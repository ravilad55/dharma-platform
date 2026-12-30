using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>Received food orders, planted by a test because customers place them in the other API. What was ordered never changes, like in MySQL.</summary>
public sealed partial class InMemoryFood
{
    /// <summary>One order of 2 Thali with an add-on and 1 Samosa, received at <paramref name="now"/>.</summary>
    internal StoredFoodOrder PlantOrder(Guid business, Guid outlet, FoodOrderStatus status = FoodOrderStatus.Placed, bool isDelivery = true, DateTimeOffset? now = null, FoodPaymentMethod method = FoodPaymentMethod.Cod,
        FoodPaymentStatus payment = FoodPaymentStatus.Pending)
    {
        var at = EntityVersion.Truncate(now ?? DateTimeOffset.UtcNow);
        var (id, customer, isOver) = (Guid.NewGuid(), Guid.NewGuid(), FoodOrderLifecycle.IsOver(status));
        var lines = new StoredFoodOrderLine[]
        {
            new(Guid.NewGuid(), "Thali", Guid.NewGuid(), "Full", 2, FoodMoney.FromMinorUnits(20000), [new StoredFoodOrderAddOn(Guid.NewGuid(), "Naan", Guid.NewGuid(), "Bread", FoodMoney.FromMinorUnits(4000))]),
            new(Guid.NewGuid(), "Samosa", Guid.NewGuid(), null, 1, FoodMoney.FromMinorUnits(1000), [])
        };
        var order = new StoredFoodOrder(id, FoodOrderReference.Create(), customer, business, outlet, "Annapurna Kothrud", OutletKind.Restaurant, Guid.NewGuid(), 1, isDelivery ? FulfilmentType.Delivery : FulfilmentType.Takeaway, status, method,
            payment, lines, FoodMoney.FromMinorUnits(49000), FoodMoney.FromMinorUnits(8000), FoodMoney.FromMinorUnits(isDelivery ? 3000 : 0), new FoodTaxes("included_in_prices", 0, []), FoodMoney.FromMinorUnits(isDelivery ? 52000 : 49000),
            new FoodOrderContact("Asha Customer", "+919100000123"), isDelivery ? new FoodOrderAddress("2 Secret Lane", null, "Pune", "MH", "411038", "IN") : null, null, isDelivery ? null : "Back door", "key", at)
        {
            ReceivedAt = at, AcceptBefore = at.AddMinutes(10), EndedAt = isOver ? at : null, EndReason = isOver && status != FoodOrderStatus.Completed ? "too_busy" : null,
            History = [new StoredFoodOrderEvent(1, null, status, FoodOrderActor.Customer(customer), null, null, at)]
        };
        committed = committed with { Orders = committed.Orders.Add(id, order) };
        return order;
    }

    internal sealed partial class Session : IFoodPartnerOrderStore, IFoodOrderStore
    {
        private readonly HashSet<Guid> lockedOrders = [];

        Task<StoredFoodOrder?> IFoodOrderStore.FindAsync(Guid customerId, Guid orderId, CancellationToken cancellationToken) =>
            Task.FromResult(Now.Orders.TryGetValue(orderId, out var order) && order.CustomerId == customerId ? order : null);

        Task<FoodOrderProgress?> IFoodPartnerOrderStore.FindAsync(Guid orderId, CancellationToken cancellationToken) =>
            Task.FromResult(Now.Orders.TryGetValue(orderId, out var order) && order.ReceivedAt is not null ? ProgressOf(order) : null);

        public Task<FoodOrderProgress?> LockAsync(Guid orderId, CancellationToken cancellationToken)
        {
            Assert.Equal(Dharma.Infrastructure.Persistence.PartnerLock.Outlet, last);
            lockedOrders.Add(orderId);
            return ((IFoodPartnerOrderStore)this).FindAsync(orderId, cancellationToken);
        }

        public Task<StoredFoodOrderEvent> GetLastEventAsync(Guid orderId, CancellationToken cancellationToken) => Task.FromResult(Now.Orders[orderId].History[^1]);

        public Task StageAsync(FoodOrderProgress order, FoodOrderActor actor, string? reason, string? note, string correlationId, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Assert.Contains(order.OrderId, lockedOrders);
            var stored = Now.Orders[order.OrderId];
            Assert.Equal(stored.Version + 1, order.Version);
            Change = Now with
            {
                Orders = Now.Orders.SetItem(stored.Id, stored with
                {
                    Status = order.Status, Version = order.Version, EndedAt = order.EndedAt, EndReason = order.EndReason, PaymentNeedsReview = order.NeedsReview,
                    History = [.. stored.History, new StoredFoodOrderEvent(stored.History.Count + 1, stored.Status, order.Status, actor, reason, note, now)]
                })
            };
            return Task.CompletedTask;
        }

