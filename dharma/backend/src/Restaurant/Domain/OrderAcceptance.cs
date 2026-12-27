namespace Dharma.Restaurant.Domain;

/// <summary>
/// The pause of an outlet, set by its staff. It ends at <see cref="UntilUtc"/>, or only when somebody resumes, if that is null.
/// </summary>
public readonly record struct OutletPause
{
    private OutletPause(DateTimeOffset? untilUtc) => UntilUtc = untilUtc;

    public DateTimeOffset? UntilUtc { get; }

    public static OutletPause UntilResumed => default;
    public static OutletPause Until(DateTimeOffset end) => new(end.ToUniversalTime());

    /// <summary>The end itself is no longer paused.</summary>
    public bool IsInForceAt(DateTimeOffset instant) => UntilUtc is not { } end || instant < end;
}

/// <summary>What the decision needs to know about an outlet, as it is at the moment.</summary>
/// <param name="Business">The status of its business.</param>
/// <param name="Outlet">Its own status.</param>
/// <param name="TimeZone">Where the outlet is. The opening hours must have the same one.</param>
/// <param name="Licence"><see cref="OutletLicence.None"/> if none was submitted yet.</param>
/// <param name="Services">Null if the kind and services were not configured yet.</param>
/// <param name="Hours">Null if no opening hours were configured yet.</param>
/// <param name="Closures">In any order; they may overlap.</param>
/// <param name="Pause">Null if the outlet is not paused.</param>
/// <param name="Archived">Null if the outlet is not archived.</param>
public sealed record OutletOperatingState(
    BusinessStatus Business,
    OutletStatus Outlet,
    OutletTimeZone TimeZone,
    OutletLicence Licence,
    OutletServices? Services,
    OpeningHours? Hours,
    IReadOnlyCollection<TemporaryClosure> Closures,
    OutletPause? Pause,
    ArchiveEntry? Archived = null);

/// <summary>Why an outlet takes an order or not. The order of the members is the order in which they are checked.</summary>
public enum OrderAcceptanceReason
{
    Accepted = 0,
    BusinessNotApproved = 1,
    BusinessSuspended = 2,
    OutletInactive = 3,
    LicenceMissing = 4,
    LicenceExpired = 5,
    OutletNotConfigured = 6,
    FulfilmentNotOffered = 7,
    TemporarilyClosed = 8,
    OutsideOpeningHours = 9,
    OutletPaused = 10
}

/// <summary>Spelled out, so that renaming an enum member can never change what clients receive.</summary>
public static class OrderAcceptanceCodes
{
    public static string Of(OrderAcceptanceReason reason) => reason switch
    {
        OrderAcceptanceReason.Accepted => "accepted",
        OrderAcceptanceReason.BusinessNotApproved => "business_not_approved",
        OrderAcceptanceReason.BusinessSuspended => "business_suspended",
        OrderAcceptanceReason.OutletInactive => "outlet_inactive",
        OrderAcceptanceReason.LicenceMissing => "licence_missing",
        OrderAcceptanceReason.LicenceExpired => "licence_expired",
        OrderAcceptanceReason.OutletNotConfigured => "outlet_not_configured",
        OrderAcceptanceReason.FulfilmentNotOffered => "fulfilment_not_offered",
        OrderAcceptanceReason.TemporarilyClosed => "temporarily_closed",
        OrderAcceptanceReason.OutsideOpeningHours => "outside_opening_hours",
        OrderAcceptanceReason.OutletPaused => "outlet_paused",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown reason.")
    };
}

public readonly record struct OrderAcceptanceDecision(OrderAcceptanceReason Reason)
{
    public bool IsAccepted => Reason == OrderAcceptanceReason.Accepted;
    public string Code => OrderAcceptanceCodes.Of(Reason);
}

/// <summary>
/// Whether an outlet can take an order at an instant. Lasting obstacles are named before passing ones, so "paused" always means that the outlet
/// would otherwise take the order. The PIN code, the minimum order and the menu are not part of this decision.
/// <para>It is made once, when an order is accepted. Whatever changes afterwards, such as an expiring licence, does not concern that order.</para>
/// </summary>
public static class OrderAcceptance
{
    public static OrderAcceptanceDecision Decide(OutletOperatingState state, FulfilmentType fulfilment, DateTimeOffset instant)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!Enum.IsDefined(fulfilment)) throw new ArgumentOutOfRangeException(nameof(fulfilment), fulfilment, "Unknown fulfilment type.");
        return new OrderAcceptanceDecision(ReasonFor(state, fulfilment, instant));
    }

    private static OrderAcceptanceReason ReasonFor(OutletOperatingState state, FulfilmentType fulfilment, DateTimeOffset instant)
    {
        if (BusinessObstacle(state) is { } business) return business;
        if (!IsInOperation(state)) return OrderAcceptanceReason.OutletInactive;
        if (SetupObstacle(state, instant) is { } setup) return setup;
        if (!state.Services!.Offers(fulfilment)) return OrderAcceptanceReason.FulfilmentNotOffered;
        if (state.Closures.Any(closure => closure.Covers(instant))) return OrderAcceptanceReason.TemporarilyClosed;
        if (!state.Hours!.IsOpenAt(instant)) return OrderAcceptanceReason.OutsideOpeningHours;
        if (state.Pause is { } pause && pause.IsInForceAt(instant)) return OrderAcceptanceReason.OutletPaused;
        return OrderAcceptanceReason.Accepted;
    }

    /// <summary>
    /// Whether customers can find the outlet and look at it. That is less than taking orders: an outlet with dine-in only is shown too, and so is
    /// one that is closed, paused or without a valid licence.
    /// </summary>
    public static bool IsDiscoverable(OutletOperatingState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return BusinessObstacle(state) is null && IsInOperation(state);
    }

    // Anything but the one good status is refused, also a value that does not exist.
    internal static OrderAcceptanceReason? BusinessObstacle(OutletOperatingState state) => state.Business switch
    {
        BusinessStatus.Approved => null,
        BusinessStatus.Suspended => OrderAcceptanceReason.BusinessSuspended,
        _ => OrderAcceptanceReason.BusinessNotApproved
    };

    /// <summary>What an outlet needs before it can operate. The licence comes first, because only Dharma can solve that.</summary>
    internal static OrderAcceptanceReason? SetupObstacle(OutletOperatingState state, DateTimeOffset instant)
    {
        if (state.Hours is { } hours && hours.TimeZoneId != state.TimeZone.Id)
            throw new ArgumentException("The opening hours have another time zone than the outlet.", nameof(state));
        if (state.Licence.Verified is not { } verified) return OrderAcceptanceReason.LicenceMissing;
        if (!verified.Licence.IsValidAt(instant, state.TimeZone)) return OrderAcceptanceReason.LicenceExpired;
        return state.Services is null || state.Hours is not { Periods.Count: > 0 } ? OrderAcceptanceReason.OutletNotConfigured : null;
    }

    private static bool IsInOperation(OutletOperatingState state) => state.Outlet == OutletStatus.Active && state.Archived is null;
}
