using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mail;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using HealthTrack.Data;
using HealthTrack.Models;

namespace HealthTrack.Services
{
    public class NotificationService
    {
        private readonly ApplicationDbContext _context;
        private readonly IConfiguration? _configuration;

        public NotificationService(ApplicationDbContext context, IConfiguration? configuration = null)
        {
            _context = context;
            _configuration = configuration;
        }

        public async Task<bool> AddAsync(string userId, NotificationType type, string message, string? reminderKey = null, string? emailSubject = null)
        {
            if (!string.IsNullOrEmpty(reminderKey))
            {
                bool exists = await _context.Notifications
                    .AnyAsync(n => n.UserId == userId && n.ReminderKey == reminderKey);

                if (exists)
                {
                    return false;
                }
            }

            var notification = new Notification
            {
                UserId = userId,
                Type = type,
                Message = message,
                ReminderKey = reminderKey,
                CreatedAt = DateTime.UtcNow,
                IsRead = false
            };

            _context.Notifications.Add(notification);

            try
            {
                await _context.SaveChangesAsync();

                if (!string.IsNullOrEmpty(emailSubject))
                {
                    await TrySendEmailAsync(userId, emailSubject, message);
                }

                return true;
            }
            catch (DbUpdateException)
            {
                _context.Entry(notification).State = EntityState.Detached;
                return false;
            }
        }

        public async Task GenerateDueRemindersAsync(string userId, DateTime nowUtc)
        {
            NotificationType defaultType = default;

            var upcomingAppointments = await _context.Appointments
                .Where(a => a.ClientId == userId && a.Status == AppointmentStatus.Approved)
                .ToListAsync();

            foreach (var appt in upcomingAppointments)
            {
                var appTime = appt.StartUtc; 
                if (appTime > nowUtc)
                {
                    var timeUntil = appTime - nowUtc;

                    if (timeUntil.TotalHours >= 23 && timeUntil.TotalHours <= 25)
                    {
                        await AddAsync(userId, defaultType, $"Reminder: You have an appointment in 24 hours ({appTime:g}).", $"APPT-24-{appt.Id}", "Appointment Reminder");
                    }

                    if (timeUntil.TotalMinutes >= 45 && timeUntil.TotalMinutes <= 75)
                    {
                        await AddAsync(userId, defaultType, $"Reminder: You have an appointment in 1 hour ({appTime:t}).", $"APPT-1-{appt.Id}", "Appointment Reminder");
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

        public bool TryAddNotificationInMemory(List<Notification> list, string userId, NotificationType type, string message, string? reminderKey)
        {
            if (!string.IsNullOrEmpty(reminderKey) && list.Any(n => n.UserId == userId && n.ReminderKey == reminderKey))
            {
                return false;
            }

            list.Add(new Notification { UserId = userId, Type = type, Message = message, ReminderKey = reminderKey, IsRead = false });
            return true;
        }

        public static int GetUnreadCountInMemory(IEnumerable<Notification> notifications)
        {
            return notifications.Count(n => !n.IsRead);
        }
    }
}