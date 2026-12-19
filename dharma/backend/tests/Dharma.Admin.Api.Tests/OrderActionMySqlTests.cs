using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;
using Dharma.Infrastructure.Auditing;
using Dharma.Infrastructure.Persistence;
using Dharma.Order.Application;
using Dharma.Order.Domain;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace Dharma.Admin.Api.Tests;

/// <summary>Its own database on the isolated server: people, four shops and a product in each. Orders are added by each test.</summary>
public sealed class OrderActionFixture : IAsyncLifetime
{
    internal MigrationDatabase Database { get; } = MigrationDatabase.CreateNew("orderact");
    public Guid Customer { get; } = Guid.NewGuid();
    public Guid OtherCustomer { get; } = Guid.NewGuid();
    public Guid Owner { get; } = Guid.NewGuid();
    public Guid OtherOwner { get; } = Guid.NewGuid();
    public Guid Shop { get; } = Guid.NewGuid();
    public Guid OtherShop { get; } = Guid.NewGuid();
    public Guid DharmaShop { get; } = Guid.NewGuid();
    public Guid InactiveShop { get; } = Guid.NewGuid();
    public Dictionary<Guid, Guid> ProductOf { get; } = [];

    public async Task InitializeAsync()
    {
        await Database.MigrateToAsync(null);
        await using var db = Database.CreateContext();
        var now = EntityVersion.Truncate(DateTimeOffset.UtcNow.AddMinutes(-5));
        var phone = 0;
        foreach (var user in new[] { Customer, OtherCustomer, Owner, OtherOwner })
        {
            var number = $"+9196{++phone:D8}";
            db.IdentityUsers.Add(new IdentityUserRecord { Id = user, PhoneNormalized = number, PhoneLookupHash = number, DisplayName = "Order actions", IsActive = true, CreatedAt = now, UpdatedAt = now });
        }
        db.PoojaShops.AddRange(
            new PoojaShopRecord { Id = Shop, OperatedBy = ShopOperatedBy.Partner, OwnerUserId = Owner, Name = "Order shop", IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now },
            new PoojaShopRecord { Id = OtherShop, OperatedBy = ShopOperatedBy.Partner, OwnerUserId = OtherOwner, Name = "Other shop", IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now },
            new PoojaShopRecord { Id = DharmaShop, OperatedBy = ShopOperatedBy.Dharma, OwnerUserId = null, Name = "Dharma shop", IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now },
            new PoojaShopRecord { Id = InactiveShop, OperatedBy = ShopOperatedBy.Partner, OwnerUserId = Owner, Name = "Inactive shop", IsActive = false, CreatedAtUtc = now, UpdatedAtUtc = now });
        var category = Guid.NewGuid();
        db.ProductCategories.Add(new ProductCategoryRecord { Id = category, Name = "Order actions", SortOrder = 1, IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now });
        await db.SaveChangesAsync();
        foreach (var shop in new[] { Shop, OtherShop, DharmaShop, InactiveShop })
        {
            var product = Guid.NewGuid();
            ProductOf[shop] = product;
            db.Products.Add(new ProductRecord
            {
                Id = product, PoojaShopId = shop, CategoryId = category, Name = "Diya", Sku = $"SKU-{product:N}", Price = 100m, Currency = "INR",
                IsActive = true, IsAvailable = true, ApprovalStatus = ProductApprovalStatus.Approved, CreatedAtUtc = now, UpdatedAtUtc = now
            });
        }
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await Database.DisposeAsync();
}

/// <summary>
/// Phase 6 stage A (doc 28 §20): the order actions through the real service, stores, transaction boundary and audit trail on the isolated
/// MySQL server. Covers the lifecycle, locks and their order, versions, duplicate protection, access, inactive shops, the customer's limits,
/// races between actions and with a shop deactivation, lock timeouts, and commits whose outcome was not confirmed. No API is started.
/// The orders have reserved stock since step B3; what the actions do with it is in OrderStockActionMySqlTests.
/// </summary>
public sealed class OrderActionMySqlTests(OrderActionFixture fixture) : IClassFixture<OrderActionFixture>
{
    private OrderActionAccess AsOwner => OrderActionAccess.ShopOwner(new AuditActor(fixture.Owner, Guid.NewGuid(), "owner-corr"), fixture.Shop);
    private OrderActionAccess AsOwnerOf(Guid shop) => OrderActionAccess.ShopOwner(new AuditActor(fixture.Owner, Guid.NewGuid(), "owner-corr"), shop);
    private OrderActionAccess AsOtherOwner => OrderActionAccess.ShopOwner(new AuditActor(fixture.OtherOwner, Guid.NewGuid(), "other-corr"), fixture.OtherShop);
    private static readonly AuditActor Admin = new(Guid.NewGuid(), Guid.NewGuid(), "admin-corr");
    private static OrderActionAccess AsAdmin => OrderActionAccess.Administrator(Admin);
    private OrderActionAccess AsCustomer => OrderActionAccess.Customer(new AuditActor(fixture.Customer, Guid.NewGuid(), "customer-corr"));
    private OrderActionAccess AsOtherCustomer => OrderActionAccess.Customer(new AuditActor(fixture.OtherCustomer, Guid.NewGuid(), "customer-corr"));

    private static readonly OrderCancellationInput OutOfStock = new("out_of_stock", null);

