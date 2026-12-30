using System.Data;
using System.Text.Json;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Dharma.Infrastructure.Persistence;

/// <inheritdoc cref="IFoodPartnerOrderStore"/>
internal sealed class EfFoodPartnerOrderStore(DharmaDbContext dbContext) : IFoodPartnerOrderStore
{
    public async Task<FoodOrderProgress?> FindAsync(Guid orderId, CancellationToken cancellationToken) =>
        await dbContext.FoodOrders.AsNoTracking().SingleOrDefaultAsync(order => order.Id == orderId && order.ReceivedAtUtc != null, cancellationToken) is { } row ? ProgressOf(row) : null;

    public async Task<FoodOrderProgress?> LockAsync(Guid orderId, CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("A food order is locked only inside a READ COMMITTED transaction.");
        if (dbContext.ChangeTracker.Entries<FoodOrderRecord>().Any()) throw new InvalidOperationException("The food order was read before it was locked.");
        // Looked for without a lock first. An order that waits for its payment is locked by the payment, which may then want the outlet: waiting here with a lock on the outlet could be a deadlock.
        if (!await dbContext.FoodOrders.AnyAsync(order => order.Id == orderId && order.ReceivedAtUtc != null, cancellationToken)) return null;
        return await dbContext.FoodOrders.FromSql($"SELECT * FROM `food_orders` WHERE `Id` = {orderId} FOR UPDATE").ToListAsync(cancellationToken) is [var row] ? ProgressOf(row) : null;
    }

    public async Task<StoredFoodOrderEvent> GetLastEventAsync(Guid orderId, CancellationToken cancellationToken) =>
        FoodOrderModel.EventOf(await dbContext.FoodOrderEvents.AsNoTracking().Where(entry => entry.OrderId == orderId).OrderByDescending(entry => entry.Sequence).FirstAsync(cancellationToken));

    public async Task StageAsync(FoodOrderProgress order, FoodOrderActor actor, string? reason, string? note, string correlationId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var row = dbContext.FoodOrders.Local.SingleOrDefault(row => row.Id == order.OrderId) ?? throw new InvalidOperationException("The food order must be locked first.");
        if (order.Version != row.Version + 1 || order.Status == row.Status) throw new InvalidOperationException("Every step changes the state and moves the version on by one.");
        var from = row.Status;
        (row.Status, row.EndedAtUtc, row.EndReason, row.PaymentNeedsReview, row.Version, row.UpdatedAtUtc) = (order.Status, order.EndedAt, order.EndReason, order.NeedsReview, order.Version, now);
        await dbContext.StageFoodOrderEventAsync(row, from, actor, reason, note, correlationId, now, cancellationToken);
    }

    public async Task<(IReadOnlyList<FoodOrderRow> Orders, int Total)> ListAsync(FoodOrderFilter filter, CancellationToken cancellationToken)
    {
        var found = Matching(filter);
        if (filter.Statuses.Count > 0) found = found.Where(order => filter.Statuses.Contains(order.Status));
        var total = await found.CountAsync(cancellationToken);
        if (total <= filter.Skip) return ([], total);
        var sorted = filter.OldestFirst ? found.OrderBy(order => order.ReceivedAtUtc).ThenBy(order => order.Id) : found.OrderByDescending(order => order.ReceivedAtUtc).ThenByDescending(order => order.Id);
        var rows = await sorted.Skip(filter.Skip).Take(filter.Take)
            .Select(order => new
            {
                Order = order, Units = dbContext.FoodOrderItems.Where(item => item.OrderId == order.Id).Sum(item => item.Quantity),
                Name = dbContext.FoodOrderContacts.Where(contact => contact.OrderId == order.Id).Select(contact => contact.ContactName).FirstOrDefault()
            }).ToListAsync(cancellationToken);
        return ([.. rows.Select(row => new FoodOrderRow(ProgressOf(row.Order), row.Order.OutletName, row.Units, row.Order.TotalMinor, row.Name))], total);
    }

    public async Task<IReadOnlyDictionary<FoodOrderStatus, int>> CountAsync(FoodOrderFilter filter, CancellationToken cancellationToken) =>
        await Matching(filter).GroupBy(order => order.Status).Select(group => new { Status = group.Key, Count = group.Count() }).ToDictionaryAsync(group => group.Status, group => group.Count, cancellationToken);

