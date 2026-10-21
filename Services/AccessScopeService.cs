using System.Linq.Expressions;
using System.Security.Claims;
using HealthTrack.Data;
using HealthTrack.Models;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Services;

/// <summary>
/// Ownership rules for personal data. A Trainer's access follows ApplicationUser.TrainerId (Appendix B.1): unassigning or
/// reassigning a Client ends it at once. Where a user holds several roles the most restrictive reading wins
/// (Administrator, then Trainer, then Client).
/// </summary>
public class AccessScopeService(IHttpContextAccessor httpContextAccessor, ApplicationDbContext context) : IAccessScopeService
{
    private ClaimsPrincipal? Principal => httpContextAccessor.HttpContext?.User;

    public string? UserId => Principal?.Identity?.IsAuthenticated == true ? Principal.FindFirstValue(ClaimTypes.NameIdentifier) : null;

    public bool IsAdministrator => UserId is not null && Principal!.IsInRole(AppRoles.Administrator);
    public bool IsTrainer => UserId is not null && !IsAdministrator && Principal!.IsInRole(AppRoles.Trainer);
    public bool IsClient => UserId is not null && !IsAdministrator && !IsTrainer && Principal!.IsInRole(AppRoles.Client);

    public async Task<bool> CanAccessClientAsync(string? clientId, CancellationToken cancellationToken = default)
    {
        var me = UserId;
        if (me is null || string.IsNullOrEmpty(clientId))
        {
            return false;
        }

        if (IsClient)
        {
            return me == clientId;
        }

        if (IsTrainer)
        {
            return await IsAssignedAsync(me, clientId, cancellationToken);
        }

        return false;
    }

    public async Task<bool> IsAssignedAsync(string? trainerId, string? clientId, CancellationToken cancellationToken = default) =>
        !string.IsNullOrWhiteSpace(trainerId) && !string.IsNullOrWhiteSpace(clientId)
        && await context.Users.AnyAsync(u => u.Id == clientId && u.TrainerId == trainerId, cancellationToken);

    public IQueryable<T> ScopeToCurrentUser<T>(IQueryable<T> query, Expression<Func<T, string>> ownerId)
    {
        var me = UserId;

        if (IsClient)
        {
            // Read through a holder object so EF sends the id as a SQL parameter, not as a literal.
            var holder = Expression.Property(Expression.Constant(new IdHolder(me!)), nameof(IdHolder.Value));
            var equals = Expression.Equal(ownerId.Body, holder);
            return query.Where(Expression.Lambda<Func<T, bool>>(equals, ownerId.Parameters));
        }

        if (IsTrainer)
        {
            // owner IN (SELECT Id FROM AspNetUsers WHERE TrainerId = me), evaluated in the database.
            var assigned = context.Users.Where(u => u.TrainerId == me).Select(u => u.Id);
            var contains = Expression.Call(typeof(Queryable), nameof(Queryable.Contains), [typeof(string)], assigned.Expression, ownerId.Body);
            return query.Where(Expression.Lambda<Func<T, bool>>(contains, ownerId.Parameters));
        }

        // Administrators, anonymous users and unknown roles get no individual rows (BR-08).
        return query.Where(_ => false);
    }

    public async Task<AggregateCounts?> GetAggregateCountsAsync(CancellationToken cancellationToken = default)
    {
        if (!IsAdministrator)
        {
            return null;
        }

        Task<int> InRole(string role) =>
            (from ur in context.UserRoles
             join r in context.Roles on ur.RoleId equals r.Id
             where r.Name == role
             select ur.UserId).CountAsync(cancellationToken);

        // Sequential awaits: one DbContext cannot run two queries at the same time.
        var clients = await InRole(AppRoles.Client);
        var trainers = await InRole(AppRoles.Trainer);
        var administrators = await InRole(AppRoles.Administrator);
        var assigned = await context.Users.CountAsync(u => u.TrainerId != null, cancellationToken);

        return new AggregateCounts(
            clients, trainers, administrators, assigned,
            await context.WorkoutLogs.CountAsync(cancellationToken),
            await context.MealLogs.CountAsync(cancellationToken),
            await context.HealthMeasurements.CountAsync(cancellationToken),
            await context.Appointments.CountAsync(cancellationToken));
    }

    private sealed record IdHolder(string Value);
}
