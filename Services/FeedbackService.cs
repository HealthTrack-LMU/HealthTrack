using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Services;

/// <summary>
/// Trainer feedback for Clients (Appendix B.5): reading the newest message, the Trainer's history, and sending
/// (REQ-FUNC-3.4). The message is encrypted and decrypted here only (REQ-NF-SEC-3.3).
/// </summary>
public sealed class FeedbackService(
    ApplicationDbContext context,
    IEncryptionService encryption,
    ILogger<FeedbackService> logger,
    IAccessScopeService scope,
    NotificationService notifications,
    IAuditService audit,
    TimeProvider time)
{
    /// <summary>Longest message allowed after trimming (REQ-FUNC-3.4).</summary>
    public const int MaxMessageLength = 1000;

    private const string SendFailed = "Your feedback could not be sent. Please try again.";

    /// <summary>
    /// The newest feedback row of the given Client (REQ-FUNC-2.5) with the trainer's name. If the stored text cannot be
    /// decrypted, the error is logged (the exception holds no ciphertext) and a neutral Unreadable result is returned, so
    /// the dashboard still renders.
    /// </summary>
    public async Task<ClientFeedback> GetLatestForClientAsync(string clientId)
    {
        var row = await context.Feedbacks.AsNoTracking()
            .Where(f => f.ClientId == clientId)
            .OrderByDescending(f => f.CreatedAt).ThenByDescending(f => f.Id)
            .Select(f => new { f.Id, f.MessageEnc, TrainerName = f.Trainer.FullName, f.CreatedAt })
            .FirstOrDefaultAsync();

        if (row is null)
        {
            return ClientFeedback.None;
        }

        return TryRead(row.Id, row.MessageEnc) is { } message
            ? new ClientFeedback(FeedbackStatus.Available, message, row.TrainerName, row.CreatedAt)
            : new ClientFeedback(FeedbackStatus.Unreadable, null, row.TrainerName, row.CreatedAt);
    }

    /// <summary>
    /// The feedback one Trainer sent to one Client, newest first, decrypted (a row that cannot be decrypted has a null
    /// Message). The caller has already checked that the Trainer may see this Client. At most 20 rows are returned.
    /// </summary>
    public async Task<IReadOnlyList<FeedbackHistoryRow>> GetHistoryAsync(string trainerId, string clientId)
    {
        var rows = await context.Feedbacks.AsNoTracking()
            .Where(f => f.ClientId == clientId && f.TrainerId == trainerId)
            .OrderByDescending(f => f.CreatedAt).ThenByDescending(f => f.Id)
            .Take(20)
            .Select(f => new { f.Id, f.MessageEnc, f.CreatedAt })
            .ToListAsync();

        return rows.Select(r => new FeedbackHistoryRow(r.CreatedAt, TryRead(r.Id, r.MessageEnc))).ToList();
    }

    /// <summary>
    /// Sends feedback from the signed-in Trainer to an assigned Client (REQ-FUNC-3.4, BR-03). The message is trimmed and must be
    /// 1 to 1000 characters. In ONE transaction: the encrypted feedback row, an Alert for the Client (without the text), and an
    /// audit row (without the text). If any step fails nothing is kept (REQ-NF-RELY-5.4). A deactivated assigned Client can still
    /// receive feedback (BR-09: history is kept).
    /// </summary>
    public async Task<ServiceResult> SendAsync(string clientId, string? message)
    {
        // The Trainer is the signed-in principal, and must be assigned to this Client.
        if (!scope.IsTrainer || scope.UserId is not { } trainerId || !await scope.CanAccessClientAsync(clientId))
        {
            return ServiceResult.Forbidden();
        }

        var text = (message ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return ServiceResult.Invalid("Message", "Please write a message.");
        }

        if (text.Length > MaxMessageLength)
        {
            return ServiceResult.Invalid("Message", $"The message can be at most {MaxMessageLength} characters.");
        }

        try
        {
            await using var transaction = await context.Database.BeginTransactionAsync();

            var trainerName = await context.Users.AsNoTracking().Where(u => u.Id == trainerId).Select(u => u.FullName).FirstOrDefaultAsync()
                ?? "Your trainer";
            var feedback = new Feedback
            {
                TrainerId = trainerId,
                ClientId = clientId,
                MessageEnc = encryption.Encrypt(text)!,
                CreatedAt = time.GetUtcNow().UtcDateTime
            };
            context.Feedbacks.Add(feedback);
            await context.SaveChangesAsync();

            // AddAsync saves by itself and returns Failed instead of throwing, so the result must be checked.
            if (await notifications.AddAsync(clientId, NotificationType.Alert, $"{trainerName} left feedback on your progress.") == AddResult.Failed)
            {
                context.ChangeTracker.Clear();
                return ServiceResult.Failed(SendFailed);
            }

            await audit.LogAsync(trainerId, "TrainerSentFeedback", clientId);
            await transaction.CommitAsync();
            return ServiceResult.Ok(feedback.Id);
        }
        catch (DbUpdateException ex)   // includes DbUpdateConcurrencyException
        {
            context.ChangeTracker.Clear();
            logger.LogError(ex, "Sending feedback to client {ClientId} failed while saving.", clientId);
            return ServiceResult.Failed(SendFailed);
        }
    }

    // The decrypted text, or null when it cannot be decrypted (logged without ciphertext).
    private string? TryRead(int feedbackId, string messageEnc)
    {
        if (encryption.TryDecrypt(messageEnc, out var plain))
        {
            return plain;
        }

        logger.LogError("Feedback {FeedbackId} could not be decrypted and is not shown.", feedbackId);
        return null;
    }
}
