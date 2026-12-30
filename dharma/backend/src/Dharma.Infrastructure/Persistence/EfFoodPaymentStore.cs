using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

/// <summary>The only class that touches the tables of the payments. The lock on the order covers them (doc 35 §5).</summary>
internal sealed class EfFoodPaymentStore(DharmaDbContext dbContext) : IFoodPaymentStore
{
    public async Task<IReadOnlyList<FoodPaymentAttempt>> ListAsync(Guid orderId, CancellationToken cancellationToken) =>
        [.. (await dbContext.FoodPaymentAttempts.AsNoTracking().Where(attempt => attempt.OrderId == orderId).OrderBy(attempt => attempt.Number).ToListAsync(cancellationToken)).Select(row =>
            new FoodPaymentAttempt(row.Id, row.OrderId, row.Number, row.Provider, row.Status, FoodMoney.FromMinorUnits(row.AmountMinor, row.Currency), row.GatewayOrderId, row.FailureCode,
                row.PaidAtUtc is { } paidAt ? new FoodPaymentReceipt(row.GatewayPaymentId!, row.PaidAmountMinor!.Value, row.PaidCurrency!, paidAt) : null, row.ReviewReason, row.CheckedAtUtc, row.CreatedAtUtc))];

    public async Task<(Guid AttemptId, Guid OrderId)?> FindAsync(string provider, Guid? attemptId, string? gatewayOrderId, CancellationToken cancellationToken)
    {
        var ours = dbContext.FoodPaymentAttempts.AsNoTracking().Where(attempt => attempt.Provider == provider);
        if (attemptId is { } id) ours = ours.Where(attempt => attempt.Id == id);
        else if (!string.IsNullOrEmpty(gatewayOrderId)) ours = ours.Where(attempt => attempt.GatewayOrderId == gatewayOrderId);
        else return null;
        return await ours.Select(attempt => new { attempt.Id, attempt.OrderId }).SingleOrDefaultAsync(cancellationToken) is { } found ? (found.Id, found.OrderId) : null;
    }

    public async Task StageAsync(FoodPaymentAttempt attempt, FoodPaymentSource source, string correlationId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var row = await dbContext.FoodPaymentAttempts.FindAsync([attempt.Id], cancellationToken);
        FoodPaymentStatus? from = row?.Status;
        if (row is null)
        {
            row = new FoodPaymentAttemptRecord { Id = attempt.Id, OrderId = attempt.OrderId, Number = attempt.Number, Provider = attempt.Provider, AmountMinor = attempt.Amount.MinorUnits, CreatedAtUtc = attempt.CreatedAt };
            dbContext.FoodPaymentAttempts.Add(row);
        }
        // Money that was recorded is never replaced by something else.
        else if (row.PaidAtUtc is not null && attempt.Receipt is null) throw new InvalidOperationException("What was paid cannot be removed from an attempt.");
        (row.Status, row.GatewayOrderId, row.FailureCode, row.CheckedAtUtc, row.UpdatedAtUtc) = (attempt.Status, attempt.GatewayOrderId, attempt.FailureCode, attempt.CheckedAt, now);
        (row.GatewayPaymentId, row.PaidAmountMinor, row.PaidCurrency, row.PaidAtUtc) = (attempt.Receipt?.GatewayPaymentId, attempt.Receipt?.AmountMinor, attempt.Receipt?.Currency, attempt.Receipt?.PaidAt);
        if (row.ReviewReason != attempt.Review) (row.ReviewReason, row.ReviewSinceUtc) = (attempt.Review, attempt.Review is null ? null : now);
        if (from == attempt.Status) return;
        // Also those of this transaction that are not saved yet: an attempt can fail and be cancelled in one go.
        var sequence = Math.Max(await dbContext.FoodPaymentEvents.Where(entry => entry.AttemptId == attempt.Id).MaxAsync(entry => (int?)entry.Sequence, cancellationToken) ?? 0,
            dbContext.FoodPaymentEvents.Local.Where(entry => entry.AttemptId == attempt.Id).Select(entry => entry.Sequence).DefaultIfEmpty().Max());
        dbContext.FoodPaymentEvents.Add(new FoodPaymentEventRecord
        {
            AttemptId = attempt.Id, Sequence = sequence + 1, FromStatus = from, ToStatus = attempt.Status, Source = source.ToString(), Reason = attempt.Review ?? attempt.FailureCode, CorrelationId = correlationId, CreatedAtUtc = now
        });
    }

    public Task<bool> HasNotificationAsync(string provider, string eventId, CancellationToken cancellationToken) =>
        dbContext.FoodPaymentNotifications.AnyAsync(notification => notification.Provider == provider && notification.EventId == eventId, cancellationToken);

    public void Stage(FoodPaymentNotification notification) => dbContext.FoodPaymentNotifications.Add(new FoodPaymentNotificationRecord
    {
        Id = Guid.NewGuid(), Provider = notification.Provider, EventId = notification.EventId, Kind = notification.Kind, AttemptId = notification.AttemptId, PayloadHash = notification.PayloadHash,
        OccurredAtUtc = notification.OccurredAt, ReceivedAtUtc = notification.ReceivedAt
    });
}
