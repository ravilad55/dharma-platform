using System.Data;
using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Dharma.Infrastructure.Persistence;

/// <summary>Inventory tables with MySQL row locks. Staged changes are saved by the caller's transaction.</summary>
internal sealed class EfInventoryStore(DharmaDbContext dbContext) : IInventoryStore
{
    // Every staff request writes at most one movement. The column exists for later operations with several.
    private const int FirstLine = 1;

    // What this transaction has locked. Both are empty again in the next transaction, see LocksOfThisTransaction.
    private readonly HashSet<Guid> lockedShops = [];
    private readonly HashSet<Guid> lockedProducts = [];
    private Guid lockingTransaction;

    // Locking statements are not composed with LINQ: EF would wrap them in a derived table, where MySQL allows no locking clause.
    public async Task<LockedShop?> LockShopAsync(Guid shopId, CancellationToken cancellationToken)
    {
        RequireTransaction();
        var id = shopId.ToString();
        var rows = await dbContext.Database
            .SqlQuery<ShopRow>($"SELECT `OwnerUserId`, `OperatedBy`, `IsActive` FROM `pooja_shops` WHERE `Id` = {id} FOR SHARE")
            .ToListAsync(cancellationToken);
        LocksOfThisTransaction(lockedShops).Add(shopId);
        return rows is [var shop] ? new LockedShop(shopId, shop.OwnerUserId, Enum.Parse<ShopOperatedBy>(shop.OperatedBy), shop.IsActive) : null;
    }

    public Task<Guid?> GetProductShopAsync(Guid productId, CancellationToken cancellationToken)
    {
        RequireTransaction();
        return dbContext.Products.AsNoTracking().Where(product => product.Id == productId)
            .Select(product => (Guid?)product.PoojaShopId).SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<LockedInventory?> LockInventoryAsync(Guid productId, CancellationToken cancellationToken)
    {
        RequireTransaction();
        // EF keeps the values of a record that it already tracks, so the numbers read under the lock would be ignored.
        if (dbContext.ChangeTracker.Entries<InventoryItemRecord>().Any(entry => entry.Entity.ProductId == productId))
            throw new InvalidOperationException("The inventory record must not be loaded before it is locked.");
        var id = productId.ToString();
        var rows = await dbContext.InventoryItems
            .FromSql($"SELECT * FROM `inventory_items` WHERE `ProductId` = {id} FOR UPDATE")
            .ToListAsync(cancellationToken);
        LocksOfThisTransaction(lockedProducts).Add(productId);
        return rows is [var item]
            ? new LockedInventory(new StockBalance(item.OnHandQuantity, item.ReservedQuantity), item.LastMovementNumber, item.UpdatedAtUtc)
            : null;
    }

    public async Task<InventoryRecording?> FindRecordingAsync(Guid productId, InventoryOperation operation, string requestKey, CancellationToken cancellationToken)
    {
        RequireTransaction();
        var movements = dbContext.InventoryMovements.AsNoTracking().Where(movement => movement.ProductId == productId);
        if (operation != InventoryOperation.StockCount)
        {
            var movement = await movements.SingleOrDefaultAsync(row => row.RequestKey == requestKey && row.RequestLine == FirstLine, cancellationToken);
            return movement is null ? null : new InventoryRecording(ToEntry(movement), null);
        }

        var count = await dbContext.InventoryStockCounts.AsNoTracking()
            .SingleOrDefaultAsync(row => row.ProductId == productId && row.RequestKey == requestKey, cancellationToken);
        if (count is null) return null;
        var adjustment = count.MovementId is { } id ? await movements.SingleAsync(row => row.Id == id, cancellationToken) : null;
        return new InventoryRecording(adjustment is null ? null : ToEntry(adjustment), ToEntry(count));
    }

    public void Stage(InventoryBalanceUpdate? balance, InventoryRecording recording)
    {
        ArgumentNullException.ThrowIfNull(recording);
        RequireTransaction();
        RequireConsistent(balance, recording);
        if (balance is not null) StageBalance(balance);
        if (recording.Movement is { } movement) dbContext.InventoryMovements.Add(ToRecord(movement));
        if (recording.Count is { } count) dbContext.InventoryStockCounts.Add(ToRecord(count));
    }

    private void StageBalance(InventoryBalanceUpdate balance)
    {
        InventoryItemRecord item;
        if (balance.Configuration is { } configuration)
        {
            item = new InventoryItemRecord
            {
                ProductId = balance.ProductId,
                Unit = configuration.Unit,
                LowStockThreshold = configuration.LowStockThreshold,
                CreatedAtUtc = balance.VersionUtc
            };
            dbContext.InventoryItems.Add(item);
        }
        else
        {
            item = Locked(balance.ProductId)!;
        }
        item.OnHandQuantity = balance.Balance.OnHand;
        item.ReservedQuantity = balance.Balance.Reserved;
        item.LastMovementNumber = balance.LastMovementNumber;
        item.UpdatedAtUtc = balance.VersionUtc;
    }

    /// <summary>
    /// The runner already guarantees all of this. It is checked again at the last point before the database, because MySQL does not
    /// compare the balance with the ledger: without this, a balance could be saved that no movement explains.
    /// </summary>
    private void RequireConsistent(InventoryBalanceUpdate? balance, InventoryRecording recording)
    {
        var (movement, count) = recording;
        Require(movement is not null || count is not null, "A change of stock is recorded as a movement or a stock count.");
        var (product, shop) = movement is not null ? (movement.ProductId, movement.ShopId) : (count!.ProductId, count.ShopId);
        Require(LocksOfThisTransaction(lockedShops).Contains(shop) && LocksOfThisTransaction(lockedProducts).Contains(product),
            "The shop and the inventory record must be locked before stock is changed.");

        Require((balance is null) == (movement is null), "A balance is saved exactly when its movement is.");
        var item = Locked(product);
        var (onHand, reserved, lastNumber) = (item?.OnHandQuantity ?? 0, item?.ReservedQuantity ?? 0, item?.LastMovementNumber ?? 0);
        if (balance is not null && movement is not null)
        {
            Require((balance.Configuration is null) == (item is not null), "The unit is set exactly when the inventory record is created.");
            Require(movement.OnHandBefore == onHand && movement.Reserved == reserved && movement.Number == lastNumber + 1, "The movement does not continue the locked balance.");
            Require(balance.ProductId == product && balance.Balance == new StockBalance(movement.OnHandAfter, movement.Reserved)
                && balance.LastMovementNumber == movement.Number && balance.VersionUtc == movement.OccurredAtUtc, "The balance is not the one that the movement leads to.");
        }
        if (count is not null)
        {
            Require(item is not null, "A product is configured before it is counted.");
            Require(count.ProductId == product && count.ShopId == shop && count.MovementId == movement?.Id, "The movement belongs to another count.");
            Require(count.ExpectedQuantity == onHand && count.Reserved == reserved && count.CountedQuantity == (movement?.OnHandAfter ?? onHand), "The count does not fit the balance or its movement.");
        }

        var target = product.ToString();
        Require(dbContext.ChangeTracker.Entries<AdminAuditEventRecord>().Any(entry =>
            entry.State == EntityState.Added && entry.Entity.Outcome == AdminAuditOutcome.Succeeded && entry.Entity.TargetId == target),
            "The success audit record is saved in the same transaction, so it must be staged first.");
    }

    private InventoryItemRecord? Locked(Guid productId) => dbContext.InventoryItems.Local.SingleOrDefault(row => row.ProductId == productId);

    /// <summary>Locks end with their transaction, so those of an earlier one in the same scope do not count.</summary>
    private HashSet<Guid> LocksOfThisTransaction(HashSet<Guid> locks)
    {
        var current = dbContext.Database.CurrentTransaction!.TransactionId;
        if (lockingTransaction == current) return locks;
        lockedShops.Clear();
        lockedProducts.Clear();
        lockingTransaction = current;
        return locks;
    }

    private static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }

