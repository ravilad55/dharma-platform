using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Dharma.Restaurant.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Dharma.Admin.Api.Tests.FoodCartMySqlTests;
using static Dharma.Admin.Api.Tests.FoodCheckoutMySqlTests;

namespace Dharma.Admin.Api.Tests;

using Customer = FoodCartMySqlTests.Customer;

/// <summary>
/// Payments of food orders through the real customer API on MySQL (doc 35). The provider is <see cref="TestPaymentGateway"/>, so nothing here says that a real provider works.
/// </summary>
public sealed class FoodPaymentMySqlTests(FoodFixture fixture) : IClassFixture<FoodFixture>
{
    private const string Orders = "/api/v1/food/orders";
    private const string Webhook = "/api/v1/food/payments/webhooks/test";

    /// <summary>One customer with a filled cart, and a clock that stands at the moment of the order.</summary>
    private sealed class Shop(FoodHost host, CartHost api, Place place, Customer customer, Guid address) : IAsyncDisposable
    {
        public FoodHost Host => host;
        public CartHost Api => api;
        public Place Place => place;
        public Customer Customer => customer;
        public TestPaymentGateway Gateway => api.Gateway!;
        public DateTimeOffset Start { get; private set; }

        public static async Task<Shop> OpenAsync(FoodFixture fixture, bool withGateway = true, bool withWorker = false)
        {
            var host = await FoodHost.CreateAsync(fixture);
            var api = new CartHost(fixture.Database.Name) { Gateway = withGateway ? new TestPaymentGateway() : null, WithPaymentWorker = withWorker };
            var (place, customer, address) = await ReadyAsync(host, api);
            return new Shop(host, api, place, customer, address);
        }

        public void At(double minutes) => api.Clock.Now = Start.AddMinutes(minutes);

        public async Task<JsonElement> QuoteAsync(bool delivery = true)
        {
            Ok(await customer.Add(place.SamosaOf(2)));
            return Ok(await (delivery ? Deliver(customer, address) : Collect(customer)));
        }

        public Task<ApiReply> PlaceAsync(JsonElement quote, string method) =>
            TwoHosts.RequestAsync(customer.Client, HttpMethod.Post, Orders, customer.Token, new { quoteId = Id(quote), paymentMethod = method }, Guid.NewGuid().ToString("N"));

        public async Task<Guid> OrderAsync(bool delivery = true)
        {
            Start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            At(0);
            var reply = await PlaceAsync(await QuoteAsync(delivery), "online");
            Assert.True(reply.Status == HttpStatusCode.Created, reply.ToString());
            Assert.Equal(("pending_payment", "pending", Start.AddMinutes(10)), (Text(reply.Body, "status"), Text(reply.Body, "paymentStatus"), reply.Body.GetProperty("paymentExpiresAt").GetDateTimeOffset()));
            return reply.Body.GetProperty("id").GetGuid();
        }

        public Task<ApiReply> StartAsync(Guid order, Customer? who = null, object? body = null) => TwoHosts.RequestAsync(customer.Client, HttpMethod.Post, $"{Orders}/{order}/payment", (who ?? customer).Token, body);
        public Task<ApiReply> CheckAsync(Guid order, Customer? who = null, object? body = null) => TwoHosts.RequestAsync(customer.Client, HttpMethod.Post, $"{Orders}/{order}/payment/check", (who ?? customer).Token, body);
        public async Task<Guid> AttemptAsync(Guid order) => Ok(await StartAsync(order)).GetProperty("attemptId").GetGuid();

        /// <summary>Order, payment, and whether somebody must look at it, as the customer sees them.</summary>
        public async Task<(string Order, string Payment, bool InReview)> StateAsync(Guid order)
        {
            var view = Ok(await TwoHosts.RequestAsync(customer.Client, HttpMethod.Get, $"{Orders}/{order}", customer.Token));
            return (Text(view, "status"), Text(view, "paymentStatus"), view.GetProperty("paymentInReview").GetBoolean());
        }

        public async Task<HttpStatusCode> NotifyAsync((byte[] Body, string Signature) notification, string url = Webhook)
        {
            using var content = new ByteArrayContent(notification.Body);
            content.Headers.ContentType = new("application/json");
            content.Headers.Add(TestPaymentGateway.SignatureHeader, notification.Signature);
            using var client = api.CreateClient();
            return (await client.PostAsync(url, content)).StatusCode;
        }

        public Task<HttpStatusCode> NotifyAsync(Guid attempt, string type = "payment.captured") => NotifyAsync(Gateway.Notify(attempt, type, api.Clock.GetUtcNow()));

        public async Task RunAsync()
        {
            await using var scope = api.Services.CreateAsyncScope();
            Assert.Equal(0, (await scope.ServiceProvider.GetRequiredService<IFoodPaymentService>().RunDueAsync(1000)).Failed);
        }

        public async Task<string[]> AttemptsAsync(Guid order) =>
            [.. (await host.RowsAsync($"SELECT CONCAT_WS('|', `Number`, `Status`, IFNULL(`FailureCode`, '-'), IFNULL(`ReviewReason`, '-')) FROM `food_payment_attempts` WHERE `OrderId` = '{order}' ORDER BY `Number`")).Select(row => row[0])];

        public async Task<string[]> OrderEventsAsync(Guid order) =>
            [.. (await host.RowsAsync($"SELECT CONCAT_WS('|', IFNULL(`FromStatus`, '-'), `ToStatus`, `ActorType`, IFNULL(`Reason`, '-')) FROM `food_order_events` WHERE `OrderId` = '{order}' ORDER BY `Sequence`")).Select(row => row[0])];

