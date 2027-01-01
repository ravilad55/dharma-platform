using Dharma.Booking.Domain;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

// Internal, as the records of the Pandits. They share nothing with booking_slots, which belongs to the old catalogue.

internal sealed class PoojaBookingRecord
{
    public Guid Id { get; set; }
    public Guid CustomerUserId { get; set; }
    public Guid PoojaId { get; set; }
    /// <summary>A released revision never changes, and everything that matters is copied as well.</summary>
    public Guid RevisionId { get; set; }
    public string PoojaName { get; set; } = string.Empty;
    public int DurationMinutes { get; set; }
    public int RequiredPandits { get; set; }
    public long BasePriceMinor { get; set; }
    /// <summary>With the chosen charges.</summary>
    public long PriceMinor { get; set; }
    public DateTimeOffset StartsAtUtc { get; set; }
    public DateTimeOffset EndsAtUtc { get; set; }
    public string TimeZoneId { get; set; } = string.Empty;
    public string PostalCode { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public BookingState State { get; set; }
    public DateTimeOffset DeadlineUtc { get; set; }
    public DateTimeOffset? EndedAtUtc { get; set; }
    /// <summary>What somebody typed. Not in the history, which can never be changed.</summary>
    public string? EndReason { get; set; }
    public BookingAbsence? Absence { get; set; }
    public string RequestKey { get; set; } = string.Empty;
    public long Version { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>Everything personal about customer and place. It can be deleted without the booking.</summary>
internal sealed class PoojaBookingContactRecord
{
    public Guid BookingId { get; set; }
    public string ContactName { get; set; } = string.Empty;
    public string ContactPhone { get; set; } = string.Empty;
    public string AddressLine1 { get; set; } = string.Empty;
    public string? AddressLine2 { get; set; }
    public string State { get; set; } = string.Empty;
    public string? Instructions { get; set; }
    /// <summary>Of the whole request. It is made from personal data, so it goes together with them.</summary>
    public string RequestFingerprint { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
}

internal sealed class PoojaBookingChargeRecord
{
    public Guid BookingId { get; set; }
    public int Position { get; set; }
    public string Name { get; set; } = string.Empty;
    public long AmountMinor { get; set; }
}

internal sealed class PoojaBookingSamagriRecord
{
    public Guid BookingId { get; set; }
    public int Position { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public decimal? Quantity { get; set; }
    public string? Unit { get; set; }
    public bool IsMandatory { get; set; }
    public string SuppliedBy { get; set; } = string.Empty;
}

/// <summary>A Pandit of a booking. Rows are never deleted: they say who was asked, and for how long.</summary>
internal sealed class PoojaBookingAssignmentRecord
{
    public Guid Id { get; set; }
    public Guid BookingId { get; set; }
    public Guid PanditId { get; set; }
    public bool IsLead { get; set; }
    public AssignmentState State { get; set; }
    /// <summary>Of the ceremony. Repeated here, because the time of a Pandit is read without the booking.</summary>
    public DateTimeOffset StartsAtUtc { get; set; }
    public DateTimeOffset EndsAtUtc { get; set; }
    public int PauseMinutes { get; set; }
    public DateTimeOffset AskedAtUtc { get; set; }
    public DateTimeOffset? AcceptedAtUtc { get; set; }
    public DateTimeOffset? EndedAtUtc { get; set; }
    public DateTimeOffset? UnavailableAtUtc { get; set; }
    public string? Reason { get; set; }
    public Guid? AgreementConfirmedByUserId { get; set; }
    public DateTimeOffset? AgreedAtUtc { get; set; }
}

/// <summary>One quarter of an hour of a Pandit that a booking holds. The key makes two ceremonies at the same time impossible.</summary>
internal sealed class PoojaBookingQuarterRecord
{
    public Guid PanditId { get; set; }
    public DateTimeOffset StartsAtUtc { get; set; }
    public Guid BookingId { get; set; }
}

internal sealed class PoojaBookingMoveRecord
{
    public Guid Id { get; set; }
    public Guid BookingId { get; set; }
    public int Number { get; set; }
    public DateTimeOffset FromStartsAtUtc { get; set; }
    public DateTimeOffset StartsAtUtc { get; set; }
    public DateTimeOffset EndsAtUtc { get; set; }
    public DateTimeOffset DeadlineUtc { get; set; }
    public MoveState State { get; set; }
    public string RequestKey { get; set; } = string.Empty;
    public string RequestFingerprint { get; set; } = string.Empty;
    public DateTimeOffset RequestedAtUtc { get; set; }
    public DateTimeOffset? EndedAtUtc { get; set; }
}

internal sealed class PoojaBookingMoveAnswerRecord
{
    public Guid MoveId { get; set; }
    public Guid PanditId { get; set; }
    public int PauseMinutes { get; set; }
    public DateTimeOffset? AcceptedAtUtc { get; set; }
}

/// <summary>One step. Append-only, without anything that somebody typed.</summary>
internal sealed class PoojaBookingEventRecord
{
    public Guid Id { get; set; }
    public Guid BookingId { get; set; }
    public long BookingVersion { get; set; }
    public BookingStepKind Kind { get; set; }
    public BookingState? FromState { get; set; }
    public BookingState ToState { get; set; }
    public BookingActorKind ActorKind { get; set; }
    public Guid? ActorUserId { get; set; }
    public Guid? PanditId { get; set; }
    public Guid? OtherPanditId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

/// <summary>
/// The mapping of the bookings. MySQL cannot exclude periods that overlap, but all ceremonies consist of whole quarters of an hour in UTC, so the key on
/// Pandit and quarter does the same. MySQL accepts a check whose result is NULL, so columns that may be empty are compared with IS NULL first.
/// </summary>
internal static class PoojaBookingModel
{
    private static string OneOf<T>(string column) where T : struct, Enum => $"CAST(`{column}` AS BINARY) IN ({string.Join(", ", Enum.GetNames<T>().Select(name => $"'{name}'"))})";
    private static string WholeQuarter(string column) => $"MINUTE(`{column}`) % 15 = 0 AND SECOND(`{column}`) = 0 AND MICROSECOND(`{column}`) = 0";
    private const string Period = "TIMESTAMPDIFF(MINUTE, `StartsAtUtc`, `EndsAtUtc`) BETWEEN 15 AND 1440";
    private const string Pause = "`PauseMinutes` BETWEEN 0 AND 240 AND `PauseMinutes` % 15 = 0";

    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PoojaBookingRecord>(entity =>
        {
            entity.ToTable("pooja_bookings", table =>
            {
                table.HasCheckConstraint("CK_pooja_bookings_state", OneOf<BookingState>("State"));
                table.HasCheckConstraint("CK_pooja_bookings_time", $"{WholeQuarter("StartsAtUtc")} AND `DurationMinutes` BETWEEN 15 AND 1440 AND `DurationMinutes` % 15 = 0 AND TIMESTAMPDIFF(MINUTE, `StartsAtUtc`, `EndsAtUtc`) = `DurationMinutes`");
                table.HasCheckConstraint("CK_pooja_bookings_deadline", "`CreatedAtUtc` < `DeadlineUtc` AND `DeadlineUtc` <= `StartsAtUtc`");
                table.HasCheckConstraint("CK_pooja_bookings_ended", "(CAST(`State` AS BINARY) IN ('Requested', 'Confirmed')) = (`EndedAtUtc` IS NULL)");
                table.HasCheckConstraint("CK_pooja_bookings_cancelled", "(CAST(`State` AS BINARY) = 'Cancelled') = (`EndReason` IS NOT NULL)");
                table.HasCheckConstraint("CK_pooja_bookings_absence", $"(CAST(`State` AS BINARY) = 'NotHeld') = (`Absence` IS NOT NULL) AND (`Absence` IS NULL OR {OneOf<BookingAbsence>("Absence")})");
                table.HasCheckConstraint("CK_pooja_bookings_amounts", "`RequiredPandits` BETWEEN 1 AND 100 AND `BasePriceMinor` >= 0 AND `PriceMinor` >= `BasePriceMinor`");
                table.HasCheckConstraint("CK_pooja_bookings_postal_code", "REGEXP_LIKE(`PostalCode`, '^[1-9][0-9]{5}$')");
                table.HasCheckConstraint("CK_pooja_bookings_version", "`Version` >= 1");
            });
            entity.HasKey(booking => booking.Id);
            entity.Property(booking => booking.Id).ValueGeneratedNever();
            entity.Property(booking => booking.PoojaName).HasMaxLength(200).IsRequired();
            entity.Property(booking => booking.TimeZoneId).HasMaxLength(64).IsRequired();
            entity.Property(booking => booking.PostalCode).HasMaxLength(6).IsRequired();
            entity.Property(booking => booking.City).HasMaxLength(100).IsRequired();
            entity.Property(booking => booking.State).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(booking => booking.EndReason).HasMaxLength(BookingRules.MaxReasonLength);
            entity.Property(booking => booking.Absence).HasConversion<string>().HasMaxLength(20);
            entity.Property(booking => booking.RequestKey).HasMaxLength(100).IsRequired();
            // Every step locks the booking and compares the version; the token is the second line of defence.
            entity.Property(booking => booking.Version).IsConcurrencyToken();
            entity.HasIndex(booking => new { booking.CustomerUserId, booking.RequestKey }).IsUnique();
            entity.HasIndex(booking => new { booking.CustomerUserId, booking.StartsAtUtc });
            entity.HasIndex(booking => new { booking.State, booking.DeadlineUtc });
            entity.HasIndex(booking => new { booking.State, booking.StartsAtUtc });
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(booking => booking.CustomerUserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PoojaRecord>().WithMany().HasForeignKey(booking => booking.PoojaId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PoojaRevisionRecord>().WithMany().HasForeignKey(booking => booking.RevisionId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PoojaBookingContactRecord>(entity =>
        {
            entity.ToTable("pooja_booking_contacts");
            entity.HasKey(contact => contact.BookingId);
            entity.Property(contact => contact.BookingId).ValueGeneratedNever();
            entity.Property(contact => contact.ContactName).HasMaxLength(200).IsRequired();
            entity.Property(contact => contact.ContactPhone).HasMaxLength(32).IsRequired();
            entity.Property(contact => contact.AddressLine1).HasMaxLength(300).IsRequired();
            entity.Property(contact => contact.AddressLine2).HasMaxLength(300);
            entity.Property(contact => contact.State).HasMaxLength(100).IsRequired();
            entity.Property(contact => contact.Instructions).HasMaxLength(1000);
            entity.Property(contact => contact.RequestFingerprint).HasMaxLength(64).IsRequired();
            entity.HasOne<PoojaBookingRecord>().WithOne().HasForeignKey<PoojaBookingContactRecord>(contact => contact.BookingId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PoojaBookingChargeRecord>(entity =>
        {
            entity.ToTable("pooja_booking_charges", table => table.HasCheckConstraint("CK_pooja_booking_charges_amount", "`AmountMinor` >= 0 AND `Position` >= 1"));
            entity.HasKey(charge => new { charge.BookingId, charge.Position });
            entity.Property(charge => charge.Position).ValueGeneratedNever();
            entity.Property(charge => charge.Name).HasMaxLength(200).IsRequired();
            entity.HasOne<PoojaBookingRecord>().WithMany().HasForeignKey(charge => charge.BookingId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PoojaBookingSamagriRecord>(entity =>
        {
            entity.ToTable("pooja_booking_samagri", table =>
            {
                table.HasCheckConstraint("CK_pooja_booking_samagri_supplier", "CAST(`SuppliedBy` AS BINARY) IN ('customer', 'dharma', 'pandit')");
                table.HasCheckConstraint("CK_pooja_booking_samagri_quantity", "`Position` >= 1 AND (`Quantity` IS NULL OR `Quantity` > 0)");
            });
            entity.HasKey(item => new { item.BookingId, item.Position });
            entity.Property(item => item.Position).ValueGeneratedNever();
            entity.Property(item => item.Name).HasMaxLength(200).IsRequired();
            entity.Property(item => item.Description).HasMaxLength(1000);
            entity.Property(item => item.Quantity).HasPrecision(12, 3);
            entity.Property(item => item.Unit).HasMaxLength(30);
            entity.Property(item => item.SuppliedBy).HasMaxLength(20).IsRequired();
            entity.HasOne<PoojaBookingRecord>().WithMany().HasForeignKey(item => item.BookingId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PoojaBookingAssignmentRecord>(entity =>
        {
            entity.ToTable("pooja_booking_assignments", table =>
            {
                table.HasCheckConstraint("CK_pooja_booking_assignments_state", OneOf<AssignmentState>("State"));
                table.HasCheckConstraint("CK_pooja_booking_assignments_time", $"{WholeQuarter("StartsAtUtc")} AND {WholeQuarter("EndsAtUtc")} AND {Period}");
                table.HasCheckConstraint("CK_pooja_booking_assignments_pause", Pause);
                table.HasCheckConstraint("CK_pooja_booking_assignments_ended", "(CAST(`State` AS BINARY) IN ('Asked', 'Accepted')) = (`EndedAtUtc` IS NULL)");
                table.HasCheckConstraint("CK_pooja_booking_assignments_accepted", "CAST(`State` AS BINARY) <> 'Accepted' OR `AcceptedAtUtc` IS NOT NULL");
                table.HasCheckConstraint("CK_pooja_booking_assignments_agreement", "(`AgreementConfirmedByUserId` IS NULL) = (`AgreedAtUtc` IS NULL)");
            });
            entity.HasKey(assignment => assignment.Id);
            entity.Property(assignment => assignment.Id).ValueGeneratedNever();
            entity.Property(assignment => assignment.State).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(assignment => assignment.Reason).HasMaxLength(BookingRules.MaxReasonLength);
            // At most one active row for a Pandit, and one active lead. NULL is not compared, so those that ended do not count.
            entity.Property<Guid?>("ActiveBookingId").HasColumnType("char(36)").UseCollation("ascii_general_ci").HasComputedColumnSql("CASE WHEN CAST(`State` AS BINARY) IN ('Asked', 'Accepted') THEN `BookingId` END", stored: false);
            entity.Property<Guid?>("LedBookingId").HasColumnType("char(36)").UseCollation("ascii_general_ci").HasComputedColumnSql("CASE WHEN `IsLead` AND CAST(`State` AS BINARY) IN ('Asked', 'Accepted') THEN `BookingId` END", stored: false);
            entity.HasIndex("ActiveBookingId", nameof(PoojaBookingAssignmentRecord.PanditId)).IsUnique();
            entity.HasIndex("LedBookingId").IsUnique();
            entity.HasIndex(assignment => assignment.BookingId);
            entity.HasIndex(assignment => new { assignment.PanditId, assignment.State, assignment.EndsAtUtc });
            entity.HasIndex(assignment => new { assignment.PanditId, assignment.AskedAtUtc });
            entity.HasOne<PoojaBookingRecord>().WithMany().HasForeignKey(assignment => assignment.BookingId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PanditRecord>().WithMany().HasForeignKey(assignment => assignment.PanditId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(assignment => assignment.AgreementConfirmedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PoojaBookingQuarterRecord>(entity =>
        {
            entity.ToTable("pooja_booking_quarters", table => table.HasCheckConstraint("CK_pooja_booking_quarters_whole", WholeQuarter("StartsAtUtc")));
            entity.HasKey(quarter => new { quarter.PanditId, quarter.StartsAtUtc });
            entity.HasIndex(quarter => quarter.BookingId);
            entity.HasOne<PanditRecord>().WithMany().HasForeignKey(quarter => quarter.PanditId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PoojaBookingRecord>().WithMany().HasForeignKey(quarter => quarter.BookingId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PoojaBookingMoveRecord>(entity =>
        {
            entity.ToTable("pooja_booking_moves", table =>
            {
                table.HasCheckConstraint("CK_pooja_booking_moves_state", OneOf<MoveState>("State"));
                table.HasCheckConstraint("CK_pooja_booking_moves_number", $"`Number` BETWEEN 1 AND {BookingRules.MaxMoves}");
                table.HasCheckConstraint("CK_pooja_booking_moves_time", $"{WholeQuarter("StartsAtUtc")} AND {Period} AND `StartsAtUtc` <> `FromStartsAtUtc`");
                table.HasCheckConstraint("CK_pooja_booking_moves_deadline", "`RequestedAtUtc` < `DeadlineUtc` AND `DeadlineUtc` <= `FromStartsAtUtc`");
                table.HasCheckConstraint("CK_pooja_booking_moves_ended", "(CAST(`State` AS BINARY) = 'Waiting') = (`EndedAtUtc` IS NULL)");
            });
            entity.HasKey(move => move.Id);
            entity.Property(move => move.Id).ValueGeneratedNever();
            entity.Property(move => move.State).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(move => move.RequestKey).HasMaxLength(100).IsRequired();
            entity.Property(move => move.RequestFingerprint).HasMaxLength(64).IsRequired();
            entity.Property<Guid?>("OpenBookingId").HasColumnType("char(36)").UseCollation("ascii_general_ci").HasComputedColumnSql("CASE WHEN CAST(`State` AS BINARY) = 'Waiting' THEN `BookingId` END", stored: false);
            entity.HasIndex("OpenBookingId").IsUnique();
            entity.HasIndex(move => new { move.BookingId, move.Number }).IsUnique();
            entity.HasIndex(move => new { move.BookingId, move.RequestKey }).IsUnique();
            entity.HasIndex(move => new { move.State, move.DeadlineUtc });
            entity.HasOne<PoojaBookingRecord>().WithMany().HasForeignKey(move => move.BookingId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PoojaBookingMoveAnswerRecord>(entity =>
        {
            entity.ToTable("pooja_booking_move_answers", table => table.HasCheckConstraint("CK_pooja_booking_move_answers_pause", Pause));
            entity.HasKey(answer => new { answer.MoveId, answer.PanditId });
            entity.HasIndex(answer => answer.PanditId);
            entity.HasOne<PoojaBookingMoveRecord>().WithMany().HasForeignKey(answer => answer.MoveId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PanditRecord>().WithMany().HasForeignKey(answer => answer.PanditId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PoojaBookingEventRecord>(entity =>
        {
            entity.ToTable("pooja_booking_events", table =>
            {
                table.HasCheckConstraint("CK_pooja_booking_events_kind", OneOf<BookingStepKind>("Kind"));
                table.HasCheckConstraint("CK_pooja_booking_events_states", $"{OneOf<BookingState>("ToState")} AND (`FromState` IS NULL OR {OneOf<BookingState>("FromState")}) AND (`BookingVersion` = 1) = (`FromState` IS NULL)");
                table.HasCheckConstraint("CK_pooja_booking_events_actor", $"{OneOf<BookingActorKind>("ActorKind")} AND (CAST(`ActorKind` AS BINARY) = 'System') = (`ActorUserId` IS NULL)");
                table.HasCheckConstraint("CK_pooja_booking_events_version", "`BookingVersion` >= 1");
            });
            entity.HasKey(step => step.Id);
            entity.Property(step => step.Id).ValueGeneratedNever();
            entity.Property(step => step.Kind).HasConversion<string>().HasMaxLength(30).IsRequired();
            entity.Property(step => step.FromState).HasConversion<string>().HasMaxLength(20);
            entity.Property(step => step.ToState).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(step => step.ActorKind).HasConversion<string>().HasMaxLength(20).IsRequired();
            // Two steps can never lead to the same version.
            entity.HasIndex(step => new { step.BookingId, step.BookingVersion }).IsUnique();
            entity.HasOne<PoojaBookingRecord>().WithMany().HasForeignKey(step => step.BookingId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(step => step.ActorUserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PanditRecord>().WithMany().HasForeignKey(step => step.PanditId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PanditRecord>().WithMany().HasForeignKey(step => step.OtherPanditId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
