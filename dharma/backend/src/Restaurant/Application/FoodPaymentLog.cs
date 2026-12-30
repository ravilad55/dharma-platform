namespace Dharma.Restaurant.Application;

/// <summary>What operators must know. Only ids and codes, never a secret, a body, a client field or anything personal.</summary>
internal interface IFoodPaymentLog
{
    void NeedsReview(string orderReference, Guid attemptId, string reason);
    /// <summary>A paid order was rejected, cancelled or not accepted in time.</summary>
    void PaidOrderEnded(string orderReference, string reason);
    void GatewayUnavailable(string provider, Guid attemptId, Exception? cause);
    void ContradictoryAnswer(string provider, Guid attemptId);
    void SignatureRefused(string provider);
    void NotificationWithoutAttempt(string provider, string eventId);
    void OrderFailed(Guid orderId, Exception cause);
    void ExpiryFailed(Guid orderId, Exception cause);
}
