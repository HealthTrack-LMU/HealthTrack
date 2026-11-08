using System.Data;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.ViewModels;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Services;

/// <summary>What an Administrator action did: changed, nothing to change, unknown id, refused by a rule, or failed to save.</summary>
public enum AdminActionOutcome { Done, NoChange, NotFound, Refused, Failed }

/// <summary>Result of an Administrator action. Message is always friendly text (no SQL, no exception text).</summary>
public sealed record AdminActionResult(AdminActionOutcome Outcome, string Message);

/// <summary>One page of the user list: rows, the clamped page number, the page count and the total rows.</summary>
public sealed record AdminUserPage(IReadOnlyList<AdminUserRow> Items, int Page, int Pages, int Total);

/// <summary>The "Clients without a trainer" panel: up to 10 rows and the total count.</summary>
public sealed record AdminUnassignedClients(IReadOnlyList<AdminUserRow> Items, int Total);

/// <summary>A field-level error from creating a staff account (Field is empty for a general error).</summary>
public sealed record StaffCreateError(string Field, string Message);

/// <summary>Result of creating a staff account.</summary>
public sealed record StaffCreateResult(bool Succeeded, IReadOnlyList<StaffCreateError> Errors);

/// <summary>
/// Administrator user management (REQ-FUNC-4.2 to 4.5, BR-08, BR-09): the paged user list, deactivate and reactivate,
/// trainer assignment and staff creation. Account details only; it never reads workout, meal or measurement data.
/// </summary>
public sealed class AdminUserService(
    ApplicationDbContext context,
    UserManager<ApplicationUser> users,
    NotificationService notifications,
    IAuditService audit,
    ILogger<AdminUserService> logger)
{
    private const int MaxSearchLength = 100;
    private const string CreateFailed = "We couldn't create the account. Please try again.";
    private const string SaveFailed = "The change could not be saved. Nothing was changed. Please try again.";
    private static readonly string[] Roles = [AppRoles.Client, AppRoles.Trainer, AppRoles.Administrator];
    private static readonly string[] Statuses = ["Active", "Deactivated"];

    // The few facts the guards need about one account.
    private sealed record UserFacts(string Id, string FullName, bool IsActive, string Role, string? TrainerId);

    // ---- list ----

    /// <summary>Cleans the filters: trims and caps the search, and drops a role or status that is not one of the known values.</summary>
    public static (string? Search, string? Role, string? Status) NormalizeFilters(string? search, string? role, string? status)
    {
        var s = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        if (s is { Length: > MaxSearchLength }) s = s[..MaxSearchLength];
        // "Inactive" was the old name of the "Deactivated" filter; it is still understood so old links keep working (BR-09 wording).
        var statusText = string.Equals(status?.Trim(), "Inactive", StringComparison.OrdinalIgnoreCase) ? "Deactivated" : status?.Trim();
        return (s,
            Roles.FirstOrDefault(r => string.Equals(r, role?.Trim(), StringComparison.OrdinalIgnoreCase)),
            Statuses.FirstOrDefault(x => string.Equals(x, statusText, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>One filtered, ordered page of accounts: one COUNT, then OFFSET/FETCH of only the columns the table shows (REQ-NF-PERF-1.2).</summary>
    public async Task<AdminUserPage> GetPageAsync(string? search, string? role, string? status, int page)
    {
        var (s, r, st) = NormalizeFilters(search, role, status);

        var query = from u in context.Users.AsNoTracking()
                    join ur in context.UserRoles on u.Id equals ur.UserId
                    join ro in context.Roles on ur.RoleId equals ro.Id
                    select new { User = u, RoleName = ro.Name };

        if (s is not null)
            query = query.Where(x => x.User.FullName.Contains(s) || (x.User.Email != null && x.User.Email.Contains(s)));
        if (r is not null)
            query = query.Where(x => x.RoleName == r);
        if (st is not null)
        {
            var wantActive = st == "Active";
            query = query.Where(x => x.User.IsActive == wantActive);
        }

        var total = await query.CountAsync();
        var pages = Math.Max(1, (int)Math.Ceiling(total / (double)LogPaging.PageSize));
        page = Math.Clamp(page, 1, pages);

        var items = await query
            .OrderBy(x => x.User.FullName).ThenBy(x => x.User.Id)
            .Skip((page - 1) * LogPaging.PageSize).Take(LogPaging.PageSize)
            .Select(x => new AdminUserRow(
                x.User.Id, x.User.FullName, x.User.Email ?? "", x.RoleName ?? "", x.User.IsActive, x.User.Specialty,
                x.User.Trainer != null ? x.User.Trainer.FullName : null, x.User.LastLoginAt,
                context.Users.Count(c => c.TrainerId == x.User.Id)))
            .ToListAsync();

        return new AdminUserPage(items, page, pages, total);
    }

    /// <summary>Active Clients with no trainer: up to 10 rows plus the total count (REQ-FUNC-4.5).</summary>
    public async Task<AdminUnassignedClients> GetUnassignedClientsAsync()
    {
        var query = from u in context.Users.AsNoTracking()
                    join ur in context.UserRoles on u.Id equals ur.UserId
                    join ro in context.Roles on ur.RoleId equals ro.Id
                    where ro.Name == AppRoles.Client && u.IsActive && u.TrainerId == null
                    select u;

        var total = await query.CountAsync();
        var items = await query
            .OrderBy(u => u.FullName).ThenBy(u => u.Id)
            .Take(LogPaging.PageSize)
            .Select(u => new AdminUserRow(u.Id, u.FullName, u.Email ?? "", AppRoles.Client, u.IsActive, u.Specialty, null, u.LastLoginAt, 0))
            .ToListAsync();

        return new AdminUnassignedClients(items, total);
    }

    /// <summary>Active Trainers for the assign dropdowns, by name.</summary>
    public async Task<IReadOnlyList<TrainerOption>> GetActiveTrainersAsync() =>
        await (from u in context.Users.AsNoTracking()
               join ur in context.UserRoles on u.Id equals ur.UserId
               join ro in context.Roles on ur.RoleId equals ro.Id
               where ro.Name == AppRoles.Trainer && u.IsActive
               orderby u.FullName, u.Id
               select new TrainerOption(u.Id, u.FullName)).ToListAsync();

    /// <summary>Everything the /Admin/Users page needs: the page, the unassigned panel and the trainer dropdown.</summary>
    public async Task<AdminUserListViewModel> GetListAsync(string? search, string? role, string? status, int page, string currentUserId)
    {
        var (s, r, st) = NormalizeFilters(search, role, status);
        var result = await GetPageAsync(s, r, st, page);
        var unassigned = await GetUnassignedClientsAsync();
        var trainers = await GetActiveTrainersAsync();

        return new AdminUserListViewModel
        {
            Items = result.Items,
            Page = result.Page,
            Pages = result.Pages,
            Total = result.Total,
            Search = s,
            Role = r,
            Status = st,
            UnassignedClients = unassigned.Items,
            UnassignedTotal = unassigned.Total,
            Trainers = trainers,
            CurrentUserId = currentUserId
        };
    }

    // ---- deactivate / reactivate ----

    /// <summary>Deactivates an account (BR-09): only the flag changes. Refuses your own account and the last active Administrator.</summary>
    public Task<AdminActionResult> DeactivateAsync(string adminId, string userId) => SetActiveAsync(adminId, userId, active: false);

    /// <summary>Reactivates an account; the user can log in again.</summary>
    public Task<AdminActionResult> ReactivateAsync(string adminId, string userId) => SetActiveAsync(adminId, userId, active: true);

    // Flag change and audit row in one Serializable transaction, so two Administrators cannot deactivate each other at once.
    private async Task<AdminActionResult> SetActiveAsync(string adminId, string userId, bool active)
    {
        try
        {
            await using var transaction = await context.Database.BeginTransactionAsync(IsolationLevel.Serializable);

            var target = await FindFactsAsync(userId);
            if (target is null) return new(AdminActionOutcome.NotFound, "That user was not found.");
            if (target.IsActive == active)
                return new(AdminActionOutcome.NoChange, $"{target.FullName} is already {(active ? "active" : "deactivated")}.");

            if (!active)
            {
                if (userId == adminId)
                    return new(AdminActionOutcome.Refused, "You cannot deactivate your own account.");
                if (target.Role == AppRoles.Administrator && !await AnotherActiveAdministratorExistsAsync(userId))
                    return new(AdminActionOutcome.Refused, "The last active Administrator cannot be deactivated.");
            }

            var user = await context.Users.SingleAsync(u => u.Id == userId);
            user.IsActive = active;
            await context.SaveChangesAsync();
            await audit.LogAsync(adminId, active ? "AdminReactivateUser" : "AdminDeactivateUser", userId);

            await transaction.CommitAsync();
            return new(AdminActionOutcome.Done, $"{target.FullName} was {(active ? "reactivated" : "deactivated")}.");
        }
        catch (Exception ex) when (IsDatabaseFailure(ex))
        {
            context.ChangeTracker.Clear();
            logger.LogError(ex, "Changing the active flag of user {UserId} failed.", userId);
            return new(AdminActionOutcome.Failed, SaveFailed);
        }
    }

    private Task<bool> AnotherActiveAdministratorExistsAsync(string exceptUserId) =>
        (from u in context.Users
         join ur in context.UserRoles on u.Id equals ur.UserId
         join ro in context.Roles on ur.RoleId equals ro.Id
         where ro.Name == AppRoles.Administrator && u.IsActive && u.Id != exceptUserId
         select u.Id).AnyAsync();

    // ---- assign / reassign / unassign ----

    /// <summary>
    /// Assigns (or moves) a Client to an active Trainer. The TrainerId change, the alerts and the audit row are one
    /// transaction (REQ-NF-RELY-5.4): if any alert or save fails, nothing is kept.
    /// </summary>
    public async Task<AdminActionResult> AssignAsync(string adminId, string clientId, string trainerId)
    {
        try
        {
            await using var transaction = await context.Database.BeginTransactionAsync();

            var client = await FindFactsAsync(clientId);
            if (client is null) return new(AdminActionOutcome.NotFound, "That user was not found.");
            if (client.Role != AppRoles.Client) return new(AdminActionOutcome.Refused, "Only Clients can be assigned to a trainer.");
            if (!client.IsActive) return new(AdminActionOutcome.Refused, "A deactivated Client cannot be assigned to a trainer.");

            if (string.IsNullOrWhiteSpace(trainerId)) return new(AdminActionOutcome.Refused, "Choose a trainer.");
            var trainer = await FindFactsAsync(trainerId);
            if (trainer is null || trainer.Role != AppRoles.Trainer) return new(AdminActionOutcome.Refused, "Choose a valid trainer.");
            if (!trainer.IsActive) return new(AdminActionOutcome.Refused, "A deactivated Trainer cannot receive Clients.");

            if (client.TrainerId == trainerId)
                return new(AdminActionOutcome.NoChange, $"{client.FullName} is already assigned to {trainer.FullName}.");

            var previousTrainerId = client.TrainerId;
            var user = await context.Users.SingleAsync(u => u.Id == clientId);
            user.TrainerId = trainerId;
            await context.SaveChangesAsync();

            var reassigned = previousTrainerId is not null;
            var ok = await NotifyAsync(clientId, reassigned
                    ? $"Your trainer is now {trainer.FullName}."
                    : $"You have been assigned to trainer {trainer.FullName}.")
                && await NotifyAsync(trainerId, $"{client.FullName} has been assigned to you.")
                && (!reassigned || await NotifyAsync(previousTrainerId!, $"{client.FullName} has been reassigned to another trainer."));
            if (!ok) return RollBack();

            await audit.LogAsync(adminId,
                reassigned ? "AdminReassignTrainer" : "AdminAssignTrainer",
                reassigned
                    ? $"Client {clientId}, from trainer {previousTrainerId} to trainer {trainerId}"
                    : $"Client {clientId}, trainer {trainerId}");

            await transaction.CommitAsync();
            return new(AdminActionOutcome.Done, reassigned
                ? $"{client.FullName} was reassigned to {trainer.FullName}."
                : $"{client.FullName} was assigned to {trainer.FullName}.");
        }
        catch (Exception ex) when (IsDatabaseFailure(ex))
        {
            return RollBack(ex, clientId);
        }
    }

    /// <summary>Removes a Client's trainer; the alerts, the change and the audit row are one transaction.</summary>
    public async Task<AdminActionResult> UnassignAsync(string adminId, string clientId)
    {
        try
        {
            await using var transaction = await context.Database.BeginTransactionAsync();

            var client = await FindFactsAsync(clientId);
            if (client is null) return new(AdminActionOutcome.NotFound, "That user was not found.");
            if (client.Role != AppRoles.Client) return new(AdminActionOutcome.Refused, "Only Clients have a trainer.");
            if (!client.IsActive) return new(AdminActionOutcome.Refused, "A deactivated Client cannot be changed.");
            if (client.TrainerId is null) return new(AdminActionOutcome.NoChange, $"{client.FullName} has no trainer.");

            var previousTrainerId = client.TrainerId;
            var user = await context.Users.SingleAsync(u => u.Id == clientId);
            user.TrainerId = null;
            await context.SaveChangesAsync();

            if (!await NotifyAsync(clientId, "You are no longer assigned to a trainer.")
                || !await NotifyAsync(previousTrainerId, $"{client.FullName} is no longer assigned to you."))
                return RollBack();

            await audit.LogAsync(adminId, "AdminUnassignTrainer", $"Client {clientId}, trainer {previousTrainerId}");

            await transaction.CommitAsync();
            return new(AdminActionOutcome.Done, $"{client.FullName} no longer has a trainer.");
        }
        catch (Exception ex) when (IsDatabaseFailure(ex))
        {
            return RollBack(ex, clientId);
        }
    }

    // AddAsync catches its own save errors and returns Failed, so the result must be checked (it does not throw).
    private async Task<bool> NotifyAsync(string userId, string message) =>
        await notifications.AddAsync(userId, NotificationType.Alert, message) != AddResult.Failed;

    // Leaving the method without CommitAsync rolls the transaction back; the tracked entities are dropped too.
    private AdminActionResult RollBack(Exception? ex = null, string? userId = null)
    {
        context.ChangeTracker.Clear();
        if (ex is not null) logger.LogError(ex, "Changing the trainer of user {UserId} failed.", userId);
        return new(AdminActionOutcome.Failed, SaveFailed);
    }

    // ---- staff creation (REQ-FUNC-1.3) ----

    /// <summary>
    /// Creates a Trainer or Administrator with its role and audit row in one transaction, so a failed step leaves no orphan user.
    /// The role must already be restricted to Trainer or Administrator by the ViewModel (BR-01).
    /// </summary>
    public async Task<StaffCreateResult> CreateStaffAsync(string adminId, CreateStaffViewModel model)
    {
        var email = model.Email.Trim();
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            FullName = model.FullName.Trim(),
            Specialty = model.Role == AppRoles.Trainer ? model.Specialty!.Trim() : null,
            IsActive = true
        };
        PlaceholderProfile.Apply(user);

        try
        {
            await using var transaction = await context.Database.BeginTransactionAsync();

            var created = await users.CreateAsync(user, model.TemporaryPassword);
            if (!created.Succeeded)
                return new StaffCreateResult(false, created.Errors.Select(MapIdentityError).ToList());

            var inRole = await users.AddToRoleAsync(user, model.Role);
            if (!inRole.Succeeded)
            {
                // Leaving the transaction uncommitted removes the half-created user.
                logger.LogError("Adding a new staff user to a role failed: {Errors}", string.Join(", ", inRole.Errors.Select(e => e.Code)));
                return Failed();
            }

            await audit.LogAsync(adminId, "AdminCreateUser", $"Created user {user.Id} as {model.Role}");
            await transaction.CommitAsync();
            return new StaffCreateResult(true, []);
        }
        catch (DbUpdateException ex)
        {
            context.ChangeTracker.Clear();
            logger.LogError(ex, "Creating a staff account failed while saving.");
            return Failed();
        }

        static StaffCreateResult Failed() => new(false, [new StaffCreateError(string.Empty, CreateFailed)]);
    }

    private static StaffCreateError MapIdentityError(IdentityError error) => error.Code switch
    {
        nameof(IdentityErrorDescriber.DuplicateEmail) or nameof(IdentityErrorDescriber.DuplicateUserName) =>
            new(nameof(CreateStaffViewModel.Email), "That email address is already registered."),
        var code when code.StartsWith("Password", StringComparison.Ordinal) =>
            new(nameof(CreateStaffViewModel.TemporaryPassword), error.Description),
        _ => new(string.Empty, CreateFailed)
    };

    // ---- helpers ----

    // Name, active flag, role and trainer of one account, or null when it does not exist.
    private Task<UserFacts?> FindFactsAsync(string id) =>
        (from u in context.Users.AsNoTracking()
         join ur in context.UserRoles on u.Id equals ur.UserId
         join ro in context.Roles on ur.RoleId equals ro.Id
         where u.Id == id
         select new UserFacts(u.Id, u.FullName, u.IsActive, ro.Name ?? "", u.TrainerId)).FirstOrDefaultAsync();

    // A save error or a SQL deadlock/serialization failure: expected, shown as a friendly message (REQ-NF-RELY-5.5).
    private static bool IsDatabaseFailure(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException!)
            if (e is DbUpdateException || e is SqlException { Number: 1205 }) return true;
        return false;
    }
}
