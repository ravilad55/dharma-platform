using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Integration.Tests;

/// <summary>Staff enter opening stock before a product can be ordered. Neither checkout nor the development catalogue does it, so tests that place orders do.</summary>
internal static class OpeningStock
{
    /// <summary>Does nothing for a product that has inventory already.</summary>
    public static async Task EnterAsync(IServiceProvider services, Guid product, int units = 1000)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        if (await db.InventoryItems.AnyAsync(row => row.ProductId == product)) return;
        var shop = await db.Products.Where(row => row.Id == product).Select(row => row.PoojaShopId).SingleAsync();
        var now = EntityVersion.Truncate(DateTimeOffset.UtcNow);
        db.InventoryItems.Add(new InventoryItemRecord { ProductId = product, OnHandQuantity = units, Unit = InventoryUnit.Piece, LastMovementNumber = 1, CreatedAtUtc = now, UpdatedAtUtc = now });
        db.InventoryMovements.Add(new InventoryMovementRecord
        {
            Id = Guid.NewGuid(), ProductId = product, ShopId = shop, MovementNumber = 1, Type = InventoryMovementType.OpeningStock, OnHandDelta = units, OnHandAfter = units,
            ActorType = InventoryActorType.System, RequestKey = "opening", RequestLine = 1, RequestFingerprint = "f", CorrelationId = "test", OccurredAtUtc = now
        });
        await db.SaveChangesAsync();
    }
}