    public Task<int> CountNotOverAsync(Guid businessId, Guid? outletId, CancellationToken cancellationToken)
    {
        var orders = dbContext.FoodOrders.Where(order => order.BusinessId == businessId && FoodOrderLifecycle.NotOver.Contains(order.Status));
        if (outletId is { } outlet) orders = orders.Where(order => order.OutletId == outlet);
        return orders.CountAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<KitchenLine>>> GetKitchenLinesAsync(IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken)
    {
        if (orderIds.Count == 0) return new Dictionary<Guid, IReadOnlyList<KitchenLine>>();
        var items = await dbContext.FoodOrderItems.AsNoTracking().Where(item => orderIds.Contains(item.OrderId)).ToListAsync(cancellationToken);
        var addOns = (await (from addOn in dbContext.FoodOrderItemAddOns.AsNoTracking() join item in dbContext.FoodOrderItems on addOn.OrderItemId equals item.Id where orderIds.Contains(item.OrderId) select addOn)
            .ToListAsync(cancellationToken)).ToLookup(addOn => addOn.OrderItemId);
        return items.GroupBy(item => item.OrderId).ToDictionary(order => order.Key, order => (IReadOnlyList<KitchenLine>)[.. order.OrderBy(item => item.Position).Select(item => new KitchenLine(item.ItemName, item.SizeName, item.Quantity,
            [.. addOns[item.Id].Select(addOn => (addOn.GroupName, addOn.AddOnName)).Order()]))]);
    }

    public async Task<IReadOnlyList<Guid>> FindOverdueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken) =>
        await dbContext.FoodOrders.AsNoTracking().Where(order => order.Status == FoodOrderModel.Waiting && order.AcceptBeforeUtc <= now).OrderBy(order => order.AcceptBeforeUtc).ThenBy(order => order.Id).Take(limit)
            .Select(order => order.Id).ToListAsync(cancellationToken);

    /// <summary>Everything but the states.</summary>
    private IQueryable<FoodOrderRecord> Matching(FoodOrderFilter filter)
    {
        var orders = dbContext.FoodOrders.AsNoTracking().Where(order => order.ReceivedAtUtc != null);
        if (filter.BusinessId is { } business) orders = orders.Where(order => order.BusinessId == business);
        if (filter.Outlets is { } outlets) orders = orders.Where(order => outlets.Contains(order.OutletId));
        if (filter.Fulfilment is { } fulfilment) orders = orders.Where(order => order.Fulfilment == fulfilment);
        if (filter.Method is { } method) orders = orders.Where(order => order.PaymentMethod == method);
        // Its characters are checked, and none of them is a wildcard.
        if (filter.Reference is { } reference) orders = orders.Where(order => order.Reference.StartsWith(reference));
        if (filter.From is { } from) orders = orders.Where(order => order.ReceivedAtUtc >= from);
        if (filter.To is { } to) orders = orders.Where(order => order.ReceivedAtUtc < to);
        return orders;
    }

    private static FoodOrderProgress ProgressOf(FoodOrderRecord row) => new(row.Id, row.Reference, row.CustomerId, row.BusinessId, row.OutletId, row.Fulfilment, row.Status, row.PaymentMethod, row.PaymentStatus,
        row.ReceivedAtUtc!.Value, row.AcceptBeforeUtc!.Value, row.EndedAtUtc, row.EndReason, row.PaymentNeedsReview, row.Version);
}

/// <summary>Every change of the state of an order goes through here: its event and its notice are saved with it.</summary>
internal static class FoodOrderHistory
{
    public static async Task StageFoodOrderEventAsync(this DharmaDbContext dbContext, FoodOrderRecord order, FoodOrderStatus from, FoodOrderActor actor, string? reason, string? note, string correlationId, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var last = await dbContext.FoodOrderEvents.Where(entry => entry.OrderId == order.Id).MaxAsync(entry => entry.Sequence, cancellationToken);
        dbContext.StageFoodOrderEvent(order, new StoredFoodOrderEvent(last + 1, from, order.Status, actor, reason, note, now), correlationId);
    }

    public static void StageFoodOrderEvent(this DharmaDbContext dbContext, FoodOrderRecord order, StoredFoodOrderEvent entry, string correlationId)
    {
        dbContext.FoodOrderEvents.Add(new FoodOrderEventRecord
        {
            OrderId = order.Id, Sequence = entry.Sequence, FromStatus = entry.From, ToStatus = entry.To, ActorType = entry.Actor.Type, ActorUserId = entry.Actor.UserId, Reason = entry.Reason, Note = entry.Note,
            CorrelationId = correlationId, CreatedAtUtc = entry.At
        });
        // Nobody has to be told that an order waits for its payment: the customer is just paying.
        if (entry.To == FoodOrderStatus.PendingPayment) return;
        var notice = FoodNotice.Of(order.Id, order.Reference, order.OutletId, entry.To, entry.Reason, entry.At);
        dbContext.Outbox.Add(new OutboxRecord
        {
            Id = notice.Id, EventType = notice.Type, Payload = JsonSerializer.Serialize(notice), OccurredAt = entry.At, NextAttemptAtUtc = entry.At,
            // The database refuses a second notice about the same event.
            IdempotencyKey = $"food-order:{order.Id}:{entry.Sequence}"
        });
    }
}
