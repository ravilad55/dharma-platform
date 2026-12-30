using System.Globalization;
using System.Text.RegularExpressions;
using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Restaurant.Application;

/// <summary>A refused request. <see cref="Status"/> is the HTTP status.</summary>
/// <param name="code">Stable, for programs.</param>
/// <param name="status">HTTP status.</param>
/// <param name="message">For people.</param>
/// <param name="audited">Whether the refusal is recorded as Denied. Malformed requests and unknown ids are not.</param>
/// <param name="currentPause">After an outdated pause request: the pause as it is, with its ETag.</param>
/// <param name="field">The field of the request that is missing or invalid, if it is one.</param>
public sealed class FoodException(string code, int status, string message, bool audited = true, FoodPauseDetails? currentPause = null, string? field = null) : Exception(message)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
    public bool Audited { get; } = audited;
    public FoodPauseDetails? CurrentPause { get; } = currentPause;
    public string? Field { get; } = field;

    /// <summary>400 for a field of the request. The text never repeats what was sent.</summary>
    public static FoodException InvalidField(string field) => new("food_request_invalid", 400, $"The field {field} is missing or invalid.", audited: false, field: field);

    /// <summary>A refusal of the domain: 400 for what somebody typed, 403 for the wrong actor, otherwise 409.</summary>
    public static FoodException From(FoodRuleException refusal) => refusal.Code switch
    {
        OutletTimeZone.Unknown or OpeningHours.InvalidPeriod or OpeningHours.OverlappingPeriods or OpeningHours.InvalidClosure or FssaiLicence.InvalidNumber
            or InternalNote.Required or InternalNote.TooLong or FoodMembership.OwnerWithOutlets or OutletServices.CloudKitchenDineIn or OutletServices.NoService
            or DeliveryArea.InvalidPostalCode or DeliveryArea.RepeatedPostalCode or DeliveryArea.TooManyPostalCodes or FoodOrderTerms.InvalidMinimumOrder or FoodOrderTerms.InvalidDeliveryFee or FoodCashTerms.InvalidMaximum
            or MenuRules.InvalidPrice or MenuRules.InvalidVariants or MenuRules.InvalidAddOns or MenuRules.ConfirmationRequired
            => new FoodException(refusal.Code, 400, refusal.Message, audited: false),
        FoodBusiness.NotAllowed or OutletLifecycle.NotAllowed or OutletLicence.NotAllowed => new FoodException(refusal.Code, 403, refusal.Message),
        _ => new FoodException(refusal.Code, 409, refusal.Message)
    };
}

/// <summary>Who asks. The API decides by its policies whether it is an administrator; for everybody else the membership decides.</summary>
public sealed record FoodCaller(AuditActor Actor, bool IsAdministrator);

/// <summary>
/// ETags of the food resources: a prefix for the kind and the stored version, for example <c>o1-17</c>. The prefixes differ, so the ETag of
/// one resource is never accepted for another.
/// </summary>
public static partial class FoodETag
{
    public static string Organization(long version) => Of('g', version);
    public static string Business(long version) => Of('b', version);
    public static string Member(long version) => Of('m', version);
    public static string Outlet(long version) => Of('o', version);
    public static string Pause(long version) => Of('p', version);
    /// <summary>The letters of a menu: n for the menu, c for a category, i for a dish, s for what is sold out of it.</summary>
    public static string Menu(long version) => Of('n', version);
    public static string MenuCategory(long version) => Of('c', version);
    public static string MenuItem(long version) => Of('i', version);
    public static string Availability(long version) => Of('s', version);
    public static string Order(long version) => Of('r', version);

    /// <summary>The version in an <c>If-Match</c> value. <paramref name="kind"/> is the letter of the expected resource.</summary>
    internal static long Require(string? ifMatch, char kind)
    {
        if (string.IsNullOrWhiteSpace(ifMatch))
            throw new FoodException("precondition_required", 428, "Send the current version in the If-Match header.", audited: false);
        var match = Form().Match(EntityVersion.FromIfMatch(ifMatch)!);
        if (match.Success && match.Groups[1].Value[0] == kind && long.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var version))
            return version;
        throw new FoodException("if_match_invalid", 400, "The If-Match header does not hold a version of this resource.", audited: false);
    }

    internal static void RequireCurrent(long expected, long current)
    {
        if (expected != current) throw new FoodException("version_mismatch", 412, "This was changed since you loaded it. Reload and try again.");
    }

    private static string Of(char kind, long version) => string.Create(CultureInfo.InvariantCulture, $"{kind}1-{version}");

    [GeneratedRegex("^([gbmopncisr])1-([1-9][0-9]{0,18})$")]
    private static partial Regex Form();
}

