using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using HealthTrack.Data;
using HealthTrack.Models;
using HealthTrack.ViewModels;

namespace HealthTrack.Services
{
    /// <summary>What happened when a notification was added (REQ-FUNC-8.3).</summary>
    public enum AddResult
    {
        Created,    // a new row was saved
        Duplicate,  // the same (UserId, ReminderKey) already exists
        Failed      // the save failed for another reason (logged)
    }

    /// <summary>One page of a user's notifications: the rows, the (clamped) page number, the page count and the user's total unread count.</summary>
    public sealed record NotificationPage(IReadOnlyList<NotificationRow> Items, int Page, int Pages, int UnreadCount);

    public class NotificationService
    {
        // SQL Server errors for a unique index violation: unique index (2601) and unique constraint (2627).
        private const int UniqueIndexViolation = 2601;
        private const int UniqueConstraintViolation = 2627;

        private readonly ApplicationDbContext _context;
        private readonly TimeProvider _time;
        private readonly ILogger<NotificationService> _logger;
        private readonly IEmailSender? _emailSender;

        public NotificationService(
            ApplicationDbContext context,
            TimeProvider? timeProvider = null,
            ILogger<NotificationService>? logger = null,
            IEmailSender? emailSender = null)
        {
            _context = context;
            _time = timeProvider ?? TimeProvider.System;
            _logger = logger ?? NullLogger<NotificationService>.Instance;
            _emailSender = emailSender;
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

        // One reminder that is due now: what to store, before we know whether it already exists.
        private sealed record DueReminder(
            string Key, NotificationType Type, string Message, string RelatedType, int RelatedId, string? EmailSubject = null);

        // Creates the reminders due for this user now (REQ-FUNC-8.1, Appendix C.4). Safe to call on every page load.
        public async Task GenerateDueRemindersAsync(string userId, DateTime nowUtc)
        {
            // Only the three flags are read; a switched-off type creates nothing (REQ-FUNC-8.5).
            var flags = await _context.Users.AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => new { u.WorkoutReminders, u.MealReminders, u.AppointmentReminders })
                .FirstOrDefaultAsync();
            if (flags is null || !(flags.WorkoutReminders || flags.MealReminders || flags.AppointmentReminders))
            {
                return;
            }

            // The user's own calendar day, from the injected clock's zone.
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, _time.LocalTimeZone));

            var due = new List<DueReminder>();
            if (flags.AppointmentReminders) due.AddRange(await DueAppointmentRemindersAsync(userId, nowUtc));
            if (flags.WorkoutReminders) due.AddRange(await DueWorkoutRemindersAsync(userId, today));
            if (flags.MealReminders) due.AddRange(await DueMealRemindersAsync(userId, today));
            if (due.Count == 0)
            {
                return;
            }

            // One query finds the keys that already exist; only the missing ones are inserted.
            var keys = due.Select(d => d.Key).ToList();
            var existing = (await _context.Notifications.AsNoTracking()
                .Where(n => n.UserId == userId && n.ReminderKey != null && keys.Contains(n.ReminderKey))
                .Select(n => n.ReminderKey!)
                .ToListAsync()).ToHashSet();

