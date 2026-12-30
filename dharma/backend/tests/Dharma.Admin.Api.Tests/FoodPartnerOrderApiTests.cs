using System.Net;
using System.Text.Json;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using static Dharma.Admin.Api.Tests.FoodApiKit;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// What members of a business see of food orders and may do with them (doc 38), through the real API without a database. That everything holds on MySQL, also at the same time, is in
/// <c>FoodPartnerOrderMySqlTests</c>.
/// </summary>
public sealed class FoodPartnerOrderApiTests(AdminApiFactory factory) : IClassFixture<AdminApiFactory>
{
    private sealed record Kitchen(FoodApiKit Kit, string Business, string Outlet, string Other, FoodUser Owner, FoodUser Manager, FoodUser Cook)
    {
        public FoodUser As(string role) => role switch { "owner" => Owner, "manager" => Manager, _ => Cook };
        public static string Url(StoredFoodOrder order, string step = "") => $"{PartnerRoot}/outlets/{order.OutletId}/orders/{order.Id}{(step.Length == 0 ? "" : "/" + step)}";
        public Task<ApiReply> StepAsync(StoredFoodOrder order, string step, FoodUser user, object? body = null, string version = "\"r1-1\"") => Kit.SendAsync(HttpMethod.Post, Url(order, step), user, body ?? BodyOf(step), version);
        public Task<JsonElement> ListAsync(FoodUser user, string query = "") => Kit.GetAsync($"{PartnerRoot}/businesses/{Business}/orders{query}", user);
        public static FoodOrderStepRequest? BodyOf(string step) => step switch { "reject" => new("too_busy"), "cancel" => new("cannot_fulfil"), _ => null };
    }

