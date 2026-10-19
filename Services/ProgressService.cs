using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using HealthTrack.Data;
using HealthTrack.Models;

namespace HealthTrack.Services
{
    public class ProgressService
    {
        private readonly ApplicationDbContext _context;

        public ProgressService(ApplicationDbContext context)
        {
            _context = context;
        }

        public decimal CalculateBmi(decimal weightKg, decimal heightCm)
        {
            if (heightCm <= 0) return 0m;
            decimal heightM = heightCm / 100m;
            decimal bmi = weightKg / (heightM * heightM);
            return Math.Round(bmi, 1, MidpointRounding.AwayFromZero);
        }

        public string GetBmiCategory(decimal bmi)
        {
            if (bmi < 18.5m) return "Underweight";
            if (bmi >= 18.5m && bmi <= 24.9m) return "Normal";
            if (bmi >= 25.0m && bmi <= 29.9m) return "Overweight";
            return "Obese";
        }

        public async Task<List<WeightTrendDto>> GetWeightTrendAsync(string clientId, int days)
        {
            DateOnly cutoffDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-days));

            var measurements = await _context.HealthMeasurements
                .Where(m => m.ClientId == clientId && m.MeasuredOn >= cutoffDate)
                .OrderBy(m => m.MeasuredOn)
                .ToListAsync();

            return measurements.Select(m => new WeightTrendDto
            {
                Date = m.MeasuredOn.ToString("yyyy-MM-dd"),
                Weight = m.WeightKg,
                Bmi = CalculateBmi(m.WeightKg, m.HeightCm)
            }).ToList();
        }

        public List<HealthMeasurement> FilterWeightTrend(IEnumerable<HealthMeasurement> measurements, int days)
        {
            DateOnly cutoffDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-days));
            return measurements.Where(m => m.MeasuredOn >= cutoffDate).OrderBy(m => m.MeasuredOn).ToList();
        }
    }

    public class WeightTrendDto
    {
        public string Date { get; set; } = string.Empty;
        public decimal Weight { get; set; }
        public decimal Bmi { get; set; }
    }
}