    [Fact]
    public async Task TheLifecycle_ConfirmProcessReadyCancel_RaisesTheVersionOnce_AndRecordsHistoryActionAndAuditTogether()
    {
        var order = await NewOrderAsync(fixture.Shop);
        await using var host = new Host(fixture.Database);

        var confirmed = await host.RunAsync(s => s.ConfirmAsync(AsOwner, order, "\"o1\"", "k-confirm"));
        Assert.Equal(("confirm", OrderStatus.Pending, OrderStatus.Confirmed, true, "o2"), (confirmed.Action, confirmed.FromStatus, confirmed.Status, confirmed.Changed, confirmed.Version));
        var processing = await host.RunAsync(s => s.StartProcessingAsync(AsAdmin, order, "o2", "k-process"));
        Assert.Equal((OrderStatus.Processing, "o3"), (processing.Status, processing.Version));
        var ready = await host.RunAsync(s => s.MarkReadyAsync(AsOwner, order, "W/\"o3\"", "k-ready"));
        Assert.Equal((OrderStatus.ReadyForDelivery, "o4"), (ready.Status, ready.Version));
        // T9: staff may cancel a ready order before dispatch.
        var cancelled = await host.RunAsync(s => s.CancelAsync(AsOwner, order, new OrderCancellationInput(" Address_Not_Served ", null), "\"o4\"", "k-cancel"));
        Assert.Equal((OrderStatus.ReadyForDelivery, OrderStatus.Cancelled, "o5"), (cancelled.FromStatus, cancelled.Status, cancelled.Version));

        var row = await OrderAsync(order);
        Assert.Equal((OrderStatus.Cancelled, 5L, cancelled.OccurredAtUtc), (row.Status, row.Version, row.UpdatedAtUtc));
        var history = await HistoryAsync(order);
        Assert.Equal(["-:Pending:customer:", "Pending:Confirmed:partner:", "Confirmed:Processing:admin:", "Processing:ReadyForDelivery:partner:", "ReadyForDelivery:Cancelled:partner:address_not_served"], history);
        var actions = await ActionsAsync(order);
        Assert.Equal(["confirm:Partner:2", "start_processing:Admin:3", "ready:Partner:4", "cancel:Partner:5"], actions.Select(a => $"{a.Operation}:{a.ActorType}:{a.ResultVersion}"));
        Assert.All(actions, a => Assert.NotNull(a.StatusHistoryId));
        Assert.Equal(["order.confirm:Succeeded:", "order.process:Succeeded:", "order.ready:Succeeded:", "order.cancel:Succeeded:address_not_served"], await AuditsAsync(order));
        var audit = (await AuditRowsAsync(order)).Last();
        using var changes = JsonDocument.Parse(audit.Changes!);
        var (before, after) = (changes.RootElement.GetProperty("before"), changes.RootElement.GetProperty("after"));
        Assert.Equal(("ReadyForDelivery", "4", "Cancelled", "5", fixture.Shop.ToString()),
            (before.GetProperty("status").GetString(), before.GetProperty("version").GetString(), after.GetProperty("status").GetString(),
             after.GetProperty("version").GetString(), after.GetProperty("shopId").GetString()));
    }

    [Fact]
    public async Task TheTransaction_IsReadCommitted_AndLocksTheShopSharedBeforeTheOrderExclusively()
    {
        var order = await NewOrderAsync(fixture.Shop);
        var neighbour = await NewOrderAsync(fixture.Shop);
        await using var host = new Host(fixture.Database);
        List<string[]> locks = [], levels = [];
        host.Committing = async _ =>
        {
            await using var observer = await fixture.Database.OpenAsync();
            locks = await ShopMigrationKit.RowsAsync(observer,
                "SELECT `OBJECT_NAME`, `LOCK_MODE`, IFNULL(`LOCK_DATA`, '') FROM performance_schema.data_locks WHERE `OBJECT_SCHEMA` = DATABASE() AND `LOCK_TYPE` = 'RECORD' AND `OBJECT_NAME` IN ('pooja_shops', 'orders')");
            levels = await ShopMigrationKit.RowsAsync(observer,
                "SELECT DISTINCT t.`trx_isolation_level` FROM information_schema.INNODB_TRX t JOIN performance_schema.data_locks l ON l.`ENGINE_TRANSACTION_ID` = t.`trx_id` WHERE l.`OBJECT_SCHEMA` = DATABASE()");
        };

        await host.RunAsync(s => s.ConfirmAsync(AsOwner, order, "o1", "k-locks"));

        Assert.Equal([["READ COMMITTED"]], levels);
        Assert.Contains(locks, l => l[0] == "pooja_shops" && l[1] == "S,REC_NOT_GAP" && l[2].Contains(fixture.Shop.ToString(), StringComparison.Ordinal));
        Assert.Contains(locks, l => l[0] == "orders" && l[1] == "X,REC_NOT_GAP" && l[2].Contains(order.ToString(), StringComparison.Ordinal));
        // Only record locks without gaps, and never on another order.
        Assert.All(locks, l => Assert.EndsWith("REC_NOT_GAP", l[1], StringComparison.Ordinal));
        Assert.DoesNotContain(locks, l => l[2].Contains(neighbour.ToString(), StringComparison.Ordinal));
        var shopLock = host.Statements.FindIndex(sql => sql.Contains("`pooja_shops`", StringComparison.Ordinal) && sql.TrimEnd().EndsWith("FOR SHARE", StringComparison.Ordinal));
        var orderLock = host.Statements.FindIndex(sql => sql.Contains("FROM `orders`", StringComparison.Ordinal) && sql.TrimEnd().EndsWith("FOR UPDATE", StringComparison.Ordinal));
        Assert.True(shopLock >= 0 && orderLock > shopLock, string.Join(Environment.NewLine, host.Statements));
    }

