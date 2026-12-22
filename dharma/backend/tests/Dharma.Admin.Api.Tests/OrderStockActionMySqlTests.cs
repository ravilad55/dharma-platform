using System.Diagnostics;
using System.Text.Json;
using Dharma.Infrastructure.Persistence;
using Dharma.Order.Application;
using Dharma.Order.Domain;
using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Xunit.Abstractions;
using Host = Dharma.Admin.Api.Tests.OrderActionMySqlTests.Host;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Phase 6 stage B, step B3 (28-stage-b-reservation-design.md §7.3, §8): what confirming, cancelling, dispatching and a late confirmation do
/// with the reserved stock, through the real services and stores on the isolated MySQL server. In the races one transaction is stopped
/// just before its commit until MySQL reports that the other waits; nothing depends on a guessed time.
/// </summary>
public sealed class OrderStockActionMySqlTests(OrderActionFixture fixture, ITestOutputHelper output) : IClassFixture<OrderActionFixture>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
    private static readonly OrderCancellationInput OutOfStock = new("out_of_stock", null);
    private static readonly string[] ActionNames = ["confirm", "cancel", "customer", "dispatch"];
    private static readonly AuditActor Admin = new(Guid.NewGuid(), Guid.NewGuid(), "admin-corr");
    private static OrderActionAccess AsAdmin => OrderActionAccess.Administrator(Admin);
    private OrderActionAccess AsOwner => OrderActionAccess.ShopOwner(new AuditActor(fixture.Owner, Guid.NewGuid(), "owner-corr"), fixture.Shop);
    private OrderActionAccess AsCustomer => OrderActionAccess.Customer(new AuditActor(fixture.Customer, Guid.NewGuid(), "customer-corr"));

    // ---------------------------------------------------------------- confirmation

    [Fact]
    public async Task Confirming_KeepsTheReservation_AndRemovesTheDeadline()
    {
        var order = await NewOrderAsync();
        await using var host = new Host(fixture.Database);
        var stock = await StockAsync(order);

        var confirmed = await host.RunAsync(s => s.ConfirmAsync(AsOwner, order.Id, "o1", "k-1"));

        Assert.Equal((OrderStatus.Confirmed, "o2"), (confirmed.Status, confirmed.Version));
        await AssertOrderAsync(order, OrderStatus.Confirmed, 2);
        // Not reserved again, not released, not even locked: whoever holds the order is the only one who could settle it.
        Assert.Equal(stock, await StockAsync(order));
        Assert.DoesNotContain(host.Statements, sql => sql.Contains("`inventory_items`", StringComparison.Ordinal));
        Assert.Equal(["confirm:Partner:2"], await ActionsAsync(order));
        Assert.Equal(["order.confirm:Succeeded:"], await AuditsAsync(order));
        await AssertReconciledAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutAReservation_AnOrderIsNotConfirmed(bool withDeadline)
    {
        // Without a deadline: an order from before reservations existed.
        var order = await NewOrderAsync(held: false);
        if (withDeadline) await SqlAsync($"UPDATE `orders` SET `ReservationExpiresAtUtc` = '2099-01-01' WHERE `Id` = '{order.Id}'");
        await using var host = new Host(fixture.Database);
        foreach (var access in new[] { AsOwner, AsAdmin })
            Assert.Equal("reservation_missing 409", await host.TryAsync(s => s.ConfirmAsync(access, order.Id, "o1", "k-1")));
        await AssertOrderAsync(order, OrderStatus.Pending, 1, hasDeadline: withDeadline);
        Assert.Empty(await ActionsAsync(order));
        Assert.Equal(["order.confirm:Denied:reservation_missing", "order.confirm:Denied:reservation_missing"], await AuditsAsync(order));
    }

    [Fact]
    public async Task ARefusedConfirmation_LeavesTheStockReserved()
    {
        var order = await NewOrderAsync();
        var inactive = await NewOrderAsync(shop: fixture.InactiveShop);
        await using var host = new Host(fixture.Database);
        var (stock, inactiveStock) = (await StockAsync(order), await StockAsync(inactive));

        Assert.Equal("version_mismatch 412", await host.TryAsync(s => s.ConfirmAsync(AsOwner, order.Id, "o2", "k-1")));
        Assert.Equal("shop_inactive 409", await host.TryAsync(s => s.ConfirmAsync(AsAdmin, inactive.Id, "o1", "k-1")));

        await AssertOrderAsync(order, OrderStatus.Pending, 1, hasDeadline: true);
        await AssertOrderAsync(inactive, OrderStatus.Pending, 1, hasDeadline: true);
        Assert.Equal((stock, inactiveStock), (await StockAsync(order), await StockAsync(inactive)));
    }

    [Fact]
    public async Task ContradictoryStockRecords_StopTheAction_AsAnUnexpectedError()
    {
        var order = await NewOrderAsync();
        await using var host = new Host(fixture.Database);
        // Only one of the two lines is released: no service does that.
        await using (var db = fixture.Database.CreateContext())
        {
            db.InventoryMovements.Add(new InventoryMovementRecord
            {
                Id = Guid.NewGuid(), ProductId = order.Products[0], ShopId = fixture.Shop, MovementNumber = 99, Type = InventoryMovementType.Released, OnHandBefore = 10, OnHandAfter = 10, ReservedDelta = -2,
                ActorType = InventoryActorType.System, RequestKey = "raw", RequestLine = 1, RequestFingerprint = "f", CorrelationId = "raw", OccurredAtUtc = Now, OrderId = order.Id, OrderQuantity = 2
            });
            await db.SaveChangesAsync();
        }
        var stock = await StockAsync(order);
        await Assert.ThrowsAsync<OrderStockCorruptException>(() => host.RunAsync(s => s.ConfirmAsync(AsOwner, order.Id, "o1", "k-1")));
        await Assert.ThrowsAsync<OrderStockCorruptException>(() => host.RunAsync(s => s.CancelAsync(AsOwner, order.Id, OutOfStock, "o1", "k-2")));
        await AssertOrderAsync(order, OrderStatus.Pending, 1, hasDeadline: true);
        Assert.Equal(stock, await StockAsync(order));
        Assert.Equal(["order.confirm:Failed:unexpected_error", "order.cancel:Failed:unexpected_error"], await AuditsAsync(order));
        // For the tests that compare the whole database.
        await SqlAsync($"DELETE FROM `inventory_movements` WHERE `RequestKey` = 'raw' AND `OrderId` = '{order.Id}'");
    }

    // ---------------------------------------------------------------- late confirmation

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public async Task TheDeadline_IsExact(int microsecondsAfter)
    {
        var order = await NewOrderAsync(deadline: Now);
        await using var host = new Host(fixture.Database, new FixedClock(Now.AddTicks(microsecondsAfter * 10)));
        var answer = await host.TryAsync(s => s.ConfirmAsync(AsOwner, order.Id, "o1", "k-1"));
        if (microsecondsAfter < 0)
        {
            Assert.StartsWith("{", answer, StringComparison.Ordinal);
            await AssertOrderAsync(order, OrderStatus.Confirmed, 2);
            await AssertStockAsync(order, onHand: 10, reserved: true);
        }
        else
        {
            Assert.Equal("order_expired 409", answer);
            await AssertExpiredOnceAsync(order);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALateConfirmation_ExpiresTheOrderOnce_AndEveryLaterOneGetsTheSameAnswer(bool shopIsActive)
    {
        // If the shop is inactive too, the deadline counts.
        var shop = shopIsActive ? fixture.Shop : fixture.InactiveShop;
        var order = await NewOrderAsync(shop: shop, deadline: Now);
        var access = OrderActionAccess.ShopOwner(new AuditActor(fixture.Owner, Guid.NewGuid(), "owner-corr"), shop);
        await using var host = new Host(fixture.Database, new FixedClock(Now.AddMinutes(5)));

        // A page from before: its version is wrong, but the useful answer is that the order has expired.
        Assert.Equal("order_expired 409", await host.TryAsync(s => s.ConfirmAsync(access, order.Id, "o7", "k-1")));
        await AssertExpiredOnceAsync(order, audits: 1);
        Assert.Equal("order_expired 409", await host.TryAsync(s => s.ConfirmAsync(access, order.Id, "o7", "k-1")));
        Assert.Equal("order_expired 409", await host.TryAsync(s => s.ConfirmAsync(AsAdmin, order.Id, "o2", "k-2")));
        await AssertExpiredOnceAsync(order, audits: 3);

        // A cancellation finds it cancelled already.
        var cancelled = await host.RunAsync(s => s.CancelByCustomerAsync(AsCustomer, order.Id, "k-3"));
        Assert.Equal((false, OrderStatus.Cancelled, "o2"), (cancelled.Changed, cancelled.Status, cancelled.Version));
        await AssertReconciledAsync();
    }

    /// <summary>The refusal is given after the commit; raised inside the transaction it would have undone the release.</summary>
    [Fact]
    public async Task ALateConfirmation_IsAnsweredOnlyAfterTheCommit()
    {
        var order = await NewOrderAsync(deadline: Now);
        await using var host = new Host(fixture.Database, new FixedClock(Now));
        Task<string>? answer = null;
        var atCommit = string.Empty;
        host.Committing = async _ =>
        {
            Assert.False(answer!.IsCompleted);
            atCommit = $"{(await OrderAsync(order)).Status} {(await AuditsAsync(order)).Count}";
        };
        var afterCommit = string.Empty;
        host.Committed = () =>
        {
            host.Committed = null;
            using var db = fixture.Database.CreateContext();
            afterCommit = $"{db.Orders.AsNoTracking().Single(row => row.Id == order.Id).Status} {db.AdminAuditEvents.Count(row => row.TargetId == order.Id.ToString())}";
        };
        var start = new TaskCompletionSource();
        answer = Task.Run(async () => { await start.Task; return await host.TryAsync(s => s.ConfirmAsync(AsOwner, order.Id, "o1", "k-1")); });
        start.SetResult();
        Assert.Equal("order_expired 409", await answer);
        Assert.Equal(("Pending 0", "Cancelled 0"), (atCommit, afterCommit));
        await AssertExpiredOnceAsync(order);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALateConfirmationWithAnUnconfirmedCommit_ExpiresOnce(bool saved)
    {
        var order = await NewOrderAsync(deadline: Now);
        await using var host = new Host(fixture.Database, new FixedClock(Now));
        LoseOneCommit(host, saved);
        Assert.Equal("order_expired 409", await host.TryAsync(s => s.ConfirmAsync(AsOwner, order.Id, "o1", "k-1")));
        Assert.IsType<CommitOutcomeUnknownException>(Assert.Single(host.Repeated));
        await AssertExpiredOnceAsync(order);
    }

    [Fact]
    public async Task ALateConfirmationWhoseOutcomeStaysUnknown_SaysSo_AndTheRepetitionFindsTheExpiry()
    {
        var order = await NewOrderAsync(deadline: Now);
        await using var host = new Host(fixture.Database, new FixedClock(Now));
        host.Committed = () => { host.Committed = null; host.ConnectionsFail = true; throw new IOException("The confirmation was lost."); };
        Assert.Equal("order_outcome_unknown 503", await host.TryAsync(s => s.ConfirmAsync(AsOwner, order.Id, "o1", "k-1")));
        host.ConnectionsFail = false;
        Assert.Empty(await AuditsAsync(order));
        Assert.Equal("order_expired 409", await host.TryAsync(s => s.ConfirmAsync(AsOwner, order.Id, "o1", "k-1")));
        await AssertExpiredOnceAsync(order);
    }

    [Fact]
    public async Task ManyLateConfirmationsAtOnce_ExpireOnce()
    {
        var order = await NewOrderAsync(deadline: Now);
        await using var host = new Host(fixture.Database, new FixedClock(Now));
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => host.TryAsync(s => s.ConfirmAsync(AsOwner, order.Id, "o1", $"k-{i}")))));
        Assert.All(answers, answer => Assert.Equal("order_expired 409", answer));
        await AssertExpiredOnceAsync(order, audits: 8);
        await AssertReconciledAsync();
    }

    // ---------------------------------------------------------------- the customer's cancellation

    [Fact]
    public async Task TheCustomersCancellation_ReleasesTheStock_Once_WithoutAnAudit()
    {
        var order = await NewOrderAsync();
        await using var host = new Host(fixture.Database);
        var first = await host.RunAsync(s => s.CancelByCustomerAsync(AsCustomer, order.Id, "k-1"));
        Assert.Equal((true, "o2"), (first.Changed, first.Version));
        Assert.Equal(first, await host.RunAsync(s => s.CancelByCustomerAsync(AsCustomer, order.Id, "k-1")));
        Assert.False((await host.RunAsync(s => s.CancelByCustomerAsync(AsCustomer, order.Id, "k-2"))).Changed);

        await AssertOrderAsync(order, OrderStatus.Cancelled, 2);
        await AssertStockAsync(order, onHand: 10, reserved: false);
        await AssertSettledAsync(order, InventoryMovementType.Released, InventoryActorType.Customer, fixture.Customer, "order_cancelled");
        Assert.Equal("Pending:Cancelled:customer:customer_request", (await HistoryAsync(order))[^1]);
        Assert.Equal(["cancel:Customer:2", "cancel:Customer:2"], await ActionsAsync(order));
        Assert.Empty(await AuditsAsync(order));
        await AssertReconciledAsync();
    }

    [Fact]
    public async Task RefusedCustomerCancellations_LeaveTheStockReserved()
    {
        var pending = await NewOrderAsync();
        var confirmed = await NewOrderAsync(status: OrderStatus.Confirmed, version: 2);
        await using var host = new Host(fixture.Database);
        var stranger = OrderActionAccess.Customer(new AuditActor(fixture.OtherCustomer, Guid.NewGuid(), "x"));
        Assert.Equal("order_not_found 404", await host.TryAsync(s => s.CancelByCustomerAsync(stranger, pending.Id, "k-1")));
        Assert.Equal("order_state_conflict 409", await host.TryAsync(s => s.CancelByCustomerAsync(AsCustomer, confirmed.Id, "k-1")));
        await AssertOrderAsync(pending, OrderStatus.Pending, 1, hasDeadline: true);
        await AssertOrderAsync(confirmed, OrderStatus.Confirmed, 2);
        await AssertStockAsync(pending, onHand: 10, reserved: true);
        await AssertStockAsync(confirmed, onHand: 10, reserved: true);
    }

    /// <summary>Allowed as long as nobody has closed the order: the result is the same.</summary>
    [Fact]
    public async Task TheCustomer_MayCancelAfterTheDeadline_AndThatIsNotAnExpiry()
    {
        var order = await NewOrderAsync(deadline: Now);
        await using var host = new Host(fixture.Database, new FixedClock(Now.AddHours(1)));
        Assert.True((await host.RunAsync(s => s.CancelByCustomerAsync(AsCustomer, order.Id, "k-1"))).Changed);
        await AssertSettledAsync(order, InventoryMovementType.Released, InventoryActorType.Customer, fixture.Customer, "order_cancelled");
        Assert.Equal("version_mismatch 412", await host.TryAsync(s => s.ConfirmAsync(AsOwner, order.Id, "o1", "k-2")));
        Assert.Equal("order_state_conflict 409", await host.TryAsync(s => s.ConfirmAsync(AsOwner, order.Id, "o2", "k-3")));
    }

    [Fact]
    public async Task SimultaneousCancellations_ReleaseOnce()
    {
        var same = await NewOrderAsync();
        var different = await NewOrderAsync();
        await using var host = new Host(fixture.Database);
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => host.TryAsync(s => s.CancelByCustomerAsync(AsCustomer, same.Id, "k-1")))));
        Assert.StartsWith("{", Assert.Single(answers.Distinct()), StringComparison.Ordinal);
        // The customer and the shop at once, each with keys of their own.
        var mixed = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => host.RunAsync(s => i % 2 == 0
            ? s.CancelByCustomerAsync(AsCustomer, different.Id, $"k-{i}") : s.CancelAsync(AsOwner, different.Id, OutOfStock, "o1", $"k-{i}")))));
        Assert.Single(mixed, answer => answer.Changed);
        foreach (var order in new[] { same, different })
        {
            await AssertOrderAsync(order, OrderStatus.Cancelled, 2);
            await AssertStockAsync(order, onHand: 10, reserved: false);
            Assert.Equal(2, (await HistoryAsync(order)).Count);
        }
        await AssertReconciledAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConfirmationAgainstTheCustomersCancellation_TheFirstWins(bool confirmFirst)
    {
        var order = await NewOrderAsync();
        Func<IOrderActionService, Task<OrderActionDto>> confirm = s => s.ConfirmAsync(AsOwner, order.Id, "o1", "k-1"), cancel = s => s.CancelByCustomerAsync(AsCustomer, order.Id, "k-1");
        var (first, second) = await RaceAsync(confirmFirst ? confirm : cancel, confirmFirst ? cancel : confirm);
        Assert.StartsWith("{", first, StringComparison.Ordinal);
        Assert.Equal(confirmFirst ? "order_state_conflict 409" : "version_mismatch 412", second);
        await AssertOrderAsync(order, confirmFirst ? OrderStatus.Confirmed : OrderStatus.Cancelled, 2);
        await AssertStockAsync(order, onHand: 10, reserved: confirmFirst);
        Assert.Equal(2, (await HistoryAsync(order)).Count);
    }

    // ---------------------------------------------------------------- staff cancellation

    [Theory]
    [InlineData(OrderStatus.Pending, true)]
    [InlineData(OrderStatus.Confirmed, false)]
    [InlineData(OrderStatus.Processing, true)]
    [InlineData(OrderStatus.ReadyForDelivery, false)]
    public async Task StaffCancel_BeforeDispatch_AndTheStockIsReleasedOnce(OrderStatus status, bool byAdministrator)
    {
        var version = (long)status;
        var order = await NewOrderAsync(status: status, version: version);
        await using var host = new Host(fixture.Database);
        var (access, input) = (byAdministrator ? AsAdmin : AsOwner, new OrderCancellationInput("other", "Flooded on 2026-12-18.\nNo stock left."));
        Assert.Equal("version_mismatch 412", await host.TryAsync(s => s.CancelAsync(access, order.Id, input, $"o{version + 1}", "k-1")));
        await AssertStockAsync(order, onHand: 10, reserved: true);

        var first = await host.RunAsync(s => s.CancelAsync(access, order.Id, input, $"o{version}", "k-1"));
        Assert.Equal(first, await host.RunAsync(s => s.CancelAsync(access, order.Id, input, $"o{version}", "k-1")));
        Assert.False((await host.RunAsync(s => s.CancelAsync(access, order.Id, input, $"o{version}", "k-2"))).Changed);

        await AssertOrderAsync(order, OrderStatus.Cancelled, version + 1);
        await AssertStockAsync(order, onHand: 10, reserved: false);
        await AssertSettledAsync(order, InventoryMovementType.Released, byAdministrator ? InventoryActorType.Admin : InventoryActorType.Partner, access.Actor.UserId, "order_cancelled");
        Assert.Equal($"{status}:Cancelled:{(byAdministrator ? "admin" : "partner")}:other", (await HistoryAsync(order))[^1]);
        await using var db = fixture.Database.CreateContext();
        Assert.Equal("Flooded on 2026-12-18.\nNo stock left.", (await db.OrderActionRequests.AsNoTracking().FirstAsync(row => row.OrderId == order.Id && row.StatusHistoryId != null)).Note);
        // One success, with the units released; nothing for the repetition and for the cancellation that changed nothing.
        Assert.Equal(["order.cancel:Denied:version_mismatch", "order.cancel:Succeeded:other"], await AuditsAsync(order));
        await AssertAuditedUnitsAsync(order, "order.cancel", lines: 2, units: 5);
        await AssertReconciledAsync();
    }

    [Theory]
    [InlineData(OrderStatus.Pending)]
    [InlineData(OrderStatus.ReadyForDelivery)]
    public async Task AnOrderFromBeforeReservations_IsCancelledWithoutStock(OrderStatus status)
    {
        await using var host = new Host(fixture.Database);
        var order = await NewOrderAsync(status: status, held: false);
        var stock = await StockAsync(order);
        Assert.True((await host.RunAsync(s => s.CancelAsync(AsOwner, order.Id, OutOfStock, "o1", "k-1"))).Changed);
        await AssertOrderAsync(order, OrderStatus.Cancelled, 2);
        Assert.Equal(stock, await StockAsync(order));
        await AssertAuditedUnitsAsync(order, "order.cancel", lines: 0, units: 0);
        Assert.DoesNotContain(host.Statements, sql => sql.Contains("`inventory_items`", StringComparison.Ordinal));

        var byCustomer = await NewOrderAsync(held: false);
        Assert.True((await host.RunAsync(s => s.CancelByCustomerAsync(AsCustomer, byCustomer.Id, "k-1"))).Changed);
        await AssertOrderAsync(byCustomer, OrderStatus.Cancelled, 2);
        Assert.Empty(await SettledAsync(byCustomer));
    }

    [Fact]
    public async Task AnotherOwner_CannotCancelOrDispatch()
    {
        var order = await NewOrderAsync(status: OrderStatus.ReadyForDelivery);
        await using var host = new Host(fixture.Database);
        var actor = new AuditActor(fixture.OtherOwner, Guid.NewGuid(), "x");
        foreach (var (access, code) in new[] { (OrderActionAccess.ShopOwner(actor, fixture.Shop), "shop_not_found 404"), (OrderActionAccess.ShopOwner(actor, fixture.OtherShop), "order_not_found 404") })
        {
            Assert.Equal(code, await host.TryAsync(s => s.CancelAsync(access, order.Id, OutOfStock, "o1", "k-1")));
            Assert.Equal(code, await host.TryAsync(s => s.DispatchAsync(access, order.Id, "o1", "k-1")));
        }
        await AssertOrderAsync(order, OrderStatus.ReadyForDelivery, 1);
        await AssertStockAsync(order, onHand: 10, reserved: true);
        Assert.Equal(4, (await AuditsAsync(order)).Count(audit => audit.EndsWith(":Denied:shop_not_owned", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task ANoteWithContactDetailsOrControlCharacters_IsRefused()
    {
        var order = await NewOrderAsync();
        await using var host = new Host(fixture.Database);
        foreach (var note in new[] { "Call 98765 43210", "+91-98765-43210", "mail ravi@example.com", "bell\u0007here", "escape\u001b[0m" })
        {
            var refusal = await Assert.ThrowsAsync<OrderActionException>(() => host.RunAsync(s => s.CancelAsync(AsOwner, order.Id, new OrderCancellationInput("out_of_stock", note), "o1", "k-1")));
            Assert.Equal(("order_invalid", 400, "note"), (refusal.Code, refusal.Status, Assert.Single(refusal.Errors!.Keys)));
            Assert.DoesNotContain(note, refusal.Errors!["note"][0], StringComparison.Ordinal);
        }
        await AssertOrderAsync(order, OrderStatus.Pending, 1, hasDeadline: true);
        Assert.Empty(await AuditsAsync(order));
    }

    // ---------------------------------------------------------------- dispatch

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Dispatching_TakesTheWholeOrderOffTheStock_Once(bool byAdministrator)
    {
        var order = await NewOrderAsync(status: OrderStatus.ReadyForDelivery, version: 4);
        await using var host = new Host(fixture.Database);
        var access = byAdministrator ? AsAdmin : AsOwner;
        Assert.Equal("version_mismatch 412", await host.TryAsync(s => s.DispatchAsync(access, order.Id, "o3", "k-1")));
        Assert.Equal("precondition_required 428", await host.TryAsync(s => s.DispatchAsync(access, order.Id, null, "k-1")));
        Assert.Equal("idempotency_key_invalid 400", await host.TryAsync(s => s.DispatchAsync(access, order.Id, "o4", null)));

        host.Statements.Clear();
        var first = await host.RunAsync(s => s.DispatchAsync(access, order.Id, "o4", "k-1"));
        Assert.Equal(("dispatch", OrderStatus.ReadyForDelivery, OrderStatus.OutForDelivery, true, "o5"), (first.Action, first.FromStatus, first.Status, first.Changed, first.Version));
        // Shop, order, then one inventory record after the other.
        Assert.Equal(["pooja_shops", "orders", "inventory_items", "inventory_items"], host.Statements.Where(IsLocking).Select(sql => sql.Split("FROM `")[1].Split('`')[0]));

        // The same request again, also after its version has become stale.
        Assert.Equal(first, await host.RunAsync(s => s.DispatchAsync(access, order.Id, "o4", "k-1")));
        // Another request, with the old version and with the current one: never a success (D3).
        Assert.Equal("order_state_conflict 409", await host.TryAsync(s => s.DispatchAsync(access, order.Id, "o4", "k-2")));
        Assert.Equal("order_state_conflict 409", await host.TryAsync(s => s.DispatchAsync(access, order.Id, "o5", "k-3")));
        Assert.Equal("order_state_conflict 409", await host.TryAsync(s => s.CancelAsync(access, order.Id, OutOfStock, "o5", "k-4")));

        await AssertOrderAsync(order, OrderStatus.OutForDelivery, 5);
        await AssertStockAsync(order, onHand: 10, reserved: false, taken: true);
        await AssertSettledAsync(order, InventoryMovementType.Dispatched, byAdministrator ? InventoryActorType.Admin : InventoryActorType.Partner, access.Actor.UserId, null);
        Assert.Equal([$"dispatch:{(byAdministrator ? "Admin" : "Partner")}:5"], await ActionsAsync(order));
        Assert.Equal($"ReadyForDelivery:OutForDelivery:{(byAdministrator ? "admin" : "partner")}:", (await HistoryAsync(order))[^1]);
        Assert.Equal(["order.dispatch:Denied:version_mismatch", "order.dispatch:Succeeded:", "order.dispatch:Denied:order_state_conflict", "order.dispatch:Denied:order_state_conflict",
            "order.cancel:Denied:order_state_conflict"], await AuditsAsync(order));
        await AssertAuditedUnitsAsync(order, "order.dispatch", lines: 2, units: 5);
        await AssertReconciledAsync();
    }

    [Fact]
    public async Task OnlyAReadyOrderWithReservedStock_IsDispatched()
    {
        await using var host = new Host(fixture.Database);
        foreach (var status in new[] { OrderStatus.Pending, OrderStatus.Confirmed, OrderStatus.Processing })
        {
            var order = await NewOrderAsync(status: status);
            Assert.Equal("order_state_conflict 409", await host.TryAsync(s => s.DispatchAsync(AsOwner, order.Id, "o1", "k-1")));
            await AssertOrderAsync(order, status, 1, hasDeadline: status == OrderStatus.Pending);
            await AssertStockAsync(order, onHand: 10, reserved: true);
        }
        foreach (var status in new[] { OrderStatus.OutForDelivery, OrderStatus.Delivered, OrderStatus.Cancelled })
        {
            var order = await NewOrderAsync(status: status, held: false);
            Assert.Equal("order_state_conflict 409", await host.TryAsync(s => s.DispatchAsync(AsOwner, order.Id, "o1", "k-1")));
        }
        var legacy = await NewOrderAsync(status: OrderStatus.ReadyForDelivery, held: false);
        Assert.Equal("reservation_missing 409", await host.TryAsync(s => s.DispatchAsync(AsOwner, legacy.Id, "o1", "k-1")));
        await AssertOrderAsync(legacy, OrderStatus.ReadyForDelivery, 1);
        Assert.Equal(["order.dispatch:Denied:reservation_missing"], await AuditsAsync(legacy));

        // A shop that was deactivated meanwhile still delivers what it has confirmed.
        var ofInactiveShop = await NewOrderAsync(shop: fixture.InactiveShop, status: OrderStatus.ReadyForDelivery);
        Assert.True((await host.RunAsync(s => s.DispatchAsync(AsAdmin, ofInactiveShop.Id, "o1", "k-1"))).Changed);
    }

    [Fact]
    public async Task SimultaneousDispatches_TakeTheStockOnce()
    {
        var same = await NewOrderAsync(status: OrderStatus.ReadyForDelivery);
        var different = await NewOrderAsync(status: OrderStatus.ReadyForDelivery);
        await using var host = new Host(fixture.Database);
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => host.TryAsync(s => s.DispatchAsync(AsOwner, same.Id, "o1", "k-1")))));
        Assert.StartsWith("{", Assert.Single(answers.Distinct()), StringComparison.Ordinal);
        var rivals = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => host.TryAsync(s => s.DispatchAsync(i % 2 == 0 ? AsOwner : AsAdmin, different.Id, "o1", $"k-{i}")))));
        Assert.Single(rivals, answer => answer.StartsWith('{'));
        Assert.Equal(7, rivals.Count(answer => answer == "order_state_conflict 409"));
        foreach (var order in new[] { same, different })
        {
            await AssertOrderAsync(order, OrderStatus.OutForDelivery, 2);
            await AssertStockAsync(order, onHand: 10, reserved: false, taken: true);
            Assert.Single(await ActionsAsync(order));
        }
        await AssertReconciledAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DispatchAgainstStaffCancellation_TheFirstWins(bool dispatchFirst)
    {
        var order = await NewOrderAsync(status: OrderStatus.ReadyForDelivery);
        Func<IOrderActionService, Task<OrderActionDto>> dispatch = s => s.DispatchAsync(AsOwner, order.Id, "o1", "k-1"), cancel = s => s.CancelAsync(AsAdmin, order.Id, OutOfStock, "o1", "k-1");
        var (first, second) = await RaceAsync(dispatchFirst ? dispatch : cancel, dispatchFirst ? cancel : dispatch);
        Assert.StartsWith("{", first, StringComparison.Ordinal);
        Assert.Equal("version_mismatch 412", second);
        await AssertOrderAsync(order, dispatchFirst ? OrderStatus.OutForDelivery : OrderStatus.Cancelled, 2);
        await AssertStockAsync(order, onHand: 10, reserved: false, taken: dispatchFirst);
        await using var host = new Host(fixture.Database);
        Assert.Equal("order_state_conflict 409", await host.TryAsync(s => dispatchFirst ? s.CancelAsync(AsAdmin, order.Id, OutOfStock, "o2", "k-2") : s.DispatchAsync(AsOwner, order.Id, "o2", "k-2")));
        await AssertReconciledAsync();
    }

    // ---------------------------------------------------------------- delivery: the order moves on, the stock does not (doc 28 §20.8)

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Delivering_ChangesTheOrderOnce_AndNeitherReadsNorChangesStock(bool byAdministrator)
    {
        await using var host = new Host(fixture.Database);
        var order = await NewDispatchedOrderAsync(host);
        var access = byAdministrator ? AsAdmin : AsOwner;
        Assert.Equal("version_mismatch 412", await host.TryAsync(s => s.DeliverAsync(access, order.Id, "o1", "k-1")));
        Assert.Equal("precondition_required 428", await host.TryAsync(s => s.DeliverAsync(access, order.Id, null, "k-1")));
        Assert.Equal("idempotency_key_invalid 400", await host.TryAsync(s => s.DeliverAsync(access, order.Id, "o2", null)));

        var (stock, before) = (await StockAsync(order), await OrderAsync(order));
        host.Statements.Clear();
        var first = await host.RunAsync(s => s.DeliverAsync(access, order.Id, "o2", "k-1"));
        Assert.Equal(("deliver", OrderStatus.OutForDelivery, OrderStatus.Delivered, true, "o3"), (first.Action, first.FromStatus, first.Status, first.Changed, first.Version));
        Assert.Equal(["pooja_shops", "orders"], host.Statements.Where(IsLocking).Select(sql => sql.Split("FROM `")[1].Split('`')[0]));
        Assert.DoesNotContain(host.Statements, sql => sql.Contains("inventory_", StringComparison.Ordinal));

        // The same request again, and another one by somebody who has not seen the change: no second delivery.
        Assert.Equal(first, await host.RunAsync(s => s.DeliverAsync(access, order.Id, "o2", "k-1")));
        var again = await host.RunAsync(s => s.DeliverAsync(access, order.Id, "o2", "k-2"));
        Assert.Equal((OrderStatus.Delivered, OrderStatus.Delivered, false, "o3"), (again.FromStatus, again.Status, again.Changed, again.Version));

        // Delivered is final, for staff and for the customer.
        Assert.Equal("order_state_conflict 409", await host.TryAsync(s => s.CancelAsync(access, order.Id, OutOfStock, "o3", "k-3")));
        Assert.Equal("order_state_conflict 409", await host.TryAsync(s => s.CancelByCustomerAsync(AsCustomer, order.Id, "k-3")));
        Assert.Equal("order_state_conflict 409", await host.TryAsync(s => s.DispatchAsync(access, order.Id, "o3", "k-3")));
        Assert.Equal("order_state_conflict 409", await host.TryAsync(s => s.MarkReadyAsync(access, order.Id, "o3", "k-3")));

        await AssertOrderAsync(order, OrderStatus.Delivered, 3);
        Assert.Equal(stock, await StockAsync(order));
        var after = await OrderAsync(order);
        Assert.Equal((before.Subtotal, before.TaxAmount, before.DiscountAmount, before.DeliveryFee, before.TotalAmount, before.Currency, before.CreatedAtUtc),
            (after.Subtotal, after.TaxAmount, after.DiscountAmount, after.DeliveryFee, after.TotalAmount, after.Currency, after.CreatedAtUtc));
        var (actor, role) = byAdministrator ? ("admin", "Admin") : ("partner", "Partner");
        Assert.Equal(["-:Pending:customer:", "ReadyForDelivery:OutForDelivery:partner:", $"OutForDelivery:Delivered:{actor}:"], await HistoryAsync(order));
        Assert.Equal(["dispatch:Partner:2", $"deliver:{role}:3", $"deliver:{role}:3"], await ActionsAsync(order));
        Assert.Equal(["order.dispatch:Succeeded:", "order.deliver:Denied:version_mismatch", "order.deliver:Succeeded:", "order.cancel:Denied:order_state_conflict",
            "order.dispatch:Denied:order_state_conflict", "order.ready:Denied:order_state_conflict"], await AuditsAsync(order));
        var audit = Assert.Single(await AuditRowsAsync(order), row => row.Action == "order.deliver" && row.Outcome == AdminAuditOutcome.Succeeded);
        Assert.Equal(access.Actor.UserId, audit.ActorUserId);
        using var changes = JsonDocument.Parse(audit.Changes!);
        Assert.Equal(("OutForDelivery", "2"), (changes.RootElement.GetProperty("before").GetProperty("status").GetString(), changes.RootElement.GetProperty("before").GetProperty("version").GetString()));
        Assert.Equal(("Delivered", "3"), (changes.RootElement.GetProperty("after").GetProperty("status").GetString(), changes.RootElement.GetProperty("after").GetProperty("version").GetString()));
        Assert.False(changes.RootElement.GetProperty("after").TryGetProperty("stockUnits", out _));
        await AssertReconciledAsync();
    }

    [Fact]
    public async Task OnlyADispatchedOrder_IsDelivered_AlsoInAnInactiveShop()
    {
        await using var host = new Host(fixture.Database);
        foreach (var status in new[] { OrderStatus.Pending, OrderStatus.Confirmed, OrderStatus.Processing, OrderStatus.ReadyForDelivery, OrderStatus.Cancelled })
        {
            var order = await NewOrderAsync(status: status, held: status != OrderStatus.Cancelled);
            var stock = await StockAsync(order);
            var refusal = await Assert.ThrowsAsync<OrderActionException>(() => host.RunAsync(s => s.DeliverAsync(AsOwner, order.Id, "o1", "k-1")));
            Assert.Equal(("order_state_conflict", 409, $"An order in status {status} cannot be marked delivered."), (refusal.Code, refusal.Status, refusal.Message));
            await AssertOrderAsync(order, status, 1, hasDeadline: status == OrderStatus.Pending);
            Assert.Equal(stock, await StockAsync(order));
            Assert.Empty(await ActionsAsync(order));
            Assert.Single(await HistoryAsync(order));
            Assert.Equal(["order.deliver:Denied:order_state_conflict"], await AuditsAsync(order));
        }
        var ofInactiveShop = await NewDispatchedOrderAsync(host, fixture.InactiveShop);
        Assert.True((await host.RunAsync(s => s.DeliverAsync(AsAdmin, ofInactiveShop.Id, "o2", "k-1"))).Changed);
    }

    [Fact]
    public async Task SimultaneousDeliveries_AreRecordedOnce()
    {
        await using var host = new Host(fixture.Database);
        var (same, different) = (await NewDispatchedOrderAsync(host), await NewDispatchedOrderAsync(host));
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => host.TryAsync(s => s.DeliverAsync(AsOwner, same.Id, "o2", "k-1")))));
        Assert.StartsWith("{", Assert.Single(answers.Distinct()), StringComparison.Ordinal);
        var rivals = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => host.RunAsync(s => s.DeliverAsync(i % 2 == 0 ? AsOwner : AsAdmin, different.Id, "o2", $"k-{i}")))));
        Assert.Single(rivals, answer => answer.Changed);
        Assert.All(rivals, answer => Assert.Equal((OrderStatus.Delivered, "o3"), (answer.Status, answer.Version)));
        foreach (var order in new[] { same, different })
        {
            await AssertOrderAsync(order, OrderStatus.Delivered, 3);
            await AssertStockAsync(order, onHand: 10, reserved: false, taken: true);
            Assert.Single(await HistoryAsync(order), row => row.StartsWith("OutForDelivery:Delivered", StringComparison.Ordinal));
            Assert.Single(await AuditsAsync(order), row => row == "order.deliver:Succeeded:");
        }
        Assert.Equal(2, (await ActionsAsync(same)).Count);
        await AssertReconciledAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADeliveryWithAnUnconfirmedCommit_IsRecordedOnce(bool saved)
    {
        await using var host = new Host(fixture.Database);
        var order = await NewDispatchedOrderAsync(host);
        LoseOneCommit(host, saved);
        var answer = await host.RunAsync(s => s.DeliverAsync(AsOwner, order.Id, "o2", "k-1"));
        Assert.Equal((true, "o3"), (answer.Changed, answer.Version));
        Assert.IsType<CommitOutcomeUnknownException>(Assert.Single(host.Repeated));
        await AssertOrderAsync(order, OrderStatus.Delivered, 3);
        Assert.Equal(3, (await HistoryAsync(order)).Count);
        Assert.Equal(2, (await ActionsAsync(order)).Count);
        Assert.Equal(["order.dispatch:Succeeded:", "order.deliver:Succeeded:"], await AuditsAsync(order));
    }

    // ---------------------------------------------------------------- uncertain commits, failures, permissions

    [Theory]
    [InlineData("dispatch", true)]
    [InlineData("dispatch", false)]
    [InlineData("cancel", true)]
    [InlineData("cancel", false)]
    [InlineData("customer", true)]
    [InlineData("customer", false)]
    public async Task AnUnconfirmedCommit_SettlesTheStockOnce(string action, bool saved)
    {
        var order = await NewOrderAsync(status: action == "customer" ? OrderStatus.Pending : OrderStatus.ReadyForDelivery);
        await using var host = new Host(fixture.Database);
        LoseOneCommit(host, saved);
        var answer = await host.RunAsync(s => ActAsync(s, action, order, "k-1"));
        Assert.Equal((true, "o2"), (answer.Changed, answer.Version));
        Assert.IsType<CommitOutcomeUnknownException>(Assert.Single(host.Repeated));
        await AssertStockAsync(order, onHand: 10, reserved: false, taken: action == "dispatch");
        Assert.Single(await ActionsAsync(order));
        Assert.Equal(2, (await HistoryAsync(order)).Count);
        Assert.Equal(action == "customer" ? 0 : 1, (await AuditsAsync(order)).Count);
    }

    [Fact]
    public async Task ADispatchWhoseAnswerWasLost_IsFoundWithTheOriginalKey()
    {
        var order = await NewOrderAsync(status: OrderStatus.ReadyForDelivery);
        await using var host = new Host(fixture.Database);
        host.Committed = () => { host.Committed = null; host.ConnectionsFail = true; throw new IOException("The confirmation was lost."); };
        Assert.Equal("order_outcome_unknown 503", await host.TryAsync(s => s.DispatchAsync(AsOwner, order.Id, "o1", "k-1")));
        host.ConnectionsFail = false;
        Assert.Equal("order_state_conflict 409", await host.TryAsync(s => s.DispatchAsync(AsOwner, order.Id, "o1", "k-other")));
        var answer = await host.RunAsync(s => s.DispatchAsync(AsOwner, order.Id, "o1", "k-1"));
        Assert.Equal((true, "o2"), (answer.Changed, answer.Version));
        await AssertStockAsync(order, onHand: 10, reserved: false, taken: true);
    }

    /// <summary>MySQL refuses the last ledger entry: nothing of the order, its history, the action, the other product and the success audit remains.</summary>
    [Theory]
    [InlineData("dispatch")]
    [InlineData("cancel")]
    public async Task ARefusedLedgerEntry_UndoesTheWholeAction(string action)
    {
        var order = await NewOrderAsync(status: OrderStatus.ReadyForDelivery);
        await using (var db = fixture.Database.CreateContext())
        {
            // The request key of the settlement is taken on the second product, as no service would do.
            var item = await db.InventoryItems.SingleAsync(row => row.ProductId == order.Products[1]);
            item.OnHandQuantity++;
            item.LastMovementNumber++;
            db.InventoryMovements.Add(new InventoryMovementRecord
            {
                Id = Guid.NewGuid(), ProductId = order.Products[1], ShopId = fixture.Shop, MovementNumber = item.LastMovementNumber, Type = InventoryMovementType.Receipt, OnHandBefore = 10, OnHandDelta = 1, OnHandAfter = 11,
                ReservedAfter = item.ReservedQuantity, ActorType = InventoryActorType.System, RequestKey = InventoryOrderRequest.SettleKey(order.Id), RequestLine = 1, RequestFingerprint = "f", CorrelationId = "raw", OccurredAtUtc = Now
            });
            await db.SaveChangesAsync();
        }
        var stock = await StockAsync(order);
        await using var host = new Host(fixture.Database);
        await Assert.ThrowsAsync<DuplicateKeyException>(() => host.RunAsync(s => ActAsync(s, action, order, "k-1")));
        await AssertOrderAsync(order, OrderStatus.ReadyForDelivery, 1);
        Assert.Equal(stock, await StockAsync(order));
        Assert.Empty(await ActionsAsync(order));
        Assert.Single(await HistoryAsync(order));
        Assert.Equal([$"order.{action}:Failed:unexpected_error"], await AuditsAsync(order));
        await AssertReconciledAsync();
    }

    /// <summary>Every action with the least privileges the application has.</summary>
    [Fact]
    public async Task TheRuntimeAccount_CanPerformEveryAction()
    {
        await using var root = await GrantsScript.OpenRootAsync(new MySqlConnectionStringBuilder(fixture.Database.ConnectionString) { Pooling = false }.ConnectionString);
        await GrantsScript.InstallAsync(root);
        await using var runtime = await ReservationMigrationMySqlTests.RuntimeUser.CreateAsync(root, fixture.Database);
        await runtime.GrantAsync();
        var (sent, cancelled, late) = (await NewOrderAsync(), await NewOrderAsync(), await NewOrderAsync(deadline: Now));
        await using (var host = new Host(fixture.Database, connection: runtime.ConnectionString))
        {
            await host.RunAsync(s => s.ConfirmAsync(AsOwner, sent.Id, "o1", "k-1"));
            await host.RunAsync(s => s.StartProcessingAsync(AsOwner, sent.Id, "o2", "k-1"));
            await host.RunAsync(s => s.MarkReadyAsync(AsOwner, sent.Id, "o3", "k-1"));
            await host.RunAsync(s => s.DispatchAsync(AsOwner, sent.Id, "o4", "k-1"));
            await host.RunAsync(s => s.DeliverAsync(AsOwner, sent.Id, "o5", "k-1"));
            await host.RunAsync(s => s.CancelByCustomerAsync(AsCustomer, cancelled.Id, "k-1"));
        }
        await using (var host = new Host(fixture.Database, new FixedClock(Now), runtime.ConnectionString))
            Assert.Equal("order_expired 409", await host.TryAsync(s => s.ConfirmAsync(AsOwner, late.Id, "o1", "k-1")));
        await AssertOrderAsync(sent, OrderStatus.Delivered, 6);
        await AssertExpiredOnceAsync(late);
        await AssertReconciledAsync();
    }

    /// <summary>Many orders for the same two products, every action at once, twice each. Whatever wins, everything agrees in the end.</summary>
    [Fact]
    public async Task AllActionsAtOnce_LeaveOrdersAndStockInAgreement()
    {
        var products = await NewProductsAsync(fixture.Shop);
        await SqlAsync($"UPDATE `inventory_items` SET `OnHandQuantity` = 200 WHERE `ProductId` IN ('{products[0]}', '{products[1]}')");
        await SqlAsync($"UPDATE `inventory_movements` SET `OnHandDelta` = 200, `OnHandAfter` = 200 WHERE `ProductId` IN ('{products[0]}', '{products[1]}')");
        var orders = new List<TestOrder>();
        for (var i = 0; i < 24; i++)
            orders.Add(await NewOrderAsync(status: i % 3 == 2 ? OrderStatus.ReadyForDelivery : OrderStatus.Pending, products: products, deadline: i % 3 == 1 ? Now.AddYears(-1) : null));
        await using var host = new Host(fixture.Database);
        var actions = orders.SelectMany(order => ActionNames.SelectMany(action => new[] { (order, action, key: "a"), (order, action, key: "b") }))
            .OrderBy(item => item.order.Id.ToString("N")[..4] + item.action[..2] + item.key, StringComparer.Ordinal).ToList();

        var answers = await Task.WhenAll(actions.Select(item => Task.Run(() => host.TryAsync(s => ActAsync(s, item.action, item.order, item.key)))));

        foreach (var group in answers.Select((answer, i) => $"{actions[i].action}: {(answer.StartsWith('{') ? JsonDocument.Parse(answer).RootElement.GetProperty("Changed").GetBoolean() ? "changed" : "no change" : answer)}").GroupBy(text => text).OrderBy(g => g.Key, StringComparer.Ordinal))
            output.WriteLine($"{group.Key} x{group.Count()}");
        foreach (var order in orders)
        {
            var row = await OrderAsync(order);
            Assert.Equal(2, row.Version);
            Assert.Equal(2, (await HistoryAsync(order)).Count);
        }
        Assert.DoesNotContain(answers, answer => answer.StartsWith("order_outcome_unknown", StringComparison.Ordinal));
        await AssertReconciledAsync();
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Two lines, 2 and 3 units, of two products with 10 on hand each, in ascending order of the products.</summary>
    private sealed record TestOrder(Guid Id, Guid Shop, Guid[] Products);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private Task<OrderActionDto> ActAsync(IOrderActionService service, string action, TestOrder order, string key) => action switch
    {
        "confirm" => service.ConfirmAsync(AsOwner, order.Id, "o1", key),
        "cancel" => service.CancelAsync(AsOwner, order.Id, OutOfStock, "o1", key),
        "customer" => service.CancelByCustomerAsync(AsCustomer, order.Id, key),
        _ => service.DispatchAsync(AsOwner, order.Id, "o1", key)
    };

    /// <summary>The connection is lost after MySQL has committed, or (killed) before it has received the commit.</summary>
    private void LoseOneCommit(Host host, bool saved)
    {
        if (saved) host.Committed = () => { host.Committed = null; throw new IOException("The confirmation was lost."); };
        else host.Committing = connection => SqlAsync($"KILL {((MySqlConnection)connection).ServerThread}");
    }

    /// <summary>The first action holds its locks just before the commit until the second one waits for them.</summary>
    private async Task<(string First, string Second)> RaceAsync(Func<IOrderActionService, Task<OrderActionDto>> first, Func<IOrderActionService, Task<OrderActionDto>> second)
    {
        await using var one = new Host(fixture.Database);
        await using var two = new Host(fixture.Database);
        Task<string>? waiting = null;
        one.Committing = async _ =>
        {
            waiting = Task.Run(() => two.TryAsync(second));
            await WaitForLockWaitAsync();
        };
        var answer = await one.TryAsync(first);
        return (answer, await waiting!);
    }

    private async Task WaitForLockWaitAsync()
    {
        await using var connection = await fixture.Database.OpenAsync();
        for (var watch = Stopwatch.StartNew(); watch.Elapsed < TimeSpan.FromSeconds(20); await Task.Delay(20))
            if (await ShopMigrationKit.ScalarAsync(connection, "SELECT COUNT(*) FROM performance_schema.data_locks WHERE `OBJECT_SCHEMA` = DATABASE() AND `OBJECT_NAME` = 'orders' AND `LOCK_STATUS` = 'WAITING'") != "0") return;
        throw new TimeoutException("Nothing waited for the order.");
    }

    private async Task<Guid[]> NewProductsAsync(Guid shop)
    {
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() }.Order().ToArray();
        await using var db = fixture.Database.CreateContext();
        var category = await db.ProductCategories.Select(row => row.Id).FirstAsync();
        var opened = EntityVersion.Truncate(DateTimeOffset.UtcNow.AddMinutes(-10));
        foreach (var id in ids)
            db.Products.Add(new ProductRecord
            {
                Id = id, PoojaShopId = shop, CategoryId = category, Name = "Diya", Sku = $"SKU-{id:N}", Price = 100m, Currency = "INR", IsActive = true, IsAvailable = true,
                ApprovalStatus = ProductApprovalStatus.Approved, CreatedAtUtc = opened, UpdatedAtUtc = opened
            });
        await db.SaveChangesAsync();
        foreach (var id in ids)
        {
            db.InventoryItems.Add(new InventoryItemRecord { ProductId = id, OnHandQuantity = 10, Unit = InventoryUnit.Piece, LastMovementNumber = 1, CreatedAtUtc = opened, UpdatedAtUtc = opened });
            db.InventoryMovements.Add(new InventoryMovementRecord
            {
                Id = Guid.NewGuid(), ProductId = id, ShopId = shop, MovementNumber = 1, Type = InventoryMovementType.OpeningStock, OnHandDelta = 10, OnHandAfter = 10, ActorType = InventoryActorType.Admin,
                ActorUserId = Guid.NewGuid(), RequestKey = "client:opening", RequestLine = 1, RequestFingerprint = "f", CorrelationId = "seed", OccurredAtUtc = opened
            });
        }
        await db.SaveChangesAsync();
        return ids;
    }

    private async Task<TestOrder> NewOrderAsync(Guid? shop = null, OrderStatus status = OrderStatus.Pending, long version = 1, bool held = true, DateTimeOffset? deadline = null, Guid[]? products = null)
    {
        var order = new TestOrder(Guid.NewGuid(), shop ?? fixture.Shop, products ?? await NewProductsAsync(shop ?? fixture.Shop));
        await using var db = fixture.Database.CreateContext();
        // Older than every clock used here, so that versions and history follow the clock.
        var created = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
        db.Orders.Add(new OrderRecord
        {
            Id = order.Id, OrderNumber = $"OS-{order.Id:N}"[..32], CustomerId = fixture.Customer, ShopId = order.Shop, Status = status, Currency = "INR", Subtotal = 500m, TotalAmount = 500m,
            CreatedAtUtc = created, UpdatedAtUtc = created, Version = version
        });
        await db.SaveChangesAsync();
        // Against the order of the locks.
        foreach (var (product, quantity) in new[] { (order.Products[1], 3), (order.Products[0], 2) })
            db.OrderItems.Add(new OrderItemRecord { Id = Guid.NewGuid(), OrderId = order.Id, ProductId = product, ProductNameSnapshot = "Diya", SkuSnapshot = "SKU", Quantity = quantity, UnitPrice = 100m, LineTotal = 100m * quantity });
        db.OrderStatusHistory.Add(new OrderStatusHistoryRecord { Id = Guid.NewGuid(), OrderId = order.Id, ToStatus = OrderStatus.Pending, Actor = "customer", CreatedAtUtc = created });
        await db.SaveChangesAsync();
        if (held) await OrderStockSeed.HoldAsync(db, order.Id, deadline);
        return order;
    }

    /// <summary>Dispatched by the service, so that its stock is really settled. Version 2.</summary>
    private async Task<TestOrder> NewDispatchedOrderAsync(Host host, Guid? shop = null)
    {
        var order = await NewOrderAsync(shop: shop, status: OrderStatus.ReadyForDelivery);
        Assert.Equal("o2", (await host.RunAsync(s => s.DispatchAsync(shop is null ? AsOwner : AsAdmin, order.Id, "o1", "k-dispatch"))).Version);
        return order;
    }

    private async Task SqlAsync(string sql)
    {
        await using var connection = await fixture.Database.OpenAsync();
        await ReservationWorld.RunAsync(connection, sql);
    }

    private static bool IsLocking(string sql) => sql.TrimEnd().EndsWith("FOR UPDATE", StringComparison.Ordinal) || sql.TrimEnd().EndsWith("FOR SHARE", StringComparison.Ordinal);

    private async Task<OrderRecord> OrderAsync(TestOrder order)
    {
        await using var db = fixture.Database.CreateContext();
        return await db.Orders.AsNoTracking().SingleAsync(row => row.Id == order.Id);
    }

    private async Task<List<string>> HistoryAsync(TestOrder order)
    {
        await using var db = fixture.Database.CreateContext();
        var rows = await db.OrderStatusHistory.AsNoTracking().Where(row => row.OrderId == order.Id).OrderBy(row => row.CreatedAtUtc).ToListAsync();
        return rows.Select(row => $"{row.FromStatus?.ToString() ?? "-"}:{row.ToStatus}:{row.Actor}:{row.Reason}").ToList();
    }

    private async Task<List<string>> ActionsAsync(TestOrder order)
    {
        await using var db = fixture.Database.CreateContext();
        var rows = await db.OrderActionRequests.AsNoTracking().Where(row => row.OrderId == order.Id).OrderBy(row => row.OccurredAtUtc).ToListAsync();
        return rows.Select(row => $"{row.Operation}:{row.ActorType}:{row.ResultVersion}").ToList();
    }

    private async Task<List<AdminAuditEventRecord>> AuditRowsAsync(TestOrder order)
    {
        await using var db = fixture.Database.CreateContext();
        var target = order.Id.ToString();
        return await db.AdminAuditEvents.AsNoTracking().Where(row => row.TargetId == target).OrderBy(row => row.OccurredAtUtc).ToListAsync();
    }

    private async Task<List<string>> AuditsAsync(TestOrder order) => (await AuditRowsAsync(order)).Select(row => $"{row.Action}:{row.Outcome}:{row.Reason}").ToList();

    private async Task AssertAuditedUnitsAsync(TestOrder order, string action, int lines, int units)
    {
        var audit = Assert.Single(await AuditRowsAsync(order), row => row.Action == action && row.Outcome == AdminAuditOutcome.Succeeded);
        using var changes = JsonDocument.Parse(audit.Changes!);
        var after = changes.RootElement.GetProperty("after");
        Assert.Equal(($"{lines}", $"{units}"), (after.GetProperty("stockLines").GetString(), after.GetProperty("stockUnits").GetString()));
    }

    private async Task<List<InventoryMovementRecord>> SettledAsync(TestOrder order)
    {
        await using var db = fixture.Database.CreateContext();
        return await db.InventoryMovements.AsNoTracking().Where(row => row.OrderId == order.Id && row.Type != InventoryMovementType.Reserved).OrderBy(row => row.OrderQuantity).ToListAsync();
    }

    /// <summary>Exactly one entry per line, with the quantity of the line.</summary>
    private async Task AssertSettledAsync(TestOrder order, InventoryMovementType type, InventoryActorType actor, Guid? user, string? reason)
    {
        var rows = await SettledAsync(order);
        Assert.Equal([(order.Products[0], -2), (order.Products[1], -3)], rows.Select(row => (row.ProductId, row.ReservedDelta)));
        Assert.All(rows, row => Assert.Equal((type, actor, user, reason, $"order:{order.Id:N}:settle"), (row.Type, row.ActorType, row.ActorUserId, row.ReasonCode, row.RequestKey)));
    }

    private async Task AssertOrderAsync(TestOrder order, OrderStatus status, long version, bool hasDeadline = false)
    {
        var row = await OrderAsync(order);
        Assert.Equal((status, version, hasDeadline), (row.Status, row.Version, row.ReservationExpiresAtUtc is not null));
    }

    /// <summary>For an order that is the only one of its products.</summary>
    private async Task AssertStockAsync(TestOrder order, int onHand, bool reserved, bool taken = false)
    {
        await using var db = fixture.Database.CreateContext();
        foreach (var (product, quantity) in new[] { (order.Products[0], 2), (order.Products[1], 3) })
        {
            var item = await db.InventoryItems.AsNoTracking().SingleAsync(row => row.ProductId == product);
            Assert.Equal((taken ? onHand - quantity : onHand, reserved ? quantity : 0), (item.OnHandQuantity, item.ReservedQuantity));
        }
    }

    /// <summary>Everything stored about the stock of the order's products.</summary>
    private async Task<string> StockAsync(TestOrder order)
    {
        await using var connection = await fixture.Database.OpenAsync();
        var list = string.Join(", ", order.Products.Select(product => $"'{product}'"));
        var rows = new List<string>();
        foreach (var (table, key) in new[] { ("inventory_items", "ProductId"), ("inventory_movements", "Id"), ("inventory_reservations", "OrderItemId") })
            rows.AddRange((await ShopMigrationKit.RowsAsync(connection, $"SELECT * FROM `{table}` WHERE `ProductId` IN ({list}) ORDER BY `{key}`")).Select(row => $"{table}: {string.Join('|', row)}"));
        return string.Join('\n', rows);
    }

    private async Task AssertExpiredOnceAsync(TestOrder order, int audits = 1)
    {
        await AssertOrderAsync(order, OrderStatus.Cancelled, 2);
        await AssertStockAsync(order, onHand: 10, reserved: false);
        await AssertSettledAsync(order, InventoryMovementType.Released, InventoryActorType.System, null, "reservation_expired");
        Assert.Equal("Pending:Cancelled:system:reservation_expired", (await HistoryAsync(order))[^1]);
        Assert.Equal(2, (await HistoryAsync(order)).Count);
        await using var db = fixture.Database.CreateContext();
        var action = await db.OrderActionRequests.AsNoTracking().SingleAsync(row => row.OrderId == order.Id);
        Assert.Equal(("expire", "system:expire", "System", (Guid?)null, "reservation_expired", 2L), (action.Operation, action.RequestKey, action.ActorType, action.ActorUserId, action.ReasonCode!, action.ResultVersion));
        // The staff member's attempts are refusals; the expiry itself is the system's and not audited.
        Assert.Equal(Enumerable.Repeat("order.confirm:Denied:order_expired", audits), await AuditsAsync(order));
    }

    private async Task AssertReconciledAsync()
    {
        await StockReconciliation.AssertAsync(fixture.Database);
        await StockReconciliation.AssertOrdersAsync(fixture.Database);
    }
}
