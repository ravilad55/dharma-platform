using Dharma.Order.Application;
using Dharma.Order.Domain;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

/// <summary>Finds the orders that the expiry worker looks at (doc 28-B §9). No tracking, no locks, no writes.</summary>
internal sealed class EfReservationExpiryStore(DharmaDbContext dbContext) : IReservationExpiryStore
{
    public Task<IReadOnlyList<ReservationExpiryCandidate>> FindDueAsync(DateTimeOffset now, ReservationExpiryCandidate? after, int limit, CancellationToken cancellationToken) =>
        PageAsync(Pending.Where(order => order.ReservationExpiresAtUtc <= now), after, limit, cancellationToken);

    public Task<IReadOnlyList<ReservationExpiryCandidate>> FindOfInactiveShopsAsync(DateTimeOffset now, ReservationExpiryCandidate? after, int limit, CancellationToken cancellationToken) =>
        PageAsync(Pending.Where(order => order.ReservationExpiresAtUtc > now && dbContext.PoojaShops.Any(shop => shop.Id == order.ShopId && !shop.IsActive)), after, limit, cancellationToken);

    public Task<DateTimeOffset?> FindOldestDueAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        Pending.Where(order => order.ReservationExpiresAtUtc <= now).OrderBy(order => order.ReservationExpiresAtUtc).Select(order => order.ReservationExpiresAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>With a deadline: orders from before reservations existed have none.</summary>
    private IQueryable<OrderRecord> Pending =>
        dbContext.Orders.AsNoTracking().Where(order => order.Status == OrderStatus.Pending && order.ReservationExpiresAtUtc != null);

    private static async Task<IReadOnlyList<ReservationExpiryCandidate>> PageAsync(IQueryable<OrderRecord> orders, ReservationExpiryCandidate? after, int limit, CancellationToken cancellationToken)
    {
        if (after is not null)
        {
            var (id, deadline) = (after.OrderId, after.DeadlineAtUtc);
            orders = orders.Where(order => order.ReservationExpiresAtUtc > deadline || (order.ReservationExpiresAtUtc == deadline && order.Id.CompareTo(id) > 0));
        }
        return await orders.OrderBy(order => order.ReservationExpiresAtUtc).ThenBy(order => order.Id).Take(limit)
            .Select(order => new ReservationExpiryCandidate(order.Id, order.ReservationExpiresAtUtc!.Value))
            .ToListAsync(cancellationToken);
    }
}
