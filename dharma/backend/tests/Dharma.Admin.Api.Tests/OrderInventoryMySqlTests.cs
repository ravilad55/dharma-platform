using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using Dharma.Infrastructure.Auditing;
using Dharma.Infrastructure.Persistence;
using Dharma.Order.Application;
using Dharma.Order.Domain;
using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Phase 6 stage B, step B2 (28-stage-b-reservation-design.md §4, §5, §7): reserving, releasing and dispatching the stock of orders
/// through the real service, stores, lock registry and transaction boundary on the isolated MySQL server. Races are steered by held
/// locks: a test goes on when MySQL reports the wait, never after a guessed time. No order action calls this service yet.
/// </summary>
public sealed class OrderInventoryMySqlTests(OrderActionFixture fixture, ITestOutputHelper output) : IClassFixture<OrderActionFixture>
{
    private const string PhaseIndex = "IX_inventory_movements_OrderId_ProductId_OrderStockPhase";
    private static readonly DateTimeOffset Opened = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 19, 9, 30, 15, TimeSpan.Zero).AddTicks(1234567);
    private static readonly OrderStockActor SystemActor = new(OrderStockActorType.System, null);
    private static readonly OrderStockActor Admin = new(OrderStockActorType.Admin, Guid.NewGuid());

    // ---------------------------------------------------------------- reserve

    [Fact]
    public async Task Reserve_OneLine_HoldsTheUnits_AndLeavesOnHandAndVersion()
    {
        var product = await NewProductAsync(10);
        var (order, lines) = await NewOrderAsync((product, 3));
        await using var host = new Host(fixture.Database);
        var actor = new OrderStockActor(OrderStockActorType.Customer, fixture.Customer);

        var result = await host.RunAsync(async s =>
        {
            await s.LockAsync(order);
            Assert.Equal(OrderStockState.None, await s.Stock.GetStateAsync(order.Id, default));
            var reserved = await s.Stock.ReserveAsync(order.Context(actor), lines, default);
            // The state includes what is staged and not saved yet.
            Assert.Equal(OrderStockState.Held, await s.Stock.GetStateAsync(order.Id, default));
            return reserved;
        });

        Assert.Empty(result.Refused);
        var item = await ItemAsync(product);
        Assert.Equal((10, 3, 2, Opened), (item.OnHandQuantity, item.ReservedQuantity, item.LastMovementNumber, item.UpdatedAtUtc));
        var reservation = Assert.Single(await ReservationsAsync(order.Id));
        Assert.Equal((lines[0].OrderItemId, product, 3, EntityVersion.Truncate(Now)), (reservation.OrderItemId, reservation.ProductId, reservation.Quantity, reservation.CreatedAtUtc));
        var movement = Assert.Single(await MovementsAsync(order.Id));
        Assert.Equal((InventoryMovementType.Reserved, 2, 10, 0, 10, 3, 3), (movement.Type, movement.MovementNumber, movement.OnHandBefore, movement.OnHandDelta, movement.OnHandAfter, movement.ReservedDelta, movement.ReservedAfter));
        Assert.Equal((order.Shop, (Guid?)order.Id, (int?)3, (int?)1), (movement.ShopId, movement.OrderId, movement.OrderQuantity, movement.OrderStockPhase));
        Assert.Equal((InventoryActorType.Customer, (Guid?)fixture.Customer, "corr-b2", (string?)null), (movement.ActorType, movement.ActorUserId, movement.CorrelationId, movement.ReasonCode));
        Assert.Equal(($"order:{order.Id:N}:reserve", 1, InventoryOrderRequest.Fingerprint(InventoryMovementType.Reserved, order.Id, product, 3)), (movement.RequestKey, movement.RequestLine, movement.RequestFingerprint));
        Assert.Equal(OrderStockState.Held, await StateAsync(host, order));
        await AssertReconciledAsync();
    }

    [Fact]
    public async Task Reserve_SeveralLines_LocksOneRecordAtATime_InAscendingOrder_WhateverTheOrderOfTheLines()
    {
        var products = await NewProductsAsync(10, 20, 30);
        var (order, lines) = await NewOrderAsync((products[2], 5), (products[0], 1), (products[1], 20));
        await using var host = new Host(fixture.Database);

        Assert.Empty((await host.ReserveAsync(order, lines)).Refused);

        Assert.Equal(products, host.InventoryLocks);
        Assert.Equal(["pooja_shops", "orders", "inventory_items", "inventory_items", "inventory_items"], host.Locks.Select(entry => entry.Table));
        foreach (var (product, onHand, reserved) in new[] { (products[0], 10, 1), (products[1], 20, 20), (products[2], 30, 5) })
        {
            var item = await ItemAsync(product);
            Assert.Equal((onHand, reserved, Opened), (item.OnHandQuantity, item.ReservedQuantity, item.UpdatedAtUtc));
        }
        Assert.Equal(3, (await ReservationsAsync(order.Id)).Count);
        Assert.Equal(3, (await MovementsAsync(order.Id)).Count);
        await AssertReconciledAsync();
    }

    [Fact]
    public async Task Reserve_IsAllOrNothing_AndNamesEveryProductThatCannotBeReserved()
    {
        var products = await NewProductsAsync(10, 4, null, 0);
        var (earlier, earlierLines) = await NewOrderAsync((products[1], 3));
        var (order, lines) = await NewOrderAsync((products[3], 1), (products[2], 1), (products[1], 2), (products[0], 10));
        await using var host = new Host(fixture.Database);
        Assert.Empty((await host.ReserveAsync(earlier, earlierLines)).Refused);
        var before = await SnapshotAsync(products);

        // The caller commits although the reservation was refused: still nothing may be saved.
        var result = await host.ReserveAsync(order, lines);

        Assert.Equal(
        [
            new OrderStockRefusalLine(products[1], OrderStockRefusal.Insufficient, 1),
            new OrderStockRefusalLine(products[2], OrderStockRefusal.NotConfigured, 0),
            new OrderStockRefusalLine(products[3], OrderStockRefusal.Insufficient, 0)
        ], result.Refused);
        Assert.Equal(before, await SnapshotAsync(products));
        Assert.Empty(await ReservationsAsync(order.Id));
        Assert.Equal(OrderStockState.None, await StateAsync(host, order));
    }

    [Fact]
    public async Task Reserve_RefusesLinesThatAreNotThoseOfTheOrder()
    {
        var products = await NewProductsAsync(10, 10);
        var foreign = await NewProductAsync(10, fixture.OtherShop);
        var (order, lines) = await NewOrderAsync((products[0], 1), (products[1], 2));
        // Two lines with one product: the database permits them, a reservation does not.
        var (twice, twiceLines) = await NewOrderAsync((products[0], 1), (products[0], 2));
        var (mixed, mixedLines) = await NewOrderAsync((products[0], 1), (foreign, 1));
        await using var host = new Host(fixture.Database);
        var before = await SnapshotAsync([.. products, foreign]);

        await Assert.ThrowsAsync<ArgumentException>(() => host.ReserveAsync(twice, twiceLines));
        Assert.Contains("not the lines", (await Assert.ThrowsAsync<InvalidOperationException>(() => host.ReserveAsync(order, lines[..1]))).Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.ReserveAsync(order, [lines[0], lines[1] with { Quantity = 3 }]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.ReserveAsync(order, [lines[0], lines[1] with { OrderItemId = Guid.NewGuid() }]));
        Assert.Contains("does not belong to the shop", (await Assert.ThrowsAsync<InvalidOperationException>(() => host.ReserveAsync(mixed, mixedLines))).Message, StringComparison.Ordinal);

        Assert.Equal(before, await SnapshotAsync([.. products, foreign]));
        Assert.Empty(host.InventoryLocks);
    }

    [Fact]
    public async Task Reserve_Twice_IsAnError_AlsoBeforeTheFirstIsSaved_AndAfterARelease()
    {
        var product = await NewProductAsync(10);
        var (order, lines) = await NewOrderAsync((product, 2));
        await using var host = new Host(fixture.Database);

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.RunAsync(async s =>
        {
            await s.LockAsync(order);
            await s.Stock.ReserveAsync(order.Context(SystemActor), lines, default);
            return await s.Stock.ReserveAsync(order.Context(SystemActor), lines, default);
        }));
        Assert.Equal((0, 1), await ReservedAndNumberAsync(product));

        await host.ReserveAsync(order, lines);
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.ReserveAsync(order, lines));
        await host.ReleaseAsync(order);
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.ReserveAsync(order, lines));
        Assert.Equal((0, 3), await ReservedAndNumberAsync(product));
        await AssertReconciledAsync();
    }

    // ---------------------------------------------------------------- release and dispatch

    [Theory]
    [InlineData(OrderStockReleaseReason.OrderCancelled, "order_cancelled")]
    [InlineData(OrderStockReleaseReason.ReservationExpired, "reservation_expired")]
    public async Task Release_RestoresAvailability_Once_AndLeavesOnHandVersionAndReservations(OrderStockReleaseReason reason, string code)
    {
        var products = await NewProductsAsync(10, 5);
        var (order, lines) = await NewOrderAsync((products[1], 5), (products[0], 4));
        await using var host = new Host(fixture.Database);
        await host.ReserveAsync(order, lines);
        var reservations = await ReservationRowsAsync(order.Id);

        var result = await host.RunAsync(async s =>
        {
            await s.LockAsync(order);
            var first = await s.Stock.ReleaseAsync(order.Context(SystemActor), reason, default);
            // Repeated before anything is saved: nothing more to release.
            Assert.Equal(new SettleResult(0, 0), await s.Stock.ReleaseAsync(order.Context(SystemActor), reason, default));
            return first;
        });

        Assert.Equal(new SettleResult(2, 9), result);
        foreach (var (product, onHand) in new[] { (products[0], 10), (products[1], 5) })
        {
            var item = await ItemAsync(product);
            Assert.Equal((onHand, 0, 3, Opened), (item.OnHandQuantity, item.ReservedQuantity, item.LastMovementNumber, item.UpdatedAtUtc));
        }
        var released = (await MovementsAsync(order.Id)).Where(row => row.Type != InventoryMovementType.Reserved).ToList();
        Assert.Equal(2, released.Count);
        Assert.All(released, row =>
        {
            Assert.Equal((InventoryMovementType.Released, 0, -row.OrderQuantity!.Value, 0), (row.Type, row.OnHandDelta, row.ReservedDelta, row.ReservedAfter));
            Assert.Equal((code, InventoryActorType.System, (Guid?)null, $"order:{order.Id:N}:settle", (int?)2), (row.ReasonCode!, row.ActorType, row.ActorUserId, row.RequestKey, row.OrderStockPhase));
        });
        Assert.Equal(reservations, await ReservationRowsAsync(order.Id));
        Assert.Equal(OrderStockState.Released, await StateAsync(host, order));

        // Repeated in a later transaction, and dispatched afterwards.
        var before = await SnapshotAsync(products);
        Assert.Equal(new SettleResult(0, 0), await host.ReleaseAsync(order));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.DispatchAsync(order));
        Assert.Equal(before, await SnapshotAsync(products));
        await AssertReconciledAsync();
    }

    [Fact]
    public async Task AnOrderWithoutReservations_IsReleasedWithoutEffect_AndNeverDispatched()
    {
        var product = await NewProductAsync(10);
        var (order, _) = await NewOrderAsync((product, 2));
        await using var host = new Host(fixture.Database);
        Assert.Equal(OrderStockState.None, await StateAsync(host, order));
        Assert.Equal(new SettleResult(0, 0), await host.ReleaseAsync(order));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.DispatchAsync(order));
        Assert.Empty(host.InventoryLocks);
        Assert.Equal((0, 1), await ReservedAndNumberAsync(product));
    }

    [Fact]
    public async Task Dispatch_DeductsOnHandAndReserved_Once_AndChangesTheVersion()
    {
        var products = await NewProductsAsync(10, 5);
        var (other, otherLines) = await NewOrderAsync((products[0], 2));
        var (order, lines) = await NewOrderAsync((products[0], 4), (products[1], 5));
        await using var host = new Host(fixture.Database);
        await host.ReserveAsync(other, otherLines);
        await host.ReserveAsync(order, lines);
        var reservations = await ReservationRowsAsync(order.Id);

        Assert.Equal(new SettleResult(2, 9), await host.DispatchAsync(order));

        var first = await ItemAsync(products[0]);
        // The two units of the other order stay reserved, and four are available as before.
        Assert.Equal((6, 2, 4, EntityVersion.Truncate(Now)), (first.OnHandQuantity, first.ReservedQuantity, first.LastMovementNumber, first.UpdatedAtUtc));
        var second = await ItemAsync(products[1]);
        Assert.Equal((0, 0, 3, EntityVersion.Truncate(Now)), (second.OnHandQuantity, second.ReservedQuantity, second.LastMovementNumber, second.UpdatedAtUtc));
        var dispatched = (await MovementsAsync(order.Id)).Where(row => row.Type != InventoryMovementType.Reserved).ToList();
        Assert.Equal(2, dispatched.Count);
        Assert.All(dispatched, row =>
        {
            var quantity = row.OrderQuantity!.Value;
            Assert.Equal((InventoryMovementType.Dispatched, -quantity, -quantity, (string?)null, (int?)2), (row.Type, row.OnHandDelta, row.ReservedDelta, row.ReasonCode, row.OrderStockPhase));
            Assert.Equal((InventoryActorType.Admin, Admin.UserId, "corr-b2", $"order:{order.Id:N}:settle"), (row.ActorType, row.ActorUserId, row.CorrelationId, row.RequestKey));
        });
        Assert.Equal(reservations, await ReservationRowsAsync(order.Id));
        Assert.Equal(OrderStockState.Dispatched, await StateAsync(host, order));
        Assert.Equal(OrderStockState.Held, await StateAsync(host, other));

        var before = await SnapshotAsync(products);
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.DispatchAsync(order));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.ReleaseAsync(order));
        // Both in one transaction, before the first is saved.
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.RunAsync(async s =>
        {
            await s.LockAsync(other);
            await s.Stock.DispatchAsync(other.Context(Admin), default);
            return await s.Stock.ReleaseAsync(other.Context(Admin), OrderStockReleaseReason.OrderCancelled, default);
        }));
        Assert.Equal(before, await SnapshotAsync(products));
        await AssertReconciledAsync();
    }

    /// <summary>The version is the current one plus one microsecond if the clock of this server is behind.</summary>
    [Fact]
    public async Task Dispatch_AlwaysRaisesTheVersion_EvenWithAClockThatIsBehind()
    {
        var product = await NewProductAsync(10);
        var (order, lines) = await NewOrderAsync((product, 1));
        await using var host = new Host(fixture.Database);
        await host.ReserveAsync(order, lines);
        await host.RunAsync(async s =>
        {
            await s.LockAsync(order);
            return await s.Stock.DispatchAsync(order.Context(Admin) with { OccurredAtUtc = Opened.AddDays(-1) }, default);
        });
        var version = Opened.AddTicks(10);
        Assert.Equal(version, (await ItemAsync(product)).UpdatedAtUtc);
        Assert.Equal(version, (await MovementsAsync(order.Id)).Single(row => row.Type == InventoryMovementType.Dispatched).OccurredAtUtc);
    }

    // ---------------------------------------------------------------- corrupt records

    [Theory]
    [InlineData("no reserved movement")]
    [InlineData("one line without reservation")]
    [InlineData("only one line released")]
    [InlineData("lines released and dispatched")]
    [InlineData("movement of another shop")]
    public async Task ContradictoryRecords_AreReported_AndNeverRepaired(string kind)
    {
        var products = await NewProductsAsync(10, 10);
        var (order, lines) = await NewOrderAsync((products[0], 1), (products[1], 2));
        await using var host = new Host(fixture.Database);
        // Written past the service, as only a defect or a manual change could. Every database constraint still accepts it.
        if (kind is "no reserved movement" or "one line without reservation" or "movement of another shop")
        {
            foreach (var line in kind == "one line without reservation" ? lines[..1] : lines)
            {
                await SqlAsync(ReservationWorld.Reservation(line.OrderItemId, order.Id, line.ProductId, line.Quantity));
                if (kind != "no reserved movement")
                    await SqlAsync(Movement(kind == "movement of another shop" ? order with { Shop = fixture.OtherShop } : order, line, "Reserved"));
            }
        }
        else
        {
            await host.ReserveAsync(order, lines);
            await SqlAsync(Movement(order, lines[0], "Released"));
            if (kind == "lines released and dispatched") await SqlAsync(Movement(order, lines[1], "Dispatched"));
        }
        var before = await SnapshotAsync(products);

        await Assert.ThrowsAsync<OrderStockCorruptException>(() => StateAsync(host, order));
        await Assert.ThrowsAsync<OrderStockCorruptException>(() => host.ReserveAsync(order, lines));
        await Assert.ThrowsAsync<OrderStockCorruptException>(() => host.ReleaseAsync(order));
        var error = await Assert.ThrowsAsync<OrderStockCorruptException>(() => host.DispatchAsync(order));

        output.WriteLine(error.Message);
        Assert.Equal(before, await SnapshotAsync(products));
        Assert.Equal(4, host.Errors.Count);
        Assert.All(host.Errors, message => Assert.Contains(order.Id.ToString(), message, StringComparison.Ordinal));
        // So that the other tests of this database can still compare every balance with the ledger.
        await ForgetAsync(order, products);
    }

    [Fact]
    public async Task ABalanceThatDoesNotCoverTheReservation_IsCorrupt_AndNoLineIsSettled()
    {
        var products = await NewProductsAsync(10, 10);
        var (order, lines) = await NewOrderAsync((products[0], 1), (products[1], 2));
        await using var host = new Host(fixture.Database);
        await host.ReserveAsync(order, lines);
        await SqlAsync($"UPDATE `inventory_items` SET `ReservedQuantity` = 1 WHERE `ProductId` = '{products[1]}'");
        var before = await SnapshotAsync(products);
        await Assert.ThrowsAsync<OrderStockCorruptException>(() => host.ReleaseAsync(order));
        await Assert.ThrowsAsync<OrderStockCorruptException>(() => host.DispatchAsync(order));
        Assert.Equal(before, await SnapshotAsync(products));
        await ForgetAsync(order, products);
    }

    // ---------------------------------------------------------------- transaction and locks

    [Fact]
    public async Task WithoutTheCallersTransactionAndLocks_NothingIsReadOrChanged()
    {
        var product = await NewProductAsync(10);
        var (order, lines) = await NewOrderAsync((product, 2));
        var (neighbour, _) = await NewOrderAsync((product, 1));
        await using var host = new Host(fixture.Database);
        var before = await SnapshotAsync([product]);

        // No transaction.
        await host.InScopeAsync(s => AssertAllRefusedAsync(s, order, lines, "transaction"));
        // A transaction with another isolation level, although shop and order are locked in it.
        await host.InScopeAsync(async s =>
        {
            await using var transaction = await s.Db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead);
            await s.LockAsync(order);
            await AssertAllRefusedAsync(s, order, lines, "READ COMMITTED");
        });
        // Nothing locked; only the shop; only another order.
        await host.RunAsync(async s =>
        {
            await AssertAllRefusedAsync(s, order, lines, "order must be locked");
            await s.Orders.LockShopAsync(order.Shop, default);
            await AssertAllRefusedAsync(s, order, lines, "order must be locked");
            await s.Orders.LockOrderAsync(neighbour.Id, default);
            await AssertAllRefusedAsync(s, order, lines, "order must be locked");
            return 0;
        });
        // The order, but with another shop.
        await host.RunAsync(async s =>
        {
            await s.Orders.LockShopAsync(fixture.OtherShop, default);
            await s.Orders.LockOrderAsync(order.Id, default);
            await AssertAllRefusedAsync(s, order, lines, "own shop must be locked");
            return 0;
        });
        // Everything locked, but the context names another shop.
        await host.RunAsync(async s =>
        {
            await s.LockAsync(order);
            var wrong = order.Context(SystemActor) with { ShopId = fixture.OtherShop };
            await Assert.ThrowsAsync<InvalidOperationException>(() => s.Stock.ReserveAsync(wrong, lines, default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => s.Stock.ReleaseAsync(wrong, OrderStockReleaseReason.OrderCancelled, default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => s.Stock.DispatchAsync(wrong, default));
            return 0;
        });
        Assert.Empty(host.InventoryLocks);
        Assert.Equal(before, await SnapshotAsync([product]));
    }

    [Fact]
    public async Task LocksOfOneTransaction_NeverCountInAnother()
    {
        var product = await NewProductAsync(10);
        var (order, lines) = await NewOrderAsync((product, 2));
        await using var host = new Host(fixture.Database);
        await host.InScopeAsync(async s =>
        {
            for (var round = 0; round < 2; round++)
            {
                await using (var earlier = await s.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
                {
                    s.Db.ChangeTracker.Clear();
                    await s.LockAsync(order);
                    Assert.Equal(OrderStockState.None, await s.Stock.GetStateAsync(order.Id, default));
                    if (round == 1) await earlier.CommitAsync();
                    else await earlier.RollbackAsync();
                }
                // The same scope, context and registry: after the end of the transaction, and in the next one.
                await AssertAllRefusedAsync(s, order, lines, "transaction");
                await using var later = await s.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
                await AssertAllRefusedAsync(s, order, lines, "order must be locked");
            }
            // Another scope at the same time has its own registry.
            await using var mine = await s.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            s.Db.ChangeTracker.Clear();
            await s.LockAsync(order);
            await host.RunAsync(async other =>
            {
                await AssertAllRefusedAsync(other, order, lines, "order must be locked");
                return 0;
            });
        });
    }

    [Fact]
    public async Task TheWrongLockOrder_IsRefusedBeforeTheStatementIsSent()
    {
        var products = await NewProductsAsync(10, 10);
        var (order, _) = await NewOrderAsync((products[0], 1));
        var (second, _) = await NewOrderAsync((products[0], 1));
        await using var host = new Host(fixture.Database);

        await RefusedAsync("order before any shop", s => s.Orders.LockOrderAsync(order.Id, default), _ => Task.CompletedTask);
        await RefusedAsync("shop after an order", s => s.Orders.LockShopAsync(fixture.OtherShop, default), s => s.LockAsync(order));
        await RefusedAsync("inventory before the order", s => s.Store.LockInventoryAsync(products[0], default), s => s.Orders.LockShopAsync(order.Shop, default));
        await RefusedAsync("inventory in descending order", s => s.Store.LockInventoryAsync(products[0], default), async s =>
        {
            await s.LockAsync(order);
            await s.Store.LockInventoryAsync(products[1], default);
        });
        await RefusedAsync("order after inventory", s => s.Orders.LockOrderAsync(second.Id, default), async s =>
        {
            await s.LockAsync(order);
            await s.Store.LockInventoryAsync(products[0], default);
        });
        // A record read without its lock is not trusted.
        await RefusedAsync("inventory loaded before", s => s.Store.LockInventoryAsync(products[0], default), async s =>
        {
            await s.LockAsync(order);
            await s.Db.InventoryItems.SingleAsync(row => row.ProductId == products[0]);
        });

        async Task RefusedAsync(string what, Func<Session, Task> wrong, Func<Session, Task> before) => await host.RunAsync(async s =>
        {
            await before(s);
            var locks = host.Locks.Count;
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => wrong(s));
            output.WriteLine($"{what}: {error.Message}");
            Assert.Equal(locks, host.Locks.Count);
            return 0;
        });
    }

    /// <summary>One transaction, the caller's: the service neither begins, saves, commits nor rolls back, and everything goes with the caller.</summary>
    [Fact]
    public async Task TheService_OnlyStages_InTheCallersTransaction()
    {
        var product = await NewProductAsync(10);
        var (order, lines) = await NewOrderAsync((product, 2));
        var (held, heldLines) = await NewOrderAsync((product, 3));
        await using var host = new Host(fixture.Database);
        await host.ReserveAsync(held, heldLines);
        var before = await SnapshotAsync([product]);
        host.Events.Clear();

        await host.InScopeAsync(async s =>
        {
            await using var transaction = await s.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            await s.LockAsync(order);
            await s.Orders.LockOrderAsync(held.Id, default);

            await s.Stock.ReserveAsync(order.Context(SystemActor), lines, default);
            await s.Stock.GetStateAsync(order.Id, default);
            await s.Stock.DispatchAsync(held.Context(Admin), default);
            Assert.Equal(["began"], host.Events);
            Assert.Equal(transaction.TransactionId, s.Db.Database.CurrentTransaction!.TransactionId);
            Assert.Equal((1, 2), (Added<InventoryReservationRecord>(s), Added<InventoryMovementRecord>(s)));
            // Not even inside the transaction has anything been written.
            Assert.Equal(0, await s.Db.InventoryReservations.AsNoTracking().CountAsync(row => row.OrderId == order.Id));

            await s.Db.SaveChangesAsync();
            Assert.Equal(1, await s.Db.InventoryReservations.AsNoTracking().CountAsync(row => row.OrderId == order.Id));
            Assert.Equal(before, await SnapshotAsync([product]));
            await transaction.RollbackAsync();
        });
        Assert.Equal(["began", "saved", "rolled back"], host.Events);
        Assert.Equal(before, await SnapshotAsync([product]));

        static int Added<T>(Session s) where T : class => s.Db.ChangeTracker.Entries<T>().Count(entry => entry.State == EntityState.Added);
    }

    // ---------------------------------------------------------------- failures and uncertain commits

    [Fact]
    public async Task AFailure_LeavesNoPartOfTheTransaction()
    {
        var products = await NewProductsAsync(10, 10);
        var (order, lines) = await NewOrderAsync((products[0], 1), (products[1], 2));
        await using var host = new Host(fixture.Database);
        var before = await SnapshotAsync(products);

        // After everything, with a change of the order, was written but not committed.
        await Assert.ThrowsAsync<IOException>(() => host.RunAsync<int>(async s =>
        {
            await s.LockAsync(order);
            await s.Stock.ReserveAsync(order.Context(SystemActor), lines, default);
            s.Db.Orders.Local.Single().Version++;
            await s.Db.SaveChangesAsync();
            throw new IOException("The caller failed.");
        }));
        Assert.Equal(before, await SnapshotAsync(products));
        Assert.Empty(await ReservationsAsync(order.Id));
        Assert.Equal("1", await ScalarAsync($"SELECT `Version` FROM `orders` WHERE `Id` = '{order.Id}'"));

        // MySQL refuses the second line, because its request key is taken. That is an error, never a success.
        await host.ReserveAsync(order, lines);
        await SqlAsync($"UPDATE `inventory_items` SET `LastMovementNumber` = 3, `OnHandQuantity` = 11 WHERE `ProductId` = '{products[1]}'");
        await SqlAsync(Receipt(order.Shop, products[1], 3, 10, 1, 2, $"order:{order.Id:N}:settle"));
        before = await SnapshotAsync(products);
        var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAsync<DuplicateKeyException>(() => host.DispatchAsync(order)));
        output.WriteLine($"{error.Number} {error.Message}");
        Assert.Equal(before, await SnapshotAsync(products));
        Assert.Equal(OrderStockState.Held, await StateAsync(host, order));
        await AssertReconciledAsync();
    }

    /// <summary>The service does not repeat anything. The caller's next attempt finds out in a new scope, under the locks, what was saved.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnUnconfirmedCommit_IsSettledByTheStateInAFreshTransaction(bool saved)
    {
        var product = await NewProductAsync(10);
        var (order, lines) = await NewOrderAsync((product, 2));
        await using var host = new Host(fixture.Database);
        await host.ReserveAsync(order, lines);

        host.CommitFails = saved ? "after" : "before";
        await Assert.ThrowsAsync<CommitOutcomeUnknownException>(() => host.DispatchAsync(order));
        host.CommitFails = null;

        Assert.Equal(saved ? OrderStockState.Dispatched : OrderStockState.Held, await StateAsync(host, order));
        if (saved) await Assert.ThrowsAsync<InvalidOperationException>(() => host.DispatchAsync(order));
        else Assert.Equal(new SettleResult(1, 2), await host.DispatchAsync(order));
        var item = await ItemAsync(product);
        Assert.Equal((8, 0), (item.OnHandQuantity, item.ReservedQuantity));
        Assert.Single(await MovementsAsync(order.Id), row => row.Type == InventoryMovementType.Dispatched);
        await AssertReconciledAsync();
    }

    // ---------------------------------------------------------------- races

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheLastUnits_GoToTheFirst_AndTheSecondDecidesOnTheNewBalance(bool firstCommits)
    {
        var product = await NewProductAsync(5);
        var (a, aLines) = await NewOrderAsync((product, 3));
        var (b, bLines) = await NewOrderAsync((product, 3));
        await using var host = new Host(fixture.Database);
        var gate = new Gate();

        var first = Task.Run(() => host.RunAsync(async s =>
        {
            await s.LockAsync(a);
            var result = await s.Stock.ReserveAsync(a.Context(SystemActor), aLines, default);
            await gate.HoldAsync();
            return firstCommits ? result : throw new IOException("Rolled back on purpose.");
        }));
        await gate.Reached;
        var second = Task.Run(() => host.ReserveAsync(b, bLines));
        await WaitForLockWaitAsync("inventory_items");
        gate.Open();

        if (firstCommits)
        {
            Assert.Empty((await first).Refused);
            Assert.Equal([new OrderStockRefusalLine(product, OrderStockRefusal.Insufficient, 2)], (await second).Refused);
        }
        else
        {
            await Assert.ThrowsAsync<IOException>(() => first);
            Assert.Empty((await second).Refused);
        }
        Assert.Equal((3, 2), await ReservedAndNumberAsync(product));
        Assert.Equal(firstCommits ? 1 : 0, (await ReservationsAsync(a.Id)).Count);
        Assert.Equal(firstCommits ? 0 : 1, (await ReservationsAsync(b.Id)).Count);
        await AssertReconciledAsync();
    }

    [Fact]
    public async Task ManyOrdersAtOnce_NeverReserveMoreThanThereIs()
    {
        var product = await NewProductAsync(10);
        var orders = new List<(OrderKey Order, OrderStockLine[] Lines)>();
        for (var i = 0; i < 12; i++) orders.Add(await NewOrderAsync((product, 3)));
        await using var host = new Host(fixture.Database);
        using var start = new Barrier(orders.Count);

        var results = await Task.WhenAll(orders.Select(order => Task.Factory.StartNew(() =>
        {
            start.SignalAndWait();
            return host.ReserveAsync(order.Order, order.Lines);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap()));

        Assert.Equal(3, results.Count(result => result.Refused.Count == 0));
        Assert.All(results.Where(result => result.Refused.Count > 0), result => Assert.Equal([new OrderStockRefusalLine(product, OrderStockRefusal.Insufficient, 1)], result.Refused));
        var item = await ItemAsync(product);
        Assert.Equal((10, 9, 4), (item.OnHandQuantity, item.ReservedQuantity, item.LastMovementNumber));
        await AssertReconciledAsync();
    }

    /// <summary>
    /// The first holds the lower product and goes on to the higher one while the second waits. If the second locked in the order of its
    /// lines, it would hold the higher one by then: a deadlock.
    /// </summary>
    [Fact]
    public async Task OrdersWithTheSameProductsInOppositeOrder_WaitButNeverDeadlock()
    {
        var products = await NewProductsAsync(10, 10);
        var (a, aLines) = await NewOrderAsync((products[0], 1), (products[1], 1));
        var (b, bLines) = await NewOrderAsync((products[1], 1), (products[0], 1));
        await using var first = new Host(fixture.Database);
        await using var second = new Host(fixture.Database);
        var gate = new Gate();
        first.AfterFirstInventoryLock = gate.HoldAsync;

        var one = Task.Run(() => first.ReserveAsync(a, aLines));
        await gate.Reached;
        var two = Task.Run(() => second.ReserveAsync(b, bLines));
        await WaitForLockWaitAsync("inventory_items");
        Assert.Equal([products[0]], first.InventoryLocks);
        gate.Open();

        // Nothing is repeated: a deadlock would appear here as LockConflictException.
        Assert.Empty((await one).Refused);
        Assert.Empty((await two).Refused);
        Assert.Equal(products, first.InventoryLocks);
        Assert.Equal(products, second.InventoryLocks);
        Assert.Equal((2, 3), await ReservedAndNumberAsync(products[0]));
        Assert.Equal((2, 3), await ReservedAndNumberAsync(products[1]));
        await AssertReconciledAsync();
    }

    /// <summary>With the order lock, the second waits for the first and then sees its outcome.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ReleaseAgainstDispatch_UnderTheOrderLock_SettlesOnce(bool dispatchFirst, bool firstCommits)
    {
        var product = await NewProductAsync(10);
        var (order, lines) = await NewOrderAsync((product, 4));
        await using var host = new Host(fixture.Database);
        await host.ReserveAsync(order, lines);
        var gate = new Gate();

        var first = Task.Run(() => host.RunAsync(async s =>
        {
            await s.LockAsync(order);
            var result = await SettleAsync(s, order, dispatchFirst);
            await gate.HoldAsync();
            return firstCommits ? result : throw new IOException("Rolled back on purpose.");
        }));
        await gate.Reached;
        var second = Task.Run(() => host.RunAsync(async s =>
        {
            await s.LockAsync(order);
            return await SettleAsync(s, order, !dispatchFirst);
        }));
        await WaitForLockWaitAsync("orders");
        gate.Open();

        if (firstCommits)
        {
            Assert.Equal(new SettleResult(1, 4), await first);
            await Assert.ThrowsAsync<InvalidOperationException>(() => second);
        }
        else
        {
            await Assert.ThrowsAsync<IOException>(() => first);
            Assert.Equal(new SettleResult(1, 4), await second);
        }
        var dispatched = dispatchFirst == firstCommits;
        Assert.Equal(dispatched ? OrderStockState.Dispatched : OrderStockState.Released, await StateAsync(host, order));
        var item = await ItemAsync(product);
        Assert.Equal((dispatched ? 6 : 10, 0, 3), (item.OnHandQuantity, item.ReservedQuantity, item.LastMovementNumber));
        await AssertReconciledAsync();
    }

    /// <summary>
    /// A programming error skips the order lock: both transactions see "held". Another order's units hide the mistake from the balance, so
    /// only the unique indexes are left. The loser's whole transaction is undone.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReleaseAgainstDispatch_WithoutTheOrderLock_IsDecidedByTheDatabase(bool dispatchFirst)
    {
        var product = await NewProductAsync(10);
        var (order, lines) = await NewOrderAsync((product, 4));
        var (other, otherLines) = await NewOrderAsync((product, 4));
        await using var host = new Host(fixture.Database);
        await host.ReserveAsync(order, lines);
        await host.ReserveAsync(other, otherLines);
        var gate = new Gate();

        var first = Task.Run(() => host.RunAsync(async s =>
        {
            PretendToLock(s, order);
            var result = await SettleAsync(s, order, dispatchFirst);
            await gate.HoldAsync();
            return result;
        }));
        await gate.Reached;
        // The second reads "held", because the first has not committed, and then waits for the balance.
        var second = Task.Run(() => host.RunAsync(async s =>
        {
            PretendToLock(s, order);
            return await SettleAsync(s, order, !dispatchFirst);
        }));
        await WaitForLockWaitAsync("inventory_items");
        gate.Open();

        Assert.Equal(new SettleResult(1, 4), await first);
        var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAsync<DuplicateKeyException>(() => second));
        output.WriteLine($"{error.Number} {error.Message}");
        Assert.Equal(MySqlErrors.Duplicate, error.Number);
        Assert.Equal(dispatchFirst ? OrderStockState.Dispatched : OrderStockState.Released, await StateAsync(host, order));
        var item = await ItemAsync(product);
        Assert.Equal((dispatchFirst ? 6 : 10, 4, 4), (item.OnHandQuantity, item.ReservedQuantity, item.LastMovementNumber));
        await AssertReconciledAsync();

        // The shared request key alone may have refused that. With another key, the index of the outcome does.
        var refused = await Assert.ThrowsAsync<MySqlException>(() => SqlAsync(Movement(order, lines[0], dispatchFirst ? "Released" : "Dispatched")));
        output.WriteLine($"{refused.Number} {refused.Message}");
        Assert.Equal(MySqlErrors.Duplicate, refused.Number);
        Assert.Contains(PhaseIndex, refused.Message, StringComparison.Ordinal);
    }

    /// <summary>Orders and staff on the same two products at once. Whatever the interleaving, balance, ledger and reservations agree, and staff never go below the reserved units.</summary>
    [Fact]
    public async Task OrdersAndStaffAtOnce_KeepBalanceLedgerAndReservationsInAgreement()
    {
        var products = await NewProductsAsync(40, 40);
        var orders = new List<(OrderKey Order, OrderStockLine[] Lines)>();
        for (var i = 0; i < 16; i++)
            orders.Add(i % 2 == 0 ? await NewOrderAsync((products[0], 3), (products[1], 2)) : await NewOrderAsync((products[1], 3), (products[0], 2)));
        await using var host = new Host(fixture.Database);
        var access = ProductAccess.ShopOwner(new AuditActor(fixture.Owner, Guid.NewGuid(), "owner"), fixture.Shop);

        var customers = orders.Select((order, i) => Task.Run(async () =>
        {
            if ((await host.ReserveAsync(order.Order, order.Lines)).Refused.Count > 0) return OrderStockState.None;
            if (i % 4 == 0) return OrderStockState.Held;
            await (i % 4 == 1 ? host.ReleaseAsync(order.Order) : host.DispatchAsync(order.Order));
            return i % 4 == 1 ? OrderStockState.Released : OrderStockState.Dispatched;
        })).ToArray();
        var staff = Enumerable.Range(0, 12).Select(i => Task.Run(() => host.StaffAsync(service => i % 2 == 0
            ? service.ReceiveStockAsync(access, products[i / 2 % 2], new StockReceiptInput(2), $"receipt-{i}")
            : service.WriteOffStockAsync(access, products[i / 2 % 2], new StockWriteOffInput("damage", 4, "broken"), $"write-off-{i}")))).ToArray();
        var states = await Task.WhenAll(customers);
        await Task.WhenAll(staff);

        for (var i = 0; i < orders.Count; i++) Assert.Equal(states[i], await StateAsync(host, orders[i].Order));
        foreach (var product in products)
        {
            var item = await ItemAsync(product);
            output.WriteLine($"on hand {item.OnHandQuantity}, reserved {item.ReservedQuantity}, {item.LastMovementNumber} movements");
            Assert.InRange(item.ReservedQuantity, 0, item.OnHandQuantity);
        }
        await AssertReconciledAsync();
    }

    [Fact]
    public async Task AReservation_LeavesTheOpenStaffFormValid_ButStaffCannotRemoveTheHeldUnits()
    {
        var product = await NewProductAsync(10);
        var (order, lines) = await NewOrderAsync((product, 8));
        await using var host = new Host(fixture.Database);
        var access = ProductAccess.ShopOwner(new AuditActor(fixture.Owner, Guid.NewGuid(), "owner"), fixture.Shop);
        await host.ReserveAsync(order, lines);
        Assert.Equal(Opened, (await ItemAsync(product)).UpdatedAtUtc);

        var refusal = await Assert.ThrowsAsync<CatalogAdminException>(() => host.StaffAsync(service =>
            service.WriteOffStockAsync(access, product, new StockWriteOffInput("damage", 3, "broken"), "too-many"), tolerate: false));
        Assert.Equal("quantity_exceeds_stock", refusal.Code);
        await host.StaffAsync(service => service.WriteOffStockAsync(access, product, new StockWriteOffInput("damage", 2, "broken"), "fits"), tolerate: false);
        Assert.Equal(new SettleResult(1, 8), await host.DispatchAsync(order));
        var item = await ItemAsync(product);
        Assert.Equal((0, 0), (item.OnHandQuantity, item.ReservedQuantity));
        await AssertReconciledAsync();
    }

    // ---------------------------------------------------------------- the runtime account

    /// <summary>The whole cycle with the least privileges the application has. What was recorded cannot be changed by it.</summary>
    [Fact]
    public async Task TheRuntimeAccount_CanReserveReleaseAndDispatch_ButNeverChangeWhatWasRecorded()
    {
        var products = await NewProductsAsync(10, 10);
        var (sent, sentLines) = await NewOrderAsync((products[0], 1), (products[1], 2));
        var (cancelled, cancelledLines) = await NewOrderAsync((products[0], 3));
        await using var root = await GrantsScript.OpenRootAsync(new MySqlConnectionStringBuilder(fixture.Database.ConnectionString) { Pooling = false }.ConnectionString);
        await GrantsScript.InstallAsync(root);
        await using var runtime = await ReservationMigrationMySqlTests.RuntimeUser.CreateAsync(root, fixture.Database);
        await runtime.GrantAsync();
        await using (var host = new Host(fixture.Database, runtime.ConnectionString))
        {
            await host.ReserveAsync(sent, sentLines);
            await host.ReserveAsync(cancelled, cancelledLines);
            Assert.Equal(new SettleResult(1, 3), await host.ReleaseAsync(cancelled));
            Assert.Equal(new SettleResult(2, 3), await host.DispatchAsync(sent));
        }
        var before = await SnapshotAsync(products);
        await using var app = await runtime.OpenAsync();
        Assert.StartsWith(runtime.Name, await ShopMigrationKit.ScalarAsync(app, "SELECT CURRENT_USER()"), StringComparison.Ordinal);
        foreach (var statement in new[]
                 {
                     "UPDATE `inventory_reservations` SET `Quantity` = 1", "DELETE FROM `inventory_reservations`", "TRUNCATE TABLE `inventory_reservations`",
                     "UPDATE `inventory_movements` SET `ReservedDelta` = 0", "DELETE FROM `inventory_movements`", "TRUNCATE TABLE `inventory_movements`"
                 })
        {
            var error = await Assert.ThrowsAsync<MySqlException>(() => ReservationWorld.RunAsync(app, statement));
            output.WriteLine($"{statement}: {error.Number}");
            Assert.Equal(MySqlErrors.NoPrivilege, error.Number);
        }
        Assert.Equal(before, await SnapshotAsync(products));
        await AssertReconciledAsync();
    }

    // ---------------------------------------------------------------- helpers

    private sealed record OrderKey(Guid Id, Guid Shop)
    {
        public OrderStockContext Context(OrderStockActor actor) => new(Id, Shop, actor, "corr-b2", Now);
    }

    private static Task<SettleResult> SettleAsync(Session s, OrderKey order, bool dispatch) => dispatch
        ? s.Stock.DispatchAsync(order.Context(Admin), default)
        : s.Stock.ReleaseAsync(order.Context(SystemActor), OrderStockReleaseReason.OrderCancelled, default);

    /// <summary>Claims the locks without taking them, as a defect in a store would.</summary>
    private static void PretendToLock(Session s, OrderKey order)
    {
        s.Registry.ShopLocked(order.Shop);
        s.Registry.OrderLocked(order.Id, order.Shop);
    }

    private static async Task AssertAllRefusedAsync(Session s, OrderKey order, OrderStockLine[] lines, string message)
    {
        foreach (var call in new Func<Task>[]
                 {
                     () => s.Stock.ReserveAsync(order.Context(SystemActor), lines, default), () => s.Stock.GetStateAsync(order.Id, default),
                     () => s.Stock.ReleaseAsync(order.Context(SystemActor), OrderStockReleaseReason.OrderCancelled, default), () => s.Stock.DispatchAsync(order.Context(Admin), default)
                 })
            Assert.Contains(message, (await Assert.ThrowsAsync<InvalidOperationException>(call)).Message, StringComparison.Ordinal);
        Assert.Empty(s.Db.ChangeTracker.Entries<InventoryMovementRecord>());
    }

    private static Task<OrderStockState> StateAsync(Host host, OrderKey order) => host.RunAsync(async s =>
    {
        await s.LockAsync(order);
        return await s.Stock.GetStateAsync(order.Id, default);
    });

    private async Task<Guid> NewProductAsync(int? onHand, Guid? shop = null) => (await NewProductsInAsync(shop ?? fixture.Shop, onHand))[0];

    private Task<Guid[]> NewProductsAsync(params int?[] onHand) => NewProductsInAsync(fixture.Shop, onHand);

    /// <summary>Products in ascending order of their ids, with opening stock; null is a product without inventory.</summary>
    private async Task<Guid[]> NewProductsInAsync(Guid shop, params int?[] onHand)
    {
        var ids = onHand.Select(_ => Guid.NewGuid()).Order().ToArray();
        await using var db = fixture.Database.CreateContext();
        var category = await db.ProductCategories.Select(row => row.Id).FirstAsync();
        foreach (var id in ids)
            db.Products.Add(new ProductRecord
            {
                Id = id, PoojaShopId = shop, CategoryId = category, Name = "Diya", Sku = $"SKU-{id:N}", Price = 100m, Currency = "INR", IsActive = true, IsAvailable = true,
                ApprovalStatus = ProductApprovalStatus.Approved, CreatedAtUtc = Opened, UpdatedAtUtc = Opened
            });
        await db.SaveChangesAsync();
        foreach (var (id, quantity) in ids.Zip(onHand))
        {
            if (quantity is not { } units) continue;
            db.InventoryItems.Add(new InventoryItemRecord { ProductId = id, OnHandQuantity = units, Unit = InventoryUnit.Piece, LastMovementNumber = 1, CreatedAtUtc = Opened, UpdatedAtUtc = Opened });
            db.InventoryMovements.Add(new InventoryMovementRecord
            {
                Id = Guid.NewGuid(), ProductId = id, ShopId = shop, MovementNumber = 1, Type = InventoryMovementType.OpeningStock, OnHandDelta = units, OnHandAfter = units,
                ActorType = InventoryActorType.Admin, ActorUserId = Guid.NewGuid(), RequestKey = "client:opening", RequestLine = 1, RequestFingerprint = "f", CorrelationId = "seed", OccurredAtUtc = Opened
            });
        }
        await db.SaveChangesAsync();
        return ids;
    }

    private async Task<(OrderKey Order, OrderStockLine[] Lines)> NewOrderAsync(params (Guid Product, int Quantity)[] items)
    {
        var order = new OrderKey(Guid.NewGuid(), fixture.Shop);
        var lines = items.Select(item => new OrderStockLine(Guid.NewGuid(), item.Product, item.Quantity)).ToArray();
        await using var db = fixture.Database.CreateContext();
        db.Orders.Add(new OrderRecord
        {
            Id = order.Id, OrderNumber = $"OI-{order.Id:N}"[..32], CustomerId = fixture.Customer, ShopId = order.Shop, Status = OrderStatus.Pending, Subtotal = 1, TotalAmount = 1,
            Currency = "INR", CreatedAtUtc = Opened, UpdatedAtUtc = Opened, Version = 1
        });
        db.OrderItems.AddRange(lines.Select(line => new OrderItemRecord
        {
            Id = line.OrderItemId, OrderId = order.Id, ProductId = line.ProductId, ProductNameSnapshot = "Diya", SkuSnapshot = "SKU", Quantity = line.Quantity, UnitPrice = 1, LineTotal = line.Quantity
        }));
        await db.SaveChangesAsync();
        return (order, lines);
    }

    /// <summary>A movement of an order with a request key of its own, as no service writes it.</summary>
    private static string Movement(OrderKey order, OrderStockLine line, string type)
    {
        var (q, number) = (line.Quantity, Random.Shared.Next(1000, int.MaxValue));
        var (onHand, reserved) = type switch { "Reserved" => (0, q), "Released" => (0, -q), _ => (-q, -q) };
        return "INSERT INTO `inventory_movements` (`Id`, `ProductId`, `MovementNumber`, `ShopId`, `Type`, `OnHandBefore`, `OnHandDelta`, `OnHandAfter`, `ReservedDelta`, `ReservedAfter`, `ActorType`, `RequestKey`, `RequestLine`, `RequestFingerprint`, `CorrelationId`, `OccurredAtUtc`, `OrderId`, `OrderQuantity`) " +
            $"VALUES ('{Guid.NewGuid()}', '{line.ProductId}', {number}, '{order.Shop}', '{type}', 10, {onHand}, {10 + onHand}, {reserved}, 0, 'System', 'raw:{number}', 1, 'f', 'raw', UTC_TIMESTAMP(6), '{order.Id}', {q})";
    }

    private static string Receipt(Guid shop, Guid product, int number, int before, int delta, int reservedAfter, string key) =>
        "INSERT INTO `inventory_movements` (`Id`, `ProductId`, `MovementNumber`, `ShopId`, `Type`, `OnHandBefore`, `OnHandDelta`, `OnHandAfter`, `ReservedDelta`, `ReservedAfter`, `ActorType`, `RequestKey`, `RequestLine`, `RequestFingerprint`, `CorrelationId`, `OccurredAtUtc`) " +
        $"VALUES ('{Guid.NewGuid()}', '{product}', {number}, '{shop}', 'Receipt', {before}, {delta}, {before + delta}, 0, {reservedAfter}, 'System', '{key}', 1, 'f', 'raw', UTC_TIMESTAMP(6))";

    /// <summary>Removes the deliberately contradictory rows of one test, as root.</summary>
    private async Task ForgetAsync(OrderKey order, Guid[] products)
    {
        var list = string.Join(", ", products.Select(product => $"'{product}'"));
        await SqlAsync($"DELETE FROM `inventory_movements` WHERE `ProductId` IN ({list})");
        await SqlAsync($"DELETE FROM `inventory_reservations` WHERE `OrderId` = '{order.Id}'");
        await SqlAsync($"DELETE FROM `inventory_items` WHERE `ProductId` IN ({list})");
    }

    private async Task SqlAsync(string sql)
    {
        await using var connection = await fixture.Database.OpenAsync();
        await ReservationWorld.RunAsync(connection, sql);
    }

    private async Task<string> ScalarAsync(string sql)
    {
        await using var connection = await fixture.Database.OpenAsync();
        return await ShopMigrationKit.ScalarAsync(connection, sql);
    }

    private async Task<InventoryItemRecord> ItemAsync(Guid product)
    {
        await using var db = fixture.Database.CreateContext();
        return await db.InventoryItems.AsNoTracking().SingleAsync(row => row.ProductId == product);
    }

    private async Task<(int Reserved, int Number)> ReservedAndNumberAsync(Guid product)
    {
        var item = await ItemAsync(product);
        return (item.ReservedQuantity, item.LastMovementNumber);
    }

    private async Task<List<InventoryMovementRecord>> MovementsAsync(Guid order)
    {
        await using var db = fixture.Database.CreateContext();
        return await db.InventoryMovements.AsNoTracking().Where(row => row.OrderId == order).OrderBy(row => row.MovementNumber).ToListAsync();
    }

    private async Task<List<InventoryReservationRecord>> ReservationsAsync(Guid order)
    {
        await using var db = fixture.Database.CreateContext();
        return await db.InventoryReservations.AsNoTracking().Where(row => row.OrderId == order).ToListAsync();
    }

    private async Task<string> ReservationRowsAsync(Guid order) =>
        string.Join('\n', (await ReservationsAsync(order)).OrderBy(row => row.ProductId)
            .Select(row => string.Create(CultureInfo.InvariantCulture, $"{row.OrderItemId} {row.ProductId} {row.Quantity} {row.CreatedAtUtc:O}")));

    /// <summary>Every stored value of balances, ledger and reservations of these products.</summary>
    private async Task<string> SnapshotAsync(Guid[] products)
    {
        await using var connection = await fixture.Database.OpenAsync();
        var list = string.Join(", ", products.Select(product => $"'{product}'"));
        var rows = new List<string>();
        foreach (var (table, key) in new[] { ("inventory_items", "ProductId"), ("inventory_movements", "Id"), ("inventory_reservations", "OrderItemId") })
            rows.AddRange((await ShopMigrationKit.RowsAsync(connection, $"SELECT * FROM `{table}` WHERE `ProductId` IN ({list}) ORDER BY `{key}`")).Select(row => $"{table}: {string.Join('|', row)}"));
        return string.Join('\n', rows);
    }

    private Task AssertReconciledAsync() => StockReconciliation.AssertAsync(fixture.Database);

    /// <summary>Returns when MySQL reports that a transaction of this database waits for a row of the table.</summary>
    private async Task WaitForLockWaitAsync(string table)
    {
        await using var connection = await fixture.Database.OpenAsync();
        for (var watch = Stopwatch.StartNew(); watch.Elapsed < TimeSpan.FromSeconds(20); await Task.Delay(20))
            if (await ShopMigrationKit.ScalarAsync(connection, $"SELECT COUNT(*) FROM performance_schema.data_locks WHERE `OBJECT_SCHEMA` = DATABASE() AND `OBJECT_NAME` = '{table}' AND `LOCK_STATUS` = 'WAITING'") != "0") return;
        throw new TimeoutException($"Nothing waited for a row of {table}.");
    }

    /// <summary>Holds one transaction at a point until the test lets it go on.</summary>
    private sealed class Gate
    {
        private readonly TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource open = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Reached => reached.Task.WaitAsync(TimeSpan.FromSeconds(30));
        public void Open() => open.TrySetResult();
        public Task HoldAsync()
        {
            reached.TrySetResult();
            return open.Task.WaitAsync(TimeSpan.FromSeconds(60));
        }
    }

    /// <summary>The services of one dependency-injection scope.</summary>
    private sealed record Session(DharmaDbContext Db, IOrderActionStore Orders, IOrderInventory Stock, IOrderInventoryStore Store, TransactionLockRegistry Registry)
    {
        /// <summary>As an order action does: the shop (shared), then the order.</summary>
        public async Task LockAsync(OrderKey order)
        {
            Assert.NotNull(await Orders.LockShopAsync(order.Shop, default));
            Assert.NotNull(await Orders.LockOrderAsync(order.Id, default));
        }
    }

    /// <summary>The real services without an API. It records locking statements and the events of transactions. Nothing is repeated.</summary>
    private sealed class Host : IAsyncDisposable, ILogger<OrderInventoryService>
    {
        // Long enough that a busy test machine does not look like a lost race.
        private static readonly TransactionSettings Settings = new(IsolationLevel.ReadCommitted, LockWaitSeconds: 30);
        private readonly ServiceProvider provider;

        public Host(MigrationDatabase database, string? connection = null)
        {
            var connectionString = new MySqlConnectionStringBuilder(connection ?? database.ConnectionString) { ApplicationName = Guid.NewGuid().ToString("N") }.ConnectionString;
            var version = ServerVersion.AutoDetect(connectionString);
            provider = new ServiceCollection()
                .AddSingleton(TimeProvider.System)
                .AddLogging()
                .AddSingleton<ILogger<OrderInventoryService>>(this)
                .AddDbContext<DharmaDbContext>(options => options.UseMySql(connectionString, version).AddInterceptors(new Statements(this), new Transactions(this), new Saves(this)))
                .AddScoped<ITransactionBoundary, EfTransactionBoundary>()
                .AddScoped<TransactionLockRegistry>()
                .AddScoped<IOrderActionStore, EfOrderActionStore>()
                .AddScoped<IOrderInventoryStore, EfOrderInventoryStore>()
                .AddScoped<IOrderInventory, OrderInventoryService>()
                .AddScoped<IInventoryStore, EfInventoryStore>()
                .AddScoped<IProductAdminStore, EfProductAdminStore>()
                .AddScoped<IAdminAuditTrail, EfAdminAuditTrail>()
                .AddScoped<InventoryTransactionRunner>()
                .AddScoped<IInventoryAdministrationService, InventoryAdministrationService>()
                .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        }

        public ConcurrentQueue<(string Table, string Id)> Locks { get; } = new();
        public Guid[] InventoryLocks => Locks.Where(entry => entry.Table == "inventory_items").Select(entry => Guid.Parse(entry.Id)).ToArray();
        public ConcurrentQueue<string> Events { get; } = new();
        public ConcurrentQueue<string> Errors { get; } = new();
        public Func<Task>? AfterFirstInventoryLock { get; set; }
        /// <summary>The connection reports an error "before" or "after" MySQL has really committed.</summary>
        public string? CommitFails { get; set; }

        public async Task InScopeAsync(Func<Session, Task> action)
        {
            await using var scope = provider.CreateAsyncScope();
            await action(SessionOf(scope.ServiceProvider));
        }

        /// <summary>One transaction in a scope of its own, with the real boundary, once.</summary>
        public async Task<T> RunAsync<T>(Func<Session, Task<T>> action)
        {
            await using var scope = provider.CreateAsyncScope();
            var session = SessionOf(scope.ServiceProvider);
            T? result = default;
            await scope.ServiceProvider.GetRequiredService<ITransactionBoundary>().ExecuteAsync(async _ => result = await action(session), Settings);
            return result!;
        }

        public Task<ReserveResult> ReserveAsync(OrderKey order, OrderStockLine[] lines) => RunAsync(async s =>
        {
            await s.LockAsync(order);
            return await s.Stock.ReserveAsync(order.Context(SystemActor), lines, default);
        });

        public Task<SettleResult> ReleaseAsync(OrderKey order) => RunAsync(async s =>
        {
            await s.LockAsync(order);
            return await SettleAsync(s, order, dispatch: false);
        });

        public Task<SettleResult> DispatchAsync(OrderKey order) => RunAsync(async s =>
        {
            await s.LockAsync(order);
            return await SettleAsync(s, order, dispatch: true);
        });

        /// <summary>A staff operation. By default too little stock is an acceptable answer.</summary>
        public async Task StaffAsync(Func<IInventoryAdministrationService, Task> operation, bool tolerate = true)
        {
            await using var scope = provider.CreateAsyncScope();
            try { await operation(scope.ServiceProvider.GetRequiredService<IInventoryAdministrationService>()); }
            catch (CatalogAdminException refusal) when (tolerate && refusal.Code == "quantity_exceeds_stock") { }
        }

        public async ValueTask DisposeAsync()
        {
            await using (var scope = provider.CreateAsyncScope())
                await MySqlConnection.ClearPoolAsync((MySqlConnection)scope.ServiceProvider.GetRequiredService<DharmaDbContext>().Database.GetDbConnection());
            await provider.DisposeAsync();
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Error) Errors.Enqueue(formatter(state, exception));
        }

        private static Session SessionOf(IServiceProvider services) => new(services.GetRequiredService<DharmaDbContext>(), services.GetRequiredService<IOrderActionStore>(),
            services.GetRequiredService<IOrderInventory>(), services.GetRequiredService<IOrderInventoryStore>(), services.GetRequiredService<TransactionLockRegistry>());

        private sealed class Statements(Host host) : DbCommandInterceptor
        {
            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
            {
                if (TableOf(command) is { } table) host.Locks.Enqueue((table, command.Parameters[0].Value!.ToString()!));
                return ValueTask.FromResult(result);
            }

            public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
            {
                if (TableOf(command) == "inventory_items" && host.AfterFirstInventoryLock is { } act)
                {
                    host.AfterFirstInventoryLock = null;
                    await act();
                }
                return result;
            }

            private static readonly string[] LockedTables = ["pooja_shops", "orders", "inventory_items"];

            private static string? TableOf(DbCommand command) =>
                !command.CommandText.Contains(" FOR UPDATE", StringComparison.Ordinal) && !command.CommandText.Contains(" FOR SHARE", StringComparison.Ordinal) ? null
                : LockedTables.Single(table => command.CommandText.Contains($"FROM `{table}`", StringComparison.Ordinal));
        }

        private sealed class Transactions(Host host) : DbTransactionInterceptor
        {
            public override ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
            {
                host.Events.Enqueue("began");
                return ValueTask.FromResult(result);
            }

            public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
                host.CommitFails == "before" ? throw new IOException("The connection was lost.") : ValueTask.FromResult(result);

            public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
            {
                host.Events.Enqueue("committed");
                return host.CommitFails == "after" ? throw new IOException("The answer was lost.") : Task.CompletedTask;
            }

            public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
            {
                host.Events.Enqueue("rolled back");
                return Task.CompletedTask;
            }
        }

        private sealed class Saves(Host host) : SaveChangesInterceptor
        {
            public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            {
                host.Events.Enqueue("saved");
                return ValueTask.FromResult(result);
            }
        }
    }
}