        public Task<(IReadOnlyList<FoodOrderRow> Orders, int Total)> ListAsync(FoodOrderFilter filter, CancellationToken cancellationToken)
        {
            var found = Matching(filter).Where(order => filter.Statuses.Count == 0 || filter.Statuses.Contains(order.Status)).ToArray();
            var sorted = filter.OldestFirst ? found.OrderBy(order => order.ReceivedAt) : found.OrderByDescending(order => order.ReceivedAt);
            return Task.FromResult<(IReadOnlyList<FoodOrderRow>, int)>(([.. sorted.Skip(filter.Skip).Take(filter.Take)
                .Select(order => new FoodOrderRow(ProgressOf(order), order.OutletName, order.Lines.Sum(line => line.Quantity), order.Total.MinorUnits, order.Contact.Name))], found.Length));
        }

        public Task<IReadOnlyDictionary<FoodOrderStatus, int>> CountAsync(FoodOrderFilter filter, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<FoodOrderStatus, int>>(Matching(filter).GroupBy(order => order.Status).ToDictionary(group => group.Key, group => group.Count()));

        public Task<int> CountNotOverAsync(Guid businessId, Guid? outletId, CancellationToken cancellationToken)
        {
            // Without this lock an order could be placed right after the count.
            Assert.Equal(outletId is null ? Dharma.Infrastructure.Persistence.PartnerLock.Business : Dharma.Infrastructure.Persistence.PartnerLock.Outlet, last);
            return Task.FromResult(Now.Orders.Values.Count(order => order.BusinessId == businessId && (outletId is null || order.OutletId == outletId) && !FoodOrderLifecycle.IsOver(order.Status)));
        }

        public Task<IReadOnlyDictionary<Guid, IReadOnlyList<KitchenLine>>> GetKitchenLinesAsync(IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<KitchenLine>>>(orderIds.ToDictionary(id => id, id => (IReadOnlyList<KitchenLine>)[.. Now.Orders[id].Lines
                .Select(line => new KitchenLine(line.Name, line.SizeName, line.Quantity, [.. line.AddOns.Select(addOn => (addOn.GroupName, addOn.Name))]))]));

        private IEnumerable<StoredFoodOrder> Matching(FoodOrderFilter filter) => Now.Orders.Values.Where(order => order.ReceivedAt is not null && (filter.BusinessId is null || order.BusinessId == filter.BusinessId)
            && (filter.Outlets is null || filter.Outlets.Contains(order.OutletId)) && (filter.Fulfilment is null || order.Fulfilment == filter.Fulfilment) && (filter.Method is null || order.PaymentMethod == filter.Method)
            && (filter.Reference is null || order.Reference.StartsWith(filter.Reference, StringComparison.Ordinal)) && !(order.ReceivedAt < filter.From) && !(order.ReceivedAt >= filter.To));

        private static FoodOrderProgress ProgressOf(StoredFoodOrder order) => new(order.Id, order.Reference, order.CustomerId, order.BusinessId, order.OutletId, order.Fulfilment, order.Status, order.PaymentMethod, order.PaymentStatus,
            order.ReceivedAt!.Value, order.AcceptBefore!.Value, order.EndedAt, order.EndReason, order.PaymentNeedsReview, order.Version);

        // The other API uses these.
        public Task<IReadOnlyList<Guid>> FindOverdueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<(IReadOnlyList<FoodOrderEntry> Orders, int Total)> ListAsync(Guid customerId, int skip, int take, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<StoredFoodOrder?> FindByKeyAsync(Guid customerId, string key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<FoodOrderDestination?> FindDestinationAsync(Guid customerId, Guid addressId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<FoodOrderContact> GetAccountContactAsync(Guid customerId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void Stage(StoredFoodOrder order, string correlationId) => throw new NotSupportedException();
        public Task<FoodOrderPayment?> FindPaymentAsync(Guid orderId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>> FindPaymentsDueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<FoodOrderPayment?> LockPaymentAsync(Guid orderId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task StagePaymentAsync(FoodOrderPayment order, string? reason, string correlationId, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
