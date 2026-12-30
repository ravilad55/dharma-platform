using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Dharma.Infrastructure.Messaging;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using static Dharma.Admin.Api.Tests.FoodCartMySqlTests;
using static Dharma.Admin.Api.Tests.FoodCheckoutMySqlTests;

namespace Dharma.Admin.Api.Tests;

using Customer = FoodCartMySqlTests.Customer;

/// <summary>
/// What outlets do with food orders, on MySQL (doc 38). Every order here was placed by a customer through the real customer API, and the customer sees every step there.
/// </summary>
public sealed class FoodPartnerOrderMySqlTests(FoodFixture fixture) : IClassFixture<FoodFixture>
{
    private const string Orders = "/api/v1/food/orders";

    /// <summary>One outlet with an owner, a manager and a cook, one customer, and clocks that stand still.</summary>
    private sealed class Kitchen(FoodHost host, CartHost api, Place place, Customer customer, Guid address) : IAsyncDisposable
    {
        public FoodHost Host => host;
        public Place Place => place;
        public Customer Customer => customer;
        public FoodCaller Owner => place.Owner;
        public FoodCaller Manager { get; private set; } = null!;
        public FoodCaller Cook { get; private set; } = null!;
        public DateTimeOffset Start { get; } = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        public static async Task<Kitchen> OpenAsync(FoodFixture fixture)
        {
            var host = await FoodHost.CreateAsync(fixture);
            var api = new CartHost(fixture.Database.Name);
            var (place, customer, address) = await ReadyAsync(host, api);
            var kitchen = new Kitchen(host, api, place, customer, address)
            {
                Manager = FoodHost.CallerOf((await host.AddMemberAsync(place.Business, FoodMemberRole.Manager, place.Outlet)).UserId),
                Cook = FoodHost.CallerOf((await host.AddMemberAsync(place.Business, FoodMemberRole.KitchenStaff, place.Outlet)).UserId)
            };
            kitchen.At(0);
            return kitchen;
        }

        public void At(double minutes) => (host.Clock.Now, api.Clock.Now) = (Start.AddMinutes(minutes), Start.AddMinutes(minutes));

        private async Task<JsonElement> PlaceAsync(bool delivery, string method)
        {
            Ok(await customer.Add(place.ThaliOf("Full", 2, "Naan", "Curd")));
            var quote = Ok(await (delivery ? Deliver(customer, address) : Collect(customer)));
            var reply = await TwoHosts.RequestAsync(customer.Client, HttpMethod.Post, Orders, customer.Token, new { quoteId = Id(quote), paymentMethod = method }, Guid.NewGuid().ToString("N"));
            Assert.True(reply.Status == HttpStatusCode.Created, reply.ToString());
            return reply.Body;
        }

        public async Task<Guid> CashAsync(bool delivery = true) => (await PlaceAsync(delivery, "cod")).GetProperty("id").GetGuid();

        /// <summary>An online order that waits for its payment. The provider is the one for tests.</summary>
        public async Task<Guid> UnpaidAsync() => (await PlaceAsync(true, "online")).GetProperty("id").GetGuid();

        public async Task PayAsync(Guid order)
        {
            var attempt = Ok(await TwoHosts.RequestAsync(customer.Client, HttpMethod.Post, $"{Orders}/{order}/payment", customer.Token)).GetProperty("attemptId").GetGuid();
            api.Gateway!.Pay(attempt, api.Clock.GetUtcNow());
            Ok(await TwoHosts.RequestAsync(customer.Client, HttpMethod.Post, $"{Orders}/{order}/payment/check", customer.Token));
        }

        public Task<PartnerFoodOrder> GetAsync(Guid order, FoodCaller? who = null) => host.Orders(service => service.GetAsync(who ?? Owner, place.Outlet, order));

        public Task<PartnerFoodOrder> StepAsync(Guid order, FoodOrderStep step, long version, FoodCaller? who = null, string? reason = null, string? note = null) =>
            host.Orders(service => service.TakeStepAsync(who ?? Owner, place.Outlet, order, step, new FoodOrderStepRequest(reason, note), FoodETag.Order(version)));

        /// <summary>The steps one after the other, each on the version that the one before has left.</summary>
        public async Task<PartnerFoodOrder> WalkAsync(Guid order, params FoodOrderStep[] steps)
        {
            var now = await GetAsync(order);
            foreach (var step in steps) now = await host.Orders(service => service.TakeStepAsync(Owner, place.Outlet, order, step, new FoodOrderStepRequest(), now.Version));
            return now;
        }

        public async Task<JsonElement> SeenAsync(Guid order) => Ok(await TwoHosts.RequestAsync(customer.Client, HttpMethod.Get, $"{Orders}/{order}", customer.Token));

        public async Task<string[]> EventsAsync(Guid order) =>
            [.. (await host.RowsAsync($"SELECT CONCAT_WS('|', IFNULL(`FromStatus`, '-'), `ToStatus`, `ActorType`, IFNULL(`Reason`, '-')) FROM `food_order_events` WHERE `OrderId` = '{order}' ORDER BY `Sequence`")).Select(row => row[0])];

        /// <summary>The notices about an order, in the order of its events.</summary>
        public async Task<string[]> NoticesAsync(Guid order) =>
            [.. (await host.RowsAsync($"SELECT `EventType` FROM `outbox_messages` WHERE `IdempotencyKey` LIKE 'food-order:{order}:%' ORDER BY CAST(SUBSTRING_INDEX(`IdempotencyKey`, ':', -1) AS UNSIGNED)")).Select(row => row[0])];

        public async Task<string> StateAsync(Guid order) =>
            string.Join('|', (await host.RowsAsync($"SELECT `Status`, `PaymentStatus`, `Version`, IFNULL(`EndReason`, '-'), `PaymentNeedsReview` + 0 FROM `food_orders` WHERE `Id` = '{order}'")).Single());

