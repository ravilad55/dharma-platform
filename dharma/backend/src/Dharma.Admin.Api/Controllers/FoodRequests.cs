using System.Globalization;
using System.Text.RegularExpressions;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;

namespace Dharma.Admin.Api.Controllers;

// Bodies of the food endpoints. Every field may be missing here, so that a missing one is answered with its name and the food code instead of
// the framework's text. Fields that a body does not list, such as an owner or a status, are ignored.

/// <summary>A partner's own application. The owner is always the signed-in user.</summary>
/// <param name="LegalName">The company.</param>
/// <param name="DisplayName">As customers know it.</param>
/// <param name="ContactPhone">With country code.</param>
/// <param name="ContactEmail">Optional.</param>
/// <param name="Gstin">Optional.</param>
/// <param name="PreviousBusinessId">The own rejected application that this one follows.</param>
public sealed record FoodApplicationRequest(string? LegalName, string? DisplayName, string? ContactPhone, string? ContactEmail, string? Gstin, Guid? PreviousBusinessId)
{
    internal FoodOwnApplication ToInput() => new(LegalName!, DisplayName!, new FoodBusinessProfile(ContactPhone!, ContactEmail, Gstin), PreviousBusinessId);
}

/// <summary>An application that an administrator enters for somebody else.</summary>
public sealed record FoodAdminApplicationRequest(
    string? LegalName, string? DisplayName, string? ContactPhone, string? ContactEmail, string? Gstin, Guid? PreviousBusinessId, Guid? OwnerUserId)
{
    internal FoodApplication ToInput() =>
        new(LegalName!, DisplayName!, new FoodBusinessProfile(ContactPhone!, ContactEmail, Gstin), FoodRequest.Id(OwnerUserId, "ownerUserId"), PreviousBusinessId);
}

public sealed record FoodBusinessProfileRequest(string? ContactPhone, string? ContactEmail, string? Gstin)
{
    internal FoodBusinessProfile ToInput() => new(ContactPhone!, ContactEmail, Gstin);
}

public sealed record FoodNamesRequest(string? LegalName, string? DisplayName);

/// <summary>A rejection or an archiving. The reason <c>other</c> needs a note; only administrators see it.</summary>
public sealed record FoodDecisionRequest(string? Reason, string? Note);

public sealed record FoodOutletRequest(
    string? Kind, string? Name, string? Description, string? ContactPhone, string? AddressLine1, string? AddressLine2, string? City, string? State, string? PostalCode,
    string? Country, decimal? Latitude, decimal? Longitude, string? TimeZoneId)
{
    internal OutletKind ToKind() => FoodCodes.Require<OutletKind>(Kind, FoodCodes.Of, "kind");

    internal FoodOutletProfile ToProfile() => new(Name!, ContactPhone!, AddressLine1!, City!, State!, PostalCode!, Country!, Description, AddressLine2, Latitude, Longitude);
}

/// <summary>The whole profile without the kind, which never changes.</summary>
public sealed record FoodOutletProfileRequest(
    string? Name, string? Description, string? ContactPhone, string? AddressLine1, string? AddressLine2, string? City, string? State, string? PostalCode,
    string? Country, decimal? Latitude, decimal? Longitude, string? TimeZoneId)
{
    internal FoodOutletProfile ToProfile() => new(Name!, ContactPhone!, AddressLine1!, City!, State!, PostalCode!, Country!, Description, AddressLine2, Latitude, Longitude);
}

/// <summary>What a member changes. A missing description is cleared.</summary>
public sealed record FoodOutletContactRequest(string? ContactPhone, string? Description);

/// <summary>All three are required, so that a forgotten one is not read as "no".</summary>
public sealed record FoodServicesRequest(bool? DineIn, bool? Takeaway, bool? Delivery)
{
    internal (bool DineIn, bool Takeaway, bool Delivery) ToInput() =>
        (DineIn ?? throw FoodException.InvalidField("dineIn"), Takeaway ?? throw FoodException.InvalidField("takeaway"), Delivery ?? throw FoodException.InvalidField("delivery"));
}

/// <param name="Day"><c>monday</c> to <c>sunday</c>: the day on which it opens.</param>
/// <param name="OpensAt"><c>HH:mm</c> in the outlet's time zone.</param>
/// <param name="ClosesAt"><c>HH:mm</c>; at or before the opening time means the next day.</param>
public sealed record FoodPeriodDto(string? Day, string? OpensAt, string? ClosesAt);

/// <summary>Always the whole week.</summary>
public sealed record FoodHoursRequest(IReadOnlyList<FoodPeriodDto?>? Periods)
{
    /// <summary>Ten a day. Periods cannot overlap, so more is a mistake.</summary>
    public const int MaxPeriods = 70;

