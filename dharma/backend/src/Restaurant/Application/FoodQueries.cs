using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Restaurant.Application;

/// <summary>
/// The words of the API for statuses, kinds, roles and reasons. Spelled out, so that renaming an enum member can never change what clients receive.
/// Reading is exact: another spelling is unknown.
/// </summary>
public static class FoodCodes
{
    public static string Of(BusinessStatus status) => status switch
    {
        BusinessStatus.PendingApproval => "pending_approval",
        BusinessStatus.Approved => "approved",
        BusinessStatus.Suspended => "suspended",
        BusinessStatus.Rejected => "rejected",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown business status.")
    };

    public static string Of(OutletStatus status) => status switch
    {
        OutletStatus.Draft => "draft",
        OutletStatus.Active => "active",
        OutletStatus.Deactivated => "deactivated",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown outlet status.")
    };

    public static string Of(OutletKind kind) => kind switch
    {
        OutletKind.Restaurant => "restaurant",
        OutletKind.CloudKitchen => "cloud_kitchen",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown outlet kind.")
    };

    public static string Of(FoodOrderStatus status) => status switch
    {
        FoodOrderStatus.PendingPayment => "pending_payment",
        FoodOrderStatus.Placed => "placed",
        FoodOrderStatus.Expired => "expired",
        FoodOrderStatus.Cancelled => "cancelled",
        FoodOrderStatus.Accepted => "accepted",
        FoodOrderStatus.Rejected => "rejected",
        FoodOrderStatus.Preparing => "preparing",
        FoodOrderStatus.ReadyForPickup => "ready_for_pickup",
        FoodOrderStatus.ReadyForDispatch => "ready_for_dispatch",
        FoodOrderStatus.Dispatched => "dispatched",
        FoodOrderStatus.Completed => "completed",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown order status.")
    };

    public static string Of(FoodOrderStep step) => step switch
    {
        FoodOrderStep.Accept => "accept",
        FoodOrderStep.Reject => "reject",
        FoodOrderStep.StartPreparing => "start_preparing",
        FoodOrderStep.ReadyForPickup => "ready_for_pickup",
        FoodOrderStep.ReadyForDispatch => "ready_for_dispatch",
        FoodOrderStep.Dispatch => "dispatch",
        FoodOrderStep.Complete => "complete",
        FoodOrderStep.Cancel => "cancel",
        _ => throw new ArgumentOutOfRangeException(nameof(step), step, "Unknown step.")
    };

    public static string Of(FulfilmentType fulfilment) => fulfilment switch
    {
        FulfilmentType.Delivery => "delivery",
        FulfilmentType.Takeaway => "takeaway",
        _ => throw new ArgumentOutOfRangeException(nameof(fulfilment), fulfilment, "Unknown fulfilment.")
    };

    public static string Of(FoodPaymentMethod method) => method switch
    {
        FoodPaymentMethod.Cod => "cod",
        FoodPaymentMethod.Online => "online",
        _ => throw new ArgumentOutOfRangeException(nameof(method), method, "Unknown payment method.")
    };

    public static string Of(FoodPaymentStatus status) => status switch
    {
        FoodPaymentStatus.Pending => "pending",
        FoodPaymentStatus.Initiated => "initiated",
        FoodPaymentStatus.Succeeded => "succeeded",
        FoodPaymentStatus.Failed => "failed",
        FoodPaymentStatus.Cancelled => "cancelled",
        FoodPaymentStatus.RefundPending => "refund_pending",
        FoodPaymentStatus.Refunded => "refunded",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown payment status.")
    };

    public static string Of(FoodMemberRole role) => role switch
    {
        FoodMemberRole.Owner => "owner",
        FoodMemberRole.Manager => "manager",
        FoodMemberRole.KitchenStaff => "kitchen_staff",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown member role.")
    };

    public static string Of(MenuStatus status) => status switch
    {
        MenuStatus.Draft => "draft",
        MenuStatus.Published => "published",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown menu status.")
    };

