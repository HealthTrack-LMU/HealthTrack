using HealthTrack.Data;
using HealthTrack.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Services;

/// <summary>
/// Trainer feedback for Clients (Appendix B.5). This stage only reads: the newest message for one Client, decrypted here
/// (REQ-NF-SEC-3.3); sending arrives with the Trainer feedback stage.
/// </summary>
public sealed class FeedbackService(ApplicationDbContext context, IEncryptionService encryption, ILogger<FeedbackService> logger)
{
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

        try
        {
            return new ClientFeedback(FeedbackStatus.Available, encryption.Decrypt(row.MessageEnc), row.TrainerName, row.CreatedAt);
        }
        catch (EncryptionException ex)
        {
            logger.LogError(ex, "Feedback {FeedbackId} could not be decrypted and is not shown.", row.Id);
            return new ClientFeedback(FeedbackStatus.Unreadable, null, row.TrainerName, row.CreatedAt);
        }
    }
}
