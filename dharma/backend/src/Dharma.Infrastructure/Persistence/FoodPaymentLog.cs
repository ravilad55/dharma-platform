using Dharma.Restaurant.Application;
using Microsoft.Extensions.Logging;

namespace Dharma.Infrastructure.Persistence;

/// <inheritdoc cref="IFoodPaymentLog"/>
internal sealed partial class FoodPaymentLog(ILogger<FoodPaymentLog> log) : IFoodPaymentLog
{
    // The generator of the methods below looks for a field.
    private readonly ILogger logger = log;

    [LoggerMessage(EventId = 3321, Level = LogLevel.Error, Message = "Money has arrived that needs a review: order {OrderReference}, payment attempt {AttemptId}, reason {Reason}.")]
    public partial void NeedsReview(string orderReference, Guid attemptId, string reason);

    [LoggerMessage(EventId = 3327, Level = LogLevel.Error, Message = "Paid order {OrderReference} has ended without being completed, reason {Reason}. Somebody must look at the money.")]
    public partial void PaidOrderEnded(string orderReference, string reason);

    /// <summary>Only the type of the error: its message is written by an adapter and could repeat what was sent.</summary>
    public void GatewayUnavailable(string provider, Guid attemptId, Exception? cause) => LogUnavailable(provider, attemptId, (cause?.InnerException ?? cause)?.GetType().Name);

    [LoggerMessage(EventId = 3322, Level = LogLevel.Warning, Message = "Payment provider {Provider} gave no usable answer for attempt {AttemptId} ({ErrorType}). It is asked again.")]
    private partial void LogUnavailable(string provider, Guid attemptId, string? errorType);

    [LoggerMessage(EventId = 3323, Level = LogLevel.Error, Message = "Payment provider {Provider} contradicts what it said before about attempt {AttemptId}. The answer was not used.")]
    public partial void ContradictoryAnswer(string provider, Guid attemptId);

    [LoggerMessage(EventId = 3324, Level = LogLevel.Warning, Message = "A notification for payment provider {Provider} had no valid signature and was refused.")]
    public partial void SignatureRefused(string provider);

    [LoggerMessage(EventId = 3325, Level = LogLevel.Warning, Message = "Notification {EventId} of payment provider {Provider} belongs to no attempt of ours.")]
    public partial void NotificationWithoutAttempt(string provider, string eventId);

    [LoggerMessage(EventId = 3326, Level = LogLevel.Error, Message = "The payment of food order {OrderId} could not be settled. It is tried again.")]
    public partial void OrderFailed(Guid orderId, Exception cause);

    [LoggerMessage(EventId = 3328, Level = LogLevel.Error, Message = "Food order {OrderId} was not accepted in time, but could not be ended. It is tried again.")]
    public partial void ExpiryFailed(Guid orderId, Exception cause);
}