        public async Task<string[]> PaymentEventsAsync(Guid order) => [.. (await host.RowsAsync("SELECT CONCAT_WS('|', a.`Number`, IFNULL(e.`FromStatus`, '-'), e.`ToStatus`, e.`Source`) FROM `food_payment_events` e " +
            $"JOIN `food_payment_attempts` a ON a.`Id` = e.`AttemptId` WHERE a.`OrderId` = '{order}' ORDER BY a.`Number`, e.`Sequence`")).Select(row => row[0])];

        public async Task<int> CountAsync(string table, string where = "TRUE") => int.Parse((await host.RowsAsync($"SELECT COUNT(*) FROM `{table}` WHERE {where}")).Single()[0], System.Globalization.CultureInfo.InvariantCulture);

        public async ValueTask DisposeAsync()
        {
            await api.DisposeAsync();
            await host.DisposeAsync();
        }
    }

    private static string Text(JsonElement of, string name) => of.GetProperty(name).GetString()!;
    private static readonly string[] PlacedOnce = ["-|PendingPayment|Customer|-", "PendingPayment|Placed|System|-"];

    // ---------------------------------------------------------------- cash

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cash_IsPlacedAtOnce_AndStaysUnpaid(bool delivery)
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var quote = await shop.QuoteAsync(delivery);
        var payment = quote.GetProperty("payment");
        Assert.Equal((true, JsonValueKind.Null, JsonValueKind.Null, true), (payment.GetProperty("cashOnDelivery").GetBoolean(), payment.GetProperty("cashProblem").ValueKind, payment.GetProperty("cashMaximumMinor").ValueKind, payment.GetProperty("online").GetBoolean()));
        var reply = await shop.PlaceAsync(quote, "cod");
        Assert.Equal((HttpStatusCode.Created, "placed", "pending", JsonValueKind.Null), (reply.Status, Text(reply.Body, "status"), Text(reply.Body, "paymentStatus"), reply.Body.GetProperty("paymentExpiresAt").ValueKind));
        var order = reply.Body.GetProperty("id").GetGuid();
        Refused(await shop.StartAsync(order), HttpStatusCode.Conflict, "food_order_not_payable");
        Ok(await shop.CheckAsync(order));
        await shop.RunAsync();
        Assert.Equal(("placed", "pending", false), await shop.StateAsync(order));
        Assert.Empty(await shop.AttemptsAsync(order));
        Assert.Equal(0, shop.Gateway.Fetches);
    }

    [Fact]
    public async Task Cash_NeedsTheConsentOfTheOutlet_AndRespectsItsLimit()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        Task Set(bool enabled, long? maximum) => shop.Host.Outlets(async service => await service.SetCashTermsAsync(shop.Place.Owner.Actor, shop.Place.Outlet, enabled, maximum, (await service.GetAsync(shop.Place.Owner, shop.Place.Outlet))!.ETag));
        // Two samosas and the fee.
        const long total = 2 * 2000 + 3500;
        var quote = await shop.QuoteAsync();
        Assert.Equal(total, Minor(quote, "totalMinor"));
        // The quote said that cash is possible. The order asks again.
        await Set(false, null);
        Refused(await shop.PlaceAsync(quote, "cod"), HttpStatusCode.Conflict, "cod_not_offered");
        await Set(true, total - 1);
        Refused(await shop.PlaceAsync(quote, "cod"), HttpStatusCode.Conflict, "cod_limit_exceeded");
        // Changing the terms does not end the quote, and a refusal keeps cart and quote.
        var again = Ok(await Collect(shop.Customer)).GetProperty("payment");
        Assert.True(again.GetProperty("cashOnDelivery").GetBoolean(), "4,000 paise without the fee are below the limit");
        quote = Ok(await Deliver(shop.Customer, await AddressAsync(shop.Customer)));
        Assert.Equal((false, "cod_limit_exceeded", total - 1), (quote.GetProperty("payment").GetProperty("cashOnDelivery").GetBoolean(), Text(quote.GetProperty("payment"), "cashProblem"), Minor(quote.GetProperty("payment"), "cashMaximumMinor")));
        await Set(true, total);
        Assert.Equal(HttpStatusCode.Created, (await shop.PlaceAsync(quote, "cod")).Status);
    }

    // ---------------------------------------------------------------- success, and who may say so

    /// <summary>Each of the three ways is enough, also if the other two never happen.</summary>
    [Theory]
    [InlineData("webhook", "Provider")]
    [InlineData("app", "Customer")]
    [InlineData("worker", "System")]
    public async Task APaidOrder_IsPlaced_OnceTheProviderHasConfirmedIt(string way, string source)
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync(delivery: way != "app");
        var start = Ok(await shop.StartAsync(order));
        var attempt = start.GetProperty("attemptId").GetGuid();
        var total = way == "app" ? 4000 : 7500;
        Assert.Equal(("test", total, "INR", shop.Start.AddMinutes(10), "test_public_key"), (Text(start, "provider"), Minor(start, "amountMinor"), Text(start, "currency"), start.GetProperty("expiresAt").GetDateTimeOffset(), Text(start.GetProperty("clientFields"), "publicKey")));
        Assert.Equal((attempt, (long)total, "INR", shop.Start.AddMinutes(10)), shop.Gateway.Requests.Select(request => (request.AttemptId, request.AmountMinor, request.Currency, request.ExpiresAt)).Single());
        Assert.Equal(("pending_payment", "initiated", false), await shop.StateAsync(order));

        shop.At(2);
        shop.Gateway.Pay(attempt, shop.Start.AddMinutes(2), payment: $"pay-{attempt}");
        // The provider has the money, but nobody has asked it yet.
        Assert.Equal(("pending_payment", "initiated", false), await shop.StateAsync(order));
        if (way == "webhook") Assert.Equal(HttpStatusCode.NoContent, await shop.NotifyAsync(attempt));
        else if (way == "app") Assert.Equal("placed", Text(Ok(await shop.CheckAsync(order)), "status"));
        else await shop.RunAsync();

        Assert.Equal(("placed", "succeeded", false), await shop.StateAsync(order));
        Assert.Equal(["1|Succeeded|-|-"], await shop.AttemptsAsync(order));
        Assert.Equal(PlacedOnce, await shop.OrderEventsAsync(order));
        Assert.Equal(["1|-|Pending|Customer", "1|Pending|Initiated|Customer", $"1|Initiated|Succeeded|{source}"], await shop.PaymentEventsAsync(order));
        // What a refund would need.
        var row = (await shop.Host.RowsAsync($"SELECT `GatewayOrderId`, `GatewayPaymentId`, `PaidAmountMinor`, `PaidCurrency` FROM `food_payment_attempts` WHERE `Id` = '{attempt}'")).Single();
        Assert.Equal([Text(start, "gatewayOrderId"), $"pay-{attempt}", $"{total}", "INR"], row);
        // Finished: the worker does not look at it again, and it cannot be paid again.
        Assert.Equal(1, await shop.CountAsync("food_orders", $"`Id` = '{order}' AND `NextPaymentCheckAtUtc` IS NULL"));
        Refused(await shop.StartAsync(order), HttpStatusCode.Conflict, "food_order_not_payable");
    }

    [Fact]
    public async Task NothingThatTheAppSends_MakesAnOrderPaid()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync();
        var claim = new { status = "succeeded", paid = true, amountMinor = 1, paymentId = "pay_1", signature = "x" };
        var attempt = Ok(await shop.StartAsync(order, body: claim)).GetProperty("attemptId").GetGuid();
        Assert.Equal(7500, shop.Gateway.Requests.Single().AmountMinor);
        shop.At(1);
        Assert.Equal(("pending_payment", "initiated"), (Text(Ok(await shop.CheckAsync(order, body: claim)), "status"), Text(Ok(await shop.CheckAsync(order, body: claim)), "paymentStatus")));
        // Tapping again and again does not reach the provider each time.
        Assert.Equal(1, shop.Gateway.Fetches);
        // Even a signed message that says "paid" only makes the server ask.
        Assert.Equal(HttpStatusCode.NoContent, await shop.NotifyAsync(attempt, "payment.captured"));
        Assert.Equal(("pending_payment", "initiated", false), await shop.StateAsync(order));
        Assert.Equal(["1|Initiated|-|-"], await shop.AttemptsAsync(order));
    }

    [Fact]
    public async Task NobodyPaysOrChecksTheOrderOfSomebodyElse()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync();
        var other = await SignInAsync(shop.Api);
        foreach (var call in new Func<Task<ApiReply>>[] { () => shop.StartAsync(order, other), () => shop.CheckAsync(order, other), () => shop.StartAsync(Guid.NewGuid()), () => shop.CheckAsync(Guid.NewGuid()) })
            Refused(await call(), HttpStatusCode.NotFound, "food_order_not_found");
        foreach (var url in new[] { $"{Orders}/{order}/payment", $"{Orders}/{order}/payment/check" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await TwoHosts.RequestAsync(other.Client, HttpMethod.Post, url, null)).Status);
        Assert.Empty(await shop.AttemptsAsync(order));
        // They do not even cause a question to the provider.
        await shop.AttemptAsync(order);
        Refused(await shop.CheckAsync(order, other), HttpStatusCode.NotFound, "food_order_not_found");
        Assert.Equal(0, shop.Gateway.Fetches);
    }

    // ---------------------------------------------------------------- failure and repetition

    [Fact]
    public async Task AFailedPayment_CanBeTriedAgain_ButNotForever()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync();
        for (var number = 1; number <= 5; number++)
        {
            shop.At(number);
            var attempt = await shop.AttemptAsync(order);
            shop.Gateway.Fail(attempt);
            Assert.Equal(HttpStatusCode.NoContent, await shop.NotifyAsync(attempt, "payment.failed"));
            Assert.Equal(("pending_payment", "failed", false), await shop.StateAsync(order));
        }
        Assert.Equal(Enumerable.Range(1, 5).Select(number => $"{number}|Failed|declined_by_bank|-"), await shop.AttemptsAsync(order));
        Refused(await shop.StartAsync(order), HttpStatusCode.Conflict, "payment_attempts_exhausted");
        shop.At(10);
        await shop.RunAsync();
        Assert.Equal(("expired", "cancelled", false), await shop.StateAsync(order));
        Assert.Equal(["-|PendingPayment|Customer|-", "PendingPayment|Expired|System|not_paid_in_time"], await shop.OrderEventsAsync(order));
    }

    [Fact]
    public async Task AfterAFailure_TheSecondAttemptPaysTheOrder()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync();
        var first = await shop.AttemptAsync(order);
        shop.Gateway.Fail(first);
        await shop.NotifyAsync(first, "payment.failed");
        shop.At(3);
        var second = await shop.AttemptAsync(order);
        Assert.NotEqual(first, second);
        Assert.Equal(("pending_payment", "initiated", false), await shop.StateAsync(order));
        shop.Gateway.Pay(second, shop.Start.AddMinutes(4));
        shop.At(4);
        await shop.NotifyAsync(second);
        Assert.Equal(("placed", "succeeded", false), await shop.StateAsync(order));
        Assert.Equal(["1|Failed|declined_by_bank|-", "2|Succeeded|-|-"], await shop.AttemptsAsync(order));

        // Much later the first one turns out to be paid as well. The order is as it was, and the money is not forgotten.
        shop.Gateway.Pay(first, shop.Start.AddMinutes(1));
        shop.At(26);
        await shop.RunAsync();
        Assert.Equal(("placed", "succeeded", true), await shop.StateAsync(order));
        Assert.Equal(["1|Succeeded|-|paid_twice", "2|Succeeded|-|-"], await shop.AttemptsAsync(order));
        Assert.Equal(PlacedOnce, await shop.OrderEventsAsync(order));
    }

    [Fact]
    public async Task StartingTwice_AlsoAtTheSameMoment_GivesOnePayment()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync();
        var replies = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => shop.StartAsync(order)));
        // A request can lose the race for the lock too often. Then it says so, and gives no second payment.
        Assert.All(replies, reply => Assert.True(reply.Status == HttpStatusCode.OK || (reply.Status == HttpStatusCode.ServiceUnavailable && Text(reply.Body, "code") == "payment_busy"), reply.ToString()));
        var last = Ok(await shop.StartAsync(order));
        var given = replies.Where(reply => reply.Status == HttpStatusCode.OK).Select(reply => reply.Body.GetRawText()).Append(last.GetRawText()).Distinct().ToArray();
        Assert.Single(given);
        Assert.Equal(1, shop.Gateway.Payments);
        Assert.Equal(["1|Initiated|-|-"], await shop.AttemptsAsync(order));
        Assert.Equal(["1|-|Pending|Customer", "1|Pending|Initiated|Customer"], await shop.PaymentEventsAsync(order));
    }

    // ---------------------------------------------------------------- timeouts and uncertainty

    [Fact]
    public async Task IfTheAnswerOfTheProviderIsLost_TheNextRequestFindsTheSamePayment()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync();
        shop.Gateway.LosesAnswers = true;
        Refused(await shop.StartAsync(order), HttpStatusCode.ServiceUnavailable, "payment_outcome_unknown");
        Assert.Equal(["1|Pending|-|-"], await shop.AttemptsAsync(order));
        shop.Gateway.LosesAnswers = false;
        await shop.AttemptAsync(order);
        Assert.Equal((1, 2), (shop.Gateway.Payments, shop.Gateway.Requests.Count));
        Assert.Equal(["1|Initiated|-|-"], await shop.AttemptsAsync(order));
    }

    /// <summary>The customer paid at the provider although our server never got the answer to the creation. The provider is asked by our own reference.</summary>
    [Fact]
    public async Task APaymentWhoseCreationWasNeverConfirmed_IsStillFound()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync();
        shop.Gateway.LosesAnswers = true;
        Refused(await shop.StartAsync(order), HttpStatusCode.ServiceUnavailable, "payment_outcome_unknown");
        shop.Gateway.Pay(shop.Gateway.Requests.Single().AttemptId, shop.Start.AddMinutes(1));
        shop.At(2);
        await shop.RunAsync();
        Assert.Equal(("placed", "succeeded", false), await shop.StateAsync(order));
    }

    [Fact]
    public async Task AProviderThatNeverAnswers_IsGivenUpAfterTenSeconds()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync();
        shop.Gateway.Delay = cancellation => Task.Delay(Timeout.Infinite, cancellation);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Refused(await shop.StartAsync(order), HttpStatusCode.ServiceUnavailable, "payment_outcome_unknown");
        Assert.InRange(watch.Elapsed.TotalSeconds, 9, 30);
        // No transaction was open in the meantime, and the order can still be paid.
        shop.Gateway.Delay = null;
        await shop.AttemptAsync(order);
    }

    /// <summary>Real providers wait about five seconds for the answer to a notification, and stop sending after too many slow ones.</summary>
    [Fact]
    public async Task ANotification_IsAnsweredWithinSeconds_AlsoIfTheProviderIsSlow_AndTheWorkerDoesTheRest()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync();
        shop.Gateway.Fail(await shop.AttemptAsync(order));
        Ok(await shop.CheckAsync(order));
        var second = await shop.AttemptAsync(order);
        shop.Gateway.Pay(second, shop.Start);
        // Two questions are open now. They share the time.
        shop.Gateway.FetchDelay = ct => Task.Delay(Timeout.Infinite, ct);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(HttpStatusCode.NoContent, await shop.NotifyAsync(second));
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(2.9), TimeSpan.FromSeconds(4.9));
        Assert.Equal(("pending_payment", "initiated", false), await shop.StateAsync(order));
        shop.Gateway.FetchDelay = null;
        shop.At(0.5);
        await shop.RunAsync();
        Assert.Equal(("placed", "succeeded", false), await shop.StateAsync(order));
    }

    [Fact]
    public async Task ARefusalOfTheProvider_IsNoOpenPayment()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync();
        shop.Gateway.Refuses = true;
        Refused(await shop.StartAsync(order), HttpStatusCode.ServiceUnavailable, "online_payment_unavailable");
        Assert.Equal(("pending_payment", "failed", false), await shop.StateAsync(order));
        shop.Gateway.Refuses = false;
        await shop.AttemptAsync(order);
        Assert.Equal(["1|Failed|refused_by_provider|-", "2|Initiated|-|-"], await shop.AttemptsAsync(order));
    }

    /// <summary>At the end of the window the provider cannot be reached. The order waits a little, takes no new payment, and is decided by what the provider says afterwards.</summary>
    [Theory]
    [InlineData(9.9, 12, "placed", "succeeded", false)]
    [InlineData(9.9, 15, "expired", "cancelled", false)]
    // Whoever pays at the end of the window or later has paid too late, although the order still waits for the answer.
    [InlineData(10, 12, "expired", "succeeded", true)]
    public async Task AnUncertainResult_IsNeitherPaidNorForgotten(double paidAt, int answerAt, string status, string payment, bool review)
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync();
        var attempt = await shop.AttemptAsync(order);
        shop.Gateway.Pay(attempt, shop.Start.AddMinutes(paidAt));
        shop.Gateway.IsDown = true;
        shop.At(10);
        await shop.RunAsync();
        Assert.Equal(("pending_payment", "initiated", false), await shop.StateAsync(order));
        Refused(await shop.StartAsync(order), HttpStatusCode.Conflict, "payment_window_over");
        shop.At(answerAt);
        if (answerAt < 15) shop.Gateway.IsDown = false;
        await shop.RunAsync();
        Assert.Equal((status, payment, review), await shop.StateAsync(order));
        if (answerAt < 15) return;
        // The provider was away for too long. When it is back, the money is found and marked.
        shop.Gateway.IsDown = false;
        shop.At(26);
        await shop.RunAsync();
        Assert.Equal(("expired", "succeeded", true), await shop.StateAsync(order));
        Assert.Equal(["1|Succeeded|-|paid_late"], await shop.AttemptsAsync(order));
    }

    [Fact]
    public async Task AnAnswerThatContradictsTheProviderItself_IsNotUsed()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync();
        var attempt = await shop.AttemptAsync(order);
        shop.Gateway.Pay(attempt, shop.Start.AddMinutes(1));
        shop.Gateway.Contradict(attempt);
        shop.At(1);
        Assert.Equal(HttpStatusCode.NoContent, await shop.NotifyAsync(attempt));
        Assert.Equal(("pending_payment", "initiated", false), await shop.StateAsync(order));
    }

    // ---------------------------------------------------------------- notifications

    [Fact]
    public async Task ARepeatedNotification_ChangesNothing()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync();
        var attempt = await shop.AttemptAsync(order);
        shop.Gateway.Pay(attempt, shop.Start.AddMinutes(1));
        shop.At(1);
        var notification = shop.Gateway.Notify(attempt, "payment.captured", shop.Api.Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.NoContent, await shop.NotifyAsync(notification));
        var (fetches, saved) = (shop.Gateway.Fetches, await RowAsync(shop, order));
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.NoContent, await shop.NotifyAsync(notification));
        Assert.Equal((fetches, 1), (shop.Gateway.Fetches, await shop.CountAsync("food_payment_notifications", $"`AttemptId` = '{attempt}'")));
        Assert.Equal(saved, await RowAsync(shop, order));
        Assert.Equal(PlacedOnce, await shop.OrderEventsAsync(order));
    }

    private static async Task<string> RowAsync(Shop shop, Guid order) => string.Join('|', (await shop.Host.RowsAsync($"SELECT * FROM `food_orders` WHERE `Id` = '{order}'")).Single());

    /// <summary>The same event six times and six different events, together with the app and two workers.</summary>
    [Fact]
    public async Task EverythingAtOnce_PlacesTheOrderOnce()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync();
        var attempt = await shop.AttemptAsync(order);
        shop.Gateway.Pay(attempt, shop.Start.AddMinutes(9.5));
        // The window has just ended, so a worker may also try to end the order.
        shop.At(10);
        var same = shop.Gateway.Notify(attempt, "payment.captured", shop.Api.Clock.GetUtcNow());
        var answers = await Task.WhenAll(Enumerable.Range(0, 4).SelectMany(_ => new[] { shop.NotifyAsync(same), shop.NotifyAsync(attempt), StatusOf(shop.CheckAsync(order)), StatusOf(Work()) }));
        Assert.All(answers, answer => Assert.Contains(answer, new[] { HttpStatusCode.NoContent, HttpStatusCode.OK, HttpStatusCode.ServiceUnavailable }));
        Assert.Contains(HttpStatusCode.NoContent, answers);
        Assert.Equal(("placed", "succeeded", false), await shop.StateAsync(order));
        Assert.Equal(PlacedOnce, await shop.OrderEventsAsync(order));
        Assert.Equal(["1|-|Pending", "1|Pending|Initiated", "1|Initiated|Succeeded"], (await shop.PaymentEventsAsync(order)).Select(entry => entry[..entry.LastIndexOf('|')]));

        async Task<ApiReply> Work()
        {
            await using var scope = shop.Api.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IFoodPaymentService>().RunDueAsync(1000);
            return new ApiReply(HttpStatusCode.OK, default, null, "", null);
        }
        static async Task<HttpStatusCode> StatusOf(Task<ApiReply> call) => (await call).Status;
    }

    [Fact]
    public async Task ANotificationWithoutAValidSignature_IsRefused_AndLeavesNoTrace()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync();
        var attempt = await shop.AttemptAsync(order);
        shop.Gateway.Pay(attempt, shop.Start.AddMinutes(1));
        shop.At(1);
        var before = (shop.Gateway.Fetches, await shop.CountAsync("food_payment_notifications"));
        var (body, signature) = shop.Gateway.Notify(attempt, "payment.captured", shop.Api.Clock.GetUtcNow());
        var changed = (byte[])body.Clone();
        changed[^3] ^= 1;
        var foreign = new TestPaymentGateway().Notify(attempt, "payment.captured", shop.Api.Clock.GetUtcNow());
        foreach (var wrong in new[] { (changed, signature), (body, ""), (body, "1.AB"), (body, signature[..^1] + (signature[^1] == '0' ? '1' : '0')), foreign, ([], signature) }) Assert.Equal(HttpStatusCode.BadRequest, await shop.NotifyAsync(wrong));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await shop.NotifyAsync((new byte[64 * 1024 + 1], signature)));
        Assert.Equal(HttpStatusCode.NotFound, await shop.NotifyAsync((body, signature), "/api/v1/food/payments/webhooks/other"));
        Assert.Equal(before, (shop.Gateway.Fetches, await shop.CountAsync("food_payment_notifications")));
        Assert.Equal(("pending_payment", "initiated", false), await shop.StateAsync(order));
        // The original is still good.
        Assert.Equal(HttpStatusCode.NoContent, await shop.NotifyAsync((body, signature)));
        Assert.Equal(("placed", "succeeded", false), await shop.StateAsync(order));
    }

    /// <summary>Somebody has recorded a genuine notification and sends it again: at once, or when its signature is old.</summary>
    [Fact]
    public async Task AReplay_IsRefusedOrIgnored()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var first = await shop.OrderAsync();
        var attempt = await shop.AttemptAsync(first);
        shop.Gateway.Pay(attempt, shop.Start.AddMinutes(1));
        shop.At(1);
        var recorded = shop.Gateway.Notify(attempt, "payment.captured", shop.Api.Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.NoContent, await shop.NotifyAsync(recorded));
        // A new order of the same customer is not paid by it.
        var second = await shop.OrderAsync();
        await shop.AttemptAsync(second);
        Assert.Equal(HttpStatusCode.NoContent, await shop.NotifyAsync(recorded));
        shop.At(8);
        Assert.Equal(HttpStatusCode.BadRequest, await shop.NotifyAsync(recorded));
        Assert.Equal(("pending_payment", "initiated", false), await shop.StateAsync(second));
        Assert.Equal(1, await shop.CountAsync("food_payment_notifications", $"`AttemptId` = '{attempt}'"));
    }

    [Fact]
    public async Task NotificationsInTheWrongOrder_LeadToTheSameResult()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync();
        var attempt = await shop.AttemptAsync(order);
        // First a card was declined, then the customer paid by another way. The two messages arrive the wrong way round.
        shop.Gateway.Pay(attempt, shop.Start.AddMinutes(2));
        shop.At(2);
        await shop.NotifyAsync(attempt, "payment.captured");
        await shop.NotifyAsync(attempt, "payment.failed");
        await shop.NotifyAsync(attempt, "payment.created");
        Assert.Equal(("placed", "succeeded", false), await shop.StateAsync(order));
        // Not even a provider that changes its mind makes a paid order unpaid.
        shop.Gateway.Fail(attempt);
        await shop.NotifyAsync(attempt, "payment.failed");
        Ok(await shop.CheckAsync(order));
        Assert.Equal(("placed", "succeeded", false), await shop.StateAsync(order));
        Assert.Equal(["1|Succeeded|-|-"], await shop.AttemptsAsync(order));

        // The other way round: "failed" was true when it was said.
        var other = await shop.OrderAsync();
        var tried = await shop.AttemptAsync(other);
        shop.Gateway.Fail(tried);
        await shop.NotifyAsync(tried, "payment.failed");
        Assert.Equal(("pending_payment", "failed", false), await shop.StateAsync(other));
        shop.Gateway.Pay(tried, shop.Start.AddMinutes(1));
        await shop.NotifyAsync(tried, "payment.captured");
        Assert.Equal(("placed", "succeeded", false), await shop.StateAsync(other));
    }

    /// <summary>Paid in time, and told late. As long as the order has not ended, it counts.</summary>
    /// <summary>The server stops right after it has saved a notification. The next run of the worker goes on, without waiting for its usual time.</summary>
    [Fact]
    public async Task ASavedNotification_IsNotForgotten_IfItsRequestBreaksOff()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync();
        var attempt = await shop.AttemptAsync(order);
        shop.Gateway.Pay(attempt, shop.Start);
        using var broken = new CancellationTokenSource();
        shop.Gateway.FetchDelay = async ct => { await broken.CancelAsync(); ct.ThrowIfCancellationRequested(); };
        var (body, signature) = shop.Gateway.Notify(attempt, "payment.captured", shop.Start);
        await using (var scope = shop.Api.Services.CreateAsyncScope())
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scope.ServiceProvider.GetRequiredService<IFoodPaymentService>().NotifyAsync("test", body, _ => signature, "c", broken.Token));
        Assert.Equal(1, await shop.CountAsync("food_payment_notifications", $"`AttemptId` = '{attempt}'"));
        Assert.Equal(("pending_payment", "initiated", false), await shop.StateAsync(order));
        shop.Gateway.FetchDelay = null;
        await shop.RunAsync();
        Assert.Equal(("placed", "succeeded", false), await shop.StateAsync(order));
    }

    /// <summary>The version of the row would notice most races as well. Here only the lock helps: the order ends in another transaction while the request waits.</summary>
    [Fact]
    public async Task AStart_WaitsForTheOrder_AndSeesWhatHasHappenedMeanwhile()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync();
        await using var other = await shop.Host.ConnectAsync();
        await using var transaction = await other.BeginTransactionAsync();
        await ShopMigrationKit.ExecuteAsync(other, transaction, $"UPDATE `food_orders` SET `Status` = 'Expired', `PaymentStatus` = 'Cancelled', `EndedAtUtc` = UTC_TIMESTAMP(6), `EndReason` = 'not_paid_in_time' WHERE `Id` = '{order}'");
        var start = Task.Run(() => shop.StartAsync(order));
        await shop.Host.WaitForWaitersAsync(1);
        await transaction.CommitAsync();
        Refused(await start, HttpStatusCode.Conflict, "payment_window_over");
        Assert.Empty(await shop.AttemptsAsync(order));
    }

    [Fact]
    public async Task ADelayedNotification_StillPlacesAnOrderThatHasNotEnded()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync();
        var attempt = await shop.AttemptAsync(order);
        shop.Gateway.Pay(attempt, shop.Start.AddMinutes(9.99));
        shop.At(11);
        await shop.NotifyAsync(attempt);
        Assert.Equal(("placed", "succeeded", false), await shop.StateAsync(order));
    }

    // ---------------------------------------------------------------- money that does not fit

    [Theory]
    [InlineData("webhook")]
    [InlineData("worker")]
    public async Task MoneyAfterTheEnd_IsKeptForAReview_AndMakesNoOrder(string way)
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync();
        var attempt = await shop.AttemptAsync(order);
        shop.At(10);
        await shop.RunAsync();
        Assert.Equal(("expired", "cancelled", false), await shop.StateAsync(order));
        Assert.Equal(["1|Cancelled|-|-"], await shop.AttemptsAsync(order));
        Refused(await shop.StartAsync(order), HttpStatusCode.Conflict, "payment_window_over");

        shop.Gateway.Pay(attempt, shop.Start.AddMinutes(10.5), payment: $"late-{attempt}");
        var logs = new Logs();
        shop.Api.Services.GetRequiredService<ILoggerFactory>().AddProvider(logs);
        shop.At(way == "webhook" ? 11 : 25);
        if (way == "webhook") Assert.Equal(HttpStatusCode.NoContent, await shop.NotifyAsync(attempt));
        else await shop.RunAsync();
        Assert.Equal(("expired", "succeeded", true), await shop.StateAsync(order));
        Assert.Equal(["1|Succeeded|-|paid_late"], await shop.AttemptsAsync(order));
        Assert.Equal([$"late-{attempt}", "7500", "INR", "1"], (await shop.Host.RowsAsync($"SELECT `GatewayPaymentId`, `PaidAmountMinor`, `PaidCurrency`, `ReviewSinceUtc` IS NOT NULL FROM `food_payment_attempts` WHERE `Id` = '{attempt}'")).Single());
        // No new order, and the old one was not opened again.
        Assert.Equal(1, await shop.CountAsync("food_orders", $"`CustomerId` = '{shop.Customer.Id}'"));
        Assert.Equal(["-|PendingPayment|Customer|-", "PendingPayment|Expired|System|not_paid_in_time"], await shop.OrderEventsAsync(order));
        Assert.Single(logs.Lines, line => line.StartsWith("Error 3321", StringComparison.Ordinal) && line.Contains(attempt.ToString(), StringComparison.Ordinal) && line.Contains("paid_late", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("paused", "outlet_unavailable")]
    [InlineData("closed", "outlet_unavailable")]
    [InlineData("licence", "outlet_unavailable")]
    [InlineData("account", "account_inactive")]
    [InlineData("amount", "wrong_amount")]
    [InlineData("currency", "wrong_amount")]
    public async Task MoneyForAnOrderThatIsNoLongerPossible_EndsTheOrder_AndIsKeptForAReview(string obstacle, string reason)
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync();
        var attempt = await shop.AttemptAsync(order);
        shop.At(3);
        shop.Gateway.Pay(attempt, shop.Start.AddMinutes(3), obstacle == "amount" ? 7499 : null, obstacle == "currency" ? "USD" : "INR");
        var (owner, outlet) = (shop.Place.Owner, shop.Place.Outlet);
        if (obstacle == "paused") await shop.Host.Outlets(async service => await service.PauseAsync(owner, outlet, null, (await service.GetAsync(owner, outlet))!.Pause.ETag));
        if (obstacle == "closed") await shop.Host.ExecuteAsync($"DELETE FROM `food_outlet_hours` WHERE `OutletId` = '{outlet}'");
        if (obstacle == "licence") await shop.Host.ExecuteAsync($"UPDATE `food_outlets` SET `FssaiExpiresOn` = '2020-01-01' WHERE `Id` = '{outlet}'");
        if (obstacle == "account") await shop.Host.DeactivateAsync(shop.Customer.Id);
        Assert.Equal(HttpStatusCode.NoContent, await shop.NotifyAsync(attempt));
        Assert.Equal([$"1|Succeeded|-|{reason}"], await shop.AttemptsAsync(order));
        Assert.Equal(["Cancelled", "Succeeded", "1"], (await shop.Host.RowsAsync($"SELECT `Status`, `PaymentStatus`, `PaymentNeedsReview` FROM `food_orders` WHERE `Id` = '{order}'")).Single());
        Assert.Equal(["-|PendingPayment|Customer|-", $"PendingPayment|Cancelled|System|{reason}"], await shop.OrderEventsAsync(order));
    }

    [Fact]
    public async Task OnePaymentOfTheProvider_NeverPaysTwoOrders()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var (first, payment) = (await shop.OrderAsync(), $"pay_{Guid.NewGuid():N}");
        var paid = await shop.AttemptAsync(first);
        shop.Gateway.Pay(paid, shop.Start, payment: payment);
        await shop.NotifyAsync(paid);
        var second = await shop.OrderAsync();
        var attempt = await shop.AttemptAsync(second);
        shop.Gateway.Pay(attempt, shop.Start, payment: payment);
        Assert.Equal(HttpStatusCode.NoContent, await shop.NotifyAsync(attempt));
        Assert.Equal(("placed", "succeeded", false), await shop.StateAsync(first));
        Assert.Equal(("pending_payment", "initiated", false), await shop.StateAsync(second));
    }

    // ---------------------------------------------------------------- the worker by itself

    /// <summary>No app and no notification: the background service of the host finds the payment, and ends the order that nobody pays.</summary>
    [Fact]
    public async Task TheWorker_FindsAPaymentThatNobodyAnnounced_AndEndsAnUnpaidOrder()
    {
        await using var shop = await Shop.OpenAsync(fixture, withWorker: true);
        var (paid, unpaid) = (await shop.OrderAsync(), await shop.OrderAsync());
        shop.Gateway.Pay(await shop.AttemptAsync(paid), shop.Start.AddMinutes(1));
        shop.At(2);
        await UntilAsync(paid, "placed");
        Assert.Equal(("pending_payment", "pending", false), await shop.StateAsync(unpaid));
        shop.At(10);
        await UntilAsync(unpaid, "expired");
        Assert.Equal((("placed", "succeeded", false), ("expired", "cancelled", false)), (await shop.StateAsync(paid), await shop.StateAsync(unpaid)));
        Assert.Equal(PlacedOnce, await shop.OrderEventsAsync(paid));

        async Task UntilAsync(Guid order, string status)
        {
            for (var watch = System.Diagnostics.Stopwatch.StartNew(); watch.Elapsed < TimeSpan.FromSeconds(60); await Task.Delay(200))
                if ((await shop.StateAsync(order)).Order == status) return;
            Assert.Fail($"The worker did not make the order {status}.");
        }
    }

    /// <summary>What the app needs for the provider's checkout is for this customer at this moment only.</summary>
    [Fact]
    public async Task AnswersAboutPayments_AreNeitherStoredNorCompressed()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var order = await shop.OrderAsync();
        foreach (var url in new[] { $"{Orders}/{order}/payment", $"{Orders}/{order}/payment/check" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.Authorization = new("Bearer", shop.Customer.Token);
            request.Headers.AcceptEncoding.ParseAdd("gzip, br");
            using var response = await shop.Customer.Client.SendAsync(request);
            Assert.Equal((HttpStatusCode.OK, true, 0), (response.StatusCode, response.Headers.CacheControl?.NoStore, response.Content.Headers.ContentEncoding.Count));
        }
    }

    // ---------------------------------------------------------------- without a provider, and what is kept

    /// <summary>As on every real server today.</summary>
    [Fact]
    public async Task WithoutAProvider_OnlineOrdersAreRefused_AndTheCartIsKept()
    {
        await using var shop = await Shop.OpenAsync(fixture, withGateway: false);
        var quote = await shop.QuoteAsync();
        Assert.False(quote.GetProperty("payment").GetProperty("online").GetBoolean());
        Refused(await shop.PlaceAsync(quote, "online"), HttpStatusCode.Conflict, "online_payment_unavailable");
        Assert.Equal(1, await shop.CountAsync("food_cart_items", $"`CartId` IN (SELECT `Id` FROM `food_carts` WHERE `CustomerId` = '{shop.Customer.Id}')"));
        Assert.Equal(HttpStatusCode.NotFound, await shop.NotifyAsync(([1], "x")));
        Assert.Equal(HttpStatusCode.Created, (await shop.PlaceAsync(quote, "cod")).Status);
    }

    [Fact]
    public async Task WhileOrderingIsSwitchedOff_NoPaymentStarts_ButAnOpenOneIsSettled()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var (open, untouched) = (await shop.OrderAsync(), await shop.OrderAsync());
        var attempt = await shop.AttemptAsync(open);
        shop.Api.Ordering = new FoodOrdering(false);
        Refused(await shop.StartAsync(untouched), HttpStatusCode.Forbidden, "food_orders_disabled");
        shop.Gateway.Pay(attempt, shop.Start.AddMinutes(1));
        shop.At(1);
        await shop.NotifyAsync(attempt);
        Assert.Equal(("placed", "succeeded", false), await shop.StateAsync(open));
    }

    [Fact]
    public async Task NoSecretAndNoPayer_IsLoggedStoredOrReturned()
    {
        await using var shop = await Shop.OpenAsync(fixture);
        var logs = new Logs();
        shop.Api.Services.GetRequiredService<ILoggerFactory>().AddProvider(logs);
        var order = await shop.OrderAsync();
        var start = Ok(await shop.StartAsync(order));
        var attempt = start.GetProperty("attemptId").GetGuid();
        shop.Gateway.Pay(attempt, shop.Start.AddMinutes(1));
        var (body, signature) = shop.Gateway.Notify(attempt, "payment.captured", shop.Api.Clock.GetUtcNow());
        await shop.NotifyAsync((body, "1.AB"));
        await shop.NotifyAsync((body, signature));
        shop.Gateway.IsDown = true;
        await shop.NotifyAsync(Guid.NewGuid());
        var view = Ok(await shop.CheckAsync(order));
        var tables = new List<string>();
        foreach (var table in new[] { "food_orders", "food_payment_attempts", "food_payment_events", "food_payment_notifications" }) tables.AddRange((await shop.Host.RowsAsync($"SELECT * FROM `{table}`")).Select(row => string.Join('|', row)));
        Assert.NotEmpty(logs.Lines);
        string[] secrets = [shop.Gateway.SecretText, signature, "Private Payer", "private@upi", $"session-of-{attempt:N}"];
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(logs.Lines, line => line.Contains(secret, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(tables, row => row.Contains(secret, StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(secret, view.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }
        Assert.DoesNotContain(shop.Gateway.SecretText, start.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    private sealed class Logs : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Lines { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Lines.Enqueue($"{logLevel} {eventId.Id} {formatter(state, exception)} {exception}");
        public void Dispose() { }
    }
}
