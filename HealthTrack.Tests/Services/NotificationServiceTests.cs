using Microsoft.VisualStudio.TestTools.UnitTesting;
using HealthTrack.Services;
using HealthTrack.Models;
using System.Collections.Generic;
using System.Linq;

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
            // Cast integer 0 to NotificationType to bypass enum naming mismatches
            bool added = serviceMockable.TryAddNotificationInMemory(notifications, userId, (NotificationType)0, "Reminder 2", key);

            Assert.IsFalse(added);
            Assert.HasCount(1, notifications);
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
    }
}