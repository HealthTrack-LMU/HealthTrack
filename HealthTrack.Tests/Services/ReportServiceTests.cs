using Microsoft.VisualStudio.TestTools.UnitTesting;
using HealthTrack.Services;
using HealthTrack.Models;
using System.Collections.Generic;
using System.Linq;

namespace HealthTrack.Tests.Services
{
    [TestClass]
    public class ReportServiceTests
    {
        [TestMethod]
        public void GetPopularRoutines_RanksByCountDescending()
        {
            // Arrange (Given Squat logged 5 times and Lunge 2 times)
            var logs = new List<WorkoutLog>
            {
                new WorkoutLog { ExerciseName = "Lunge" },
                new WorkoutLog { ExerciseName = "Squat" },
                new WorkoutLog { ExerciseName = "Squat" },
                new WorkoutLog { ExerciseName = "Lunge" },
                new WorkoutLog { ExerciseName = "Squat" },
                new WorkoutLog { ExerciseName = "Squat" },
                new WorkoutLog { ExerciseName = "Squat" }
            };

            // Act
            var ranked = ReportService.RankPopularRoutines(logs);

            // Assert (Then Squat ranks above Lunge)
            Assert.AreEqual(2, ranked.Count);
            Assert.AreEqual("Squat", ranked.First().ExerciseName);
            Assert.AreEqual(5, ranked.First().Count);
            Assert.AreEqual("Lunge", ranked.Last().ExerciseName);
            Assert.AreEqual(2, ranked.Last().Count);
        }
    }
}