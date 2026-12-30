using System.Security.Cryptography;

namespace Dharma.Restaurant.Domain;

/// <summary>Where an order stands. It says nothing about money: that is <see cref="FoodPaymentStatus"/>. Which change is possible says <see cref="FoodOrderLifecycle"/>.</summary>
public enum FoodOrderStatus
{
    /// <summary>An online order that nobody has paid yet. The outlet must not start with it.</summary>
    PendingPayment = 1,
    /// <summary>The outlet has it and must accept or reject it in time.</summary>
    Placed = 2,
    /// <summary>Not paid in time (doc 35), or not accepted in time (doc 38). It is over: later money or a late acceptance never opens it again.</summary>
    Expired = 3,
    /// <summary>Paid, but it could not be passed to the outlet any more; or ended by the outlet after it had accepted. If it was paid online, somebody must look at the money.</summary>
    Cancelled = 4,
    Accepted = 5,
    /// <summary>The outlet has refused it.</summary>
    Rejected = 6,
    Preparing = 7,
    /// <summary>Takeaway only.</summary>
    ReadyForPickup = 8,
    /// <summary>Delivery only.</summary>
    ReadyForDispatch = 9,
    /// <summary>Delivery only: it has left the outlet.</summary>
    Dispatched = 10,
    /// <summary>The customer has it.</summary>
    Completed = 11
}

public enum FoodPaymentMethod
{
    /// <summary>Cash on delivery, or at the counter for takeaway.</summary>
    Cod = 1,
    Online = 2
}

/// <summary>How an order begins (doc 34 §3).</summary>
public static class FoodOrderRules
{
    public static FoodOrderStatus InitialStatus(FoodPaymentMethod method) => method switch
    {
        FoodPaymentMethod.Cod => FoodOrderStatus.Placed,
        FoodPaymentMethod.Online => FoodOrderStatus.PendingPayment,
        _ => throw new ArgumentOutOfRangeException(nameof(method), method, "Unknown payment method.")
    };
}

/// <summary>What a member of the outlet does with an order.</summary>
public enum FoodOrderStep
{
    Accept = 1,
    Reject = 2,
    StartPreparing = 3,
    ReadyForPickup = 4,
    ReadyForDispatch = 5,
    Dispatch = 6,
    Complete = 7,
    /// <summary>After it was accepted. Before that, an outlet rejects.</summary>
    Cancel = 8
}

/// <summary>
/// The life of an order after it has reached the outlet (doc 38 §2). This is the only place that knows which change is possible. There is no way back, and nothing
/// follows an end.
/// </summary>
public static class FoodOrderLifecycle
{
    /// <summary>Decided by the product owner. A setting can change it, for the whole system.</summary>
    public static readonly TimeSpan DefaultAcceptanceTime = TimeSpan.FromMinutes(10);
    /// <summary>How long after its end the outlet still sees who the customer is. Decided by the product owner.</summary>
    public static readonly TimeSpan CustomerVisibleAfterEnd = TimeSpan.FromHours(24);

    /// <summary>What the kitchen works with, in the order of the work.</summary>
    public static IReadOnlyList<FoodOrderStatus> Open { get; } =
        [FoodOrderStatus.Placed, FoodOrderStatus.Accepted, FoodOrderStatus.Preparing, FoodOrderStatus.ReadyForPickup, FoodOrderStatus.ReadyForDispatch, FoodOrderStatus.Dispatched];

    /// <summary>Everything that has not ended, also an order that waits for its payment: it may still be paid and then needs its outlet.</summary>
    public static IReadOnlyList<FoodOrderStatus> NotOver { get; } = [.. Enum.GetValues<FoodOrderStatus>().Where(status => !IsOver(status))];

    /// <summary>The state after the step, or null if the step is not possible now.</summary>
    public static FoodOrderStatus? Next(FoodOrderStep step, FoodOrderStatus from, FulfilmentType fulfilment) => (step, from, fulfilment) switch
    {
        (FoodOrderStep.Accept, FoodOrderStatus.Placed, _) => FoodOrderStatus.Accepted,
        (FoodOrderStep.Reject, FoodOrderStatus.Placed, _) => FoodOrderStatus.Rejected,
        (FoodOrderStep.StartPreparing, FoodOrderStatus.Accepted, _) => FoodOrderStatus.Preparing,
        (FoodOrderStep.ReadyForPickup, FoodOrderStatus.Preparing, FulfilmentType.Takeaway) => FoodOrderStatus.ReadyForPickup,
        (FoodOrderStep.ReadyForDispatch, FoodOrderStatus.Preparing, FulfilmentType.Delivery) => FoodOrderStatus.ReadyForDispatch,
        (FoodOrderStep.Dispatch, FoodOrderStatus.ReadyForDispatch, FulfilmentType.Delivery) => FoodOrderStatus.Dispatched,
        (FoodOrderStep.Complete, FoodOrderStatus.ReadyForPickup, FulfilmentType.Takeaway) or (FoodOrderStep.Complete, FoodOrderStatus.Dispatched, FulfilmentType.Delivery) => FoodOrderStatus.Completed,
        (FoodOrderStep.Cancel, FoodOrderStatus.Accepted or FoodOrderStatus.Preparing or FoodOrderStatus.ReadyForPickup or FoodOrderStatus.ReadyForDispatch or FoodOrderStatus.Dispatched, _) => FoodOrderStatus.Cancelled,
        _ => null
    };

