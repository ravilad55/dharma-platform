namespace Dharma.Restaurant.Domain;

/// <summary>Where the money stands, of an order or of one attempt to pay it. It is separate from <see cref="FoodOrderStatus"/>.</summary>
public enum FoodPaymentStatus
{
    /// <summary>Nothing was paid online. Cash always stays here: nobody records that it was collected (doc 38 §5).</summary>
    Pending = 1,
    /// <summary>The provider waits for the customer.</summary>
    Initiated = 2,
    /// <summary>The provider has confirmed the money to our server.</summary>
    Succeeded = 3,
    Failed = 4,
    /// <summary>The time to pay is over. Money can still arrive late.</summary>
    Cancelled = 5,
    /// <summary>For a later phase: somebody has decided to give the money back.</summary>
    RefundPending = 6,
    /// <summary>For a later phase.</summary>
    Refunded = 7
}

/// <summary>Why somebody must look at money that has arrived (doc 35 §6).</summary>
public static class FoodPaymentReview
{
    public const string PaidLate = "paid_late";
    public const string PaidTwice = "paid_twice";
    public const string WrongAmount = "wrong_amount";
    public const string OutletUnavailable = "outlet_unavailable";
    public const string AccountInactive = "account_inactive";
}

/// <summary>The time for an online payment, and which changes of state are possible (doc 35 §4).</summary>
public static class FoodPaymentRules
{
    /// <summary>Decided by the product owner.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
    /// <summary>How long an order waits for an answer of the provider after the window. Nobody can start a payment in this time.</summary>
    public static readonly TimeSpan LongestUncertainty = TimeSpan.FromMinutes(5);
    /// <summary>For one order. Against misuse, not a business rule.</summary>
    public const int MaxAttempts = 5;

    /// <summary>When the provider is asked once more, counted from the end of the window: a payment can become known long after it was made.</summary>
    private static readonly TimeSpan[] LateChecks = [TimeSpan.FromMinutes(15), TimeSpan.FromHours(1), TimeSpan.FromHours(6), TimeSpan.FromHours(24)];

    public static bool IsOver(DateTimeOffset dueAt, DateTimeOffset now) => now >= dueAt;

    /// <summary>Null after the last one.</summary>
    public static DateTimeOffset? NextLateCheck(DateTimeOffset dueAt, DateTimeOffset now) =>
        LateChecks.Select(delay => (DateTimeOffset?)(dueAt + delay)).FirstOrDefault(check => check > now);

    /// <summary>Whether the provider may still say something new about an attempt. A failed one can turn out as paid.</summary>
    public static bool IsUnsettled(FoodPaymentStatus attempt) => attempt is FoodPaymentStatus.Pending or FoodPaymentStatus.Initiated or FoodPaymentStatus.Failed or FoodPaymentStatus.Cancelled;

    /// <summary>For an order. A failed payment can be tried again, and money that arrives after the end is still recorded.</summary>
    public static bool CanMove(FoodPaymentStatus from, FoodPaymentStatus to) => (from, to) switch
    {
        (FoodPaymentStatus.Pending, FoodPaymentStatus.Initiated or FoodPaymentStatus.Succeeded or FoodPaymentStatus.Failed or FoodPaymentStatus.Cancelled) => true,
        (FoodPaymentStatus.Initiated, FoodPaymentStatus.Succeeded or FoodPaymentStatus.Failed or FoodPaymentStatus.Cancelled) => true,
        (FoodPaymentStatus.Failed, FoodPaymentStatus.Initiated or FoodPaymentStatus.Succeeded or FoodPaymentStatus.Cancelled) => true,
        (FoodPaymentStatus.Cancelled, FoodPaymentStatus.Succeeded) => true,
        (FoodPaymentStatus.Succeeded, FoodPaymentStatus.RefundPending) => true,
        (FoodPaymentStatus.RefundPending, FoodPaymentStatus.Refunded) => true,
        _ => false
    };

    /// <summary>For one attempt. It is never opened again: a new try is a new attempt.</summary>
    public static bool CanMoveAttempt(FoodPaymentStatus from, FoodPaymentStatus to) => CanMove(from, to) && (from, to) is not (FoodPaymentStatus.Failed, FoodPaymentStatus.Initiated);

    /// <exception cref="InvalidOperationException">The change is not possible.</exception>
    public static FoodPaymentStatus Move(FoodPaymentStatus from, FoodPaymentStatus to) =>
        CanMove(from, to) ? to : throw new InvalidOperationException($"A payment cannot go from {from} to {to}.");

    /// <exception cref="InvalidOperationException">The change is not possible.</exception>
    public static FoodPaymentStatus MoveAttempt(FoodPaymentStatus from, FoodPaymentStatus to) =>
        CanMoveAttempt(from, to) ? to : throw new InvalidOperationException($"An attempt to pay cannot go from {from} to {to}.");
}

/// <summary>Whether an outlet takes cash, and up to which total. Until somebody turns it on, it does not (doc 35 §2).</summary>
public sealed record FoodCashTerms
{
    public const string InvalidMaximum = "cash_maximum_invalid";
    /// <summary>₹50,000: against typing mistakes, not a business rule.</summary>
    public static readonly FoodMoney HighestMaximum = FoodMoney.FromMinorUnits(5_000_000);

    private FoodCashTerms(bool isEnabled, FoodMoney? maximum) => (IsEnabled, Maximum) = (isEnabled, maximum);

    public static FoodCashTerms Off { get; } = new(false, null);

    public bool IsEnabled { get; }
    /// <summary>For the whole order with fee and taxes, included. Null: none. It is kept while cash is off.</summary>
    public FoodMoney? Maximum { get; }

    /// <param name="isEnabled">Whether customers may pay in cash.</param>
    /// <param name="maximumMinor">Paise, or null.</param>
    public static FoodCashTerms Create(bool isEnabled, long? maximumMinor) => maximumMinor is < 1 || maximumMinor > HighestMaximum.MinorUnits
        ? throw new FoodRuleException(InvalidMaximum, "The highest order for cash must be from ₹0.01 to ₹50,000, or empty.")
        : Restore(isEnabled, maximumMinor);

    /// <summary>From stored values, which the database has checked.</summary>
    public static FoodCashTerms Restore(bool isEnabled, long? maximumMinor) => new(isEnabled, maximumMinor is { } maximum ? FoodMoney.FromMinorUnits(maximum) : null);

    public bool Allows(FoodMoney total) => Maximum is not { } maximum || total <= maximum;
}
