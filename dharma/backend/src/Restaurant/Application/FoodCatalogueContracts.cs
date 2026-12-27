using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Restaurant.Application;

// What customers and anonymous visitors receive (doc 31). Every property here is public. Nothing internal may be added: no phone number, no address of a
// cloud kitchen, no reason of a closure, nothing about members, reviews or versions. FoodCatalogueApiTests holds the complete list of names.

/// <param name="City">City.</param>
/// <param name="State">State.</param>
public sealed record CatalogueArea(string City, string State);

/// <summary>Only for restaurants, where guests go. A cloud kitchen has none here.</summary>
public sealed record CatalogueAddress(string Line1, string? Line2, string PostalCode);

public sealed record CatalogueServices(bool DineIn, bool Takeaway, bool Delivery);

/// <param name="IsOpen">By weekly hours and closures. Null if no hours are set.</param>
/// <param name="ClosesAt">Only while open, in local time. Null if it does not close.</param>
/// <param name="OpensAt">Only while closed, in local time.</param>
public sealed record CatalogueOpening(bool? IsOpen, DateTimeOffset? ClosesAt, DateTimeOffset? OpensAt);

/// <param name="Day">The local day on which it opens, for example <c>monday</c>.</param>
/// <param name="OpensAt">HH:mm.</param>
/// <param name="ClosesAt">HH:mm. At or before the opening time: on the next day.</param>
public sealed record CataloguePeriod(string Day, string OpensAt, string ClosesAt);

/// <summary>Never with the partner's reason.</summary>
public sealed record CatalogueClosure(DateTimeOffset From, DateTimeOffset Until);

/// <param name="Id">The outlet.</param>
/// <param name="Name">As customers know it.</param>
/// <param name="Kind"><c>restaurant</c> or <c>cloud_kitchen</c>.</param>
/// <param name="Description">Optional.</param>
/// <param name="Area">City and state, for both kinds.</param>
/// <param name="Services">What it offers in general.</param>
/// <param name="Opening">At this moment.</param>
/// <param name="Takeaway">A value of <see cref="CatalogueAvailability"/>.</param>
/// <param name="Delivery">The same, for the PIN code of the request.</param>
public sealed record CatalogueOutletCard(
    Guid Id, string Name, string Kind, string? Description, CatalogueArea Area, CatalogueServices Services, CatalogueOpening Opening, string Takeaway, string Delivery);

/// <param name="Id">The outlet.</param>
/// <param name="Name">As customers know it.</param>
/// <param name="Kind"><c>restaurant</c> or <c>cloud_kitchen</c>.</param>
/// <param name="Description">Optional.</param>
/// <param name="Area">City and state, for both kinds.</param>
/// <param name="Address">Null for a cloud kitchen.</param>
/// <param name="Services">What it offers in general.</param>
/// <param name="Opening">At this moment.</param>
/// <param name="Hours">The whole week, from Sunday on.</param>
/// <param name="TimeZone">The IANA name in which the hours are meant.</param>
/// <param name="Closure">One that applies now or begins within seven days.</param>
/// <param name="Takeaway">A value of <see cref="CatalogueAvailability"/>.</param>
/// <param name="Delivery">The same.</param>
/// <param name="FssaiNumber">Of the verified licence, which is valid: other outlets are not shown.</param>
public sealed record CatalogueOutletDetails(
    Guid Id, string Name, string Kind, string? Description, CatalogueArea Area, CatalogueAddress? Address, CatalogueServices Services, CatalogueOpening Opening,
    IReadOnlyList<CataloguePeriod> Hours, string TimeZone, CatalogueClosure? Closure, string Takeaway, string Delivery, string FssaiNumber);

/// <summary>What the PIN code of the request changes, and nothing else. The list of PIN codes of an outlet is never public.</summary>
public sealed record CatalogueServiceability(string Pin, string Takeaway, string Delivery);

public sealed record CatalogueOutletPage(IReadOnlyList<CatalogueOutletCard> Items, int Page, int PageSize, int TotalCount);

public sealed record CatalogueSize(Guid Id, string Name, long PriceMinor, bool IsSoldOut);

