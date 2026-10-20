using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.EntityFrameworkCore;
using HealthTrack.Services;
using HealthTrack.Models;
using HealthTrack.Data;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace HealthTrack.Tests.Services
{
    [TestClass]
    public class NotificationServiceTests
    {
        [TestMethod]
        public void AddNotification_DuplicateReminderKey_DoesNotCreateSecondRow()
        {
            string userId = "user-test-id";
            string key = "APPT-24-5";
            
            var notifications = new List<Notification>
            {
                new Notification { UserId = userId, ReminderKey = key, Message = "Reminder 1", IsRead = false }
            };

            var serviceMockable = new NotificationService(null!);
            bool added = serviceMockable.TryAddNotificationInMemory(notifications, userId, (NotificationType)0, "Reminder 2", key);

            Assert.IsFalse(added);
            Assert.HasCount(1, notifications);
        }

        [TestMethod]
        public async Task GenerateDueReminders_MultipleCalls_CreatesOnlyOne24HourReminder()
        {
            var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(databaseName: "HealthTrack_ReminderTest_" + Guid.NewGuid())
                .Options;

            using var context = new ApplicationDbContext(dbOptions);
            var service = new NotificationService(context);

            string userId = "client-test-id";
            DateTime now = DateTime.UtcNow;

            var appointment = new Appointment
            {
                Id = 10,
                ClientId = userId,
                StartUtc = now.AddHours(23),
                Status = AppointmentStatus.Approved
            };
            context.Appointments.Add(appointment);
            await context.SaveChangesAsync();

            await service.GenerateDueRemindersAsync(userId, now);
            await service.GenerateDueRemindersAsync(userId, now);
            await service.GenerateDueRemindersAsync(userId, now);

            int reminderCount = await context.Notifications
                .CountAsync(n => n.UserId == userId && n.ReminderKey == "APPT-24-10");

            Assert.AreEqual(1, reminderCount);
        }

        [TestMethod]
        public async Task AddAlert_NewWorkoutPlan_CreatesClientNotification()
        {
            var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(databaseName: "HealthTrack_AlertTest_" + Guid.NewGuid())
                .Options;

            using var context = new ApplicationDbContext(dbOptions);
            var service = new NotificationService(context);

            string clientId = "client-alert-id";
            string message = "Your trainer has assigned a new workout plan.";

            await service.AddAsync(clientId, default, message, reminderKey: null);

            var notification = await context.Notifications
                .FirstOrDefaultAsync(n => n.UserId == clientId);

            Assert.IsNotNull(notification);
            Assert.AreEqual(message, notification.Message);
            Assert.IsNull(notification.ReminderKey);
        }

        [TestMethod]
        public void UnreadCount_CalculatesCorrectly()
        {
            var notifications = new List<Notification>
            {
                new Notification { IsRead = false },
                new Notification { IsRead = true },
                new Notification { IsRead = false }
            };

            int unread = NotificationService.GetUnreadCountInMemory(notifications);

            Assert.AreEqual(2, unread);
        }

        [TestMethod]
        public async Task MarkAllReadAsync_SetsUnreadCountToZero()
        {
            var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(databaseName: "HealthTrack_MarkReadTest_" + Guid.NewGuid())
                .Options;

            using var context = new ApplicationDbContext(dbOptions);
            var service = new NotificationService(context);

            string userId = "user-unread-id";
            context.Notifications.AddRange(
                new Notification { UserId = userId, Message = "Test 1", IsRead = false },
                new Notification { UserId = userId, Message = "Test 2", IsRead = false }
            );
            await context.SaveChangesAsync();

            // Act
            await service.MarkAllReadAsync(userId);

            // Assert
            int unreadCount = await service.UnreadCountAsync(userId);
            Assert.AreEqual(0, unreadCount);
        }
    }
}