    internal OpeningPeriod[] ToInput()
    {
        if (Periods is null || Periods.Count > MaxPeriods) throw FoodException.InvalidField("periods");
        return [.. Periods.Select((period, index) => new OpeningPeriod(
            FoodCodes.Require<DayOfWeek>(period?.Day, FoodCodes.Of, $"periods[{index}].day"),
            FoodRequest.Time(period?.OpensAt, $"periods[{index}].opensAt"), FoodRequest.Time(period?.ClosesAt, $"periods[{index}].closesAt")))];
    }
}

/// <summary>Always the whole list; an empty one means that the outlet delivers nowhere.</summary>
public sealed record FoodDeliveryAreaRequest(IReadOnlyList<string?>? PostalCodes);

/// <summary>Always all three. Amounts are whole paise.</summary>
/// <param name="MinimumOrderMinor">For delivery; 0 for none.</param>
/// <param name="DeliveryFeeMinor">The same for every delivery; 0 for none.</param>
/// <param name="CollectionInstructions">What customers read before they collect an order. Missing: none.</param>
public sealed record FoodOrderTermsRequest(long? MinimumOrderMinor, long? DeliveryFeeMinor, string? CollectionInstructions);

/// <summary>Always both.</summary>
/// <param name="Enabled">Whether customers may pay in cash.</param>
/// <param name="MaximumMinor">The highest total for cash in paise. Missing: no limit.</param>
public sealed record FoodCashTermsRequest(bool? Enabled, long? MaximumMinor);

/// <summary>Both times with <c>Z</c> or an offset.</summary>
public sealed record FoodClosureRequest(string? StartsAt, string? EndsAt, string? Reason);

/// <param name="Until">With <c>Z</c> or an offset. Missing: until somebody resumes.</param>
public sealed record FoodPauseRequest(string? Until);

/// <param name="Number">14 digits.</param>
/// <param name="ExpiresOn"><c>yyyy-MM-dd</c>, the last valid day.</param>
public sealed record FoodLicenceRequest(string? Number, string? ExpiresOn);

/// <param name="Reason"><c>licence_not_found</c>, <c>licence_details_mismatch</c>, <c>licence_not_in_force</c> or <c>licence_expired</c>.</param>
public sealed record FoodLicenceRefusalRequest(string? Reason);

/// <param name="UserId">An existing, active account.</param>
/// <param name="Role"><c>owner</c>, <c>manager</c> or <c>kitchen_staff</c>.</param>
/// <param name="OutletIds">Not for an owner.</param>
public sealed record FoodMemberRequest(Guid? UserId, string? Role, IReadOnlyList<Guid>? OutletIds);

public sealed record FoodRoleRequest(string? Role);

public sealed record FoodMemberOutletsRequest(IReadOnlyList<Guid>? OutletIds);

/// <param name="ToMembershipId">The new owner.</param>
/// <param name="PreviousOwner"><c>manager</c>, <c>kitchen_staff</c> or <c>revoke</c>. Always said explicitly, so that nobody is removed by a forgotten field.</param>
public sealed record FoodTransferRequest(Guid? ToMembershipId, string? PreviousOwner)
{
    public const string Revoke = "revoke";

    internal FoodMemberRole? ToRole() => PreviousOwner == Revoke ? null : FoodCodes.Require<FoodMemberRole>(PreviousOwner, FoodCodes.Of, "previousOwner");
}

/// <summary>Reads the values of the bodies. A wrong one is <c>400 food_request_invalid</c> with the name of the field.</summary>
internal static partial class FoodRequest
{
    /// <summary>Each outlet of an assignment is locked, so their number is limited.</summary>
    private const int MaxOutlets = 500;

    public static Guid Id(Guid? id, string field) => id is { } value && value != Guid.Empty ? value : throw FoodException.InvalidField(field);

    public static IReadOnlyList<Guid> OutletIds(IReadOnlyList<Guid>? ids) =>
        ids is null || ids.Count > MaxOutlets || ids.Contains(Guid.Empty) ? throw FoodException.InvalidField("outletIds") : ids;

    public static FoodMemberRole Role(string? role) => FoodCodes.Require<FoodMemberRole>(role, FoodCodes.Of, "role");

    public static TimeOnly Time(string? value, string field) =>
        TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : throw FoodException.InvalidField(field);

    public static DateOnly Date(string? value, string field) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : throw FoodException.InvalidField(field);

    /// <summary>An exact moment: a local time without an offset would depend on the server's time zone.</summary>
    public static DateTimeOffset Instant(string? value, string field) =>
        value is not null && ExplicitOffset().IsMatch(value) && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var instant)
            ? instant.ToUniversalTime()
            : throw FoodException.InvalidField(field);

    [GeneratedRegex(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}(:[0-9]{2}(\.[0-9]{1,7})?)?(Z|[+-][0-9]{2}:[0-9]{2})\z", RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitOffset();
}
