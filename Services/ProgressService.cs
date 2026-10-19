using System;

namespace HealthTrack.Services
{
    public class ProgressService
    {
        /// <summary>
        /// Calculates Body Mass Index from weight in kg and height in cm.
        /// Formula: weight / (heightInMeters ^ 2), rounded to 1 decimal place.
        /// </summary>
        public decimal CalculateBmi(decimal weightKg, decimal heightCm)
        {
            if (heightCm <= 0) return 0m;
            decimal heightM = heightCm / 100m;
            decimal bmi = weightKg / (heightM * heightM);
            return Math.Round(bmi, 1, MidpointRounding.AwayFromZero);
        }

        /// <summary>
        /// Determines the standard WHO BMI category range.
        /// </summary>
        public string GetBmiCategory(decimal bmi)
        {
            if (bmi < 18.5m) return "Underweight";
            if (bmi >= 18.5m && bmi <= 24.9m) return "Normal";
            if (bmi >= 25.0m && bmi <= 29.9m) return "Overweight";
            return "Obese";
        }
    }
}