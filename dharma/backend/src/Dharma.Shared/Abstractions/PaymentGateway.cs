namespace Dharma.SharedKernel.Abstractions;

// The contract with a payment provider (doc 35 §3). No provider is chosen, so nothing in the product implements it yet: only the tests do.
// An adapter belongs into Dharma.Payment.Infrastructure. It keeps its secrets to itself: they never appear in one of these types, in a log, or in a message.

/// <param name="AttemptId">Our id of the attempt. The provider keeps it as merchant reference, and it is the idempotency key.</param>
/// <param name="Reference">Of the order, for statements and support.</param>
/// <param name="AmountMinor">Paise.</param>
/// <param name="Currency">ISO code.</param>
/// <param name="ExpiresAt">After this moment the provider should accept no payment.</param>
public sealed record GatewayPaymentRequest(Guid AttemptId, string Reference, long AmountMinor, string Currency, DateTimeOffset ExpiresAt);

/// <summary>What the mobile app needs to open the provider's checkout.</summary>
/// <param name="GatewayOrderId">The provider's id for this attempt.</param>
/// <param name="ClientFields">For the provider's app component, such as a public key or a session id. Only what the provider declares safe for clients; never stored or logged.</param>
public sealed record GatewayCheckout(string GatewayOrderId, IReadOnlyDictionary<string, string> ClientFields)
{
    /// <summary>Without the fields, so that a log can never contain them.</summary>
    public override string ToString() => $"GatewayCheckout {{ GatewayOrderId = {GatewayOrderId} }}";
}

public enum GatewayPaymentState
{
    /// <summary>The provider does not know the attempt.</summary>
    Unknown = 0,
    /// <summary>Nobody has paid, or the result is not certain yet.</summary>
    Open = 1,
    /// <summary>The money was taken.</summary>
    Succeeded = 2,
    /// <summary>The last try has failed or was given up by the customer.</summary>
    Failed = 3
}

/// <summary>What the provider itself says about an attempt, asked by our server. Only this ever makes an order paid.</summary>
/// <param name="State">The present state.</param>
/// <param name="GatewayOrderId">Null only if unknown.</param>
/// <param name="GatewayPaymentId">The provider's id of the payment; required with success.</param>
/// <param name="AmountMinor">What was paid.</param>
/// <param name="Currency">Of the amount.</param>
/// <param name="PaidAt">When, by the clock of the provider.</param>
/// <param name="FailureCode">A short code without personal data.</param>
public sealed record GatewayPayment(
    GatewayPaymentState State, string? GatewayOrderId = null, string? GatewayPaymentId = null, long AmountMinor = 0, string? Currency = null, DateTimeOffset? PaidAt = null, string? FailureCode = null);

/// <summary>A notification whose signature was valid. It says that something has happened; what is true now is asked from the provider.</summary>
/// <param name="EventId">Unique at the provider, and the same if the notification is repeated.</param>
/// <param name="Kind">The provider's name for it, only for the record.</param>
/// <param name="AttemptId">Our reference, if the notification has it.</param>
/// <param name="GatewayOrderId">The provider's reference, if the notification has it.</param>
/// <param name="OccurredAt">By the clock of the provider.</param>
public sealed record GatewayNotification(string EventId, string Kind, Guid? AttemptId, string? GatewayOrderId, DateTimeOffset? OccurredAt);

/// <summary>One payment provider.</summary>
public interface IPaymentGateway
{
    /// <summary>A short name in lower case. It is stored with each attempt and is part of the address for notifications.</summary>
    string Code { get; }

    /// <summary>Prepares a payment. Repeating it with the same attempt must give the same payment at the provider, never a second one.</summary>
    /// <exception cref="GatewayUnavailableException">It is not known whether the provider has it.</exception>
    /// <exception cref="GatewayRefusedException">The provider has refused it for certain.</exception>
    Task<GatewayCheckout> CreateAsync(GatewayPaymentRequest request, CancellationToken cancellationToken);

    /// <summary>Asks the provider for the present state.</summary>
    /// <param name="attemptId">Our reference.</param>
    /// <param name="gatewayOrderId">Null if the answer to <see cref="CreateAsync"/> was lost: the provider must be asked by our reference.</param>
    /// <param name="cancellationToken">Also ends the call when it takes too long.</param>
    /// <exception cref="GatewayUnavailableException">No reliable answer.</exception>
    Task<GatewayPayment> FetchAsync(Guid attemptId, string? gatewayOrderId, CancellationToken cancellationToken);

    /// <summary>Checks the signature over exactly these bytes, in constant time and before anything is parsed, and the time of the signature if the provider signs one.</summary>
    /// <param name="body">As it was received.</param>
    /// <param name="header">The value of a request header, or null.</param>
    /// <param name="now">For the age of the signature.</param>
    /// <exception cref="GatewaySignatureException">Not from the provider, changed, or signed too long ago.</exception>
    GatewayNotification ReadNotification(ReadOnlyMemory<byte> body, Func<string, string?> header, DateTimeOffset now);
}

/// <summary>A timeout, a lost connection or an answer that makes no sense. The result is uncertain.</summary>
public sealed class GatewayUnavailableException : Exception
{
    public GatewayUnavailableException() { }
    public GatewayUnavailableException(string message) : base(message) { }
    public GatewayUnavailableException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>A certain refusal.</summary>
public sealed class GatewayRefusedException : Exception
{
    public GatewayRefusedException() { }
    public GatewayRefusedException(string message) : base(message) { }
    public GatewayRefusedException(string message, Exception innerException) : base(message, innerException) { }
}

public sealed class GatewaySignatureException : Exception
{
    public GatewaySignatureException() { }
    public GatewaySignatureException(string message) : base(message) { }
    public GatewaySignatureException(string message, Exception innerException) : base(message, innerException) { }
}
