using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Infrastructure.Persistence;

// The tables of doc 29 §11. Internal: no other project can receive a record, only the snapshots of the stores.

/// <summary>Module Identity. Its row is locked for every change of members.</summary>
internal sealed class PartnerOrganizationRecord
{
    public Guid Id { get; set; }
    public string LegalName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public long Version { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

internal enum PartnerMembershipStatus { Active = 1, Revoked = 2 }

/// <summary>Module Identity.</summary>
internal sealed class PartnerMembershipRecord
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid UserId { get; set; }
    public PartnerRole Role { get; set; }
    public PartnerMembershipStatus Status { get; set; }
    public DateTimeOffset? RevokedAtUtc { get; set; }
    public long Version { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

internal sealed class FoodBusinessRecord
{
    public Guid OrganizationId { get; set; }
    /// <summary>The rejected application that this one follows.</summary>
    public Guid? PreviousOrganizationId { get; set; }
    public BusinessStatus Status { get; set; }
    public string? Gstin { get; set; }
    public string ContactPhone { get; set; } = string.Empty;
    public string? ContactEmail { get; set; }
    public DateTimeOffset? RejectedAtUtc { get; set; }
    public Guid? RejectedByUserId { get; set; }
    public string? RejectionReasonCode { get; set; }
    public string? RejectionNote { get; set; }
    public DateTimeOffset? ArchivedAtUtc { get; set; }
    public Guid? ArchivedByUserId { get; set; }
    public string? ArchiveReasonCode { get; set; }
    public string? ArchiveNote { get; set; }
    public long Version { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

internal sealed class FoodOutletRecord
{
    public Guid Id { get; set; }
    /// <summary>Never changes.</summary>
    public Guid OrganizationId { get; set; }
    public OutletKind Kind { get; set; }
    public OutletStatus Status { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool OffersDineIn { get; set; }
    public bool OffersTakeaway { get; set; }
    public bool OffersDelivery { get; set; }
    /// <summary>Paise. For delivery only.</summary>
    public long MinimumOrderMinor { get; set; }
    /// <summary>Paise, the same for every delivery.</summary>
    public long DeliveryFeeMinor { get; set; }
    public string? CollectionInstructions { get; set; }
    /// <summary>Whether customers may pay in cash.</summary>
    public bool CashEnabled { get; set; }
    /// <summary>Paise of a whole order. Null: no limit.</summary>
    public long? CashMaximumMinor { get; set; }
    public string ContactPhone { get; set; } = string.Empty;
    public string AddressLine1 { get; set; } = string.Empty;
    public string? AddressLine2 { get; set; }
    public string City { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public string PostalCode { get; set; } = string.Empty;
    public string Country { get; set; } = string.Empty;
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }
    public string TimeZoneId { get; set; } = string.Empty;
    public string? FssaiNumber { get; set; }
    public DateOnly? FssaiExpiresOn { get; set; }
    public DateTimeOffset? FssaiVerifiedAtUtc { get; set; }
    public Guid? FssaiVerifiedByUserId { get; set; }
    public string? SubmittedFssaiNumber { get; set; }
    public DateOnly? SubmittedFssaiExpiresOn { get; set; }
    public DateTimeOffset? FssaiSubmittedAtUtc { get; set; }
    public Guid? FssaiSubmittedByUserId { get; set; }
    public DateTimeOffset? FssaiRefusedAtUtc { get; set; }
    public string? FssaiRefusalReasonCode { get; set; }
    public DateTimeOffset? PausedAtUtc { get; set; }
    public DateTimeOffset? PausedUntilUtc { get; set; }
    public long PauseVersion { get; set; }
    public DateTimeOffset? ArchivedAtUtc { get; set; }
    public Guid? ArchivedByUserId { get; set; }
    public string? ArchiveReasonCode { get; set; }
    public string? ArchiveNote { get; set; }
    public long Version { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>One <see cref="OrganizationId"/> in both foreign keys: a member can be assigned only to outlets of the own business.</summary>
internal sealed class FoodOutletStaffRecord
{
    public Guid MembershipId { get; set; }
    public Guid OutletId { get; set; }
    public Guid OrganizationId { get; set; }
    public DateTimeOffset AssignedAtUtc { get; set; }
}

internal sealed class FoodOutletHoursRecord
{
    public Guid Id { get; set; }
    public Guid OutletId { get; set; }
    /// <summary>The outlet's local day on which the period begins; 0 is Sunday, as in .NET.</summary>
    public DayOfWeek DayOfWeek { get; set; }
    public TimeOnly OpensAt { get; set; }
    public TimeOnly ClosesAt { get; set; }
}

/// <summary>A PIN code to which the outlet delivers. Not the PIN code of its address.</summary>
internal sealed class FoodOutletServiceAreaRecord
{
    public Guid OutletId { get; set; }
    public string PostalCode { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public Guid CreatedByUserId { get; set; }
}

/// <summary>Never deleted; a cancelled one keeps its time of cancellation.</summary>
internal sealed class FoodOutletClosureRecord
{
    public Guid Id { get; set; }
    public Guid OutletId { get; set; }
    public DateTimeOffset StartsAtUtc { get; set; }
    public DateTimeOffset EndsAtUtc { get; set; }
    public string? Reason { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? CancelledAtUtc { get; set; }
}
