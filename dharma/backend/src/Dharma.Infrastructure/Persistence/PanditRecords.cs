namespace Dharma.Infrastructure.Persistence;

/// <summary>
/// Persistence record for a Pandit provider. Languages are stored as a single delimited column
/// (see DharmaDbContext value conversion) to keep the discovery slice free of an extra join table.
/// </summary>
public sealed class PanditRecord
{
    public Guid Id { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string? ImageUrl { get; set; }
    public string? ShortDescription { get; set; }
    public int ExperienceYears { get; set; }
    public string City { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public List<string> Languages { get; set; } = [];
    public decimal Rating { get; set; }
    public int ReviewCount { get; set; }
    public bool IsAvailable { get; set; }
    public bool IsActive { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }

    // Only of Pandits with a provider (see PanditProviderModel). A row of the old catalogue has none of these values, and is not a Pandit that Dharma works with.
    /// <summary>The provider. Null for a row of the old catalogue.</summary>
    public Guid? OrganizationId { get; set; }
    public Dharma.Pandit.Domain.VerificationStatus? VerificationStatus { get; set; }
    /// <summary>The number of the last row in <c>pandit_verifications</c>; 0 without a provider.</summary>
    public int VerificationNumber { get; set; }
    public DateTimeOffset? VerifiedAtUtc { get; set; }
    public Guid? VerifiedByUserId { get; set; }
    public long Version { get; set; } = 1;
}

/// <summary>Persistence record for a service offered by a Pandit. Money uses decimal(18,2).</summary>
public sealed class PanditServiceRecord
{
    public Guid Id { get; set; }
    public Guid PanditId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int DurationMinutes { get; set; }
    public decimal Price { get; set; }
    public string Currency { get; set; } = "INR";
    public bool IsActive { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public PanditRecord Pandit { get; set; } = null!;
}

/// <summary>
/// Persistence record for an explicit booking slot. Times are stored in UTC. Status is an int-backed
/// enum (1 Available, 2 Held, 3 Booked, 4 Blocked). Read-only for BOOKING-03.
/// </summary>
public sealed class BookingSlotRecord
{
    public Guid Id { get; set; }
    public Guid PanditId { get; set; }
    public Guid ServiceId { get; set; }
    public DateTimeOffset StartAtUtc { get; set; }
    public DateTimeOffset EndAtUtc { get; set; }
    public int Status { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public PanditRecord Pandit { get; set; } = null!;
    public PanditServiceRecord Service { get; set; } = null!;
}
