using HealthTrack.Models;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace HealthTrack.Data;

/// <summary>EF Core context for HealthTrack: Identity tables plus the domain tables of SRS Appendix B.</summary>
public class ApplicationDbContext : IdentityDbContext<ApplicationUser>
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options)
    {
    }

    public DbSet<WorkoutPlan> WorkoutPlans => Set<WorkoutPlan>();
    public DbSet<WorkoutPlanItem> WorkoutPlanItems => Set<WorkoutPlanItem>();
    public DbSet<DietPlan> DietPlans => Set<DietPlan>();
    public DbSet<DietPlanItem> DietPlanItems => Set<DietPlanItem>();
    public DbSet<WorkoutLog> WorkoutLogs => Set<WorkoutLog>();
    public DbSet<MealLog> MealLogs => Set<MealLog>();
    public DbSet<HealthMeasurement> HealthMeasurements => Set<HealthMeasurement>();
    public DbSet<Appointment> Appointments => Set<Appointment>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<Feedback> Feedbacks => Set<Feedback>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        // Every foreign key to AspNetUsers is Restrict: users are deactivated, never deleted (BR-09),
        // and it also avoids SQL Server "multiple cascade paths" errors.
        ConfigureUsers(builder);
        ConfigureWorkoutPlans(builder);
        ConfigureDietPlans(builder);
        ConfigureLogs(builder);
        ConfigureAppointments(builder);
        ConfigureNotifications(builder);
        ConfigureFeedbackAndAudit(builder);
    }

    private static void ConfigureUsers(ModelBuilder builder)
    {
        builder.Entity<ApplicationUser>(e =>
        {
            e.ToTable("AspNetUsers");

            e.HasOne(u => u.Trainer)
                .WithMany(t => t.Clients)
                .HasForeignKey(u => u.TrainerId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict);

            e.HasIndex(u => u.TrainerId).HasDatabaseName("IX_AspNetUsers_TrainerId");

            e.Property(u => u.CreatedAt).HasDefaultValueSql("GETUTCDATE()");

            // ValueGeneratedNever stops EF treating an explicit false as "unset" and inserting the default true.
            e.Property(u => u.IsActive).HasDefaultValue(true).ValueGeneratedNever();
        });
    }

    private static void ConfigureWorkoutPlans(ModelBuilder builder)
    {
        builder.Entity<WorkoutPlan>(e =>
        {
            e.ToTable("WorkoutPlans");

            e.HasOne(p => p.Trainer).WithMany().HasForeignKey(p => p.TrainerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(p => p.Client).WithMany().HasForeignKey(p => p.ClientId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(p => p.Items).WithOne(i => i.WorkoutPlan).HasForeignKey(i => i.WorkoutPlanId).OnDelete(DeleteBehavior.Cascade);

            e.HasIndex(p => p.TrainerId);
            e.HasIndex(p => p.ClientId);

            e.Property(p => p.IsActive).HasDefaultValue(true).ValueGeneratedNever();
        });

        builder.Entity<WorkoutPlanItem>(e =>
        {
            e.ToTable("WorkoutPlanItems");

            // System.DayOfWeek is an int enum; Appendix B stores it as tinyint (0 to 6).
            e.Property(i => i.DayOfWeek).HasConversion<byte>();
        });
    }

    private static void ConfigureDietPlans(ModelBuilder builder)
    {
        builder.Entity<DietPlan>(e =>
        {
            e.ToTable("DietPlans");

            e.HasOne(p => p.Trainer).WithMany().HasForeignKey(p => p.TrainerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(p => p.Client).WithMany().HasForeignKey(p => p.ClientId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(p => p.Items).WithOne(i => i.DietPlan).HasForeignKey(i => i.DietPlanId).OnDelete(DeleteBehavior.Cascade);

            e.HasIndex(p => p.TrainerId);
            e.HasIndex(p => p.ClientId);

            e.Property(p => p.IsActive).HasDefaultValue(true).ValueGeneratedNever();
        });

        builder.Entity<DietPlanItem>(e => e.ToTable("DietPlanItems"));
    }

    private static void ConfigureLogs(ModelBuilder builder)
    {
        builder.Entity<WorkoutLog>(e =>
        {
            e.ToTable("WorkoutLogs");

            e.HasOne(l => l.Client).WithMany().HasForeignKey(l => l.ClientId).OnDelete(DeleteBehavior.Restrict);

            // Deleting a plan must never delete the client's logged history.
            e.HasOne(l => l.WorkoutPlanItem).WithMany().HasForeignKey(l => l.WorkoutPlanItemId)
                .IsRequired(false).OnDelete(DeleteBehavior.SetNull);

            e.HasIndex(l => new { l.ClientId, l.LogDate });
        });

        builder.Entity<MealLog>(e =>
        {
            e.ToTable("MealLogs");

            e.HasOne(l => l.Client).WithMany().HasForeignKey(l => l.ClientId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(l => l.DietPlanItem).WithMany().HasForeignKey(l => l.DietPlanItemId)
                .IsRequired(false).OnDelete(DeleteBehavior.SetNull);

            e.HasIndex(l => new { l.ClientId, l.LogDate });
        });

        builder.Entity<HealthMeasurement>(e =>
        {
            e.ToTable("HealthMeasurements");

            e.HasOne(m => m.Client).WithMany().HasForeignKey(m => m.ClientId).OnDelete(DeleteBehavior.Restrict);

            e.HasIndex(m => new { m.ClientId, m.MeasuredOn });
        });
    }

    private static void ConfigureAppointments(ModelBuilder builder)
    {
        builder.Entity<Appointment>(e =>
        {
            e.ToTable("Appointments");

            e.HasOne(a => a.Client).WithMany().HasForeignKey(a => a.ClientId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(a => a.Provider).WithMany().HasForeignKey(a => a.ProviderId).OnDelete(DeleteBehavior.Restrict);

            // Supports the overlap test of Appendix C.1.
            e.HasIndex(a => new { a.ProviderId, a.StartUtc, a.EndUtc });
            e.HasIndex(a => new { a.ClientId, a.StartUtc });

            e.Property(a => a.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
        });
    }

    private static void ConfigureNotifications(ModelBuilder builder)
    {
        builder.Entity<Notification>(e =>
        {
            e.ToTable("Notifications");

            e.HasOne(n => n.User).WithMany().HasForeignKey(n => n.UserId).OnDelete(DeleteBehavior.Restrict);

            e.HasIndex(n => new { n.UserId, n.IsRead });

            // Blocks duplicate reminders (Appendix C.4). The filter is essential: alerts have a null ReminderKey
            // and SQL Server treats NULLs as equal in a unique index, so each user would get only one alert.
            e.HasIndex(n => new { n.UserId, n.ReminderKey })
                .IsUnique()
                .HasFilter("[ReminderKey] IS NOT NULL");

            e.Property(n => n.IsRead).HasDefaultValue(false).ValueGeneratedNever();
            e.Property(n => n.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
        });
    }

    private static void ConfigureFeedbackAndAudit(ModelBuilder builder)
    {
        builder.Entity<Feedback>(e =>
        {
            // The table is singular (Appendix B.5) while the DbSet is Feedbacks.
            e.ToTable("Feedback");

            e.HasOne(f => f.Trainer).WithMany().HasForeignKey(f => f.TrainerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(f => f.Client).WithMany().HasForeignKey(f => f.ClientId).OnDelete(DeleteBehavior.Restrict);

            e.Property(f => f.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
        });

        builder.Entity<AuditLog>(e =>
        {
            e.ToTable("AuditLogs");

            e.HasOne(a => a.User).WithMany().HasForeignKey(a => a.UserId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);

            e.Property(a => a.CreatedAt).HasDefaultValueSql("GETUTCDATE()");
        });
    }
}