    private async Task<Kitchen> OpenAsync()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApprovedAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        await kit.OutletAsync(outlet, HttpMethod.Put, "services", new { dineIn = false, takeaway = true, delivery = true });
        await kit.OutletAsync(outlet, HttpMethod.Put, "hours", AllWeek);
        await kit.OutletAsync(outlet, HttpMethod.Post, "licence/submit", new { number = "10012345678901", expiresOn = "2090-12-31" });
        await kit.OutletAsync(outlet, HttpMethod.Post, "licence/accept");
        await kit.OutletAsync(outlet, HttpMethod.Post, "activate");
        var other = await kit.AddOutletAsync(business, owner, "cloud_kitchen", "Second outlet");
        var (manager, _) = await kit.MemberAsync(business, "manager", outlet);
        var (cook, _) = await kit.MemberAsync(business, "kitchen_staff", outlet);
        return new Kitchen(kit, business, outlet, other, owner, manager, cook);
    }

    private StoredFoodOrder Plant(Kitchen kitchen, FoodOrderStatus status = FoodOrderStatus.Placed, bool isDelivery = true, DateTimeOffset? at = null, string? outlet = null, FoodPaymentMethod method = FoodPaymentMethod.Cod,
        FoodPaymentStatus payment = FoodPaymentStatus.Pending) => factory.Food.PlantOrder(Guid.Parse(kitchen.Business), Guid.Parse(outlet ?? kitchen.Outlet), status, isDelivery, at, method, payment);

    private StoredFoodOrder Stored(StoredFoodOrder order) => factory.Food.Stored.Orders[order.Id];
    private static string Text(JsonElement of, string name) => of.GetProperty(name).GetString()!;
    private static string[] Steps(JsonElement of) => [.. of.GetProperty("steps").EnumerateArray().Select(step => step.GetString()!)];
    private static readonly string[] AllSteps = ["accept", "reject", "start-preparing", "ready-for-pickup", "ready-for-dispatch", "dispatch", "complete", "cancel"];

    /// <summary>Every role with every step in every state and for both ways of handing over: 8 steps, 10 states, 2 ways, 3 roles.</summary>
    [Theory]
    [InlineData("owner")]
    [InlineData("manager")]
    [InlineData("kitchen_staff")]
    public async Task EachStep_IsPossibleOnlyFromItsState_AndOnlyForItsRoles(string role)
    {
        var kitchen = await OpenAsync();
        var mayAll = role != "kitchen_staff";
        foreach (var isDelivery in new[] { true, false })
        {
            var ready = isDelivery ? FoodOrderStatus.ReadyForDispatch : FoodOrderStatus.ReadyForPickup;
            var allowed = new Dictionary<(string Step, FoodOrderStatus From), FoodOrderStatus>
            {
                [("accept", FoodOrderStatus.Placed)] = FoodOrderStatus.Accepted, [("reject", FoodOrderStatus.Placed)] = FoodOrderStatus.Rejected, [("start-preparing", FoodOrderStatus.Accepted)] = FoodOrderStatus.Preparing,
                [(isDelivery ? "ready-for-dispatch" : "ready-for-pickup", FoodOrderStatus.Preparing)] = ready, [("complete", isDelivery ? FoodOrderStatus.Dispatched : ready)] = FoodOrderStatus.Completed,
                [("cancel", FoodOrderStatus.Accepted)] = FoodOrderStatus.Cancelled, [("cancel", FoodOrderStatus.Preparing)] = FoodOrderStatus.Cancelled, [("cancel", ready)] = FoodOrderStatus.Cancelled
            };
            if (isDelivery) (allowed[("dispatch", ready)], allowed[("cancel", FoodOrderStatus.Dispatched)]) = (FoodOrderStatus.Dispatched, FoodOrderStatus.Cancelled);
            foreach (var from in Enum.GetValues<FoodOrderStatus>().Where(status => status != FoodOrderStatus.PendingPayment))
            {
                if (from == (isDelivery ? FoodOrderStatus.ReadyForPickup : FoodOrderStatus.ReadyForDispatch) || (!isDelivery && from == FoodOrderStatus.Dispatched)) continue; // no such order
                var offered = Steps(await kitchen.Kit.GetAsync(Kitchen.Url(Plant(kitchen, from, isDelivery)), kitchen.As(role)));
                foreach (var step in AllSteps)
                {
                    var order = Plant(kitchen, from, isDelivery);
                    var reply = await kitchen.StepAsync(order, step, kitchen.As(role));
                    var what = $"{step} from {from} as {role}, delivery {isDelivery}: {reply}";
                    var hasRole = mayAll || step is "start-preparing" or "ready-for-pickup" or "ready-for-dispatch";
                    var isPossible = allowed.TryGetValue((step, from), out var next);
                    if (!hasRole) ShopApiDriver.AssertProblem(reply, HttpStatusCode.Forbidden, "permission_denied");
                    else if (isPossible)
                    {
                        Assert.True(reply.Status == HttpStatusCode.OK, what);
                        Assert.Equal((FoodCodes.Of(next), "\"r1-2\""), (Text(reply.Body, "status"), reply.ETag));
                    }
                    else ShopApiDriver.AssertProblem(reply, HttpStatusCode.Conflict, "food_order_step_not_possible");
                    Assert.True((Stored(order).Status, Stored(order).History.Count) == (hasRole && isPossible ? (next, 2) : (from, 1)), what);
                    // The portal offers exactly what the server allows.
                    Assert.True(offered.Contains(step.Replace('-', '_')) == (hasRole && isPossible), $"offered for {what}");
                }
            }
        }
    }

    [Fact]
    public async Task AWholeDelivery_IsRecordedStepByStep_AndNothingOfTheOrderItselfChanges()
    {
        var kitchen = await OpenAsync();
        var order = Plant(kitchen);
        var steps = new (string Step, FoodUser User, object? Body)[]
        {
            ("accept", kitchen.Manager, null), ("start-preparing", kitchen.Cook, null), ("ready-for-dispatch", kitchen.Cook, null), ("dispatch", kitchen.Owner, new { note = "Given to Ravi" }), ("complete", kitchen.Manager, null)
        };
        for (var index = 0; index < steps.Length; index++)
            Assert.Equal(HttpStatusCode.OK, (await kitchen.StepAsync(order, steps[index].Step, steps[index].User, steps[index].Body, $"\"r1-{index + 1}\"")).Status);
        var stored = Stored(order);
        Assert.Equal(["Placed Customer", $"Accepted Partner {kitchen.Manager.Id}", $"Preparing Partner {kitchen.Cook.Id}", $"ReadyForDispatch Partner {kitchen.Cook.Id}", $"Dispatched Partner {kitchen.Owner.Id} Given to Ravi", $"Completed Partner {kitchen.Manager.Id}"],
            stored.History.Select(entry => $"{entry.To} {entry.Actor.Type}{(entry.From is null ? "" : $" {entry.Actor.UserId}")} {entry.Note}".TrimEnd()));
        // Money, dishes, address and payment are what they were. Completing says nothing about cash.
        Assert.Equal(order, stored with { Status = order.Status, Version = 1, EndedAt = null, History = order.History });
        Assert.Equal(FoodPaymentStatus.Pending, stored.PaymentStatus);
        var view = await kitchen.Kit.GetAsync(Kitchen.Url(order), kitchen.Owner);
        Assert.Empty(Steps(view));
        Assert.Equal(6, view.GetProperty("events").GetArrayLength());
        Assert.Equal("Given to Ravi", Text(view.GetProperty("events")[4], "note"));
        Assert.Equal(JsonValueKind.Null, view.GetProperty("events")[4].GetProperty("actorUserId").ValueKind);
    }

    [Fact]
    public async Task TheSameStepAgain_ChangesNothing_ButSomebodyElsesOrAnotherOneIsRefused()
    {
        var kitchen = await OpenAsync();
        var order = Plant(kitchen);
        Assert.Equal(HttpStatusCode.OK, (await kitchen.StepAsync(order, "accept", kitchen.Owner)).Status);
        var after = factory.Food.Stored;
        var again = await kitchen.StepAsync(order, "accept", kitchen.Owner);
        Assert.Equal((HttpStatusCode.OK, "accepted", "\"r1-2\""), (again.Status, Text(again.Body, "status"), again.ETag));
        ShopApiDriver.AssertProblem(await kitchen.StepAsync(order, "accept", kitchen.Manager), HttpStatusCode.PreconditionFailed, "version_mismatch");
        ShopApiDriver.AssertProblem(await kitchen.StepAsync(order, "reject", kitchen.Owner), HttpStatusCode.PreconditionFailed, "version_mismatch");
        ShopApiDriver.AssertProblem(await kitchen.StepAsync(order, "accept", kitchen.Owner, version: "\"r1-2\""), HttpStatusCode.Conflict, "food_order_step_not_possible");
        Assert.Same(after.Orders[order.Id], Stored(order));

        // A repeated rejection with another reason is another decision.
        var second = Plant(kitchen);
        Assert.Equal(HttpStatusCode.OK, (await kitchen.StepAsync(second, "reject", kitchen.Owner)).Status);
        Assert.Equal(HttpStatusCode.OK, (await kitchen.StepAsync(second, "reject", kitchen.Owner)).Status);
        ShopApiDriver.AssertProblem(await kitchen.StepAsync(second, "reject", kitchen.Owner, new { reason = "closing_soon" }), HttpStatusCode.PreconditionFailed, "version_mismatch");
        Assert.Equal(2, Stored(second).History.Count);
    }

    [Theory]
    [InlineData("accept", "owner")]
    [InlineData("reject", "manager")]
    public async Task AnAnswerAfterTheTime_EndsTheOrder_AndIsRefused(string step, string role)
    {
        var kitchen = await OpenAsync();
        var order = Plant(kitchen, at: DateTimeOffset.UtcNow.AddMinutes(-10).AddSeconds(-1));
        Assert.Empty(Steps(await kitchen.Kit.GetAsync(Kitchen.Url(order), kitchen.As(role))));
        ShopApiDriver.AssertProblem(await kitchen.StepAsync(order, step, kitchen.As(role)), HttpStatusCode.Conflict, "food_order_accept_too_late");
        var stored = Stored(order);
        Assert.Equal((FoodOrderStatus.Expired, "not_accepted_in_time", 2L), (stored.Status, stored.EndReason, stored.Version));
        Assert.Equal((FoodOrderActor.System, "not_accepted_in_time"), (stored.History[^1].Actor, stored.History[^1].Reason));
        // Once only, and it stays over.
        ShopApiDriver.AssertProblem(await kitchen.StepAsync(order, step, kitchen.As(role)), HttpStatusCode.PreconditionFailed, "version_mismatch");
        ShopApiDriver.AssertProblem(await kitchen.StepAsync(order, step, kitchen.As(role), version: "\"r1-2\""), HttpStatusCode.Conflict, "food_order_step_not_possible");
        Assert.Equal(2, Stored(order).History.Count);
    }

    [Fact]
    public async Task ReasonsAndNotes_AreChecked()
    {
        var kitchen = await OpenAsync();
        var (delivery, takeaway) = (Plant(kitchen), Plant(kitchen, isDelivery: false));
        var (cooking, collecting) = (Plant(kitchen, FoodOrderStatus.Preparing), Plant(kitchen, FoodOrderStatus.ReadyForPickup, isDelivery: false));
        foreach (var (order, step, body, field) in new (StoredFoodOrder, string, object, string)[]
        {
            (delivery, "reject", new { }, "reason"), (delivery, "reject", new { reason = "because" }, "reason"), (delivery, "reject", new { reason = "Too_Busy" }, "reason"), (delivery, "reject", new { reason = "customer_request" }, "reason"),
            (delivery, "reject", new { reason = "not_accepted_in_time" }, "reason"), (takeaway, "reject", new { reason = "cannot_deliver" }, "reason"), (delivery, "reject", new { reason = "other" }, "note"),
            (delivery, "reject", new { reason = "other", note = "  " }, "note"), (delivery, "reject", new { reason = "too_busy", note = new string('x', 301) }, "note"), (delivery, "reject", new { reason = "too_busy", note = "a\u0007b" }, "note"),
            (cooking, "cancel", new { }, "reason"), (cooking, "cancel", new { reason = "too_busy" }, "reason"), (cooking, "cancel", new { reason = "not_collected" }, "reason"), (cooking, "cancel", new { reason = "other" }, "note"),
            (collecting, "complete", new { reason = "customer_request" }, "reason")
        })
        {
            var reply = await kitchen.StepAsync(order, step, kitchen.Owner, body);
            ShopApiDriver.AssertProblem(reply, HttpStatusCode.BadRequest, "food_request_invalid");
            Assert.True(reply.Body.GetProperty("errors").TryGetProperty(field, out _), reply.ToString());
            Assert.Single(Stored(order).History);
        }
        foreach (var (order, step, body, reason) in new (StoredFoodOrder, string, object, string)[]
        {
            (delivery, "reject", new { reason = "cannot_deliver" }, "cannot_deliver"), (takeaway, "reject", new { reason = "other", note = " Gas is empty " }, "other"), (collecting, "cancel", new { reason = "not_collected" }, "not_collected")
        })
        {
            Assert.Equal(HttpStatusCode.OK, (await kitchen.StepAsync(order, step, kitchen.Owner, body)).Status);
            Assert.Equal(reason, Stored(order).EndReason);
        }
        Assert.Equal("Gas is empty", Stored(takeaway).History[^1].Note);
    }

    [Fact]
    public async Task KitchenStaff_SeeNoCustomerNoAmountAndNoPayment_Anywhere()
    {
        var kitchen = await OpenAsync();
        var order = Plant(kitchen);
        Assert.Equal(HttpStatusCode.OK, (await kitchen.StepAsync(Plant(kitchen), "reject", kitchen.Owner, new { reason = "other", note = "Internal words" })).Status);
        var urls = new[] { Kitchen.Url(order), $"{PartnerRoot}/businesses/{kitchen.Business}/orders", $"{PartnerRoot}/outlets/{kitchen.Outlet}/kitchen" };
        foreach (var url in urls)
        {
            var text = (await kitchen.Kit.GetAsync(url, kitchen.Cook)).GetRawText();
            foreach (var secret in new[] { "Asha", "+919100000123", "Secret Lane", "52000", "49000", "24000", "3000", "\"cod\"", "pending", "Internal words", "\"other\"" }) Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
            Assert.Contains(order.Reference, text, StringComparison.Ordinal);
        }
        // The board shows none of it to anybody.
        Assert.DoesNotContain("Asha", (await kitchen.Kit.GetAsync(urls[2], kitchen.Owner)).GetRawText(), StringComparison.Ordinal);

        var full = await kitchen.Kit.GetAsync(urls[0], kitchen.Manager);
        Assert.Equal(("Asha Customer", "+919100000123", "2 Secret Lane"), (Text(full.GetProperty("customer"), "name"), Text(full.GetProperty("customer"), "phone"), Text(full.GetProperty("customer").GetProperty("address"), "line1")));
        Assert.Equal(("cod", "pending", 52000L), (Text(full.GetProperty("payment"), "method"), Text(full.GetProperty("payment"), "status"), full.GetProperty("payment").GetProperty("totalMinor").GetInt64()));
        Assert.Equal(("Thali", "Full", 2, 24000L, 48000L), (Text(full.GetProperty("items")[0], "name"), Text(full.GetProperty("items")[0], "sizeName"), full.GetProperty("items")[0].GetProperty("quantity").GetInt32(),
            full.GetProperty("items")[0].GetProperty("unitPriceMinor").GetInt64(), full.GetProperty("items")[0].GetProperty("lineTotalMinor").GetInt64()));
    }

    [Theory]
    [InlineData(23.9, true)]
    [InlineData(24.1, false)]
    public async Task TheCustomer_IsShownUntilADayAfterTheEnd(double hours, bool isVisible)
    {
        var kitchen = await OpenAsync();
        var order = Plant(kitchen, FoodOrderStatus.Completed, at: DateTimeOffset.UtcNow.AddHours(-hours));
        var listed = (await kitchen.ListAsync(kitchen.Owner)).GetProperty("items").EnumerateArray().Single();
        Assert.Equal(isVisible ? JsonValueKind.String : JsonValueKind.Null, listed.GetProperty("customerName").ValueKind);
        var admin = await kitchen.Kit.GetAsync($"{AdminRoot}/orders/{order.Id}", kitchen.Kit.Admin);
        foreach (var view in new[] { await kitchen.Kit.GetAsync(Kitchen.Url(order), kitchen.Owner), admin })
        {
            Assert.Equal(isVisible ? JsonValueKind.Object : JsonValueKind.Null, view.GetProperty("customer").ValueKind);
            Assert.Equal(52000, view.GetProperty("payment").GetProperty("totalMinor").GetInt64());
        }
    }

    /// <summary>Its members could not reach the order any more. Orders that have ended, and those of other outlets, do not matter.</summary>
    [Fact]
    public async Task AnOutletWithAnOpenOrder_CannotBeArchived()
    {
        async Task RefusedAsync(Kitchen kitchen, string path, string version, string code, object? body = null)
        {
            var reply = await kitchen.Kit.SendAsync(HttpMethod.Post, $"{AdminRoot}/{path}/archive", kitchen.Kit.Admin, body ?? new { reason = "business_closed" }, version);
            ShopApiDriver.AssertProblem(reply, HttpStatusCode.Conflict, code);
        }

        foreach (var status in Enum.GetValues<FoodOrderStatus>())
        {
            var kitchen = await OpenAsync();
            await kitchen.Kit.OutletAsync(kitchen.Outlet, HttpMethod.Post, "deactivate");
            Plant(kitchen, status, isDelivery: status != FoodOrderStatus.ReadyForPickup, method: status == FoodOrderStatus.PendingPayment ? FoodPaymentMethod.Online : FoodPaymentMethod.Cod);
            var version = await kitchen.Kit.OutletVersionAsync(kitchen.Outlet);
            // The other outlet has no order, whatever this one has.
            await kitchen.Kit.OutletAsync(kitchen.Other, HttpMethod.Post, "archive", new { reason = "business_closed" });
            if (FoodOrderLifecycle.IsOver(status))
            {
                await kitchen.Kit.OutletAsync(kitchen.Outlet, HttpMethod.Post, "archive", new { reason = "business_closed" });
                await kitchen.Kit.DecideAsync(kitchen.Business, "suspend");
                await kitchen.Kit.DecideAsync(kitchen.Business, "archive", new { reason = "business_closed" });
                continue;
            }
            await RefusedAsync(kitchen, $"outlets/{kitchen.Outlet}", version, "outlet_has_open_orders");
            // Nothing was changed, also not the version.
            Assert.Equal(version, await kitchen.Kit.OutletVersionAsync(kitchen.Outlet));
            await kitchen.Kit.DecideAsync(kitchen.Business, "suspend");
            var business = FoodApiKit.Version(await kitchen.Kit.GetAsync($"{AdminRoot}/businesses/{kitchen.Business}", kitchen.Kit.Admin));
            await RefusedAsync(kitchen, $"businesses/{kitchen.Business}", business, "business_has_outlets");
        }
    }

    [Fact]
    public async Task Lists_ShowOnlyReachableOutlets_AndFilterAndCount()
    {
        var kitchen = await OpenAsync();
        var now = DateTimeOffset.UtcNow;
        var oldest = Plant(kitchen, at: now.AddMinutes(-9));
        var newer = Plant(kitchen, isDelivery: false, at: now.AddMinutes(-3));
        var done = Plant(kitchen, FoodOrderStatus.Completed, at: now.AddDays(-2));
        var elsewhere = Plant(kitchen, outlet: kitchen.Other, at: now.AddMinutes(-5));
        static string[] Ids(JsonElement page) => [.. page.GetProperty("items").EnumerateArray().Select(Id)];
        static string[] Of(params StoredFoodOrder[] orders) => [.. orders.Select(order => order.Id.ToString())];

        // Newest first for everything, oldest first for work that is waiting.
        Assert.Equal(Of(newer, elsewhere, oldest, done), Ids(await kitchen.ListAsync(kitchen.Owner)));
        Assert.Equal(Of(oldest, elsewhere, newer), Ids(await kitchen.ListAsync(kitchen.Owner, "?status=placed")));
        foreach (var assigned in new[] { kitchen.Manager, kitchen.Cook })
        {
            var page = await kitchen.ListAsync(assigned);
            Assert.Equal(Of(newer, oldest, done), Ids(page));
            Assert.Equal((2, 1, 3), (page.GetProperty("counts").GetProperty("placed").GetInt32(), page.GetProperty("counts").GetProperty("completed").GetInt32(), page.GetProperty("totalCount").GetInt32()));
            ShopApiDriver.AssertProblem(await kitchen.Kit.SendAsync(HttpMethod.Get, $"{PartnerRoot}/businesses/{kitchen.Business}/orders?outletId={kitchen.Other}", assigned), HttpStatusCode.NotFound, "outlet_not_found");
        }
        Assert.Equal(Of(elsewhere), Ids(await kitchen.ListAsync(kitchen.Owner, $"?outletId={kitchen.Other}")));
        // An owner reaches every outlet of the own business, and none of another one.
        var foreign = await OpenAsync();
        foreach (var outlet in new[] { foreign.Outlet, Guid.NewGuid().ToString() })
            ShopApiDriver.AssertProblem(await kitchen.Kit.SendAsync(HttpMethod.Get, $"{PartnerRoot}/businesses/{kitchen.Business}/orders?outletId={outlet}", kitchen.Owner), HttpStatusCode.NotFound, "outlet_not_found");
        Assert.Equal(Of(newer), Ids(await kitchen.ListAsync(kitchen.Owner, "?fulfilment=takeaway&paymentMethod=cod")));
        Assert.Equal(Of(done), Ids(await kitchen.ListAsync(kitchen.Owner, "?status=completed,rejected")));
        Assert.Empty(Ids(await kitchen.ListAsync(kitchen.Owner, "?paymentMethod=online")));
        // Kitchen staff do not see how an order is paid, so they cannot ask for it either.
        foreach (var method in new[] { "cod", "online" })
        {
            var refusal = await kitchen.Kit.SendAsync(HttpMethod.Get, $"{PartnerRoot}/businesses/{kitchen.Business}/orders?paymentMethod={method}", kitchen.Cook);
            ShopApiDriver.AssertProblem(refusal, HttpStatusCode.BadRequest, "food_request_invalid");
            Assert.True(refusal.Body.GetProperty("errors").TryGetProperty("paymentMethod", out _), refusal.ToString());
        }
        Assert.Equal(Of(newer, oldest, done), Ids(await kitchen.ListAsync(kitchen.Manager, "?paymentMethod=cod")));
        Assert.Equal(Of(oldest), Ids(await kitchen.ListAsync(kitchen.Owner, $"?reference={oldest.Reference[5..].ToLowerInvariant()}")));
        Assert.Equal(Of(done), Ids(await kitchen.ListAsync(kitchen.Owner, $"?to={Uri.EscapeDataString(now.AddDays(-1).ToString("O"))}")));
        var second = await kitchen.ListAsync(kitchen.Owner, "?page=2&pageSize=3");
        Assert.Equal((1, 4), (Ids(second).Length, second.GetProperty("totalCount").GetInt32()));
        foreach (var bad in new[] { "status=pending_payment", "status=nonsense", "status=Placed", "fulfilment=dine_in", "paymentMethod=card", "reference=FOOD-%25", "reference=IL", "page=0", "pageSize=101", "from=2026-01-02T00:00:00Z&to=2026-01-01T00:00:00Z", "outletId=x" })
            ShopApiDriver.AssertProblem(await kitchen.Kit.SendAsync(HttpMethod.Get, $"{PartnerRoot}/businesses/{kitchen.Business}/orders?{bad}", kitchen.Owner), HttpStatusCode.BadRequest, "food_request_invalid");

        // An administrator finds all of them and learns no name in the list.
        var all = await kitchen.Kit.GetAsync($"{AdminRoot}/orders?businessId={kitchen.Business}", kitchen.Kit.Admin);
        Assert.Equal(Of(newer, elsewhere, oldest, done), Ids(all));
        Assert.DoesNotContain("Asha", all.GetRawText(), StringComparison.Ordinal);
        var one = await kitchen.Kit.GetAsync($"{AdminRoot}/orders/{oldest.Id}", kitchen.Kit.Admin);
        Assert.Empty(Steps(one));
        ShopApiDriver.AssertProblem(await kitchen.Kit.SendAsync(HttpMethod.Get, $"{AdminRoot}/orders/{Guid.NewGuid()}", kitchen.Kit.Admin), HttpStatusCode.NotFound, "food_order_not_found");
    }

    [Fact]
    public async Task TheBoard_HoldsOpenWorkOfOneOutlet_OldestFirst()
    {
        var kitchen = await OpenAsync();
        var now = DateTimeOffset.UtcNow;
        var ready = Plant(kitchen, FoodOrderStatus.ReadyForPickup, isDelivery: false, at: now.AddMinutes(-30));
        var cooking = Plant(kitchen, FoodOrderStatus.Preparing, at: now.AddMinutes(-20));
        var fresh = Plant(kitchen, at: now.AddMinutes(-1));
        foreach (var gone in new[] { FoodOrderStatus.Dispatched, FoodOrderStatus.Completed, FoodOrderStatus.Rejected, FoodOrderStatus.Expired, FoodOrderStatus.Cancelled }) Plant(kitchen, gone);
        Plant(kitchen, outlet: kitchen.Other);
        var board = await kitchen.Kit.GetAsync($"{PartnerRoot}/outlets/{kitchen.Outlet}/kitchen", kitchen.Cook);
        var orders = board.GetProperty("orders").EnumerateArray().ToArray();
        Assert.Equal(new[] { ready, cooking, fresh }.Select(order => order.Id.ToString()), orders.Select(Id));
        Assert.Equal([[], ["ready_for_dispatch"], []], orders.Select(Steps));
        Assert.Equal(("Thali", "Full", "Naan", "Bread"), (Text(orders[0].GetProperty("items")[0], "name"), Text(orders[0].GetProperty("items")[0], "sizeName"), Text(orders[0].GetProperty("items")[0].GetProperty("addOns")[0], "name"),
            Text(orders[0].GetProperty("items")[0].GetProperty("addOns")[0], "groupName")));
        Assert.True(board.GetProperty("isComplete").GetBoolean());
    }

    [Fact]
    public async Task AnOrder_IsFoundOnlyInItsOwnOutlet_AndAnOrderWithoutPaymentNowhere()
    {
        var kitchen = await OpenAsync();
        var (stranger, order) = (await OpenAsync(), Plant(kitchen));
        foreach (var (outlet, user) in new[] { (kitchen.Other, kitchen.Owner), (stranger.Outlet, stranger.Owner) })
        {
            var moved = order with { OutletId = Guid.Parse(outlet) };
            ShopApiDriver.AssertProblem(await kitchen.Kit.SendAsync(HttpMethod.Get, Kitchen.Url(moved), user), HttpStatusCode.NotFound, "food_order_not_found");
            foreach (var step in AllSteps) ShopApiDriver.AssertProblem(await kitchen.StepAsync(moved, step, user), HttpStatusCode.NotFound, "food_order_not_found");
        }
        Assert.Single(Stored(order).History);
        foreach (var (payment, expected) in new[] { (FoodPaymentStatus.Succeeded, HttpStatusCode.OK), (FoodPaymentStatus.RefundPending, HttpStatusCode.Conflict), (FoodPaymentStatus.Refunded, HttpStatusCode.Conflict), (FoodPaymentStatus.Pending, HttpStatusCode.Conflict) })
        {
            var online = Plant(kitchen, method: FoodPaymentMethod.Online, payment: payment);
            var reply = await kitchen.StepAsync(online, "accept", kitchen.Owner);
            Assert.True(reply.Status == expected && (reply.Status == HttpStatusCode.OK || reply.Code == "food_order_not_paid"), $"{payment}: {reply}");
        }
    }

    [Fact]
    public async Task APaidOrderThatIsRejectedOrCancelled_NeedsAReview_ButACashOrderDoesNot()
    {
        var kitchen = await OpenAsync();
        foreach (var (status, step) in new[] { (FoodOrderStatus.Placed, "reject"), (FoodOrderStatus.Accepted, "cancel") })
        {
            var (paid, cash) = (Plant(kitchen, status, method: FoodPaymentMethod.Online, payment: FoodPaymentStatus.Succeeded), Plant(kitchen, status));
            var reply = await kitchen.StepAsync(paid, step, kitchen.Owner);
            Assert.True(reply.Body.GetProperty("payment").GetProperty("inReview").GetBoolean());
            // Nobody has decided about the money.
            Assert.Equal((FoodPaymentStatus.Succeeded, true), (Stored(paid).PaymentStatus, Stored(paid).PaymentNeedsReview));
            Assert.Equal(HttpStatusCode.OK, (await kitchen.StepAsync(cash, step, kitchen.Owner)).Status);
            Assert.False(Stored(cash).PaymentNeedsReview);
        }
        Assert.Contains(factory.Logs.Entries, entry => entry.Text.Contains("Somebody must look at the money", StringComparison.Ordinal));
    }

    [Fact]
    public async Task APausedOrClosedOutlet_StillWorks_ButASuspendedOrInactiveOneAcceptsNothing()
    {
        var kitchen = await OpenAsync();
        var outlet = Guid.Parse(kitchen.Outlet);
        factory.Food.Rewrite(outlet, stored => stored with { Operation = stored.Operation with { Pause = OutletPause.UntilResumed, Hours = null, Licence = OutletLicence.None } });
        Assert.Equal(HttpStatusCode.OK, (await kitchen.StepAsync(Plant(kitchen), "accept", kitchen.Owner)).Status);

        factory.Food.Rewrite(outlet, stored => stored with { Operation = stored.Operation with { Outlet = OutletStatus.Deactivated } });
        await NothingNewAsync();
        factory.Food.Rewrite(outlet, stored => stored with { Operation = stored.Operation with { Outlet = OutletStatus.Active } });
        await kitchen.Kit.DecideAsync(kitchen.Business, "suspend");
        await NothingNewAsync();

        async Task NothingNewAsync()
        {
            var waiting = Plant(kitchen);
            Assert.Equal(["reject"], Steps(await kitchen.Kit.GetAsync(Kitchen.Url(waiting), kitchen.Owner)));
            ShopApiDriver.AssertProblem(await kitchen.StepAsync(waiting, "accept", kitchen.Owner), HttpStatusCode.Conflict, "outlet_not_operating");
            Assert.Equal(HttpStatusCode.OK, (await kitchen.StepAsync(waiting, "reject", kitchen.Owner)).Status);
            // What was accepted is finished.
            Assert.Equal(HttpStatusCode.OK, (await kitchen.StepAsync(Plant(kitchen, FoodOrderStatus.Accepted), "start-preparing", kitchen.Cook)).Status);
            Assert.Equal(HttpStatusCode.OK, (await kitchen.StepAsync(Plant(kitchen, FoodOrderStatus.Dispatched), "complete", kitchen.Manager)).Status);
        }
    }

    /// <summary>The token still says who somebody is. What counts is the membership at this moment.</summary>
    [Fact]
    public async Task ALostMembershipOrAssignment_CountsAtOnce()
    {
        var kitchen = await OpenAsync();
        var order = Plant(kitchen);
        var (manager, membership) = await kitchen.Kit.MemberAsync(kitchen.Business, "manager", kitchen.Outlet);
        Assert.Equal(HttpStatusCode.OK, (await kitchen.Kit.SendAsync(HttpMethod.Get, Kitchen.Url(order), manager)).Status);
        Assert.Equal(HttpStatusCode.OK, (await kitchen.Kit.ChangeMemberAsync(kitchen.Business, membership, HttpMethod.Put, "outlets", new { outletIds = new[] { kitchen.Other } })).Status);
        ShopApiDriver.AssertProblem(await kitchen.StepAsync(order, "accept", manager), HttpStatusCode.NotFound, "outlet_not_found");
        Assert.Equal(HttpStatusCode.OK, (await kitchen.Kit.ChangeMemberAsync(kitchen.Business, membership, HttpMethod.Post, "revoke")).Status);
        ShopApiDriver.AssertProblem(await kitchen.Kit.SendAsync(HttpMethod.Get, $"{PartnerRoot}/businesses/{kitchen.Business}/orders", manager), HttpStatusCode.NotFound, "business_not_found");
        Assert.Single(Stored(order).History);
    }

    [Fact]
    public async Task TooManyRequests_StopOnlyTheUserWhoSendsThem()
    {
        var kitchen = await OpenAsync();
        var url = $"{PartnerRoot}/businesses/{kitchen.Business}/orders?page=0";
        for (var sent = 0; sent < 300; sent++) Assert.Equal(HttpStatusCode.BadRequest, (await kitchen.Kit.SendAsync(HttpMethod.Get, url, kitchen.Cook)).Status);
        ShopApiDriver.AssertProblem(await kitchen.Kit.SendAsync(HttpMethod.Get, url, kitchen.Cook), HttpStatusCode.TooManyRequests, "too_many_requests");
        await kitchen.ListAsync(kitchen.Owner);
    }
}