    [Fact]
    public async Task ARepetition_ReturnsTheRecordedOutcome_AfterLaterChanges_AndOtherContentIsRefused()
    {
        var order = await NewOrderAsync(fixture.Shop);
        await using var host = new Host(fixture.Database);
        var first = Json(await host.RunAsync(s => s.ConfirmAsync(AsOwner, order, "o1", "k-1")));
        await host.RunAsync(s => s.StartProcessingAsync(AsOwner, order, "o2", "k-2"));

        // Same key, even with a stale If-Match and through the administrator's route of the same person: the first answer.
        Assert.Equal(first, Json(await host.RunAsync(s => s.ConfirmAsync(AsOwner, order, "o1", "k-1"))));
        Assert.Equal(first, Json(await host.RunAsync(s => s.ConfirmAsync(OrderActionAccess.Administrator(new AuditActor(fixture.Owner, Guid.NewGuid(), "x")), order, "o9", "k-1"))));
        // The key belongs to one operation and one person: elsewhere it is a new request.
        Assert.True((await host.RunAsync(s => s.MarkReadyAsync(AsOwner, order, "o3", "k-1"))).Changed);

        var cancel = Json(await host.RunAsync(s => s.CancelAsync(AsAdmin, order, OutOfStock, "o4", "k-cancel")));
        Assert.Equal("idempotency_conflict 409", await host.TryAsync(s => s.CancelAsync(AsAdmin, order, new OrderCancellationInput("other", "Changed my mind"), "o5", "k-cancel")));
        // The reason is read trimmed and ignoring case, and a blank note is absent, so this is the same request.
        Assert.Equal(cancel, Json(await host.RunAsync(s => s.CancelAsync(AsAdmin, order, new OrderCancellationInput(" OUT_OF_STOCK ", "  "), "o5", "k-cancel"))));

        Assert.Equal(4, (await ActionsAsync(order)).Count);
        Assert.Equal(5, (await HistoryAsync(order)).Count);
        Assert.Contains("order.cancel:Denied:idempotency_conflict", await AuditsAsync(order));
    }

    [Fact]
    public async Task AnOrderAlreadyInTheTargetStatus_AnswersWithoutAChange_AndRecordsTheKey()
    {
        var order = await NewOrderAsync(fixture.Shop);
        await using var host = new Host(fixture.Database);
        await host.RunAsync(s => s.ConfirmAsync(AsAdmin, order, "o1", "k-a"));

        // Another person, a stale version: still 200, because the order is already confirmed (doc 28 §10.4), checked before If-Match.
        var again = await host.RunAsync(s => s.ConfirmAsync(AsOwner, order, "o1", "k-b"));
        Assert.Equal((false, OrderStatus.Confirmed, OrderStatus.Confirmed, "o2"), (again.Changed, again.FromStatus, again.Status, again.Version));
        // The order moves on; the repetition still answers what was recorded.
        await host.RunAsync(s => s.StartProcessingAsync(AsAdmin, order, "o2", "k-c"));
        Assert.Equal(Json(again), Json(await host.RunAsync(s => s.ConfirmAsync(AsOwner, order, "o9", "k-b"))));
        Assert.Equal("order_state_conflict 409", await host.TryAsync(s => s.ConfirmAsync(AsOwner, order, "o3", "k-d")));

        var actions = await ActionsAsync(order);
        Assert.Equal(["confirm:2:True", "confirm:2:False", "start_processing:3:True"], actions.Select(a => $"{a.Operation}:{a.ResultVersion}:{a.StatusHistoryId is not null}"));
        Assert.Equal(3, (await HistoryAsync(order)).Count);
        Assert.Equal(3L, (await OrderAsync(order)).Version);
    }

    [Fact]
    public async Task TheVersion_IsRequiredAndCompared_AndARefusalChangesNothing()
    {
        var order = await NewOrderAsync(fixture.Shop);
        await using var host = new Host(fixture.Database);

        Assert.Equal("precondition_required 428", await host.TryAsync(s => s.ConfirmAsync(AsOwner, order, null, "k-1")));
        Assert.Equal("precondition_required 428", await host.TryAsync(s => s.CancelAsync(AsOwner, order, OutOfStock, "  ", "k-1")));
        Assert.Equal("version_mismatch 412", await host.TryAsync(s => s.ConfirmAsync(AsOwner, order, "o2", "k-1")));
        Assert.Equal("version_mismatch 412", await host.TryAsync(s => s.ConfirmAsync(AsOwner, order, "v1-123", "k-1")));
        Assert.Equal("idempotency_key_invalid 400", await host.TryAsync(s => s.ConfirmAsync(AsOwner, order, "o1", "has space")));
        Assert.Equal("idempotency_key_invalid 400", await host.TryAsync(s => s.ConfirmAsync(AsOwner, order, "o1", null)));
        Assert.Equal("idempotency_key_invalid 400", await host.TryAsync(s => s.ConfirmAsync(AsOwner, order, "o1", new string('k', 101))));

        var row = await OrderAsync(order);
        Assert.Equal((OrderStatus.Pending, 1L), (row.Status, row.Version));
        Assert.Empty(await ActionsAsync(order));
        // Only the refusal decided under the lock is audited.
        Assert.Equal(["order.confirm:Denied:version_mismatch", "order.confirm:Denied:version_mismatch"], await AuditsAsync(order));
        // The key stayed free.
        Assert.True((await host.RunAsync(s => s.ConfirmAsync(AsOwner, order, "o1", "k-1"))).Changed);
    }

