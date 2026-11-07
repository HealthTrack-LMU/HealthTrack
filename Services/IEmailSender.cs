namespace HealthTrack.Services;

/// <summary>Sends the optional email copy of an appointment reminder (REQ-FUNC-8.6).</summary>
public interface IEmailSender
{
    /// <summary>Hands one mail to the SMTP server. Never throws; returns true only when the server accepted it.</summary>
    Task<bool> SendAsync(string toAddress, string subject, string body);
}
