namespace Dharma.Restaurant.Domain;

/// <summary>Whether an outlet is in operation. It never says whether Dharma approved the business: only <see cref="BusinessStatus"/> does.</summary>
public enum OutletStatus
{
    /// <summary>Being set up, never open yet.</summary>
    Draft = 1,
    Active = 2,
    /// <summary>Taken out of operation. It can be activated again.</summary>
    Deactivated = 3
}

public enum OutletAction
{
    /// <summary>For the first time, or again after a deactivation.</summary>
    Activate = 1,
    Deactivate = 2,
    Archive = 3
}

/// <summary>
/// The status of an outlet. Only Dharma's administrators change it; the staff of an outlet pause it instead (<see cref="FoodCapability.PauseOutlet"/>).
/// Every method returns the state after the change.
/// </summary>
public static class OutletLifecycle
{
    public const string NotAllowed = "outlet_action_forbidden";
    public const string InvalidTransition = "outlet_status_conflict";
    public const string AlreadyArchived = "outlet_archived";
    public const string HasOpenOrders = "outlet_has_open_orders";

    public static bool MayPerform(FoodActor actor, OutletAction action) => Enum.IsDefined(action) && actor == FoodActor.Administrator;

    /// <summary>
    /// Also a repeated activation needs an approved business, a verified licence that has not expired, services and opening hours. What is
    /// missing is named with the same codes as for orders.
    /// </summary>
    public static OutletOperatingState Activate(OutletOperatingState outlet, ActingUser by, DateTimeOffset instant)
    {
        Require(outlet, OutletAction.Activate, by, outlet?.Outlet is OutletStatus.Draft or OutletStatus.Deactivated);
        var obstacle = OrderAcceptance.BusinessObstacle(outlet!) ?? OrderAcceptance.SetupObstacle(outlet!, instant);
        if (obstacle is { } reason) throw new FoodRuleException(OrderAcceptanceCodes.Of(reason), "The outlet cannot be activated yet.");
        return outlet! with { Outlet = OutletStatus.Active };
    }

    /// <summary>Always possible for an active outlet, whatever its business or licence is like.</summary>
    public static OutletOperatingState Deactivate(OutletOperatingState outlet, ActingUser by)
    {
        Require(outlet, OutletAction.Deactivate, by, outlet?.Outlet == OutletStatus.Active);
        return outlet! with { Outlet = OutletStatus.Deactivated };
    }

    /// <summary>Puts the outlet away for good and leaves its status as it is. An active one must be deactivated first, and its orders must have ended.</summary>
    /// <param name="openOrders">How many of its orders have not ended yet (<see cref="FoodOrderLifecycle.NotOver"/>).</param>
    public static OutletOperatingState Archive(OutletOperatingState outlet, ActingUser by, ArchiveReason reason, string? note, DateTimeOffset at, int openOrders)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(openOrders);
        Require(outlet, OutletAction.Archive, by, outlet?.Outlet is OutletStatus.Draft or OutletStatus.Deactivated);
        var entry = new ArchiveEntry(reason, note, by, at);
        // Its members would lose the order, and the customer would wait for ever.
        if (openOrders > 0) throw new FoodRuleException(HasOpenOrders, "The outlet still has orders that have not ended. Archive it when they have.");
        return outlet! with { Archived = entry };
    }

    private static void Require(OutletOperatingState? outlet, OutletAction action, ActingUser by, bool statusAllowsIt)
    {
        ArgumentNullException.ThrowIfNull(outlet);
        if (!MayPerform(by.Actor, action)) throw new FoodRuleException(NotAllowed, $"{by.Actor} may not perform {action} on an outlet.");
        by.RequireId();
        if (outlet.Archived is not null) throw new FoodRuleException(AlreadyArchived, "An archived outlet cannot be changed.");
        if (!statusAllowsIt) throw new FoodRuleException(InvalidTransition, $"An outlet that is {outlet.Outlet} does not allow {action}.");
    }
}