    [Fact]
    public async Task Cancellation_NeedsAValidReason_AndANoteForOther()
    {
        var order = await NewOrderAsync(fixture.Shop);
        await using var host = new Host(fixture.Database);
        foreach (var input in new[] { new OrderCancellationInput(null, null), new OrderCancellationInput("lost_interest", null), new OrderCancellationInput("other", " "),
                     new OrderCancellationInput("customer_request", new string('n', 501)) })
            Assert.Equal("order_invalid 400", await host.TryAsync(s => s.CancelAsync(AsOwner, order, input, "o1", "k-1")));
        var errors = await Assert.ThrowsAsync<OrderActionException>(() => host.RunAsync(s => s.CancelAsync(AsOwner, order, new OrderCancellationInput("other", null), "o1", "k-1")));
        Assert.Equal(["note"], errors.Errors!.Keys);

        var done = await host.RunAsync(s => s.CancelAsync(AsOwner, order, new OrderCancellationInput("other", " Customer moved away "), "o1", "k-1"));
        Assert.True(done.Changed);
        var action = Assert.Single(await ActionsAsync(order));
        Assert.Equal(("other", "Customer moved away"), (action.ReasonCode, action.Note));
        Assert.DoesNotContain(await AuditsAsync(order), a => a.Contains("Denied", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Access_AnotherOwnersShop_AnOrderOfAnotherShop_AndADharmaShop_AreNotFound_AndRecorded()
    {
        var order = await NewOrderAsync(fixture.Shop);
        var dharmaOrder = await NewOrderAsync(fixture.DharmaShop);
        await using var host = new Host(fixture.Database);

        // The other owner names our shop in the route.
        var intruder = OrderActionAccess.ShopOwner(new AuditActor(fixture.OtherOwner, Guid.NewGuid(), "x"), fixture.Shop);
        Assert.Equal("shop_not_found 404", await host.TryAsync(s => s.ConfirmAsync(intruder, order, "o1", "k-1")));
        // The other owner names their own shop, but our order.
        Assert.Equal("order_not_found 404", await host.TryAsync(s => s.CancelAsync(AsOtherOwner, order, OutOfStock, "o1", "k-1")));
        // A Dharma-operated shop has no owner.
        Assert.Equal("shop_not_found 404", await host.TryAsync(s => s.ConfirmAsync(AsOwnerOf(fixture.DharmaShop), dharmaOrder, "o1", "k-1")));
        // An unknown order, through every route; nobody is told whether it exists.
        var unknown = Guid.NewGuid();
        Assert.Equal("order_not_found 404", await host.TryAsync(s => s.ConfirmAsync(AsAdmin, unknown, "o1", "k-1")));
        Assert.Equal("order_not_found 404", await host.TryAsync(s => s.ConfirmAsync(AsOwner, unknown, "o1", "k-1")));
        Assert.Equal("order_not_found 404", await host.TryAsync(s => s.CancelByCustomerAsync(AsCustomer, unknown, "k-1")));
        // Reads answer the same, without an audit.
        await Assert.ThrowsAsync<OrderActionException>(() => host.GetAsync(intruder, order));
        Assert.Equal("order_not_found", (await Assert.ThrowsAsync<OrderActionException>(() => host.GetAsync(AsOtherOwner, order))).Code);

        Assert.Equal((OrderStatus.Pending, 1L), ((await OrderAsync(order)).Status, (await OrderAsync(order)).Version));
        Assert.Equal(["order.confirm:Denied:shop_not_owned", "order.cancel:Denied:shop_not_owned"], await AuditsAsync(order));
        Assert.Equal(["order.confirm:Denied:shop_not_owned"], await AuditsAsync(dharmaOrder));
        Assert.Empty(await AuditsAsync(unknown));

        // The administrator reaches every shop, the Dharma shop included, and reads the version.
        Assert.True((await host.RunAsync(s => s.ConfirmAsync(AsAdmin, dharmaOrder, "o1", "k-1"))).Changed);
        var read = await host.GetAsync(AsAdmin, dharmaOrder);
        Assert.Equal((OrderStatus.Confirmed, "o2", 2, 1), (read.Status, read.Version, read.History.Count, read.Items.Count));
        Assert.Equal("o1", (await host.GetAsync(AsOwner, order)).Version);
    }

    [Fact]
    public async Task Transitions_FollowTheStateMachine_AndNothingIsCancelledAfterDispatch()
    {
        await using var host = new Host(fixture.Database);
        var processing = await NewOrderAsync(fixture.Shop, status: OrderStatus.Processing, version: 3);
        Assert.Equal("order_state_conflict 409", await host.TryAsync(s => s.ConfirmAsync(AsOwner, processing, "o3", "k-1")));
        var pending = await NewOrderAsync(fixture.Shop);
        Assert.Equal("order_state_conflict 409", await host.TryAsync(s => s.StartProcessingAsync(AsOwner, pending, "o1", "k-1")));
        foreach (var status in new[] { OrderStatus.OutForDelivery, OrderStatus.Delivered })
        {
            var order = await NewOrderAsync(fixture.Shop, status: status, version: 6);
            Assert.Equal("order_state_conflict 409", await host.TryAsync(s => s.CancelAsync(AsAdmin, order, OutOfStock, "o6", "k-1")));
            Assert.Equal(status, (await OrderAsync(order)).Status);
            Assert.Equal(["order.cancel:Denied:order_state_conflict"], await AuditsAsync(order));
        }
    }

    [Fact]
    public async Task AnInactiveShop_RefusesConfirmation_ButItsOrdersCanStillBeProcessedAndCancelled()
    {
        await using var host = new Host(fixture.Database);
        var pending = await NewOrderAsync(fixture.InactiveShop);
        var confirmed = await NewOrderAsync(fixture.InactiveShop, status: OrderStatus.Confirmed, version: 2);

        Assert.Equal("shop_inactive 409", await host.TryAsync(s => s.ConfirmAsync(AsOwnerOf(fixture.InactiveShop), pending, "o1", "k-1")));
        Assert.Equal("shop_inactive 409", await host.TryAsync(s => s.ConfirmAsync(AsAdmin, pending, "o1", "k-2")));
        Assert.Equal(["order.confirm:Denied:shop_inactive", "order.confirm:Denied:shop_inactive"], await AuditsAsync(pending));

        Assert.True((await host.RunAsync(s => s.StartProcessingAsync(AsOwnerOf(fixture.InactiveShop), confirmed, "o2", "k-1"))).Changed);
        Assert.True((await host.RunAsync(s => s.CancelAsync(AsOwnerOf(fixture.InactiveShop), pending, OutOfStock, "o1", "k-3"))).Changed);
        Assert.Equal(OrderStatus.Cancelled, (await OrderAsync(pending)).Status);
    }

    [Fact]
    public async Task TheCustomer_CancelsOnlyTheirOwnPendingOrder_WithoutAnAudit()
    {
        await using var host = new Host(fixture.Database);
        var pending = await NewOrderAsync(fixture.Shop);
        var confirmed = await NewOrderAsync(fixture.Shop, status: OrderStatus.Confirmed, version: 2);

        Assert.Equal("order_not_found 404", await host.TryAsync(s => s.CancelByCustomerAsync(AsOtherCustomer, pending, "k-1")));
        // B1: never after confirmation, also with the same rules that let staff cancel it.
        Assert.Equal("order_state_conflict 409", await host.TryAsync(s => s.CancelByCustomerAsync(AsCustomer, confirmed, "k-1")));
        var cancelled = await host.RunAsync(s => s.CancelByCustomerAsync(AsCustomer, pending, "k-1"));
        Assert.Equal((OrderStatus.Cancelled, "o2", true), (cancelled.Status, cancelled.Version, cancelled.Changed));
        Assert.Equal(Json(cancelled), Json(await host.RunAsync(s => s.CancelByCustomerAsync(AsCustomer, pending, "k-1"))));

        Assert.Equal("Pending:Cancelled:customer:customer_request", (await HistoryAsync(pending))[^1]);
        Assert.Equal(OrderStatus.Confirmed, (await OrderAsync(confirmed)).Status);
        Assert.Empty(await AuditsAsync(pending));
        Assert.Empty(await AuditsAsync(confirmed));
    }

    [Fact]
    public async Task ConfirmationRacingTheCustomersCancellation_ExactlyOneWins_EveryTime()
    {
        await using var staff = new Host(fixture.Database);
        await using var customer = new Host(fixture.Database);
        var orders = new List<Guid>();
        for (var i = 0; i < 20; i++) orders.Add(await NewOrderAsync(fixture.Shop));

        var results = await Task.WhenAll(orders.Select(async order =>
        {
            var confirm = Task.Run(() => staff.TryAsync(s => s.ConfirmAsync(AsOwner, order, "o1", $"race-confirm-{order:N}")));
            var cancel = Task.Run(() => customer.TryAsync(s => s.CancelByCustomerAsync(AsCustomer, order, $"race-cancel-{order:N}")));
            return (order, confirm: await confirm, cancel: await cancel);
        }));

        foreach (var (order, confirm, cancel) in results)
        {
            var row = await OrderAsync(order);
            Assert.Equal(2L, row.Version);
            Assert.Equal(2, (await HistoryAsync(order)).Count);
            // The customer sends no version and loses on the status; the shop's If-Match no longer fits once the order was cancelled.
            if (row.Status == OrderStatus.Confirmed) Assert.Equal((true, "order_state_conflict 409"), (confirm.StartsWith('{'), cancel));
            else
            {
                Assert.Equal(OrderStatus.Cancelled, row.Status);
                Assert.Equal((true, "version_mismatch 412"), (cancel.StartsWith('{'), confirm));
            }
        }
    }

    [Fact]
    public async Task SimultaneousDuplicates_ApplyOnce_AndAllAnswerTheSame()
    {
        var order = await NewOrderAsync(fixture.Shop);
        var other = await NewOrderAsync(fixture.Shop);
        await using var host = new Host(fixture.Database);

        var same = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => host.TryAsync(s => s.ConfirmAsync(AsOwner, order, "o1", "dup-key")))));
        Assert.Single(same.Distinct());
        Assert.StartsWith("{", same[0], StringComparison.Ordinal);
        Assert.Single(await ActionsAsync(order));
        Assert.Equal(2, (await HistoryAsync(order)).Count);
        Assert.Single(await AuditsAsync(order), a => a.Contains("Succeeded", StringComparison.Ordinal));

        // Different keys: one change, the others see it was done.
        var different = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => Task.Run(() => host.RunAsync(s => s.CancelAsync(AsAdmin, other, OutOfStock, "o1", $"cancel-{i}")))));
        Assert.Single(different, answer => answer.Changed);
        Assert.All(different, answer => Assert.Equal((OrderStatus.Cancelled, "o2"), (answer.Status, answer.Version)));
        Assert.Equal(6, (await ActionsAsync(other)).Count);
        Assert.Equal(2, (await HistoryAsync(other)).Count);
    }

    [Fact]
    public async Task ALockTimeout_IsRepeatedInAFreshTransaction_AndSucceedsOnceTheLockIsFree()
    {
        var order = await NewOrderAsync(fixture.Shop);
        await using var host = new Host(fixture.Database);
        await using var blocker = await fixture.Database.OpenAsync();
        await using var transaction = await blocker.BeginTransactionAsync();
        Execute(blocker, transaction, $"SELECT `Id` FROM `orders` WHERE `Id` = '{order}' FOR UPDATE");

        var action = Task.Run(() => host.RunAsync(s => s.ConfirmAsync(AsOwner, order, "o1", "k-timeout")));
        for (var watch = Stopwatch.StartNew(); host.Repeated.IsEmpty; await Task.Delay(50))
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), "The first attempt never timed out.");
        await transaction.CommitAsync();

        var result = await action;
        Assert.True(result.Changed);
        Assert.IsType<LockConflictException>(Assert.Single(host.Repeated));
        Assert.Equal(2, host.Attempts);
        Assert.Single(await ActionsAsync(order));
    }

    [Fact]
    public async Task ALockHeldThroughAllAttempts_AnswersBusy_RecordsFailed_AndChangesNothing()
    {
        var order = await NewOrderAsync(fixture.Shop);
        await using var host = new Host(fixture.Database);
        await using var blocker = await fixture.Database.OpenAsync();
        await using var transaction = await blocker.BeginTransactionAsync();
        Execute(blocker, transaction, $"SELECT `Id` FROM `orders` WHERE `Id` = '{order}' FOR UPDATE");

        Assert.Equal("order_busy 409", await host.TryAsync(s => s.ConfirmAsync(AsOwner, order, "o1", "k-busy")));
        await transaction.RollbackAsync();

        Assert.Equal(3, host.Attempts);
        Assert.Equal((OrderStatus.Pending, 1L), ((await OrderAsync(order)).Status, (await OrderAsync(order)).Version));
        Assert.Empty(await ActionsAsync(order));
        Assert.Equal(["order.confirm:Failed:order_busy"], await AuditsAsync(order));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnUnconfirmedCommit_IsSettledByTheKey_AndAppliedOnce(bool saved)
    {
        var order = await NewOrderAsync(fixture.Shop);
        await using var host = new Host(fixture.Database);
        if (saved) host.Committed = () => { host.Committed = null; throw new IOException("The confirmation was lost."); };
        else host.Committing = connection => ExecuteAsync($"KILL {((MySqlConnection)connection).ServerThread}");

        var result = await host.RunAsync(s => s.ConfirmAsync(AsOwner, order, "o1", "k-unknown"));

        Assert.Equal((true, "o2"), (result.Changed, result.Version));
        Assert.IsType<CommitOutcomeUnknownException>(Assert.Single(host.Repeated));
        Assert.Single(await ActionsAsync(order));
        Assert.Equal(2, (await HistoryAsync(order)).Count);
        Assert.Equal(["order.confirm:Succeeded:"], await AuditsAsync(order));
    }

    [Fact]
    public async Task AnOutcomeThatCannotBeEstablished_Answers503_AndTheSameKeyLaterReturnsTheSavedResult()
    {
        var order = await NewOrderAsync(fixture.Shop);
        await using var host = new Host(fixture.Database);
        host.Committed = () => { host.Committed = null; host.ConnectionsFail = true; throw new IOException("The confirmation was lost."); };

        Assert.Equal("order_outcome_unknown 503", await host.TryAsync(s => s.ConfirmAsync(AsOwner, order, "o1", "k-lost")));
        host.ConnectionsFail = false;

        // It had been saved; nothing claimed otherwise, and the repetition finds it.
        // Only the success record that was committed with the change; no Denied or Failed record claims that nothing was saved.
        Assert.Equal(["order.confirm:Succeeded:"], await AuditsAsync(order));
        var again = await host.RunAsync(s => s.ConfirmAsync(AsOwner, order, "o1", "k-lost"));
        Assert.Equal((true, "o2"), (again.Changed, again.Version));
        Assert.Single(await ActionsAsync(order));
    }

    [Fact]
    public async Task ADeactivationCommittedFirst_MakesAWaitingConfirmationFindTheShopInactive()
    {
        var shop = await NewShopAsync();
        var order = await NewOrderAsync(shop);
        await using var host = new Host(fixture.Database);
        await using var deactivation = await fixture.Database.OpenAsync();
        await using var transaction = await deactivation.BeginTransactionAsync();
        Execute(deactivation, transaction, $"UPDATE `pooja_shops` SET `IsActive` = 0 WHERE `Id` = '{shop}'");

        var confirm = Task.Run(() => host.TryAsync(s => s.ConfirmAsync(AsOwnerOf(shop), order, "o1", "k-1")));
        await WaitForLockWaitAsync();
        await transaction.CommitAsync();

        Assert.Equal("shop_inactive 409", await confirm);
        Assert.Equal(OrderStatus.Pending, (await OrderAsync(order)).Status);
    }

    [Fact]
    public async Task AConfirmationCommittedFirst_MakesTheDeactivationWait_AndBothAreSaved()
    {
        var shop = await NewShopAsync();
        var order = await NewOrderAsync(shop);
        await using var host = new Host(fixture.Database);
        Task? deactivation = null;
        host.Committing = async _ =>
        {
            // The confirmation still holds the shared shop lock: the deactivation has to wait for its commit.
            deactivation = ExecuteAsync($"UPDATE `pooja_shops` SET `IsActive` = 0 WHERE `Id` = '{shop}'");
            await WaitForLockWaitAsync();
        };

        var confirmed = await host.RunAsync(s => s.ConfirmAsync(AsOwnerOf(shop), order, "o1", "k-1"));
        await deactivation!;

        Assert.True(confirmed.Changed);
        Assert.Equal(OrderStatus.Confirmed, (await OrderAsync(order)).Status);
        await using var db = fixture.Database.CreateContext();
        Assert.False((await db.PoojaShops.AsNoTracking().SingleAsync(row => row.Id == shop)).IsActive);
        // From now on, confirmation is refused; the confirmed order continues (B9).
        var next = await NewOrderAsync(shop);
        Assert.Equal("shop_inactive 409", await host.TryAsync(s => s.ConfirmAsync(AsOwnerOf(shop), next, "o1", "k-2")));
        Assert.True((await host.RunAsync(s => s.StartProcessingAsync(AsOwnerOf(shop), order, "o2", "k-3"))).Changed);
    }

    // ---- data

    private async Task<Guid> NewShopAsync()
    {
        var shop = Guid.NewGuid();
        await using var db = fixture.Database.CreateContext();
        var now = EntityVersion.Truncate(DateTimeOffset.UtcNow.AddMinutes(-1));
        db.PoojaShops.Add(new PoojaShopRecord { Id = shop, OperatedBy = ShopOperatedBy.Partner, OwnerUserId = fixture.Owner, Name = "Race shop", IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now });
        await db.SaveChangesAsync();
        fixture.ProductOf[shop] = fixture.ProductOf[fixture.Shop];
        return shop;
    }

    private async Task<Guid> NewOrderAsync(Guid shop, OrderStatus status = OrderStatus.Pending, long version = 1)
    {
        var id = Guid.NewGuid();
        await using var db = fixture.Database.CreateContext();
        var now = EntityVersion.Truncate(DateTimeOffset.UtcNow.AddMinutes(-1));
        db.Orders.Add(new OrderRecord
        {
            Id = id, OrderNumber = $"OA-{id:N}"[..32], CustomerId = fixture.Customer, ShopId = shop, Status = status, Currency = "INR", Subtotal = 200m,
            TotalAmount = 200m, CreatedAtUtc = now, UpdatedAtUtc = now, Version = version
        });
        await db.SaveChangesAsync();
        db.OrderItems.Add(new OrderItemRecord
        {
            Id = Guid.NewGuid(), OrderId = id, ProductId = fixture.ProductOf[shop], ProductNameSnapshot = "Diya", SkuSnapshot = "SKU", Quantity = 2, UnitPrice = 100m,
            LineTotal = 200m, Currency = "INR"
        });
        db.OrderStatusHistory.Add(new OrderStatusHistoryRecord { Id = Guid.NewGuid(), OrderId = id, FromStatus = null, ToStatus = OrderStatus.Pending, Actor = "customer", CreatedAtUtc = now });
        await db.SaveChangesAsync();
        // As checkout will leave it (stage C). Orders that have left the shop are refused before their stock matters.
        if (status <= OrderStatus.ReadyForDelivery) await OrderStockSeed.HoldAsync(db, id);
        return id;
    }

    private async Task<OrderRecord> OrderAsync(Guid order)
    {
        await using var db = fixture.Database.CreateContext();
        return await db.Orders.AsNoTracking().SingleAsync(row => row.Id == order);
    }

    /// <summary>From, to, actor and reason, oldest first.</summary>
    private async Task<List<string>> HistoryAsync(Guid order)
    {
        await using var db = fixture.Database.CreateContext();
        var rows = await db.OrderStatusHistory.AsNoTracking().Where(row => row.OrderId == order).OrderBy(row => row.CreatedAtUtc).ThenBy(row => row.ToStatus).ToListAsync();
        return rows.Select(row => $"{row.FromStatus?.ToString() ?? "-"}:{row.ToStatus}:{row.Actor}:{row.Reason}").ToList();
    }

    private async Task<List<OrderActionRequestRecord>> ActionsAsync(Guid order)
    {
        await using var db = fixture.Database.CreateContext();
        return await db.OrderActionRequests.AsNoTracking().Where(row => row.OrderId == order).OrderBy(row => row.ResultVersion).ThenBy(row => row.OccurredAtUtc).ToListAsync();
    }

    private async Task<List<AdminAuditEventRecord>> AuditRowsAsync(Guid order)
    {
        await using var db = fixture.Database.CreateContext();
        var target = order.ToString();
        return await db.AdminAuditEvents.AsNoTracking().Where(row => row.TargetId == target).OrderBy(row => row.OccurredAtUtc).ThenBy(row => row.Id).ToListAsync();
    }

    /// <summary>Action, outcome and reason, in the order written.</summary>
    private async Task<List<string>> AuditsAsync(Guid order) =>
        (await AuditRowsAsync(order)).Select(row => $"{row.Action}:{row.Outcome}:{row.Reason}").ToList();

    private static string Json(OrderActionDto answer) => JsonSerializer.Serialize(answer);

    private static void Execute(MySqlConnection connection, MySqlTransaction? transaction, string sql)
    {
        using var command = new MySqlCommand(sql, connection, transaction);
        command.ExecuteNonQuery();
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = await fixture.Database.OpenAsync();
        Execute(connection, null, sql);
    }

    private async Task WaitForLockWaitAsync()
    {
        await using var connection = await fixture.Database.OpenAsync();
        for (var watch = Stopwatch.StartNew(); watch.Elapsed < TimeSpan.FromSeconds(30); await Task.Delay(20))
            if (await ShopMigrationKit.ScalarAsync(connection, "SELECT COUNT(*) FROM performance_schema.data_locks WHERE `OBJECT_SCHEMA` = DATABASE() AND `LOCK_STATUS` = 'WAITING'") != "0") return;
        throw new TimeoutException("Nothing waited for a lock.");
    }

    /// <summary>
    /// One client: the real service, stores, boundary and audit trail, without an API. A test can act just before a commit (once) and after
    /// every commit, and make new connections fail.
    /// </summary>
    internal sealed class Host : IAsyncDisposable, ILogger<OrderActionService>
    {
        private readonly ServiceProvider provider;
        private int attempts;

        public Host(MigrationDatabase database, TimeProvider? clock = null, string? connection = null)
        {
            // A pool of its own, so that a connection that a test has cut is never used by another.
            var connectionString = new MySqlConnectionStringBuilder(connection ?? database.ConnectionString) { ApplicationName = Guid.NewGuid().ToString("N") }.ConnectionString;
            var version = ServerVersion.AutoDetect(connectionString);
            provider = new ServiceCollection()
                .AddSingleton(clock ?? TimeProvider.System)
                .AddLogging()
                .AddSingleton<ILogger<OrderActionService>>(this)
                .AddDbContext<DharmaDbContext>(options => options.UseMySql(connectionString, version).AddInterceptors(new StatementLog(this), new Transactions(this), new Connections(this)))
                .AddScoped<ITransactionBoundary, EfTransactionBoundary>()
                .AddScoped<TransactionLockRegistry>()
                .AddScoped<IOrderActionStore, EfOrderActionStore>()
                .AddScoped<IStaffOrderReadStore, EfStaffOrderReadStore>()
                .AddScoped<IOrderInventoryStore, EfOrderInventoryStore>()
                .AddScoped<IOrderInventory, OrderInventoryService>()
                .AddScoped<IAdminAuditTrail, EfAdminAuditTrail>()
                .AddScoped<IOrderActionService, OrderActionService>()
                .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        }

        public Func<DbConnection, Task>? Committing { get; set; }
        public Action? Committed { get; set; }
        public bool ConnectionsFail { get; set; }
        public int Attempts => attempts;
        public ConcurrentQueue<Exception> Repeated { get; } = new();
        public List<string> Statements { get; } = [];

        public async Task<OrderActionDto> RunAsync(Func<IOrderActionService, Task<OrderActionDto>> action)
        {
            await using var scope = provider.CreateAsyncScope();
            return await action(scope.ServiceProvider.GetRequiredService<IOrderActionService>());
        }

        /// <summary>The answer as JSON, or the code and status of the refusal.</summary>
        public async Task<string> TryAsync(Func<IOrderActionService, Task<OrderActionDto>> action)
        {
            try { return Json(await RunAsync(action)); }
            catch (OrderActionException refusal) { return $"{refusal.Code} {refusal.Status}"; }
        }

        public async Task<StaffOrderDto> GetAsync(OrderActionAccess access, Guid order)
        {
            await using var scope = provider.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IOrderActionService>().GetAsync(access, order);
        }

        public async ValueTask DisposeAsync()
        {
            ConnectionsFail = false;
            await using (var scope = provider.CreateAsyncScope())
                await MySqlConnection.ClearPoolAsync((MySqlConnection)scope.ServiceProvider.GetRequiredService<DharmaDbContext>().Database.GetDbConnection());
            await provider.DisposeAsync();
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (eventId.Id == 3201) Repeated.Enqueue(exception!);
        }

        private sealed class StatementLog(Host host) : DbCommandInterceptor
        {
            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
            {
                lock (host.Statements) host.Statements.Add(command.CommandText);
                return ValueTask.FromResult(result);
            }
        }

        private sealed class Transactions(Host host) : DbTransactionInterceptor
        {
            public override ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
            {
                // Denied and Failed records are written with MySQL's default level. Only order actions count as attempts.
                if (result.IsolationLevel == System.Data.IsolationLevel.ReadCommitted) Interlocked.Increment(ref host.attempts);
                return ValueTask.FromResult(result);
            }

            public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
            {
                if (transaction.IsolationLevel == System.Data.IsolationLevel.ReadCommitted && host.Committing is { } act)
                {
                    host.Committing = null;
                    await act(transaction.Connection!);
                }
                return result;
            }

            public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
            {
                if (transaction.IsolationLevel == System.Data.IsolationLevel.ReadCommitted) host.Committed?.Invoke();
                return Task.CompletedTask;
            }
        }

        private sealed class Connections(Host host) : DbConnectionInterceptor
        {
            public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
                host.ConnectionsFail ? throw new IOException("The server cannot be reached.") : ValueTask.FromResult(result);
        }
    }
}
