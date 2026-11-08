using System.Net;
using System.Net.Mail;

namespace HealthTrack.Services;

/// <summary>
/// Sends mail through the SMTP server named in the Smtp configuration section. With no Smtp:Host nothing is sent
/// (in-app notifications only). Failures are logged without the address, subject, body or password.
/// </summary>
public class SmtpEmailSender(IConfiguration configuration, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    private const int TimeoutMilliseconds = 5000;

    public async Task<bool> SendAsync(string toAddress, string subject, string body)
    {
        var host = configuration["Smtp:Host"];
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        try
        {
            var port = int.TryParse(configuration["Smtp:Port"], out var p) ? p : 587;
            var sender = configuration["Smtp:SenderEmail"];
            if (string.IsNullOrWhiteSpace(sender)) sender = "noreply@healthtrack.local";
            var enableSsl = !bool.TryParse(configuration["Smtp:EnableSsl"], out var ssl) || ssl;

            using var client = new SmtpClient(host, port) { EnableSsl = enableSsl, Timeout = TimeoutMilliseconds };
            var user = configuration["Smtp:User"];
            if (!string.IsNullOrEmpty(user))
            {
                client.Credentials = new NetworkCredential(user, configuration["Smtp:Password"]);
            }

            using var mail = new MailMessage(sender, toAddress, subject, body);

            // SmtpClient.Timeout is documented for synchronous sends, so the whole send is also capped here.
            try
            {
                await client.SendMailAsync(mail).WaitAsync(TimeSpan.FromMilliseconds(TimeoutMilliseconds));
            }
            catch (TimeoutException)
            {
                client.SendAsyncCancel();
                logger.LogWarning("Reminder email could not be sent (Timeout).");
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            // Only the kind of failure is logged: messages from the mail stack can quote the recipient.
            logger.LogWarning("Reminder email could not be sent ({Reason}).",
                ex is SmtpException smtp ? $"{nameof(SmtpException)} {smtp.StatusCode}" : ex.GetType().Name);
            return false;
        }
    }
}