    private void RequireTransaction()
    {
        // With REPEATABLE READ, the ordinary reads after the lock could still return old rows.
        if (dbContext.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("Inventory is read and changed only inside a READ COMMITTED transaction.");
    }

    private static InventoryMovementEntry ToEntry(InventoryMovementRecord row) => new(
        row.Id, row.ProductId, row.ShopId, row.MovementNumber, row.Type, row.ReasonCode, row.OnHandBefore, row.OnHandAfter, row.ReservedAfter,
        row.ReferenceNumber, row.Note, row.ActorType, row.ActorUserId, row.RequestKey, row.RequestFingerprint, row.CorrelationId, row.OccurredAtUtc);

    private static InventoryStockCountEntry ToEntry(InventoryStockCountRecord row) => new(
        row.Id, row.ProductId, row.ShopId, row.MovementId, row.ExpectedQuantity, row.CountedQuantity, row.ReservedQuantity, row.ResultVersionUtc,
        row.Note, row.ActorType, row.ActorUserId, row.RequestKey, row.RequestFingerprint, row.CorrelationId, row.OccurredAtUtc);

    private static InventoryMovementRecord ToRecord(InventoryMovementEntry entry) => new()
    {
        Id = entry.Id,
        ProductId = entry.ProductId,
        ShopId = entry.ShopId,
        MovementNumber = entry.Number,
        Type = entry.Type,
        ReasonCode = entry.ReasonCode,
        OnHandBefore = entry.OnHandBefore,
        OnHandDelta = entry.OnHandDelta,
        OnHandAfter = entry.OnHandAfter,
        ReservedDelta = 0,
        ReservedAfter = entry.Reserved,
        ReferenceNumber = entry.ReferenceNumber,
        Note = entry.Note,
        ActorType = entry.ActorType,
        ActorUserId = entry.ActorUserId,
        RequestKey = entry.RequestKey,
        RequestLine = FirstLine,
        RequestFingerprint = entry.RequestFingerprint,
        CorrelationId = entry.CorrelationId,
        OccurredAtUtc = entry.OccurredAtUtc
    };

    private static InventoryStockCountRecord ToRecord(InventoryStockCountEntry entry) => new()
    {
        Id = entry.Id,
        ProductId = entry.ProductId,
        ShopId = entry.ShopId,
        MovementId = entry.MovementId,
        ExpectedQuantity = entry.ExpectedQuantity,
        CountedQuantity = entry.CountedQuantity,
        ReservedQuantity = entry.Reserved,
        ResultVersionUtc = entry.ResultVersionUtc,
        Note = entry.Note,
        ActorType = entry.ActorType,
        ActorUserId = entry.ActorUserId,
        RequestKey = entry.RequestKey,
        RequestFingerprint = entry.RequestFingerprint,
        CorrelationId = entry.CorrelationId,
        OccurredAtUtc = entry.OccurredAtUtc
    };

    private sealed record ShopRow(Guid? OwnerUserId, string OperatedBy, bool IsActive);
}