/// <param name="Id">The dish.</param>
/// <param name="Name">The dish.</param>
/// <param name="Description">Optional.</param>
/// <param name="DietaryMark">The partner's own statement. Dharma does not certify it.</param>
/// <param name="IsSoldOut">Also if all sizes are, or if a group has too few add-ons left.</param>
/// <param name="PriceMinor">Paise. Null if there are sizes.</param>
/// <param name="Sizes">Empty if there is one price.</param>
/// <param name="HasAddOns">They are in the answer for one dish.</param>
/// <param name="ImageUrl">A path in this API; <c>size</c> may be added. A new picture has a new address. Null without a processed picture or without a storage.</param>
public sealed record CatalogueDish(
    Guid Id, string Name, string? Description, string DietaryMark, bool IsSoldOut, long? PriceMinor, IReadOnlyList<CatalogueSize> Sizes, bool HasAddOns, string? ImageUrl);

public sealed record CatalogueCategory(Guid Id, string Name, string? Description, IReadOnlyList<CatalogueDish> Items);

/// <summary>The published menu: only active categories with at least one active dish.</summary>
public sealed record CatalogueMenu(Guid OutletId, string Currency, IReadOnlyList<CatalogueCategory> Categories);

/// <param name="Id">The add-on.</param>
/// <param name="Name">The add-on.</param>
/// <param name="PriceMinor">Paise, for each size alike. Zero: free.</param>
/// <param name="DietaryMark">Covered by the statement for the dish.</param>
/// <param name="IsSoldOut">Not available at the moment.</param>
public sealed record CatalogueAddOn(Guid Id, string Name, long PriceMinor, string DietaryMark, bool IsSoldOut);

public sealed record CatalogueAddOnGroup(Guid Id, string Name, int MinChoices, int MaxChoices, IReadOnlyList<CatalogueAddOn> AddOns);

/// <summary>One dish with its add-ons.</summary>
public sealed record CatalogueDishDetails(Guid OutletId, Guid CategoryId, string Currency, CatalogueDish Dish, IReadOnlyList<CatalogueAddOnGroup> AddOnGroups);

/// <summary>What customers are told about takeaway or delivery. Internal reasons are merged on purpose.</summary>
public static class CatalogueAvailability
{
    public const string Available = "available";
    /// <summary>Delivery only: the outlet would deliver now, but the request names no PIN code.</summary>
    public const string PinRequired = "pin_required";
    /// <summary>Delivery only: the outlet would deliver now, but not to the PIN code of the request.</summary>
    public const string PinNotServed = "pin_not_served";
    public const string NotOffered = "not_offered";
    public const string Closed = "closed";
    /// <summary>Paused, or something is missing. Customers do not learn which.</summary>
    public const string NotTakingOrders = "not_taking_orders";
    public const string SoldOut = "sold_out";

    /// <param name="reason">Of the accepted order rules.</param>
    /// <param name="fulfilment">Takeaway or delivery.</param>
    /// <param name="hasOrderableDish">The menu is not part of the order rules.</param>
    /// <param name="servesPin">For delivery: whether the PIN code of the request is served. Null without one.</param>
    public static string Of(OrderAcceptanceReason reason, FulfilmentType fulfilment, bool hasOrderableDish, bool? servesPin) => reason switch
    {
        OrderAcceptanceReason.Accepted when !hasOrderableDish => SoldOut,
        OrderAcceptanceReason.Accepted when fulfilment != FulfilmentType.Delivery => Available,
        OrderAcceptanceReason.Accepted => servesPin switch { null => PinRequired, false => PinNotServed, true => Available },
        OrderAcceptanceReason.FulfilmentNotOffered => NotOffered,
        OrderAcceptanceReason.TemporarilyClosed or OrderAcceptanceReason.OutsideOpeningHours => Closed,
        // Also a reason that is added later: it must not become public by itself.
        _ => NotTakingOrders
    };
}