        /// <summary>Everything about an order that no step may change.</summary>
        public async Task<string> CopyAsync(Guid order)
        {
            var rows = new List<string[]>();
            foreach (var sql in new[]
                     {
                         "SELECT `Reference`, `CustomerId`, `BusinessId`, `OutletId`, `OutletName`, `OutletKind`, `QuoteId`, `CartVersion`, `Fulfilment`, `PaymentMethod`, `PaymentStatus`, `Currency`, `ItemsMinor`, `AddOnsMinor`, `DeliveryFeeMinor`, `TaxMode`, " +
                         $"`AddedTaxMinor`, `TotalMinor`, IFNULL(`CollectionLine1`, '-'), `IdempotencyKey`, `CreatedAtUtc`, `ReceivedAtUtc`, `AcceptBeforeUtc` FROM `food_orders` WHERE `Id` = '{order}'",
                         $"SELECT * FROM `food_order_contacts` WHERE `OrderId` = '{order}'", $"SELECT * FROM `food_order_items` WHERE `OrderId` = '{order}' ORDER BY `Position`",
                         $"SELECT a.* FROM `food_order_item_addons` a JOIN `food_order_items` i ON i.`Id` = a.`OrderItemId` WHERE i.`OrderId` = '{order}' ORDER BY a.`AddOnId`"
                     })
                rows.AddRange(await host.RowsAsync(sql));
            return string.Join('\n', rows.Select(row => string.Join('|', row)));
        }

        public async ValueTask DisposeAsync()
        {
            await api.DisposeAsync();
            await host.DisposeAsync();
        }
    }

    private static string Row(Guid order) => $"SELECT 1 FROM `food_orders` WHERE `Id` = '{order}'";
    private static string? Text(JsonElement of, string name) => of.GetProperty(name).GetString();

    // ---------------------------------------------------------------- the whole way

    [Theory]
    [InlineData(true, "placed accepted preparing ready_for_dispatch dispatched completed")]
    [InlineData(false, "placed accepted preparing ready_for_pickup completed")]
    public async Task AnOrderGoesItsWay_TheCustomerSeesEveryStep_AndNothingItConsistsOfChanges(bool delivery, string way)
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        var order = await kitchen.CashAsync(delivery);
        var copy = await kitchen.CopyAsync(order);
        FoodOrderStep[] steps = delivery ? [FoodOrderStep.Accept, FoodOrderStep.StartPreparing, FoodOrderStep.ReadyForDispatch, FoodOrderStep.Dispatch, FoodOrderStep.Complete]
            : [FoodOrderStep.Accept, FoodOrderStep.StartPreparing, FoodOrderStep.ReadyForPickup, FoodOrderStep.Complete];
        var expected = way.Split(' ');
        var seen = await kitchen.SeenAsync(order);
        Assert.Equal(("placed", kitchen.Start), (Text(seen, "status"), seen.GetProperty("history")[0].GetProperty("at").GetDateTimeOffset()));

