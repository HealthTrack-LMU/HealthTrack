using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mail;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using HealthTrack.Data;
using HealthTrack.Models;

namespace HealthTrack.Services
{
    /// <summary>What happened when a notification was added (REQ-FUNC-8.3).</summary>
    public enum AddResult
    {
        Created,    // a new row was saved
        Duplicate,  // the same (UserId, ReminderKey) already exists
        Failed      // the save failed for another reason (logged)
    }

    public class NotificationService
    {
        // SQL Server errors for a unique index violation: unique index (2601) and unique constraint (2627).
        private const int UniqueIndexViolation = 2601;
        private const int UniqueConstraintViolation = 2627;

        private readonly ApplicationDbContext _context;
        private readonly IConfiguration? _configuration;
        private readonly TimeProvider _time;
        private readonly ILogger<NotificationService> _logger;

        public NotificationService(
            ApplicationDbContext context,
            IConfiguration? configuration = null,
            TimeProvider? timeProvider = null,
            ILogger<NotificationService>? logger = null)
        {
            _context = context;
            _configuration = configuration;
            _time = timeProvider ?? TimeProvider.System;
            _logger = logger ?? NullLogger<NotificationService>.Instance;
        }

        // Adds a notification. A reminder key makes it idempotent per user (Appendix C.4); alerts have no key.
        public async Task<AddResult> AddAsync(
            string userId, NotificationType type, string message, string? reminderKey = null,
            string? emailSubject = null, string? relatedType = null, int? relatedId = null)
        {
            if (!string.IsNullOrEmpty(reminderKey))
            {
                bool exists = await _context.Notifications
                    .AnyAsync(n => n.UserId == userId && n.ReminderKey == reminderKey);

                if (exists)
                {
                    return AddResult.Duplicate;
                }
            }

            // Notification.Message is StringLength(300).
            var text = message.Length > 300 ? message[..300] : message;

            var notification = new Notification
            {
                UserId = userId,
                Type = type,
                Message = text,
                ReminderKey = string.IsNullOrEmpty(reminderKey) ? null : reminderKey,
                RelatedType = relatedType,
                RelatedId = relatedId,
                CreatedAt = _time.GetUtcNow().UtcDateTime,
                IsRead = false
            };

            _context.Notifications.Add(notification);

            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException ex)
            {
                _context.Entry(notification).State = EntityState.Detached;

                // Another request created the same reminder between our check and our save: not an error.
                if (notification.ReminderKey is not null
                    && ex.InnerException is SqlException { Number: UniqueIndexViolation or UniqueConstraintViolation })
                {
                    return AddResult.Duplicate;
                }

                _logger.LogError(ex, "Could not save a notification for user {UserId}.", userId);
                return AddResult.Failed;
            }

            if (!string.IsNullOrEmpty(emailSubject))
            {
                await TrySendEmailAsync(userId, emailSubject, text);
            }

            return AddResult.Created;
        }

        public async Task GenerateDueRemindersAsync(string userId, DateTime nowUtc)
        {
            var upcomingAppointments = await _context.Appointments
                .Where(a => a.ClientId == userId && a.Status == AppointmentStatus.Approved)
                .AsNoTracking()
                .Select(a => new { a.Id, a.StartUtc })   // never read the encrypted reason (runs on every page)
                .ToListAsync();

            foreach (var appt in upcomingAppointments)
            {
                var appTime = appt.StartUtc; 
                if (appTime > nowUtc)
                {
                    var timeUntil = appTime - nowUtc;

                    if (timeUntil.TotalHours >= 23 && timeUntil.TotalHours <= 25)
                    {
                        await AddAsync(userId, NotificationType.AppointmentReminder, $"Reminder: You have an appointment in 24 hours ({appTime:g}).", $"APPT-24-{appt.Id}", "Appointment Reminder", "Appointment", appt.Id);
                    }

                    if (timeUntil.TotalMinutes >= 45 && timeUntil.TotalMinutes <= 75)
                    {
                        await AddAsync(userId, NotificationType.AppointmentReminder, $"Reminder: You have an appointment in 1 hour ({appTime:t}).", $"APPT-1-{appt.Id}", "Appointment Reminder", "Appointment", appt.Id);
                    }
                }
            }
        }

        private async Task TrySendEmailAsync(string userId, string subject, string body)
        {
            try
            {
                if (_configuration == null) return;
                string? smtpHost = _configuration["Smtp:Host"];
                if (string.IsNullOrEmpty(smtpHost)) return;

                var user = await _context.Users.FindAsync(userId);
                if (string.IsNullOrEmpty(user?.Email)) return;

                int port = int.TryParse(_configuration["Smtp:Port"], out var p) ? p : 587;
                string? senderEmail = _configuration["Smtp:SenderEmail"] ?? "noreply@healthtrack.local";

                using var client = new SmtpClient(smtpHost, port);
                var mailMessage = new MailMessage(senderEmail, user.Email, subject, body);
                
                await client.SendMailAsync(mailMessage);
            }
            catch
            {
                // Never fail request if email dispatch fails
            }
        }

        public async Task<int> UnreadCountAsync(string userId)
        {
            return await _context.Notifications
                .CountAsync(n => n.UserId == userId && !n.IsRead);
        }

        public async Task MarkReadAsync(int notificationId, string userId)
        {
            var notification = await _context.Notifications
                .FirstOrDefaultAsync(n => n.Id == notificationId && n.UserId == userId);

            if (notification != null && !notification.IsRead)
            {
                notification.IsRead = true;
                await _context.SaveChangesAsync();
            }
        }

        public async Task MarkAllReadAsync(string userId)
        {
            var unreadList = await _context.Notifications
                .Where(n => n.UserId == userId && !n.IsRead)
                .ToListAsync();

            foreach (var notification in unreadList)
            {
                notification.IsRead = true;
            }

            if (unreadList.Any())
            {
                await _context.SaveChangesAsync();
            }
        }
    }
}