/// <summary>A checked request for the list.</summary>
public sealed record CatalogueQuery
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 50;
    public const int MinSearchLength = 2;
    public const int MaxSearchLength = 100;

    private CatalogueQuery() { }

    public string? Search { get; private init; }
    public OutletKind? Kind { get; private init; }
    /// <summary>An outlet matches if it offers at least one. Empty: all match.</summary>
    public IReadOnlyCollection<string> Services { get; private init; } = [];
    public bool OpenNow { get; private init; }
    /// <summary>Delivery is told for it. Null: not known.</summary>
    public string? Pin { get; private init; }
    /// <summary>Only outlets that offer delivery and serve <see cref="Pin"/>, open or not.</summary>
    public bool DeliversToPin { get; private init; }
    public int Page { get; private init; }
    public int PageSize { get; private init; }
    public int Skip => (Page - 1) * PageSize;

    /// <summary>Null, with a message for each wrong field in <paramref name="errors"/>, if the request cannot be answered. Messages never repeat a value.</summary>
    public static CatalogueQuery? Create(string? search, string? kind, IReadOnlyCollection<string>? services, bool openNow, string? pin, bool deliversToPin, int page,
        int pageSize, out IReadOnlyDictionary<string, string[]> errors)
    {
        var found = new Dictionary<string, string[]>();
        errors = found;
        var text = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        if (text?.Length is < MinSearchLength or > MaxSearchLength) found["search"] = [$"Use {MinSearchLength} to {MaxSearchLength} characters."];
        OutletKind? outletKind = null;
        if (!string.IsNullOrEmpty(kind))
        {
            outletKind = Enum.GetValues<OutletKind>().Where(value => FoodCodes.Of(value) == kind).Select(value => (OutletKind?)value).SingleOrDefault();
            if (outletKind is null) found["kind"] = ["Use restaurant or cloud_kitchen."];
        }
        string[] wanted = [.. (services ?? []).Distinct()];
        if (wanted.Any(service => service is not (DineIn or Takeaway or Delivery))) found["service"] = [$"Use {DineIn}, {Takeaway} or {Delivery}."];
        if (CheckPin(pin) is { } wrongPin) found["pin"] = [wrongPin];
        else if (deliversToPin && string.IsNullOrEmpty(pin)) found["pin"] = ["deliversToPin needs a PIN code."];
        if (page < 1) found["page"] = ["Pages start at 1."];
        if (pageSize is < 1 or > MaxPageSize) found["pageSize"] = [$"Use 1 to {MaxPageSize}."];
        else if (page >= 1 && !Paging.OffsetFits(page, pageSize)) found["page"] = [Paging.PageTooLargeMessage];
        return found.Count > 0 ? null : new CatalogueQuery { Search = text, Kind = outletKind, Services = wanted, OpenNow = openNow,
            Pin = string.IsNullOrEmpty(pin) ? null : pin, DeliversToPin = deliversToPin, Page = page, PageSize = pageSize };
    }

    /// <summary>What is wrong with an optional PIN code, without repeating it. Null if nothing is.</summary>
    public static string? CheckPin(string? pin) =>
        string.IsNullOrEmpty(pin) || DeliveryArea.IsPostalCode(pin) ? null : $"A PIN code has {DeliveryArea.PostalCodeLength} digits and does not start with 0.";

    internal bool Offered(OutletServices? services) => Services.Count == 0 || services is not null && Services.Any(service => service switch
    {
        DineIn => services.DineIn,
        Takeaway => services.Takeaway,
        _ => services.Delivery
    });

    private const string DineIn = "dine_in";
    private const string Takeaway = "takeaway";
    private const string Delivery = "delivery";
}

/// <summary>Restaurants, cloud kitchens and their published menus for everybody. Reading only. Null: there is nothing that the public may see.</summary>
public interface IFoodCatalogue
{
    Task<CatalogueOutletPage> ListAsync(CatalogueQuery query, CancellationToken cancellationToken = default);
    /// <param name="outletId">The outlet.</param>
    /// <param name="pin">A checked PIN code, or null.</param>
    /// <param name="cancellationToken">Of the request.</param>
    Task<CatalogueOutletDetails?> FindOutletAsync(Guid outletId, string? pin, CancellationToken cancellationToken = default);
    /// <summary>The two states of <see cref="FindOutletAsync"/> for another PIN code.</summary>
    Task<CatalogueServiceability?> FindServiceabilityAsync(Guid outletId, string pin, CancellationToken cancellationToken = default);
    Task<CatalogueMenu?> FindMenuAsync(Guid outletId, CancellationToken cancellationToken = default);
    /// <summary>Also null if the dish belongs to another outlet, is inactive or is in an inactive category.</summary>
    Task<CatalogueDishDetails?> FindDishAsync(Guid outletId, Guid itemId, CancellationToken cancellationToken = default);
    /// <summary>The picture of a dish that <see cref="FindDishAsync"/> shows, as WebP. Null for every other dish, and without a processed picture.</summary>
    /// <exception cref="FoodImageUnavailableException">There should be one, but it cannot be shown.</exception>
    Task<byte[]?> ReadImageAsync(Guid outletId, Guid itemId, FoodImageSize size, CancellationToken cancellationToken = default);
}
