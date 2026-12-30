namespace Dharma.Restaurant.Domain;

/// <summary>The role of a member in one food business. It says nothing about the user's other roles, and never makes an administrator.</summary>
public enum FoodMemberRole
{
    Owner = 1,
    Manager = 2,
    KitchenStaff = 3
}

/// <summary>What a member may do in an outlet. Approving, suspending and activating belong to administrators and are deliberately missing.</summary>
public enum FoodCapability
{
    ViewOutlet = 1,
    /// <summary>Opening hours, closures, offered services, description and contact phone, and the delivery area.</summary>
    ManageOutletSettings = 2,
    ViewMenu = 3,
    /// <summary>Items, prices and pictures.</summary>
    ManageMenu = 4,
    /// <summary>Mark dishes as sold out or available again.</summary>
    ManageAvailability = 5,
    /// <summary>Pause and resume.</summary>
    PauseOutlet = 6,
    ViewOrders = 7,
    /// <summary>Start preparing and make ready. Until phase 5 this also was to include accepting and handing over (doc 38 §3).</summary>
    PrepareOrders = 8,
    /// <summary>End an order after it was accepted.</summary>
    CancelOrders = 9,
    /// <summary>Accept or reject.</summary>
    DecideOrders = 10,
    /// <summary>Dispatch and complete.</summary>
    HandOverOrders = 11,
    /// <summary>Who the customer is, what the order costs and how it is paid.</summary>
    ViewOrderCustomers = 12
}

/// <summary>The permissions of each role. A capability that is not listed is denied.</summary>
public static class FoodRolePermissions
{
    private static readonly HashSet<FoodCapability> KitchenStaff =
    [
        FoodCapability.ViewOutlet, FoodCapability.ViewMenu, FoodCapability.ManageAvailability,
        FoodCapability.PauseOutlet, FoodCapability.ViewOrders, FoodCapability.PrepareOrders
    ];

    private static readonly HashSet<FoodCapability> Manager =
        [.. KitchenStaff, FoodCapability.ManageOutletSettings, FoodCapability.ManageMenu, FoodCapability.CancelOrders, FoodCapability.DecideOrders, FoodCapability.HandOverOrders, FoodCapability.ViewOrderCustomers];

    // The same as a manager's today. An owner differs by reaching every outlet of the business.
    private static readonly HashSet<FoodCapability> Owner = [.. Manager];

    /// <summary>A new outlet belongs to nobody's assignments yet, so only somebody who reaches the whole business may create one.</summary>
    public static bool MayCreateOutlets(FoodMemberRole role) => role == FoodMemberRole.Owner;

    public static bool Allows(FoodMemberRole role, FoodCapability capability) => role switch
    {
        FoodMemberRole.Owner => Owner.Contains(capability),
        FoodMemberRole.Manager => Manager.Contains(capability),
        FoodMemberRole.KitchenStaff => KitchenStaff.Contains(capability),
        _ => false
    };
}

/// <summary>
/// The membership of a user in one food business. Owners reach all its outlets, also future ones. Managers and kitchen staff reach only the outlets
/// that are named; without any, they reach none.
/// </summary>
public sealed class FoodMembership
{
    public const string OwnerWithOutlets = "owner_outlets_not_allowed";

    private readonly HashSet<Guid> outletIds;

    private FoodMembership(Guid userId, Guid businessId, FoodMemberRole role, bool isActive, HashSet<Guid> outletIds)
    {
        UserId = userId;
        BusinessId = businessId;
        Role = role;
        IsActive = isActive;
        this.outletIds = outletIds;
    }

    public Guid UserId { get; }
    public Guid BusinessId { get; }
    public FoodMemberRole Role { get; }
    public bool IsActive { get; }

    public static FoodMembership Create(Guid userId, Guid businessId, FoodMemberRole role, bool isActive, IEnumerable<Guid>? outletIds = null)
    {
        if (userId == Guid.Empty) throw new ArgumentException("A user is required.", nameof(userId));
        if (businessId == Guid.Empty) throw new ArgumentException("A business is required.", nameof(businessId));
        if (!Enum.IsDefined(role)) throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown member role.");
        HashSet<Guid> outlets = [.. outletIds ?? []];
        if (outlets.Contains(Guid.Empty)) throw new ArgumentException("An outlet id is empty.", nameof(outletIds));
        // Refused instead of ignored: whoever names outlets expects a limit.
        if (role == FoodMemberRole.Owner && outlets.Count > 0) throw new FoodRuleException(OwnerWithOutlets, "An owner reaches every outlet and cannot be limited to some.");
        return new FoodMembership(userId, businessId, role, isActive, outlets);
    }

    internal bool Reaches(Guid outletId) => Role == FoodMemberRole.Owner || outletIds.Contains(outletId);
}

/// <summary>An outlet together with the business that owns it. Both come from the database, never from a request.</summary>
public readonly record struct OutletRef(Guid BusinessId, Guid OutletId);

public enum FoodAccessResult
{
    /// <summary>For the caller the outlet does not exist. An API must answer as for an unknown one.</summary>
    OutletNotReachable = 0,
    /// <summary>The outlet is reachable, but the role does not allow this.</summary>
    PermissionDenied = 1,
    Granted = 2
}

/// <summary>Whether a user may do something in an outlet. The default answer is no.</summary>
public static class FoodAccess
{
    /// <param name="userId">The signed-in user.</param>
    /// <param name="memberships">May contain other users, businesses and inactive ones: each is checked here.</param>
    /// <param name="outlet">The outlet as stored.</param>
    /// <param name="capability">What the user wants to do.</param>
    public static FoodAccessResult Check(Guid userId, IEnumerable<FoodMembership> memberships, OutletRef outlet, FoodCapability capability)
    {
        ArgumentNullException.ThrowIfNull(memberships);
        if (userId == Guid.Empty || outlet.BusinessId == Guid.Empty || outlet.OutletId == Guid.Empty) return FoodAccessResult.OutletNotReachable;
        var result = FoodAccessResult.OutletNotReachable;
        foreach (var membership in memberships)
        {
            if (!membership.IsActive || membership.UserId != userId || membership.BusinessId != outlet.BusinessId || !membership.Reaches(outlet.OutletId)) continue;
            if (FoodRolePermissions.Allows(membership.Role, capability)) return FoodAccessResult.Granted;
            result = FoodAccessResult.PermissionDenied;
        }
        return result;
    }
}