    public static string Of(DietaryMark mark) => mark switch
    {
        DietaryMark.Vegetarian => "vegetarian",
        _ => throw new ArgumentOutOfRangeException(nameof(mark), mark, "Unknown dietary mark.")
    };

    public static string Of(MenuPart part) => part switch
    {
        MenuPart.Item => "item",
        MenuPart.Variant => "variant",
        MenuPart.AddOn => "add_on",
        _ => throw new ArgumentOutOfRangeException(nameof(part), part, "Unknown part of a dish.")
    };

    public static string Of(DayOfWeek day) => day switch
    {
        DayOfWeek.Sunday => "sunday",
        DayOfWeek.Monday => "monday",
        DayOfWeek.Tuesday => "tuesday",
        DayOfWeek.Wednesday => "wednesday",
        DayOfWeek.Thursday => "thursday",
        DayOfWeek.Friday => "friday",
        DayOfWeek.Saturday => "saturday",
        _ => throw new ArgumentOutOfRangeException(nameof(day), day, "Unknown day of the week.")
    };

    /// <summary>The value with this code. Anything else is <c>400 food_request_invalid</c> for the field.</summary>
    public static T Require<T>(string? code, Func<T, string> codeOf, string field) where T : struct, Enum =>
        Enum.GetValues<T>().Where(value => codeOf(value) == code).Cast<T?>().SingleOrDefault() ?? throw FoodException.InvalidField(field);
}

/// <summary>Which businesses an administrator wants to see. There is no search by name yet: names belong to another module's table.</summary>
public sealed record FoodBusinessQuery
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;

    private FoodBusinessQuery(BusinessStatus? status, bool archived, int page, int pageSize) => (Status, Archived, Page, PageSize) = (status, archived, page, pageSize);

    /// <summary>Null for every status.</summary>
    public BusinessStatus? Status { get; }
    /// <summary>Either only archived ones or only those that are not.</summary>
    public bool Archived { get; }
    public int Page { get; }
    public int PageSize { get; }
    public int Skip => (Page - 1) * PageSize;

    public static FoodBusinessQuery Create(string? status = null, bool archived = false, int page = 1, int pageSize = DefaultPageSize)
    {
        if (pageSize is < 1 or > MaxPageSize) throw FoodException.InvalidField("pageSize");
        if (page < 1 || (long)(page - 1) * pageSize > int.MaxValue) throw FoodException.InvalidField("page");
        return new FoodBusinessQuery(string.IsNullOrWhiteSpace(status) ? null : FoodCodes.Require<BusinessStatus>(status.Trim(), FoodCodes.Of, "status"), archived, page, pageSize);
    }
}

public sealed record FoodBusinessListItem(FoodBusinessDetails Details, PartnerOrganization Organization, DateTimeOffset CreatedAtUtc);

public sealed record FoodBusinessPage(IReadOnlyList<FoodBusinessListItem> Items, int Page, int PageSize, int TotalCount);

/// <summary>An outlet in a list, for administrators and members.</summary>
/// <param name="Id">The outlet.</param>
/// <param name="BusinessId">Its business.</param>
/// <param name="Kind">Restaurant or cloud kitchen.</param>
/// <param name="Name">As customers know it.</param>
/// <param name="City">From the address.</param>
/// <param name="Status">Its own status.</param>
/// <param name="IsArchived">Only administrators ever see an archived one.</param>
/// <param name="LicenceExpiresOn">Of the verified licence; null without one.</param>
/// <param name="LicenceInReview">Whether a submitted licence waits for its review.</param>
/// <param name="PausedAtUtc">Null if not paused.</param>
/// <param name="PausedUntilUtc">Null: until somebody resumes.</param>
/// <param name="Version">Everything but the pause.</param>
public sealed record FoodOutletSummary(
    Guid Id, Guid BusinessId, OutletKind Kind, string Name, string City, OutletStatus Status, bool IsArchived, DateOnly? LicenceExpiresOn, bool LicenceInReview,
    DateTimeOffset? PausedAtUtc, DateTimeOffset? PausedUntilUtc, long Version)
{
    public string ETag => FoodETag.Outlet(Version);
}