        // The menu changes meanwhile. The order does not.
        await kitchen.Host.ExecuteAsync($"UPDATE `food_menu_items` SET `Name` = 'Renamed' WHERE `Id` = '{kitchen.Place.Thali.Item.Id}'");
        for (var index = 0; index < steps.Length; index++)
        {
            kitchen.At(index + 1);
            var after = await kitchen.StepAsync(order, steps[index], index + 1, steps[index] is FoodOrderStep.StartPreparing or FoodOrderStep.ReadyForDispatch or FoodOrderStep.ReadyForPickup ? kitchen.Cook : kitchen.Manager);
            Assert.Equal((expected[index + 1], FoodETag.Order(index + 2)), (after.Status, after.Version));
            seen = await kitchen.SeenAsync(order);
            Assert.Equal(expected.Take(index + 2), seen.GetProperty("history").EnumerateArray().Select(moment => Text(moment, "status")));
            Assert.Equal((expected[index + 1], kitchen.Start.AddMinutes(index + 1)), (Text(seen, "status"), seen.GetProperty("history")[index + 1].GetProperty("at").GetDateTimeOffset()));
        }
        Assert.Equal(copy, await kitchen.CopyAsync(order));
        // Cash stays as it was: nobody records it.
        Assert.Equal($"Completed|Pending|{steps.Length + 1}|-|0", await kitchen.StateAsync(order));
        // Every event knows the state before it, the state after it, and who it was.
        static string Code(string state) => state.Replace("_", "", StringComparison.Ordinal);
        Assert.Equal(expected.Select((status, index) => (index == 0 ? "-|" : Code(expected[index - 1]) + "|") + Code(status) + (index == 0 ? "|customer|-" : "|partner|-")), (await kitchen.EventsAsync(order)).Select(line => line.ToLowerInvariant()));
        var notices = await kitchen.NoticesAsync(order);
        Assert.Equal(expected.Select((status, index) => "food.order." + (index == 0 ? "received" : status)), notices);
        Assert.Equal(steps.Select(step => $"food.order.{FoodCodes.Of(step)} succeeded"), (await kitchen.Host.AuditAsync(order)).Select(line => line.ToLowerInvariant()));
        // The customer reads nothing about the people of the outlet.
        var text = seen.GetRawText();
        foreach (var who in new[] { kitchen.Owner, kitchen.Manager, kitchen.Cook }) Assert.DoesNotContain(who.Actor.UserId.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("partner", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ListsAndTheKitchen_ShowWhatEachRoleMaySee()
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        await using var elsewhere = await Kitchen.OpenAsync(fixture);
        var (first, second, unpaid, foreign) = (await kitchen.CashAsync(), await kitchen.CashAsync(false), await kitchen.UnpaidAsync(), await elsewhere.CashAsync());
        kitchen.At(1);
        await kitchen.WalkAsync(second, FoodOrderStep.Accept, FoodOrderStep.StartPreparing);

        Task<PartnerFoodOrderPage> List(FoodCaller who, FoodOrderQuery? query = null) => kitchen.Host.Orders(service => service.ListAsync(who.Actor.UserId, kitchen.Place.Business, query ?? FoodOrderQuery.Create()));
        var all = await List(kitchen.Owner);
        Assert.Equal([first, second], all.Items.Select(item => item.Id).Order(Comparer<Guid>.Create((a, b) => a == first ? -1 : b == first ? 1 : 0)));
        Assert.Equal((2, 1, 1, 2), (all.TotalCount, all.Counts["placed"], all.Counts["preparing"], all.Counts.Count));
        var card = all.Items.Single(item => item.Id == first);
        Assert.Equal(("Test Customer", 2, "cod", "pending", 64010L + 3500, kitchen.Start.AddMinutes(10)), (card.CustomerName, card.ItemCount, card.PaymentMethod, card.PaymentStatus, card.TotalMinor, card.AcceptBefore));
        // The filters, on the real database.
        foreach (var (query, found) in new[]
                 {
                     (FoodOrderQuery.Create(status: "placed"), first), (FoodOrderQuery.Create(status: "accepted,preparing"), second), (FoodOrderQuery.Create(fulfilment: "takeaway"), second),
                     (FoodOrderQuery.Create(reference: card.Reference), first), (FoodOrderQuery.Create(reference: card.Reference[5..12]), first),
                     (FoodOrderQuery.Create(outletId: kitchen.Place.Outlet, fulfilment: "delivery", paymentMethod: "cod", from: kitchen.Start, to: kitchen.Start.AddSeconds(1)), first)
                 })
            Assert.Equal([found], (await List(kitchen.Manager, query)).Items.Select(item => item.Id));
        foreach (var query in new[] { FoodOrderQuery.Create(paymentMethod: "online"), FoodOrderQuery.Create(to: kitchen.Start), FoodOrderQuery.Create(from: kitchen.Start.AddSeconds(1)), FoodOrderQuery.Create(status: "completed") })
            Assert.Empty((await List(kitchen.Owner, query)).Items);
        Assert.Equal((1, 2), ((await List(kitchen.Owner, FoodOrderQuery.Create(page: 2, pageSize: 1))).Items.Count, (await List(kitchen.Owner, FoodOrderQuery.Create(page: 3, pageSize: 1))).TotalCount));

        var cook = (await List(kitchen.Cook)).Items.Single(item => item.Id == first);
        Assert.Equal((null, null, null, null, 2), (cook.CustomerName, cook.PaymentMethod, cook.PaymentStatus, cook.TotalMinor, cook.ItemCount));
        var board = await kitchen.Host.Orders(service => service.GetKitchenAsync(kitchen.Cook, kitchen.Place.Outlet));
        Assert.Equal([("placed", true), ("preparing", true)], board.Orders.OrderByDescending(order => order.Id == first).Select(order => (order.Status, order.Items.Single() is { Name: "Thali", SizeName: "Full", Quantity: 2, AddOns.Count: 2 })));
        var text = JsonSerializer.Serialize(new { board, cook, detail = await kitchen.GetAsync(first, kitchen.Cook) });
        foreach (var secret in new[] { "Test Customer", "+919100000099", "2 Test Lane", "67510", "64010" }) Assert.DoesNotContain(secret, text, StringComparison.Ordinal);

        // Another outlet's order, and one that nobody has paid, do not exist here.
        foreach (var hidden in new[] { foreign, unpaid, Guid.NewGuid() })
        {
            await FoodHost.RefusedAsync("food_order_not_found", 404, () => kitchen.GetAsync(hidden));
            await FoodHost.RefusedAsync("food_order_not_found", 404, () => kitchen.StepAsync(hidden, FoodOrderStep.Accept, 1));
        }
        await FoodHost.RefusedAsync("outlet_not_found", 404, () => elsewhere.Host.Orders(service => service.GetAsync(kitchen.Owner, elsewhere.Place.Outlet, foreign)));
        await FoodHost.RefusedAsync("outlet_not_found", 404, () => elsewhere.Host.Orders(service => service.TakeStepAsync(kitchen.Owner, elsewhere.Place.Outlet, foreign, FoodOrderStep.Accept, new FoodOrderStepRequest(), FoodETag.Order(1))));
        await FoodHost.RefusedAsync("business_not_found", 404, () => List(elsewhere.Owner));
        Assert.Equal("Placed|Pending|1|-|0", await elsewhere.StateAsync(foreign));
    }

    [Fact]
    public async Task SomebodyWhoLeavesTheTeam_CanDoNothingAnyMore()
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        var order = await kitchen.CashAsync();
        await kitchen.Host.DeactivateAsync(kitchen.Manager.Actor.UserId);
        Assert.NotEqual("ok", await FoodHost.OutcomeAsync(() => kitchen.StepAsync(order, FoodOrderStep.Accept, 1, kitchen.Manager)));
        await kitchen.Host.ExecuteAsync($"UPDATE `partner_memberships` SET `Status` = 'Revoked', `RevokedAtUtc` = '2026-12-30' WHERE `UserId` = '{kitchen.Cook.Actor.UserId}'");
        await FoodHost.RefusedAsync("outlet_not_found", 404, () => kitchen.GetAsync(order, kitchen.Cook));
        Assert.Equal("Placed|Pending|1|-|0", await kitchen.StateAsync(order));
    }

    // ---------------------------------------------------------------- at the same time, and again

