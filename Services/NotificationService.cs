using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using HealthTrack.Data;
using HealthTrack.Models;

namespace HealthTrack.Services
{
    public class NotificationService
    {
        private readonly ApplicationDbContext _context;

        public NotificationService(ApplicationDbContext context)
        {
            _context = context;
        }

        /// <summary>
        /// Adds a notification, reminder, or event alert (REQ-FUNC-8.1, 8.2, BR-10).
        /// If a reminderKey is provided, enforces duplicate protection. Alerts with a null/empty key are always added.
        /// </summary>
        public async Task<bool> AddAsync(string userId, NotificationType type, string message, string? reminderKey = null)
        {
            if (!string.IsNullOrEmpty(reminderKey))
            {
                bool exists = await _context.Notifications
                    .AnyAsync(n => n.UserId == userId && n.ReminderKey == reminderKey);

                if (exists)
                {
                    return false; // Prevent duplication for reminders with keys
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
                return true;
            }
            catch (DbUpdateException)
            {
                // Catch unique-index constraint violation and treat as already created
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
                        await AddAsync(userId, defaultType, $"Reminder: You have an appointment in 24 hours ({appTime:g}).", $"APPT-24-{appt.Id}");
                    }

                    if (timeUntil.TotalMinutes >= 45 && timeUntil.TotalMinutes <= 75)
                    {
                        await AddAsync(userId, defaultType, $"Reminder: You have an appointment in 1 hour ({appTime:t}).", $"APPT-1-{appt.Id}");
                    }
                }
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