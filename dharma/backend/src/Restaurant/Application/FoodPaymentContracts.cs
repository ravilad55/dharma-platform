using Dharma.SharedKernel.Abstractions;

namespace Dharma.Restaurant.Application;

// Online payments of food orders (doc 35). The provider is behind IPaymentGateway.

/// <summary>What the app needs to open the checkout of the provider. That it was opened or closed proves nothing.</summary>
/// <param name="OrderId">The order.</param>
/// <param name="AttemptId">Our reference at the provider.</param>
/// <param name="Provider">Which checkout to open.</param>
/// <param name="GatewayOrderId">The provider's reference.</param>
/// <param name="AmountMinor">Paise; the total of the order.</param>
/// <param name="Currency">Of the amount.</param>
/// <param name="ExpiresAt">Until when the customer must have paid.</param>
/// <param name="ClientFields">For the provider's component. There is no secret among them.</param>
public sealed record FoodPaymentStart(
    Guid OrderId, Guid AttemptId, string Provider, string GatewayOrderId, long AmountMinor, string Currency, DateTimeOffset ExpiresAt, IReadOnlyDictionary<string, string> ClientFields);

/// <param name="Handled">Orders that were looked at.</param>
/// <param name="Failed">Of them, those with an unexpected error. They are tried again.</param>
public sealed record FoodPaymentRun(int Handled, int Failed);

/// <summary>The refusals of a payment are <see cref="FoodCartException"/>s with these codes.</summary>
public static class FoodPaymentErrors
{
    /// <summary>This server has no provider, or the provider refuses.</summary>
    public const string Unavailable = "online_payment_unavailable";
    /// <summary>The outlet takes no cash.</summary>
    public const string CashNotOffered = "cod_not_offered";
    /// <summary>The order is too large for cash.</summary>
    public const string CashLimitExceeded = "cod_limit_exceeded";
    /// <summary>For cash, already paid, or over.</summary>
    public const string NotPayable = "food_order_not_payable";
    public const string WindowOver = "payment_window_over";
    public const string TooManyAttempts = "payment_attempts_exhausted";
    /// <summary>The provider did not answer. Send the same request again.</summary>
    public const string OutcomeUnknown = "payment_outcome_unknown";
    public const string Busy = "payment_busy";
    public const string InvalidSignature = "webhook_signature_invalid";
    public const string UnknownProvider = "payment_provider_not_found";
}

/// <summary>The provider of this server, if there is one. More than one is a mistake of the configuration, because nobody could say which one takes a new payment.</summary>
public sealed class FoodPaymentGateways
{
    private readonly IPaymentGateway? gateway;

    public FoodPaymentGateways(IEnumerable<IPaymentGateway> gateways) => gateway = gateways.ToArray() switch
    {
        [] => null,
        [var only] => only,
        _ => throw new InvalidOperationException("Only one payment gateway can be registered.")
    };

    public bool IsAvailable => gateway is not null;
    internal IPaymentGateway? Active => gateway;
    /// <summary>Null also for an earlier provider that is no longer registered.</summary>
    internal IPaymentGateway? Find(string code) => gateway?.Code == code ? gateway : null;
}

/// <summary>Takes online payments for food orders. Only the provider, asked by this server, makes an order paid.</summary>
/// <exception cref="FoodCartException">The request cannot be done.</exception>
public interface IFoodPaymentService
{
    /// <summary>Starts to pay an order, or finds the attempt that is already open: repeating the request never gives a second payment. Null if the customer has no such order.</summary>
    Task<FoodPaymentStart?> StartAsync(Guid customerId, Guid orderId, string correlationId, CancellationToken cancellationToken = default);
    /// <summary>Asks the provider now, for a customer who comes back from its checkout. False if the customer has no such order.</summary>
    Task<bool> CheckAsync(Guid customerId, Guid orderId, string correlationId, CancellationToken cancellationToken = default);
    /// <summary>A notification of the provider. It is saved before this returns; a repeated one changes nothing.</summary>
    Task NotifyAsync(string provider, ReadOnlyMemory<byte> body, Func<string, string?> header, string correlationId, CancellationToken cancellationToken = default);
    /// <summary>Orders whose payment must be asked for or whose time is over.</summary>
    Task<FoodPaymentRun> RunDueAsync(int limit, CancellationToken cancellationToken = default);
}