    public static bool IsWaitingForAnswer(FoodOrderStatus status) => status == FoodOrderStatus.Placed;

    /// <summary>The end itself is too late.</summary>
    public static bool IsAnswerOverdue(FoodOrderStatus status, DateTimeOffset? acceptBefore, DateTimeOffset now) => IsWaitingForAnswer(status) && now >= acceptBefore;

    public static bool IsOver(FoodOrderStatus status) => status is FoodOrderStatus.Completed or FoodOrderStatus.Rejected or FoodOrderStatus.Expired or FoodOrderStatus.Cancelled;

    /// <summary>Who may do it. Kitchen staff only prepare and make ready.</summary>
    public static FoodCapability CapabilityFor(FoodOrderStep step) => step switch
    {
        FoodOrderStep.Accept or FoodOrderStep.Reject => FoodCapability.DecideOrders,
        FoodOrderStep.StartPreparing or FoodOrderStep.ReadyForPickup or FoodOrderStep.ReadyForDispatch => FoodCapability.PrepareOrders,
        FoodOrderStep.Dispatch or FoodOrderStep.Complete => FoodCapability.HandOverOrders,
        FoodOrderStep.Cancel => FoodCapability.CancelOrders,
        _ => throw new ArgumentOutOfRangeException(nameof(step), step, "Unknown step.")
    };

    /// <summary>Nobody works on an order that should be paid and is not. An order can always be ended.</summary>
    public static bool PaymentAllows(FoodOrderStep step, FoodPaymentMethod method, FoodPaymentStatus payment) =>
        step is FoodOrderStep.Reject or FoodOrderStep.Cancel || method == FoodPaymentMethod.Cod || payment == FoodPaymentStatus.Succeeded;
}

/// <summary>Why an order has ended without being completed. Stored and sent as they are.</summary>
public static class FoodOrderEnd
{
    public const string NotPaidInTime = "not_paid_in_time";
    public const string NotAcceptedInTime = "not_accepted_in_time";
    /// <summary>Needs a note, which only the outlet and administrators see.</summary>
    public const string Other = "other";
    private const string CannotDeliver = "cannot_deliver";
    private const string NotCollected = "not_collected";
    public const int NoteMaxLength = 300;

    /// <summary>Decided by the product owner.</summary>
    public static IReadOnlyList<string> Rejections { get; } = ["too_busy", "item_unavailable", "closing_soon", CannotDeliver, Other];
    public static IReadOnlyList<string> Cancellations { get; } = ["customer_request", "customer_unreachable", NotCollected, "cannot_fulfil", Other];

    /// <summary>Only a rejection and a cancellation have a reason, and only one that fits the order.</summary>
    public static bool IsValid(FoodOrderStep step, string? reason, FulfilmentType fulfilment) => step switch
    {
        FoodOrderStep.Reject => reason is not null && Rejections.Contains(reason) && (reason != CannotDeliver || fulfilment == FulfilmentType.Delivery),
        FoodOrderStep.Cancel => reason is not null && Cancellations.Contains(reason) && (reason != NotCollected || fulfilment == FulfilmentType.Takeaway),
        _ => reason is null
    };

    /// <summary>What a customer may be told. The words of a payment review are internal.</summary>
    public static string? ForCustomer(string? reason) => reason switch
    {
        null => null,
        FoodPaymentReview.PaidLate => NotPaidInTime,
        NotPaidInTime or NotAcceptedInTime => reason,
        _ => Rejections.Contains(reason) || Cancellations.Contains(reason) ? reason : null
    };
}

/// <summary>What customers read out on the phone, such as <c>FOOD-7K3MQ9XT2B</c>. It is no secret and gives no access.</summary>
public static class FoodOrderReference
{
    public const string Prefix = "FOOD-";
    /// <summary>Without I, L, O and U, which are easily misread.</summary>
    public const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    public const int RandomLength = 10;

    /// <summary>Random, so that it tells nobody how many orders there are. The database refuses a second one with the same text.</summary>
    public static string Create() => Prefix + RandomNumberGenerator.GetString(Alphabet, RandomLength);
}

/// <summary>The client's <c>Idempotency-Key</c>, by the same rule as for orders of Pooja Samagri.</summary>
public static class FoodOrderKey
{
    public const int MaxLength = 250;

    /// <summary>1 to 250 visible ASCII characters, without spaces and commas.</summary>
    public static bool IsValid(string? key) => key is { Length: >= 1 and <= MaxLength } && key.All(character => character is > ' ' and <= '~' and not ',');
}