            foreach (var reminder in due.Where(d => !existing.Contains(d.Key)))
            {
                // Duplicate is normal (another request won the race); Failed is logged by AddAsync and skipped.
                await AddAsync(userId, reminder.Type, reminder.Message, reminder.Key, reminder.EmailSubject,
                    reminder.RelatedType, reminder.RelatedId);
            }
        }

        // Approved future appointments within 24 h where the user is Client or Provider: keys APPT-24 and APPT-1 (BR-10).
        private async Task<List<DueReminder>> DueAppointmentRemindersAsync(string userId, DateTime nowUtc)
        {
            var horizon = nowUtc.AddHours(24);
            var upcoming = await _context.Appointments.AsNoTracking()
                .Where(a => (a.ClientId == userId || a.ProviderId == userId)
                    && a.Status == AppointmentStatus.Approved && a.StartUtc > nowUtc && a.StartUtc <= horizon)
                .Select(a => new { a.Id, a.StartUtc })   // never read the encrypted reason (runs on every page)
                .ToListAsync();

            var result = new List<DueReminder>();
            foreach (var appt in upcoming)
            {
                var local = TimeZoneInfo.ConvertTimeFromUtc(
                    DateTime.SpecifyKind(appt.StartUtc, DateTimeKind.Utc), _time.LocalTimeZone);
                var when = $"{local:dd MMM yyyy} at {local:HH:mm}";

                result.Add(new DueReminder($"APPT-24-{appt.Id}", NotificationType.AppointmentReminder,
                    $"Reminder: appointment on {when}.", "Appointment", appt.Id, "Appointment Reminder"));

                if (appt.StartUtc - nowUtc <= TimeSpan.FromHours(1))
                {
                    result.Add(new DueReminder($"APPT-1-{appt.Id}", NotificationType.AppointmentReminder,
                        $"Starting soon: appointment on {when}.", "Appointment", appt.Id, "Appointment Reminder"));
                }
            }

            return result;
        }

        // Items of the user's active workout plans that fall on today's weekday and are not logged yet today.
        private async Task<List<DueReminder>> DueWorkoutRemindersAsync(string userId, DateOnly today)
        {
            var weekday = today.DayOfWeek;
            var items = await _context.WorkoutPlanItems.AsNoTracking()
                .Where(i => i.WorkoutPlan.ClientId == userId && i.WorkoutPlan.IsActive
                    && i.WorkoutPlan.StartDate <= today && i.WorkoutPlan.EndDate >= today
                    && i.DayOfWeek == weekday
                    && !_context.WorkoutLogs.Any(l => l.ClientId == userId && l.WorkoutPlanItemId == i.Id && l.LogDate == today))
                .Select(i => new { i.Id, i.ExerciseName, PlanTitle = i.WorkoutPlan.Title })
                .ToListAsync();

            return items.Select(i => new DueReminder($"WORKOUT-{i.Id}-{today:yyyy-MM-dd}", NotificationType.WorkoutReminder,
                $"Today's workout: {i.ExerciseName} ({i.PlanTitle}).", "WorkoutPlanItem", i.Id)).ToList();
        }

        // Items of the user's active diet plans covering today (no time of day exists, so one reminder per item per day).
        private async Task<List<DueReminder>> DueMealRemindersAsync(string userId, DateOnly today)
        {
            var items = await _context.DietPlanItems.AsNoTracking()
                .Where(i => i.DietPlan.ClientId == userId && i.DietPlan.IsActive
                    && i.DietPlan.StartDate <= today && i.DietPlan.EndDate >= today)
                .Select(i => new { i.Id, i.MealType, i.Description })
                .ToListAsync();

            return items.Select(i => new DueReminder($"MEAL-{i.Id}-{today:yyyy-MM-dd}", NotificationType.MealReminder,
                $"Today's meal: {i.MealType} - {i.Description}.", "DietPlanItem", i.Id)).ToList();
        }

        // Optional email copy of a newly created reminder (REQ-FUNC-8.6). Never throws: the in-app row is already saved.
        private async Task TrySendEmailAsync(string userId, string subject, string body)
        {
            if (_emailSender is null) return;

            try
            {
                var email = await _context.Users.AsNoTracking()
                    .Where(u => u.Id == userId).Select(u => u.Email).FirstOrDefaultAsync();
                if (string.IsNullOrWhiteSpace(email)) return;

                await _emailSender.SendAsync(email, subject, body);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Reminder email step failed for user {UserId}.", userId);
            }
        }

        // One page of the user's notifications, newest first, 10 per page. The page number is clamped to a valid page.
        public async Task<NotificationPage> GetPageAsync(string userId, int page)
        {
            var query = _context.Notifications.AsNoTracking().Where(n => n.UserId == userId);

            var total = await query.CountAsync();
            var pages = Math.Max(1, (int)Math.Ceiling(total / (double)LogPaging.PageSize));
            page = Math.Clamp(page, 1, pages);

            var items = await query
                .OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id)
                .Skip((page - 1) * LogPaging.PageSize).Take(LogPaging.PageSize)
                .Select(n => new NotificationRow(n.Id, n.Type, n.Message, n.IsRead, n.CreatedAt))
                .ToListAsync();

            var unread = await _context.Notifications.AsNoTracking().CountAsync(n => n.UserId == userId && !n.IsRead);

            return new NotificationPage(items, page, pages, unread);
        }

        // Removes the APPT- reminders of one appointment for everyone (client and provider) so new ones can follow its new
        // time, or none stay after it ends. Alerts (no reminder key) are never touched. Does nothing if there are none.
        public async Task ClearAppointmentRemindersAsync(int appointmentId)
        {
            var rows = await _context.Notifications
                .Where(n => n.RelatedType == "Appointment" && n.RelatedId == appointmentId
                    && n.ReminderKey != null && n.ReminderKey.StartsWith("APPT-"))
                .ToListAsync();
            if (rows.Count == 0)
            {
                return;
            }

            _context.Notifications.RemoveRange(rows);
            await _context.SaveChangesAsync();
        }

        // The user's newest notifications for the dashboard panel: narrow projection, Take in SQL, no tracking.
        public async Task<IReadOnlyList<NotificationRow>> GetRecentAsync(string userId, int count = 3)
        {
            return await _context.Notifications.AsNoTracking()
                .Where(n => n.UserId == userId)
                .OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id)
                .Take(Math.Clamp(count, 1, 50))
                .Select(n => new NotificationRow(n.Id, n.Type, n.Message, n.IsRead, n.CreatedAt))
                .ToListAsync();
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