    [Fact]
    public async Task TwoPeopleAcceptAtOnce_OneDoes_AndTheOtherLearnsThatTheOrderHasChanged()
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        var order = await kitchen.CashAsync();
        // The outlet is the first row that both need.
        var outcomes = await kitchen.Host.RaceAsync($"SELECT 1 FROM `food_outlets` WHERE `Id` = '{kitchen.Place.Outlet}'", () => kitchen.StepAsync(order, FoodOrderStep.Accept, 1), () => kitchen.StepAsync(order, FoodOrderStep.Accept, 1, kitchen.Manager));
        Assert.Equal(["ok", "version_mismatch"], outcomes.Order());
        Assert.Equal(["-|Placed|Customer|-", "Placed|Accepted|Partner|-"], await kitchen.EventsAsync(order));
        Assert.Equal(["food.order.received", "food.order.accepted"], await kitchen.NoticesAsync(order));
    }

    [Fact]
    public async Task OneAcceptsAndOneRejectsAtOnce_OnlyOneOfTheTwoHappens()
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        var order = await kitchen.CashAsync();
        var outcomes = await kitchen.Host.RaceAsync(Row(order), () => kitchen.StepAsync(order, FoodOrderStep.Accept, 1), () => kitchen.StepAsync(order, FoodOrderStep.Reject, 1, kitchen.Manager, "too_busy"));
        Assert.Equal(["ok", "version_mismatch"], outcomes.Order());
        Assert.Equal(outcomes[0] == "ok" ? "Accepted|Pending|2|-|0" : "Rejected|Pending|2|too_busy|0", await kitchen.StateAsync(order));
        Assert.Equal(2, (await kitchen.EventsAsync(order)).Length);
    }

    /// <summary>The version would notice a conflict as well. The lock makes the second one wait instead of working on an old state.</summary>
    [Fact]
    public async Task AStepAndTheEndOfTheTime_LockTheOrder_BeforeTheyDecide()
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        var (accepted, expired) = (await kitchen.CashAsync(), await kitchen.CashAsync());
        var statements = new ConcurrentQueue<string>();
        kitchen.Host.Executing = statements.Enqueue;
        async Task LockedFirstAsync(Func<Task> work)
        {
            statements.Clear();
            await work();
            var locked = Array.FindIndex([.. statements], sql => sql.Contains("FROM `food_orders`", StringComparison.Ordinal) && sql.Contains("FOR UPDATE", StringComparison.Ordinal));
            var changed = Array.FindIndex([.. statements], sql => sql.Contains("UPDATE `food_orders` SET", StringComparison.Ordinal));
            Assert.True(locked >= 0 && locked < changed, $"Locked by statement {locked}, changed by statement {changed}.");
        }

        await LockedFirstAsync(() => kitchen.StepAsync(accepted, FoodOrderStep.Accept, 1));
        kitchen.At(10);
        await LockedFirstAsync(async () => Assert.Equal(0, (await kitchen.Host.ExpireAsync()).Failed));
        Assert.Equal("Expired|Pending|2|not_accepted_in_time|0", await kitchen.StateAsync(expired));
    }

    [Fact]
    public async Task CompletedAndCancelledAtOnce_OnlyOneOfTheTwoHappens_AndTheEndStays()
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        var order = await kitchen.CashAsync(false);
        await kitchen.WalkAsync(order, FoodOrderStep.Accept, FoodOrderStep.StartPreparing, FoodOrderStep.ReadyForPickup);
        var outcomes = await kitchen.Host.RaceAsync(Row(order), () => kitchen.StepAsync(order, FoodOrderStep.Complete, 4), () => kitchen.StepAsync(order, FoodOrderStep.Cancel, 4, kitchen.Manager, "customer_request"));
        Assert.Equal(["ok", "version_mismatch"], outcomes.Order());
        var state = await kitchen.StateAsync(order);
        Assert.Equal(outcomes[0] == "ok" ? "Completed|Pending|5|-|0" : "Cancelled|Pending|5|customer_request|0", state);
        foreach (var step in Enum.GetValues<FoodOrderStep>())
            Assert.Equal("food_order_step_not_possible",
                await FoodHost.OutcomeAsync(() => kitchen.StepAsync(order, step, 5, reason: step == FoodOrderStep.Reject ? "too_busy" : step == FoodOrderStep.Cancel ? "customer_request" : null)));
        Assert.Equal(state, await kitchen.StateAsync(order));
    }

    [Fact]
    public async Task TheSameStepAgain_ChangesNothing_AlsoIfBothArriveTogether()
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        var order = await kitchen.CashAsync(false);
        await kitchen.WalkAsync(order, FoodOrderStep.Accept, FoodOrderStep.StartPreparing, FoodOrderStep.ReadyForPickup);
        // The answer was lost, and the browser sends the request twice more.
        Assert.Equal(["ok", "ok"], await kitchen.Host.RaceAsync(Row(order), () => kitchen.StepAsync(order, FoodOrderStep.Complete, 4), () => kitchen.StepAsync(order, FoodOrderStep.Complete, 4)));
        var again = await kitchen.StepAsync(order, FoodOrderStep.Complete, 4);
        Assert.Equal(("completed", FoodETag.Order(5)), (again.Status, again.Version));
        Assert.Equal(5, (await kitchen.EventsAsync(order)).Length);
        Assert.Equal(5, (await kitchen.NoticesAsync(order)).Length);
        // Somebody else's completion is no repetition.
        await FoodHost.RefusedAsync("version_mismatch", 412, () => kitchen.StepAsync(order, FoodOrderStep.Complete, 4, kitchen.Manager));
    }

    // ---------------------------------------------------------------- the time limit

    [Fact]
    public async Task NobodyAcceptsInTime_TheOrderEndsOnce_AndTheCustomerIsToldWhy()
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        var (order, accepted) = (await kitchen.CashAsync(), await kitchen.CashAsync());
        kitchen.At(9.99);
        await kitchen.StepAsync(accepted, FoodOrderStep.Accept, 1);
        Assert.Equal(0, (await kitchen.Host.ExpireAsync()).Failed);
        Assert.Equal("Placed|Pending|1|-|0", await kitchen.StateAsync(order));
        kitchen.At(10);
        // Two servers that both wait for this order, and again later. The events below say that it has ended once.
        Assert.Equal(["ok", "ok"], await kitchen.Host.RaceAsync(Row(order), kitchen.Host.ExpireAsync, kitchen.Host.ExpireAsync));
        kitchen.At(30);
        Assert.Equal(0, (await kitchen.Host.ExpireAsync()).Failed);
        Assert.Equal("Expired|Pending|2|not_accepted_in_time|0", await kitchen.StateAsync(order));
        Assert.Equal(["-|Placed|Customer|-", "Placed|Expired|System|not_accepted_in_time"], await kitchen.EventsAsync(order));
        Assert.Equal(["food.order.received", "food.order.expired"], await kitchen.NoticesAsync(order));
        Assert.Equal("Accepted|Pending|2|-|0", await kitchen.StateAsync(accepted));
        var seen = await kitchen.SeenAsync(order);
        Assert.Equal(("expired", "not_accepted_in_time", kitchen.Start.AddMinutes(10)), (Text(seen, "status"), Text(seen, "endReason"), seen.GetProperty("history")[1].GetProperty("at").GetDateTimeOffset()));
    }

    [Fact]
    public async Task AcceptedTooLate_TheOrderEndsThere_EvenWithoutAWorker()
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        var order = await kitchen.CashAsync();
        kitchen.At(10);
        Assert.Empty((await kitchen.GetAsync(order)).Steps);
        await FoodHost.RefusedAsync("food_order_accept_too_late", 409, () => kitchen.StepAsync(order, FoodOrderStep.Accept, 1));
        Assert.Equal("Expired|Pending|2|not_accepted_in_time|0", await kitchen.StateAsync(order));
        Assert.Equal("Placed|Expired|System|not_accepted_in_time", (await kitchen.EventsAsync(order))[1]);
        await FoodHost.RefusedAsync("food_order_step_not_possible", 409, () => kitchen.StepAsync(order, FoodOrderStep.Accept, 2));
    }

    [Fact]
    public async Task AcceptedInTheLastSecond_WhileTheTimeRunsOut_OnlyOneOfTheTwoHappens()
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        await using var worker = await FoodHost.CreateAsync(fixture);
        var order = await kitchen.CashAsync();
        kitchen.At(9.99);
        worker.Clock.Now = kitchen.Start.AddMinutes(10);
        var outcomes = await kitchen.Host.RaceAsync(Row(order), () => kitchen.StepAsync(order, FoodOrderStep.Accept, 1), async () => Assert.Equal(0, (await worker.ExpireAsync()).Failed));
        Assert.Equal("ok", outcomes[1]);
        Assert.Equal(outcomes[0] == "ok" ? "Accepted|Pending|2|-|0" : "Expired|Pending|2|not_accepted_in_time|0", await kitchen.StateAsync(order));
        Assert.True(outcomes[0] is "ok" or "version_mismatch", outcomes[0]);
        Assert.Equal(2, (await kitchen.EventsAsync(order)).Length);
    }

    [Fact]
    public async Task TheWorkerOfTheCustomerApi_EndsSuchAnOrderByItself()
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        var (order, inTime) = (await kitchen.CashAsync(), await kitchen.CashAsync());
        await kitchen.Host.ExecuteAsync($"UPDATE `food_orders` SET `ReceivedAtUtc` = UTC_TIMESTAMP() - INTERVAL 11 MINUTE, `AcceptBeforeUtc` = UTC_TIMESTAMP() - INTERVAL 1 MINUTE WHERE `Id` = '{order}'");
        await using var api = new CartHost(fixture.Database.Name) { WithOrderWorker = true };
        using var client = api.CreateClient();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!(await kitchen.StateAsync(order)).StartsWith("Expired", StringComparison.Ordinal))
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), "The worker has not ended the order.");
            await Task.Delay(100);
        }
        Assert.Equal("Expired|Pending|2|not_accepted_in_time|0", await kitchen.StateAsync(order));
        Assert.Equal("Placed|Pending|1|-|0", await kitchen.StateAsync(inTime));
    }

    // ---------------------------------------------------------------- money

    [Fact]
    public async Task AnOnlineOrder_ReachesTheOutletWithItsPayment_AndItsTimeStartsThen()
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        var order = await kitchen.UnpaidAsync();
        kitchen.At(9);
        await FoodHost.RefusedAsync("food_order_not_found", 404, () => kitchen.StepAsync(order, FoodOrderStep.Accept, 1));
        await kitchen.PayAsync(order);
        var seen = await kitchen.GetAsync(order);
        Assert.Equal(("placed", kitchen.Start.AddMinutes(9), kitchen.Start.AddMinutes(19), "online", "succeeded"), (seen.Status, seen.ReceivedAt, seen.AcceptBefore, seen.Payment!.Method, seen.Payment.Status));
        Assert.Equal(["food.order.received"], await kitchen.NoticesAsync(order));
        kitchen.At(15);
        await kitchen.WalkAsync(order, FoodOrderStep.Accept, FoodOrderStep.StartPreparing, FoodOrderStep.ReadyForDispatch, FoodOrderStep.Dispatch, FoodOrderStep.Complete);
        Assert.StartsWith("Completed|Succeeded|", await kitchen.StateAsync(order), StringComparison.Ordinal);
        Assert.EndsWith("|-|0", await kitchen.StateAsync(order), StringComparison.Ordinal);
    }

    /// <summary>Nothing is refunded and nothing is promised: the money stays where it is, and somebody must look at it.</summary>
    [Theory]
    [InlineData("reject", "Rejected", "cannot_deliver")]
    [InlineData("cancel", "Cancelled", "cannot_fulfil")]
    [InlineData("expire", "Expired", "not_accepted_in_time")]
    public async Task APaidOrderThatEndsWithoutFood_GoesToTheReviewOfPayments(string end, string status, string reason)
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        var order = await kitchen.UnpaidAsync();
        await kitchen.PayAsync(order);
        var version = long.Parse((await kitchen.StateAsync(order)).Split('|')[2], CultureInfo.InvariantCulture);
        if (end == "reject") await kitchen.StepAsync(order, FoodOrderStep.Reject, version, reason: reason);
        else if (end == "cancel")
        {
            await kitchen.WalkAsync(order, FoodOrderStep.Accept);
            await kitchen.StepAsync(order, FoodOrderStep.Cancel, version + 1, reason: reason);
        }
        else
        {
            kitchen.At(10);
            Assert.Equal(0, (await kitchen.Host.ExpireAsync()).Failed);
        }
        var state = (await kitchen.StateAsync(order)).Split('|');
        Assert.Equal((status, "Succeeded", reason, "1"), (state[0], state[1], state[3], state[4]));
        var seen = await kitchen.SeenAsync(order);
        Assert.Equal((true, "succeeded"), (seen.GetProperty("paymentInReview").GetBoolean(), Text(seen, "paymentStatus")));
        Assert.DoesNotContain("refund", seen.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The database refuses what no code would do: food for an order that nobody has paid.</summary>
    [Fact]
    public async Task TheDatabase_KeepsUnpaidOrdersOutOfTheKitchen()
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        var order = await kitchen.UnpaidAsync();
        foreach (var status in "Placed Accepted Preparing ReadyForDispatch Dispatched Completed".Split(' '))
        {
            var end = status == "Completed" ? ", `EndedAtUtc` = '2026-12-30'" : "";
            var error = await Assert.ThrowsAsync<MySqlException>(() => kitchen.Host.ExecuteAsync($"UPDATE `food_orders` SET `Status` = '{status}', `ReceivedAtUtc` = '2026-12-30 10:00', `AcceptBeforeUtc` = '2026-12-30 10:10'{end} WHERE `Id` = '{order}'"));
            Assert.Contains("CK_food_orders_payment", error.Message, StringComparison.Ordinal);
        }
    }

    // ---------------------------------------------------------------- archiving

    private static string OutletRow(Kitchen kitchen) => $"SELECT 1 FROM `food_outlets` WHERE `Id` = '{kitchen.Place.Outlet}'";
    private static async Task<string> OutletTagAsync(Kitchen kitchen) => (await kitchen.Host.Outlets(service => service.GetAsync(kitchen.Host.AsAdmin, kitchen.Place.Outlet)))!.ETag;
    private static async Task DeactivateOutletAsync(Kitchen kitchen)
    {
        var tag = await OutletTagAsync(kitchen);
        await kitchen.Host.Outlets(service => service.DeactivateAsync(kitchen.Host.Admin, kitchen.Place.Outlet, tag));
    }

    private static async Task ArchiveOutletAsync(Kitchen kitchen)
    {
        var tag = await OutletTagAsync(kitchen);
        await kitchen.Host.Outlets(service => service.ArchiveAsync(kitchen.Host.Admin, kitchen.Place.Outlet, ArchiveReason.BusinessClosed, null, tag));
    }

    private static async Task ArchiveBusinessAsync(Kitchen kitchen)
    {
        var tag = (await kitchen.Host.Business(service => service.GetAsync(kitchen.Place.Business)))!.ETag;
        await kitchen.Host.Business(service => service.ArchiveAsync(kitchen.Host.Admin, kitchen.Place.Business, ArchiveReason.BusinessClosed, null, tag));
    }

    private static async Task<string> ArchivedAsync(Kitchen kitchen) =>
        (await kitchen.Host.RowsAsync($"SELECT CONCAT(o.`ArchivedAtUtc` IS NOT NULL, '|', b.`ArchivedAtUtc` IS NOT NULL) FROM `food_outlets` o JOIN `food_businesses` b ON b.`OrganizationId` = o.`OrganizationId` WHERE o.`Id` = '{kitchen.Place.Outlet}'")).Single()[0];

    [Fact]
    public async Task AnOutletWithAnOpenOrder_IsArchivedOnlyAfterItsEnd_AndThePartnerCanStillFinishIt()
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        var order = await kitchen.CashAsync();
        await DeactivateOutletAsync(kitchen);
        await FoodHost.RefusedAsync("outlet_has_open_orders", 409, () => ArchiveOutletAsync(kitchen));
        // Another outlet of the same business has no order and is not held.
        var second = await kitchen.Host.AddOutletAsync(kitchen.Place.Business);
        await kitchen.Host.Outlets(service => service.ArchiveAsync(kitchen.Host.Admin, second.Id, ArchiveReason.Other, "Entered twice", second.ETag));
        // A deactivated outlet accepts nothing more, so this order was accepted before.
        await kitchen.Host.ExecuteAsync($"UPDATE `food_orders` SET `Status` = 'Accepted' WHERE `Id` = '{order}'");
        foreach (var step in new[] { FoodOrderStep.StartPreparing, FoodOrderStep.ReadyForDispatch, FoodOrderStep.Dispatch, FoodOrderStep.Complete })
        {
            await FoodHost.RefusedAsync("outlet_has_open_orders", 409, () => ArchiveOutletAsync(kitchen));
            await kitchen.WalkAsync(order, step);
        }
        Assert.Equal("0|0", await ArchivedAsync(kitchen));
        await ArchiveOutletAsync(kitchen);
        var suspended = (await kitchen.Host.Business(service => service.GetAsync(kitchen.Place.Business)))!;
        await kitchen.Host.Business(service => service.SuspendAsync(kitchen.Host.Admin, kitchen.Place.Business, suspended.ETag));
        await ArchiveBusinessAsync(kitchen);
        Assert.Equal("1|1", await ArchivedAsync(kitchen));
        var audit = await kitchen.Host.AuditAsync(kitchen.Place.Outlet);
        Assert.Equal(5, audit.Count(line => line == "food.outlet.archive Denied outlet_has_open_orders"));
        Assert.Single(audit, line => line == "food.outlet.archive Succeeded");
    }

    /// <summary>The customer may pay at any moment, and then there must be an outlet.</summary>
    [Fact]
    public async Task AnOrderThatWaitsForItsPayment_KeepsTheOutletAsWell()
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        var order = await kitchen.UnpaidAsync();
        await DeactivateOutletAsync(kitchen);
        await FoodHost.RefusedAsync("outlet_has_open_orders", 409, () => ArchiveOutletAsync(kitchen));
        await kitchen.Host.ExecuteAsync($"UPDATE `food_orders` SET `Status` = 'Expired', `PaymentStatus` = 'Cancelled', `EndedAtUtc` = UTC_TIMESTAMP(6), `EndReason` = 'not_paid_in_time' WHERE `Id` = '{order}'");
        await ArchiveOutletAsync(kitchen);
        Assert.Equal("1|0", await ArchivedAsync(kitchen));
    }

    /// <summary>An outlet that was archived before this rule may still have an open order. Its business stays until somebody has dealt with it.</summary>
    [Fact]
    public async Task ABusiness_IsNotArchived_WhileAnArchivedOutletHasAnOpenOrder()
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        await using var elsewhere = await Kitchen.OpenAsync(fixture);
        var order = await kitchen.CashAsync();
        await PutAwayAsync(kitchen);
        await PutAwayAsync(elsewhere);
        await FoodHost.RefusedAsync("business_has_open_orders", 409, () => ArchiveBusinessAsync(kitchen));
        // The order of one business does not hold another one.
        await ArchiveBusinessAsync(elsewhere);
        await kitchen.Host.ExecuteAsync(EndOf(order));
        await ArchiveBusinessAsync(kitchen);
        Assert.Equal(("1|1", "1|1"), (await ArchivedAsync(kitchen), await ArchivedAsync(elsewhere)));
    }

    private static string EndOf(Guid order) => $"UPDATE `food_orders` SET `Status` = 'Expired', `EndedAtUtc` = UTC_TIMESTAMP(6), `EndReason` = 'not_accepted_in_time' WHERE `Id` = '{order}'";
    private static string OpenAgain(Guid order) => $"UPDATE `food_orders` SET `Status` = 'Placed', `EndedAtUtc` = NULL, `EndReason` = NULL WHERE `Id` = '{order}'";

    /// <summary>Straight in the database, as it could have been before the rule.</summary>
    private static async Task PutAwayAsync(Kitchen kitchen)
    {
        await kitchen.Host.ExecuteAsync($"UPDATE `food_businesses` SET `Status` = 'Suspended' WHERE `OrganizationId` = '{kitchen.Place.Business}'");
        await kitchen.Host.ExecuteAsync($"UPDATE `food_outlets` SET `Status` = 'Deactivated', `ArchivedAtUtc` = UTC_TIMESTAMP(6), `ArchivedByUserId` = '{kitchen.Host.Admin.UserId}', `ArchiveReasonCode` = 'business_closed' WHERE `Id` = '{kitchen.Place.Outlet}'");
    }

    /// <summary>
    /// Placing an order holds a shared lock on business and outlet until it is saved. Here that is done by hand, so that the order appears exactly while the archiving waits. Whoever counted
    /// before the lock would find nothing and archive.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOrderThatIsSavedWhileTheArchivingWaits_IsNoticed(bool wholeBusiness)
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        var order = await kitchen.CashAsync();
        await kitchen.Host.ExecuteAsync(EndOf(order));
        if (wholeBusiness) await PutAwayAsync(kitchen);
        else await DeactivateOutletAsync(kitchen);

        await using var placing = await kitchen.Host.ConnectAsync();
        await using var transaction = await placing.BeginTransactionAsync();
        await ShopMigrationKit.ExecuteAsync(placing, transaction, $"SELECT 1 FROM `food_businesses` WHERE `OrganizationId` = '{kitchen.Place.Business}' FOR SHARE");
        await ShopMigrationKit.ExecuteAsync(placing, transaction, OutletRow(kitchen) + " FOR SHARE");
        await ShopMigrationKit.ExecuteAsync(placing, transaction, OpenAgain(order));
        var archiving = Task.Run(() => FoodHost.OutcomeAsync(() => wholeBusiness ? ArchiveBusinessAsync(kitchen) : ArchiveOutletAsync(kitchen)));
        await kitchen.Host.WaitForWaitersAsync(1);
        await transaction.CommitAsync();
        Assert.Equal(wholeBusiness ? "business_has_open_orders" : "outlet_has_open_orders", await archiving);
        Assert.Equal(wholeBusiness ? "1|0" : "0|0", await ArchivedAsync(kitchen));
    }

    /// <summary>The other way round: the lock that every order takes waits for the archiving and then finds the outlet archived, which refuses the order (<c>FoodOrderServiceTests</c>).</summary>
    [Fact]
    public async Task TheLockOfAnOrder_WaitsForTheArchiving_AndSeesIt()
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        await DeactivateOutletAsync(kitchen);
        Task<string>? ordering = null;
        kitchen.Host.Committing = _ =>
        {
            kitchen.Host.Committing = null;
            ordering = Task.Run(async () =>
            {
                // The locks of an order, on a connection of its own.
                await using var other = await kitchen.Host.ConnectAsync();
                return await ShopMigrationKit.ScalarAsync(other, $"SELECT `ArchivedAtUtc` IS NULL FROM `food_outlets` WHERE `Id` = '{kitchen.Place.Outlet}' FOR SHARE");
            });
            kitchen.Host.WaitForWaitersAsync(1).GetAwaiter().GetResult();
        };
        await ArchiveOutletAsync(kitchen);
        Assert.Equal("0", await ordering!);
    }

    /// <summary>Completion and archiving at once: either the archiving waits and finds the order completed, or it is refused. Never an archived outlet with an open order.</summary>
    [Fact]
    public async Task CompletedAndArchivedAtOnce_TheOrderIsNeverLost()
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        var order = await kitchen.CashAsync(false);
        await kitchen.WalkAsync(order, FoodOrderStep.Accept, FoodOrderStep.StartPreparing, FoodOrderStep.ReadyForPickup);
        await DeactivateOutletAsync(kitchen);
        var outcomes = await kitchen.Host.RaceAsync(OutletRow(kitchen), () => kitchen.StepAsync(order, FoodOrderStep.Complete, 4), () => ArchiveOutletAsync(kitchen));
        Assert.True(outcomes[1] is "ok" or "outlet_has_open_orders", outcomes[1]);
        Assert.Equal("Completed|Pending|5|-|0", await kitchen.StateAsync(order));
        Assert.Equal(outcomes[1] == "ok" ? "1|0" : "0|0", await ArchivedAsync(kitchen));
    }

    // ---------------------------------------------------------------- all or nothing

    [Theory]
    [InlineData("food_order_events")]
    [InlineData("outbox_messages")]
    [InlineData("admin_audit_events")]
    public async Task IfOneRecordCannotBeSaved_NothingIs(string table)
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        var order = await kitchen.CashAsync();
        var failed = 0;
        kitchen.Host.Executing = sql =>
        {
            // The first writing of it. The audit trail records the failure itself afterwards.
            if (sql.Contains($"INSERT INTO `{table}`", StringComparison.Ordinal) && Interlocked.Increment(ref failed) == 1) throw new InvalidOperationException("The disk is full.");
        };
        await Assert.ThrowsAnyAsync<Exception>(() => kitchen.StepAsync(order, FoodOrderStep.Accept, 1));
        Assert.True(failed >= 1);
        kitchen.Host.Executing = null;
        Assert.Equal("Placed|Pending|1|-|0", await kitchen.StateAsync(order));
        Assert.Single(await kitchen.EventsAsync(order));
        Assert.Single(await kitchen.NoticesAsync(order));
        // And the step is still possible.
        await kitchen.StepAsync(order, FoodOrderStep.Accept, 1);
        Assert.Equal("Accepted|Pending|2|-|0", await kitchen.StateAsync(order));
    }

    // ---------------------------------------------------------------- notices

    /// <summary>Collects what it is given for one order. Others in the same database are taken without a word.</summary>
    private sealed class Channel(Guid order) : IFoodNoticeChannel
    {
        public ConcurrentQueue<FoodNotice> Sent { get; } = new();
        public Func<FoodNotice, Task>? Sending { get; set; }

        public async Task SendAsync(FoodNotice notice, CancellationToken cancellationToken)
        {
            if (notice.OrderId != order) return;
            Sent.Enqueue(notice);
            if (Sending is not null) await Sending(notice);
        }
    }

    private static Task<FoodNoticeRun> DispatchAsync(FoodHost host, params IFoodNoticeChannel[] channels) =>
        new FoodNoticeDispatcher(host.Services.GetRequiredService<IServiceScopeFactory>(), channels, host.Clock, NullLogger<FoodNoticeDispatcher>.Instance).RunAsync(1000, CancellationToken.None);

    /// <summary>Attempts, whether there is a next one, whether it was handed over, and the last error.</summary>
    private static async Task<string[]> OutboxAsync(FoodHost host, Guid order) =>
        [.. (await host.RowsAsync("SELECT CONCAT_WS('|', `EventType`, `Attempts`, IF(`NextAttemptAtUtc` IS NULL, 'never', 'later'), IF(`PublishedAt` IS NULL, 'open', 'handed over'), IFNULL(`LastError`, '-')) " +
            $"FROM `outbox_messages` WHERE `IdempotencyKey` LIKE 'food-order:{order}:%' ORDER BY `IdempotencyKey`")).Select(row => row[0])];

    [Fact]
    public async Task WithoutAChannel_NoticesStayAsTheyAre_AndNobodyClaimsADelivery()
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        var order = await kitchen.CashAsync();
        Assert.Equal(new FoodNoticeRun(0, 0, 0), await DispatchAsync(kitchen.Host));
        Assert.Equal(["food.order.received|0|later|open|-"], await OutboxAsync(kitchen.Host, order));
    }

    [Fact]
    public async Task ANotice_IsHandedOverOnce_WithoutAnythingPersonal_AlsoWithTwoServers()
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        var order = await kitchen.CashAsync();
        await kitchen.StepAsync(order, FoodOrderStep.Reject, 1, reason: FoodOrderEnd.Other, note: "The cook is ill");
        var (one, two) = (new Channel(order), new Channel(order));
        // The second server runs while the first one is still sending.
        one.Sending = _ => DispatchAsync(kitchen.Host, two);
        await DispatchAsync(kitchen.Host, one);
        await DispatchAsync(kitchen.Host, two);
        Assert.Empty(two.Sent);
        Assert.Equal([("food.order.received", FoodNoticeAudience.Outlet, "placed"), ("food.order.rejected", FoodNoticeAudience.Customer, "rejected")], one.Sent.OrderBy(notice => notice.Type).Select(notice => (notice.Type, notice.Audience, notice.Status)));
        Assert.Equal(["food.order.received|1|never|handed over|-", "food.order.rejected|1|never|handed over|-"], await OutboxAsync(kitchen.Host, order));
        var saved = string.Concat((await kitchen.Host.RowsAsync($"SELECT `Payload` FROM `outbox_messages` WHERE `IdempotencyKey` LIKE 'food-order:{order}:%'")).Select(row => row[0]));
        foreach (var secret in new[] { "Test Customer", "+9191", "Test Lane", "The cook is ill", kitchen.Customer.Id.ToString(), kitchen.Owner.Actor.UserId.ToString() }) Assert.DoesNotContain(secret, saved, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AChannelThatFails_IsTriedAgainLater_AndGivenUpInTheEnd_WhileTheOrderGoesOn()
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        var order = await kitchen.CashAsync();
        var channel = new Channel(order) { Sending = _ => throw new HttpRequestException("secret of the provider") };
        var minute = 0.0;
        for (var attempt = 1; attempt <= FoodNoticeDispatcher.Pauses.Length + 1; attempt++)
        {
            kitchen.At(minute);
            var run = await DispatchAsync(kitchen.Host, channel);
            Assert.True(run.Failed >= 1);
            // Not again before the pause is over.
            await DispatchAsync(kitchen.Host, channel);
            Assert.Equal(attempt, channel.Sent.Count);
            Assert.Equal([$"food.order.received|{attempt}|{(attempt > FoodNoticeDispatcher.Pauses.Length ? "never" : "later")}|open|HttpRequestException"], await OutboxAsync(kitchen.Host, order));
            if (attempt <= FoodNoticeDispatcher.Pauses.Length) minute += FoodNoticeDispatcher.Pauses[attempt - 1].TotalMinutes;
        }
        kitchen.At(110);
        await DispatchAsync(kitchen.Host, channel);
        Assert.Equal(FoodNoticeDispatcher.Pauses.Length + 1, channel.Sent.Count);
        Assert.Single(channel.Sent.Select(notice => notice.Id).Distinct());

        // The next order is accepted although no notice gets through.
        kitchen.At(0);
        var next = await kitchen.CashAsync();
        await kitchen.StepAsync(next, FoodOrderStep.Accept, 1);
        Assert.Equal("Accepted|Pending|2|-|0", await kitchen.StateAsync(next));
    }

    [Fact]
    public async Task AnOldNotice_IsNotSentAnyMore_AndOneThatRecoversIs()
    {
        await using var kitchen = await Kitchen.OpenAsync(fixture);
        var (old, slow) = (await kitchen.CashAsync(), await kitchen.CashAsync());
        kitchen.At(119);
        var channel = new Channel(slow) { Sending = _ => throw new TimeoutException() };
        await DispatchAsync(kitchen.Host, channel);
        await kitchen.Host.ExecuteAsync($"UPDATE `outbox_messages` SET `Attempts` = 0, `PublishedAt` = NULL, `NextAttemptAtUtc` = `OccurredAt` WHERE `IdempotencyKey` = 'food-order:{old}:1'");
        channel.Sending = null;
        kitchen.At(120);
        await DispatchAsync(kitchen.Host, channel);
        Assert.Equal(["food.order.received|2|never|handed over|-"], await OutboxAsync(kitchen.Host, slow));
        kitchen.At(121);
        await kitchen.Host.ExecuteAsync($"UPDATE `outbox_messages` SET `Attempts` = 0, `PublishedAt` = NULL, `NextAttemptAtUtc` = `OccurredAt` WHERE `IdempotencyKey` = 'food-order:{old}:1'");
        var late = new Channel(old);
        Assert.True((await DispatchAsync(kitchen.Host, late)).Outdated >= 1);
        Assert.Empty(late.Sent);
        Assert.Equal(["food.order.received|0|never|open|outdated"], await OutboxAsync(kitchen.Host, old));
    }
}