public sealed record FoodBusinessProfile(string ContactPhone, string? ContactEmail = null, string? Gstin = null);

/// <param name="LegalName">The company.</param>
/// <param name="DisplayName">As customers know it.</param>
/// <param name="Profile">Contact and tax number.</param>
/// <param name="OwnerUserId">The first owner: an existing, active account.</param>
/// <param name="PreviousBusinessId">The rejected application that this one follows, if any.</param>
public sealed record FoodApplication(string LegalName, string DisplayName, FoodBusinessProfile Profile, Guid OwnerUserId, Guid? PreviousBusinessId = null);

/// <summary>A business as administrators see it. Customers must never receive this type.</summary>
public sealed record FoodBusinessDetails(FoodBusiness Business, FoodBusinessProfile Profile, long Version)
{
    public string ETag => FoodETag.Business(Version);
}

public sealed record FoodOutletProfile(
    string Name, string ContactPhone, string AddressLine1, string City, string State, string PostalCode, string Country,
    string? Description = null, string? AddressLine2 = null, decimal? Latitude = null, decimal? Longitude = null);

/// <param name="StartsAtUtc">Included.</param>
/// <param name="EndsAtUtc">Not included.</param>
/// <param name="Reason">Internal.</param>
/// <param name="Id">Identifies it for the cancellation.</param>
public sealed record FoodClosure(Guid Id, DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc, string? Reason);

/// <param name="PausedAtUtc">Null if the outlet is not paused.</param>
/// <param name="PausedUntilUtc">Null: until somebody resumes.</param>
/// <param name="Version">Independent of the outlet's version.</param>
public sealed record FoodPauseDetails(DateTimeOffset? PausedAtUtc, DateTimeOffset? PausedUntilUtc, long Version)
{
    public string ETag => FoodETag.Pause(Version);
}

/// <summary>An outlet for administrators and for members who reach it. Customers must never receive this type.</summary>
/// <param name="Id">The outlet.</param>
/// <param name="BusinessId">Never changes.</param>
/// <param name="Kind">Never changes.</param>
/// <param name="Profile">Name, contact and address.</param>
/// <param name="Operation">What the domain decides with.</param>
/// <param name="Closures">Those that are neither over nor cancelled.</param>
/// <param name="DeliveryArea">Where it delivers. Not part of the order rules: whoever takes an order must check it as well.</param>
/// <param name="Pause">With a version of its own.</param>
/// <param name="Version">Everything but the pause.</param>
public sealed record FoodOutletDetails(
    Guid Id, Guid BusinessId, OutletKind Kind, FoodOutletProfile Profile, OutletOperatingState Operation, IReadOnlyList<FoodClosure> Closures,
    DeliveryArea DeliveryArea, FoodPauseDetails Pause, long Version)
{
    /// <summary>Minimum order, delivery fee, collection instructions (doc 33 §2) and cash (doc 35 §2). They belong to the version as well.</summary>
    public FoodOrderTerms Terms { get; init; } = FoodOrderTerms.None;
    public string ETag => FoodETag.Outlet(Version);
}

/// <param name="OutletIds">Assigned outlets of a manager or of kitchen staff. Always empty for an owner, who reaches all.</param>
/// <param name="Id">The membership.</param>
/// <param name="BusinessId">The business.</param>
/// <param name="UserId">The user.</param>
/// <param name="Role">The role.</param>
/// <param name="IsActive">False after a revocation.</param>
/// <param name="AccountIsActive">Whether the user can sign in.</param>
/// <param name="Version">Also covers the assigned outlets.</param>
public sealed record FoodMemberDetails(
    Guid Id, Guid BusinessId, Guid UserId, FoodMemberRole Role, bool IsActive, bool AccountIsActive, IReadOnlyList<Guid> OutletIds, long Version)
{
    public string ETag => FoodETag.Member(Version);
}
