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
        /// Adds a notification or reminder. Enforces duplicate protection via ReminderKey (REQ-FUNC-8.3, BR-10).
        /// If a reminder with the same UserId and ReminderKey already exists, it is ignored.
        /// </summary>
        public async Task<bool> AddAsync(string userId, NotificationType type, string message, string? reminderKey = null)
        {
            // If it's a reminder with a key, check if it already exists
            if (!string.IsNullOrEmpty(reminderKey))
            {
                bool exists = await _context.Notifications
                    .AnyAsync(n => n.UserId == userId && n.ReminderKey == reminderKey);

                if (exists)
                {
                    return false; // Prevent duplication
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
                // Catch unique-index constraint violation and treat as already created (Appendix B.5)
                _context.Entry(notification).State = EntityState.Detached;
                return false;
            }
        }

        /// <summary>
        /// Returns the count of unread notifications for a user.
        /// </summary>
        public async Task<int> UnreadCountAsync(string userId)
        {
            return await _context.Notifications
                .CountAsync(n => n.UserId == userId && !n.IsRead);
        }

        /// <summary>
        /// Marks a specific notification as read.
        /// </summary>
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

        /// <summary>
        /// Marks all unread notifications as read for a given user.
        /// </summary>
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

        // --- In-Memory Helpers for Unit Testing ---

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