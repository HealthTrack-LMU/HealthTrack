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

            var ranked = ReportService.RankPopularRoutines(logs);

            Assert.AreEqual(2, ranked.Count);
            Assert.AreEqual("Squat", ranked.First().ExerciseName);
            Assert.AreEqual(5, ranked.First().Count);
            Assert.AreEqual("Lunge", ranked.Last().ExerciseName);
            Assert.AreEqual(2, ranked.Last().Count);
        }

        [TestMethod]
        public void ExportClientPerformanceCsv_ThreeRows_ReturnsHeaderAndThreeDataRows()
        {
            var data = new List<ClientPerformanceDto>
            {
                new ClientPerformanceDto { ClientName = "Client A", Adherence = "80%", WeightChange = "-1.0 kg", WorkoutsCount = 5, CaloriesBurned = 1500 },
                new ClientPerformanceDto { ClientName = "Client B", Adherence = "90%", WeightChange = "-0.5 kg", WorkoutsCount = 6, CaloriesBurned = 1800 },
                new ClientPerformanceDto { ClientName = "Client C", Adherence = "70%", WeightChange = "+0.2 kg", WorkoutsCount = 3, CaloriesBurned = 900 }
            };

            var csvBytes = ReportService.GenerateClientPerformanceCsv(data);
            var csvString = System.Text.Encoding.UTF8.GetString(csvBytes);
            var lines = csvString.Split(new[] { "\r\n", "\n" }, System.StringSplitOptions.RemoveEmptyEntries);

            Assert.AreEqual(4, lines.Length);
            Assert.IsTrue(lines[0].Contains("Client"));
        }
    }
}