using Dharma.Pandit.Domain;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

// Internal, as the records of the providers.

/// <summary>Exists as soon as something was entered. Before that PanditSchedule.Initial applies, with version 1, so the first stored version is 2.</summary>
internal sealed class PanditScheduleRecord
{
    public Guid PanditId { get; set; }
    public string TimeZoneId { get; set; } = string.Empty;
    public int TravelBufferMinutes { get; set; }
    public long Version { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>One period of a normal week, in minutes on the clock of the schedule's time zone.</summary>
internal sealed class PanditWeeklyHoursRecord
{
    public Guid PanditId { get; set; }
    public DayOfWeek Weekday { get; set; }
    public int StartMinute { get; set; }
    public int EndMinute { get; set; }
}

/// <summary>An exception. It is never changed, only cancelled, and there is deliberately no column for a reason.</summary>
internal sealed class PanditCalendarEntryRecord
{
    public Guid Id { get; set; }
    public Guid PanditId { get; set; }
    public CalendarEntryKind Kind { get; set; }
    public DateOnly FirstDate { get; set; }
    public DateOnly LastDate { get; set; }
    public int? StartMinute { get; set; }
    public int? EndMinute { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public Guid? CancelledByUserId { get; set; }
    public DateTimeOffset? CancelledAtUtc { get; set; }
}

/// <summary>A PIN code to which the Pandit comes. The row goes when the PIN code is taken away; the history keeps the change.</summary>
internal sealed class PanditServiceAreaRecord
{
    public Guid PanditId { get; set; }
    public string PostalCode { get; set; } = string.Empty;
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

/// <summary>A Pooja that the Pandit performs, or performed until the last change.</summary>
internal sealed class PanditPoojaRecord
{
    public Guid PanditId { get; set; }
    public Guid PoojaId { get; set; }
    public bool IsActive { get; set; }
    public Guid UpdatedByUserId { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>One change of a schedule. Append-only.</summary>
internal sealed class PanditScheduleEventRecord
{
    public Guid Id { get; set; }
    public Guid PanditId { get; set; }
    public long ScheduleVersion { get; set; }
    public ScheduleAction Action { get; set; }
    public ScheduleActorKind ActorKind { get; set; }
    public Guid ActorUserId { get; set; }
    public string Summary { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
}

/// <summary>
/// The mapping of the schedules. MySQL cannot exclude periods that overlap; the domain checks the whole week, which is always replaced under the lock
/// of the Pandit. MySQL accepts a check whose result is NULL, so columns that may be empty are compared with IS NULL first.
/// </summary>
internal static class PanditScheduleModel
{
    private const string PeriodRule = "`StartMinute` >= 0 AND `EndMinute` <= 1440 AND `StartMinute` < `EndMinute` AND `StartMinute` % 15 = 0 AND `EndMinute` % 15 = 0";

    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PanditScheduleRecord>(entity =>
        {
            entity.ToTable("pandit_schedules", table =>
            {
                table.HasCheckConstraint("CK_pandit_schedules_time_zone", "TRIM(`TimeZoneId`) <> ''");
                table.HasCheckConstraint("CK_pandit_schedules_travel_buffer", "`TravelBufferMinutes` BETWEEN 0 AND 240 AND `TravelBufferMinutes` % 15 = 0");
                table.HasCheckConstraint("CK_pandit_schedules_version", "`Version` >= 2");
            });
            entity.HasKey(schedule => schedule.PanditId);
            entity.Property(schedule => schedule.PanditId).ValueGeneratedNever();
            entity.Property(schedule => schedule.TimeZoneId).HasMaxLength(64).IsRequired();
            // Every change locks the Pandit and compares the version; the token is the second line of defence.
            entity.Property(schedule => schedule.Version).IsConcurrencyToken();
            entity.HasOne<PanditRecord>().WithOne().HasForeignKey<PanditScheduleRecord>(schedule => schedule.PanditId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PanditWeeklyHoursRecord>(entity =>
        {
            entity.ToTable("pandit_weekly_hours", table =>
            {
                table.HasCheckConstraint("CK_pandit_weekly_hours_weekday", "CAST(`Weekday` AS BINARY) IN ('Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday')");
                table.HasCheckConstraint("CK_pandit_weekly_hours_period", PeriodRule);
            });
            entity.HasKey(period => new { period.PanditId, period.Weekday, period.StartMinute });
            entity.Property(period => period.Weekday).HasConversion<string>().HasMaxLength(10);
            entity.HasOne<PanditScheduleRecord>().WithMany().HasForeignKey(period => period.PanditId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PanditCalendarEntryRecord>(entity =>
        {
            entity.ToTable("pandit_calendar_entries", table =>
            {
                table.HasCheckConstraint("CK_pandit_calendar_entries_kind", "CAST(`Kind` AS BINARY) IN ('DayOff', 'Holiday', 'Unavailable', 'SpecialHours')");
                table.HasCheckConstraint("CK_pandit_calendar_entries_days", "`FirstDate` <= `LastDate`");
                table.HasCheckConstraint("CK_pandit_calendar_entries_times",
                    "(CAST(`Kind` AS BINARY) IN ('DayOff', 'Holiday') AND `StartMinute` IS NULL AND `EndMinute` IS NULL) OR " +
                    $"(CAST(`Kind` AS BINARY) IN ('Unavailable', 'SpecialHours') AND `FirstDate` = `LastDate` AND `StartMinute` IS NOT NULL AND `EndMinute` IS NOT NULL AND {PeriodRule})");
                table.HasCheckConstraint("CK_pandit_calendar_entries_cancelled", "(`CancelledAtUtc` IS NULL) = (`CancelledByUserId` IS NULL)");
            });
            entity.HasKey(entry => entry.Id);
            entity.Property(entry => entry.Id).ValueGeneratedNever();
            entity.Property(entry => entry.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.HasIndex(entry => new { entry.PanditId, entry.LastDate });
            entity.HasOne<PanditScheduleRecord>().WithMany().HasForeignKey(entry => entry.PanditId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(entry => entry.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(entry => entry.CancelledByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PanditServiceAreaRecord>(entity =>
        {
            entity.ToTable("pandit_service_areas", table => table.HasCheckConstraint("CK_pandit_service_areas_postal_code", "REGEXP_LIKE(`PostalCode`, '^[1-9][0-9]{5}$')"));
            entity.HasKey(area => new { area.PanditId, area.PostalCode });
            entity.Property(area => area.PostalCode).HasMaxLength(6);
            entity.HasIndex(area => new { area.PostalCode, area.PanditId });
            entity.HasOne<PanditScheduleRecord>().WithMany().HasForeignKey(area => area.PanditId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(area => area.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PanditPoojaRecord>(entity =>
        {
            entity.ToTable("pandit_poojas");
            entity.HasKey(performed => new { performed.PanditId, performed.PoojaId });
            entity.HasIndex(performed => new { performed.PoojaId, performed.IsActive, performed.PanditId });
            entity.HasOne<PanditScheduleRecord>().WithMany().HasForeignKey(performed => performed.PanditId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PoojaRecord>().WithMany().HasForeignKey(performed => performed.PoojaId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(performed => performed.UpdatedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PanditScheduleEventRecord>(entity =>
        {
            entity.ToTable("pandit_schedule_events", table =>
            {
                table.HasCheckConstraint("CK_pandit_schedule_events_action", "CAST(`Action` AS BINARY) IN ('SettingsChanged', 'HoursChanged', 'EntryAdded', 'EntryCancelled', 'ServiceAreaChanged', 'PoojasChanged')");
                table.HasCheckConstraint("CK_pandit_schedule_events_actor", "CAST(`ActorKind` AS BINARY) IN ('Administrator', 'Pandit')");
                // Time zone, pause, area and Poojas belong to administrators.
                table.HasCheckConstraint("CK_pandit_schedule_events_settings", "CAST(`Action` AS BINARY) NOT IN ('SettingsChanged', 'ServiceAreaChanged', 'PoojasChanged') OR CAST(`ActorKind` AS BINARY) = 'Administrator'");
                table.HasCheckConstraint("CK_pandit_schedule_events_version", "`ScheduleVersion` >= 2");
                table.HasCheckConstraint("CK_pandit_schedule_events_summary", "TRIM(`Summary`) <> ''");
            });
            entity.HasKey(change => change.Id);
            entity.Property(change => change.Id).ValueGeneratedNever();
            entity.Property(change => change.Action).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(change => change.ActorKind).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(change => change.Summary).HasMaxLength(1000).IsRequired();
            // Two changes can never lead to the same version.
            entity.HasIndex(change => new { change.PanditId, change.ScheduleVersion }).IsUnique();
            entity.HasOne<PanditScheduleRecord>().WithMany().HasForeignKey(change => change.PanditId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(change => change.ActorUserId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
