using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Identity.Infrastructure;
using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Domain;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit.Abstractions;

namespace Dharma.Integration.Tests;

/// <summary>
/// Stage C3 (28-stage-c-checkout-design.md §7): what <c>POST /api/v1/orders</c> answers, through the real customer host, MySQL and Redis. How
/// checkout itself behaves is tested in CheckoutMySqlTests. Every refusal here is compared with the order, stock and cart tables before it.
/// </summary>
public sealed partial class CheckoutApiTests(RedisMySqlWebApplicationFactory factory, ITestOutputHelper output) : IClassFixture<RedisMySqlWebApplicationFactory>, IAsyncLifetime
{
    private const string Server = "d6dc0ba2-f774-11f1-8877-26da3485ed0e";
    private const string Orders = "/api/v1/orders";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly string[] CreatedFields = ["createdAtUtc", "currency", "deliveryFee", "id", "orderNumber", "serviceCharge", "status", "subtotal", "total"];
    private static readonly string[] ProblemFields = ["code", "detail", "instance", "status", "title", "traceId", "type"];
    private static readonly string[] ProblemFieldsWithItems = [.. ProblemFields.Append("items").Order(StringComparer.Ordinal)];
    private static readonly string[] ItemFields = ["availableQuantity", "productId", "requestedQuantity"];
    private static readonly string[] CheckoutTables =
        ["orders", "order_items", "order_addresses", "order_status_history", "order_idempotency_records", "inventory_items", "inventory_reservations", "inventory_movements", "carts", "cart_items"];
    private static int phones;

    private readonly HttpClient client = factory.CreateClient();

    private sealed record Customer(Guid Id, Guid Session, string Token, Guid Address);
    private sealed record Reply(HttpStatusCode Status, string Text, string? MediaType, string? Location, string? CorrelationId)
    {
        public JsonElement Body => JsonDocument.Parse(Text).RootElement.Clone();
        public string? Code => Body.GetProperty("code").GetString();
    }

    public Task InitializeAsync() => CheckServerAsync();

    public Task DisposeAsync() => CheckServerAsync();

    // ---------------------------------------------------------------- success

    [Fact]
    public async Task ACheckout_Answers201_WithTheOrder_AndTheLedgerNamesTheRequest()
    {
        var customer = await NewCustomerAsync();
        var (one, two) = (await NewProductAsync(10), await NewProductAsync(10));
        await FillCartAsync(customer, (one, 2), (two, 3));

        var reply = await CheckoutAsync(customer, "success", correlationId: "c3-request-1");

        Assert.Equal((HttpStatusCode.Created, "application/json", "c3-request-1"), (reply.Status, reply.MediaType, reply.CorrelationId));
        var body = reply.Body;
        Assert.Equal(CreatedFields, Names(body));
        var id = body.GetProperty("id").GetGuid();
        Assert.Equal($"{Orders}/{id}", reply.Location);
        Assert.Equal((1, "INR", 0m, 0m), (body.GetProperty("status").GetInt32(), body.GetProperty("currency").GetString(), body.GetProperty("deliveryFee").GetDecimal(), body.GetProperty("serviceCharge").GetDecimal()));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        var order = await db.Orders.AsNoTracking().SingleAsync(row => row.CustomerId == customer.Id);
        Assert.Equal((id, body.GetProperty("orderNumber").GetString(), body.GetProperty("total").GetDecimal(), body.GetProperty("createdAtUtc").GetDateTimeOffset()),
            (order.Id, order.OrderNumber, order.TotalAmount, order.CreatedAtUtc));
        Assert.Equal(500m, order.TotalAmount);
        Assert.Equal(order.CreatedAtUtc.AddHours(24), order.ReservationExpiresAtUtc);
        Assert.Equal((2, 3), (await ReservedAsync(one), await ReservedAsync(two)));
        var movements = await db.InventoryMovements.AsNoTracking().Where(row => row.OrderId == id).ToListAsync();
        Assert.Equal(2, movements.Count);
        Assert.All(movements, movement => Assert.Equal((InventoryMovementType.Reserved, InventoryActorType.Customer, customer.Id, "c3-request-1"),
            (movement.Type, movement.ActorType, movement.ActorUserId, movement.CorrelationId)));
        Assert.Empty(await CartAsync(customer));

        // The reference in the answer leads to the order.
        using var read = await SendAsync(client, HttpMethod.Get, reply.Location!, customer.Token);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
    }

    /// <summary>Without a header the host chooses the id, returns it and writes it to the ledger.</summary>
    [Fact]
    public async Task WithoutACorrelationHeader_TheLedgerHasTheIdOfTheAnswer()
    {
        var customer = await NewCustomerAsync();
        var product = await NewProductAsync(5);
        await FillCartAsync(customer, (product, 1));
        var reply = await CheckoutAsync(customer, "no-header");
        Assert.Equal(HttpStatusCode.Created, reply.Status);
        Assert.Equal(reply.CorrelationId, await ScalarAsync($"SELECT `CorrelationId` FROM `inventory_movements` WHERE `OrderId` = '{reply.Body.GetProperty("id").GetGuid()}'"));
    }

    // ---------------------------------------------------------------- invalid requests

    [Theory]
    [InlineData("no address", 422, "order_validation")]
    [InlineData("unknown address", 404, "address_not_found")]
    [InlineData("another customer's address", 404, "address_not_found")]
    [InlineData("incomplete address", 422, "order_validation")]
    public async Task AnAddressThatCannotBeUsed_IsRefused(string situation, int status, string code)
    {
        var customer = await NewCustomerAsync();
        var product = await NewProductAsync(5);
        await FillCartAsync(customer, (product, 1));
        object body = situation switch
        {
            "no address" => new { },
            "unknown address" => new { addressId = Guid.NewGuid() },
            "another customer's address" => new { addressId = (await NewCustomerAsync()).Address },
            _ => new { addressId = customer.Address }
        };
        if (situation == "incomplete address") await SqlAsync($"UPDATE `customer_addresses` SET `PostalCode` = '1' WHERE `Id` = '{customer.Address}'");

        await RefusedAsync(() => CheckoutAsync(customer, "address", body), status, code);
    }

    /// <summary>A body that is no valid JSON request never reaches the controller. The framework answers as it does for every endpoint.</summary>
    [Theory]
    [InlineData("{\"addressId\":\"not-an-id\"}")]
    [InlineData("{")]
    [InlineData("")]
    public async Task AMalformedBody_Answers400(string json)
    {
        var customer = await NewCustomerAsync();
        await UnchangedAsync(async () =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Orders) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", customer.Token);
            request.Headers.Add("Idempotency-Key", "malformed");
            using var response = await client.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            output.WriteLine(text);
            Assert.Equal((HttpStatusCode.BadRequest, "application/problem+json"), (response.StatusCode, response.Content.Headers.ContentType?.MediaType));
            // The parser's own message names our .NET types (C6).
            Assert.DoesNotContain("Dharma.", text, StringComparison.Ordinal);
            Assert.DoesNotContain("System.", text, StringComparison.Ordinal);
            Assert.DoesNotContain(nameof(Dharma.Order.Application.CreateOrderRequest), text, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("two words")]
    [InlineData("a,b")]
    [InlineData("251 characters")]
    public async Task AnInvalidKey_Answers422(string? key)
    {
        var customer = await NewCustomerAsync();
        var product = await NewProductAsync(5);
        await FillCartAsync(customer, (product, 1));
        await RefusedAsync(() => CheckoutAsync(customer, key == "251 characters" ? new string('k', 251) : key), 422, "idempotency_key_invalid");
    }

    [Fact]
    public async Task AKey_MayHave250Characters()
    {
        var customer = await NewCustomerAsync();
        var product = await NewProductAsync(5);
        await FillCartAsync(customer, (product, 1));
        Assert.Equal(HttpStatusCode.Created, (await CheckoutAsync(customer, new string('k', 250))).Status);
    }

    /// <summary>A refusal of the cart has no list of products.</summary>
    [Theory]
    [InlineData("empty cart", "cart_empty")]
    [InlineData("changed price", "cart_price_changed")]
    [InlineData("inactive product", "product_unavailable")]
    public async Task ACartThatCannotBeOrdered_KeepsItsExistingCode(string situation, string code)
    {
        var customer = await NewCustomerAsync();
        var product = await NewProductAsync(5);
        await FillCartAsync(customer, (product, 1));
        await SqlAsync(situation switch
        {
            "empty cart" => $"DELETE FROM `cart_items` WHERE `ProductId` = '{product}'",
            "changed price" => $"UPDATE `products` SET `Price` = `Price` + 1 WHERE `Id` = '{product}'",
            _ => $"UPDATE `products` SET `IsActive` = 0 WHERE `Id` = '{product}'"
        });
        await RefusedAsync(() => CheckoutAsync(customer, "cart"), 409, code);
    }

    // ---------------------------------------------------------------- idempotency

    /// <summary>Byte for byte, also after the order was cancelled, the price changed and the cart was filled again.</summary>
    [Fact]
    public async Task TheSameKeyAndAddress_GiveTheOriginalAnswer_ByteForByte()
    {
        var customer = await NewCustomerAsync();
        var product = await NewProductAsync(10);
        await FillCartAsync(customer, (product, 2));
        var first = await CheckoutAsync(customer, "replay", correlationId: "c3-first");
        Assert.Equal(HttpStatusCode.Created, first.Status);
        await UnchangedAsync(async () => AssertSame(first, await CheckoutAsync(customer, "replay", correlationId: "c3-second")));

        var id = first.Body.GetProperty("id").GetGuid();
        using (var cancelled = await SendAsync(client, HttpMethod.Post, $"{Orders}/{id}/cancel", customer.Token, "cancel")) Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        await SqlAsync($"UPDATE `products` SET `Price` = 250 WHERE `Id` = '{product}'");
        await FillCartAsync(customer, (product, 1));
        await UnchangedAsync(async () => AssertSame(first, await CheckoutAsync(customer, "replay")));
        Assert.Equal("7", await ScalarAsync($"SELECT `Status` FROM `orders` WHERE `Id` = '{id}'"));
        Assert.Equal("1", await ScalarAsync($"SELECT COUNT(*) FROM `orders` WHERE `CustomerId` = '{customer.Id}'"));
        // The ledger keeps the request that reserved the units, not the one that repeated it.
        Assert.Equal("c3-first", await ScalarAsync($"SELECT `CorrelationId` FROM `inventory_movements` WHERE `OrderId` = '{id}' AND `Type` = 'Reserved'"));

        static void AssertSame(Reply expected, Reply actual) => Assert.Equal((expected.Status, expected.Text, expected.Location), (actual.Status, actual.Text, actual.Location));
    }

    [Theory]
    [InlineData("other address")]
    [InlineData("other case")]
    public async Task AUsedKey_ForSomethingElse_Answers409(string difference)
    {
        var customer = await NewCustomerAsync();
        var product = await NewProductAsync(10);
        await FillCartAsync(customer, (product, 1));
        Assert.Equal(HttpStatusCode.Created, (await CheckoutAsync(customer, "Key-A")).Status);
        await FillCartAsync(customer, (product, 1));
        var other = difference == "other address" ? await NewAddressAsync(customer.Token) : customer.Address;
        await RefusedAsync(() => CheckoutAsync(customer, difference == "other case" ? "key-a" : "Key-A", new { addressId = other }), 409, "idempotency_conflict");
    }

    /// <summary>The same key of another customer is another request.</summary>
    [Fact]
    public async Task AKey_BelongsToItsCustomer()
    {
        var product = await NewProductAsync(10);
        var ids = new List<Guid>();
        foreach (var customer in new[] { await NewCustomerAsync(), await NewCustomerAsync() })
        {
            await FillCartAsync(customer, (product, 1));
            ids.Add((await CheckoutAsync(customer, "shared-key")).Body.GetProperty("id").GetGuid());
        }
        Assert.NotEqual(ids[0], ids[1]);
    }

    // ---------------------------------------------------------------- stock

    /// <summary>Units in stock per line, "none" for a product without inventory. Three units of each are ordered.</summary>
    [Theory]
    [InlineData("inventory_not_configured", "none")]
    [InlineData("inventory_not_configured", "10", "none", "10")]
    [InlineData("insufficient_stock", "2")]
    [InlineData("insufficient_stock", "10", "0", "2")]
    [InlineData("inventory_not_configured", "2", "none", "10")]
    [InlineData("inventory_not_configured", "none", "0")]
    public async Task AStockRefusal_NamesEveryAffectedProduct_AndChangesNothing(string code, params string[] stock)
    {
        var customer = await NewCustomerAsync();
        var products = new List<(Guid Id, int? Units)>();
        foreach (var units in stock) products.Add((await NewProductAsync(units == "none" ? null : int.Parse(units, System.Globalization.CultureInfo.InvariantCulture)), units == "none" ? null : int.Parse(units, System.Globalization.CultureInfo.InvariantCulture)));
        await FillCartAsync(customer, products.Select(product => (product.Id, 3)).ToArray());

        var reply = await RefusedAsync(() => CheckoutAsync(customer, "stock"), 409, code, withItems: true);

        Assert.Equal(code == "insufficient_stock" ? "Some products are not available in the quantity you want." : "Some products cannot be ordered yet.", reply.Body.GetProperty("detail").GetString());
        var items = reply.Body.GetProperty("items").EnumerateArray().ToArray();
        Assert.All(items, item => Assert.Equal(ItemFields, Names(item)));
        Assert.Equal(products.Where(product => product.Units is null or < 3).Select(product => (product.Id, 3, product.Units ?? 0)).Order(),
            items.Select(item => (item.GetProperty("productId").GetGuid(), item.GetProperty("requestedQuantity").GetInt32(), item.GetProperty("availableQuantity").GetInt32())).Order());
        Assert.Equal("0", await ScalarAsync($"SELECT COUNT(*) FROM `orders` WHERE `CustomerId` = '{customer.Id}'"));
        Assert.Equal(products.Count, (await CartAsync(customer)).Length);
    }

    /// <summary>Units that another order holds are not available. Once staff have entered stock, the same key succeeds.</summary>
    [Fact]
    public async Task AfterAStockRefusal_TheSameKeySucceeds_OnceThereIsStock()
    {
        var (first, second) = (await NewCustomerAsync(), await NewCustomerAsync());
        var (scarce, missing) = (await NewProductAsync(5), await NewProductAsync(null));
        await FillCartAsync(first, (scarce, 4));
        Assert.Equal(HttpStatusCode.Created, (await CheckoutAsync(first, "first")).Status);
        await FillCartAsync(second, (scarce, 2));
        var refused = await RefusedAsync(() => CheckoutAsync(second, "second"), 409, "insufficient_stock", withItems: true);
        Assert.Equal(1, Assert.Single(refused.Body.GetProperty("items").EnumerateArray().ToArray()).GetProperty("availableQuantity").GetInt32());

        await SqlAsync($"DELETE i FROM `cart_items` i JOIN `carts` c ON c.`Id` = i.`CartId` WHERE c.`CustomerId` = '{second.Id}'");
        await FillCartAsync(second, (missing, 2));
        await RefusedAsync(() => CheckoutAsync(second, "second"), 409, "inventory_not_configured", withItems: true);
        await OpeningStock.EnterAsync(factory.Services, missing, 2);
        Assert.Equal(HttpStatusCode.Created, (await CheckoutAsync(second, "second")).Status);
        Assert.Equal((4, 2), (await ReservedAsync(scarce), await ReservedAsync(missing)));
    }

    // ---------------------------------------------------------------- busy, unknown

    /// <summary>A real lock on the stock outlasts three attempts of five seconds each.</summary>
    [Fact]
    public async Task WhenTheStockStaysLocked_TheOrderIsBusy_AndTheSameKeySucceedsLater()
    {
        var customer = await NewCustomerAsync();
        var product = await NewProductAsync(5);
        await FillCartAsync(customer, (product, 1));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
            await using var holder = await db.Database.BeginTransactionAsync();
            var id = product.ToString();
            Assert.Equal(1, await db.Database.ExecuteSqlAsync($"UPDATE `inventory_items` SET `UpdatedAtUtc` = `UpdatedAtUtc` + INTERVAL 1 SECOND WHERE `ProductId` = {id}"));
            await RefusedAsync(() => CheckoutAsync(customer, "busy"), 409, "order_busy");
            await holder.RollbackAsync();
        }
        Assert.Equal(HttpStatusCode.Created, (await CheckoutAsync(customer, "busy")).Status);
        Assert.Equal(1, await ReservedAsync(product));
    }

    /// <summary>The server saves the order, and the confirmation is lost: once, which the service settles, or every time.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task ALostConfirmation_IsSettled_OrAnswers503_AndNeverCreatesASecondOrder(int lost)
    {
        var customer = await NewCustomerAsync();
        var product = await NewProductAsync(5);
        await FillCartAsync(customer, (product, 2));
        var confirmations = new LostConfirmations();
        await using var host = With(services =>
        {
            var options = services.Single(service => service.ServiceType == typeof(DbContextOptions<DharmaDbContext>));
            services.Remove(options);
            services.Add(new ServiceDescriptor(options.ServiceType, provider => new DbContextOptionsBuilder<DharmaDbContext>((DbContextOptions<DharmaDbContext>)options.ImplementationFactory!(provider)).AddInterceptors(confirmations).Options, options.Lifetime));
        });
        using var http = host.CreateClient();

        confirmations.Left = lost;
        var reply = await CheckoutAsync(customer, "lost", http: http);
        Assert.Equal(0, confirmations.Left);
        if (lost == 3)
        {
            AssertProblem(reply, 503, "order_outcome_unknown");
            reply = await CheckoutAsync(customer, "lost", http: http);
        }

        Assert.Equal(HttpStatusCode.Created, reply.Status);
        Assert.Equal(reply.Body.GetProperty("id").GetString(), await ScalarAsync($"SELECT GROUP_CONCAT(`Id`) FROM `orders` WHERE `CustomerId` = '{customer.Id}'"));
        Assert.Equal(2, await ReservedAsync(product));
    }

    // ---------------------------------------------------------------- access, internals

    [Theory]
    [InlineData("no token", 401)]
    [InlineData("token of the admin API", 401)]
    [InlineData("no customer", 403)]
    public async Task OnlyACustomer_CanCheckOut(string caller, int status)
    {
        var customer = await NewCustomerAsync();
        var product = await NewProductAsync(5);
        await FillCartAsync(customer, (product, 1));
        var token = caller switch
        {
            "no token" => null,
            "no customer" => Mint(customer, AuthPolicyOptions.CustomerAudience, RoleCodes.PoojaShop),
            _ => Mint(customer, AuthPolicyOptions.AdminAudience, RoleCodes.Customer)
        };
        await UnchangedAsync(async () => Assert.Equal(status, (int)(await CheckoutAsync(customer with { Token = token! }, "access")).Status));
        // The same caller with the right token succeeds, so only the token made the difference.
        Assert.Equal(HttpStatusCode.Created, (await CheckoutAsync(customer with { Token = Mint(customer, AuthPolicyOptions.CustomerAudience, RoleCodes.Customer) }, "access")).Status);
    }

    /// <summary>
    /// An error that no client can cause or repair: the database refuses a row after the order was inserted, or the data of a product break a rule
    /// of the order. Both answer 500 without a detail, and the order is rolled back.
    /// </summary>
    [Theory]
    [InlineData("database error")]
    [InlineData("broken product data")]
    public async Task AnInternalError_Answers500_WithoutDetails_AndLeavesNothing(string cause)
    {
        var customer = await NewCustomerAsync();
        var product = await NewProductAsync(5);
        await FillCartAsync(customer, (product, 1));
        if (cause == "database error")
            await SqlAsync($"CREATE TRIGGER `c3_fault` BEFORE INSERT ON `inventory_reservations` FOR EACH ROW BEGIN IF NEW.`ProductId` = '{product}' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'internal-secret'; END IF; END");
        else await SqlAsync($"UPDATE `products` SET `Sku` = '' WHERE `Id` = '{product}'");
        try
        {
            await UnchangedAsync(async () =>
            {
                var reply = await CheckoutAsync(customer, "internal", correlationId: "c3-internal");
                Assert.Equal((HttpStatusCode.InternalServerError, "application/problem+json"), (reply.Status, reply.MediaType));
                // Support can find the request from the header as well as from the body (C6).
                Assert.False(string.IsNullOrEmpty(reply.CorrelationId));
                Assert.Equal(reply.CorrelationId, reply.Body.GetProperty("correlationId").GetString());
                Assert.Equal(["correlationId", "instance", "status", "title", "type"], Names(reply.Body));
                // The log has the cause under this id.
                Assert.Equal("c3-internal", reply.Body.GetProperty("correlationId").GetString());
                Assert.Equal("https://api.dharma.local/problems/request-failed", reply.Body.GetProperty("type").GetString());
                AssertNoInternals(reply);
            });
        }
        finally
        {
            await SqlAsync("DROP TRIGGER IF EXISTS `c3_fault`");
            await SqlAsync($"UPDATE `products` SET `Sku` = 'C3-{product:N}' WHERE `Id` = '{product}'");
        }
        Assert.Equal(HttpStatusCode.Created, (await CheckoutAsync(customer, "internal")).Status);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>The expected problem, and afterwards every table of checkout as before.</summary>
    private async Task<Reply> RefusedAsync(Func<Task<Reply>> request, int status, string code, bool withItems = false)
    {
        Reply? reply = null;
        await UnchangedAsync(async () => reply = await request());
        AssertProblem(reply!, status, code, withItems);
        return reply!;
    }

    private void AssertProblem(Reply reply, int status, string code, bool withItems = false)
    {
        output.WriteLine($"{(int)reply.Status} {reply.Text}");
        Assert.Equal((status, "application/problem+json", code), ((int)reply.Status, reply.MediaType, reply.Code));
        var body = reply.Body;
        Assert.Equal(withItems ? ProblemFieldsWithItems : ProblemFields, Names(body));
        Assert.Equal((status, "Order creation could not be completed", $"https://api.dharma.local/problems/{code}", Orders, reply.CorrelationId),
            (body.GetProperty("status").GetInt32(), body.GetProperty("title").GetString(), body.GetProperty("type").GetString(), body.GetProperty("instance").GetString(), body.GetProperty("traceId").GetString()));
        AssertNoInternals(reply);
    }

    private static void AssertNoInternals(Reply reply)
    {
        foreach (var text in new[] { "internal-secret", "Exception", "MySql", "SQL", "Dharma.", "   at ", "Parameter", "inventory_items", "order_idempotency", "9876543210", "Flat 101" })
            Assert.DoesNotContain(text, reply.Text, StringComparison.Ordinal);
    }

    private async Task UnchangedAsync(Func<Task> action)
    {
        var before = await ChecksumsAsync();
        await action();
        Assert.Equal(before, await ChecksumsAsync());
    }

    private async Task<string[]> ChecksumsAsync()
    {
        var result = new List<string>();
        foreach (var table in CheckoutTables)
            result.Add($"{table}: {await ScalarAsync($"SELECT COUNT(*) FROM `{table}`")} rows, checksum {await ScalarAsync($"CHECKSUM TABLE `{table}` EXTENDED", column: 1)}");
        return [.. result];
    }

    private static string[] Names(JsonElement element) => [.. element.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)];

    private async Task<Reply> CheckoutAsync(Customer customer, string? key, object? body = null, string? correlationId = null, HttpClient? http = null)
    {
        using var response = await SendAsync(http ?? client, HttpMethod.Post, Orders, customer.Token, key, body ?? new { addressId = customer.Address }, correlationId);
        return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync(), response.Content.Headers.ContentType?.MediaType, response.Headers.Location?.ToString(),
            response.Headers.TryGetValues("X-Correlation-ID", out var ids) ? ids.Single() : null);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, string path, string? token, string? key = null, object? body = null, string? correlationId = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (key is not null) Assert.True(request.Headers.TryAddWithoutValidation("Idempotency-Key", key));
        if (correlationId is not null) request.Headers.Add("X-Correlation-ID", correlationId);
        return await http.SendAsync(request);
    }

    private async Task<Customer> NewCustomerAsync()
    {
        var number = Interlocked.Increment(ref phones);
        var (phone, deviceId) = ($"+9198111{number:D5}", $"checkout-api-{number}");
        var challenge = await (await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = phone, deviceId })).Content.ReadFromJsonAsync<OtpResponse>(JsonOptions);
        Assert.True(factory.TryGetOtp(phone, out var otp));
        var verify = await client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { challengeId = challenge!.ChallengeId, phoneNumber = phone, otp, deviceId });
        var session = (await verify.Content.ReadFromJsonAsync<SessionResponse>(JsonOptions))!;
        return new Customer(session.User.Id, session.SessionId, session.AccessToken, await NewAddressAsync(session.AccessToken));
    }

    private async Task<Guid> NewAddressAsync(string token)
    {
        using var response = await SendAsync(client, HttpMethod.Post, "/api/v1/addresses", token, body: new { label = "Home", contactName = "Asha Rao", contactPhone = "+919876543210", addressLine1 = "Flat 101", addressLine2 = (string?)null, city = "Thane", state = "Maharashtra", postalCode = "400601", country = "IN", latitude = 19.2183m, longitude = 72.9781m, isDefault = false });
        return (await response.Content.ReadFromJsonAsync<IdResponse>(JsonOptions))!.Id;
    }

    private async Task FillCartAsync(Customer customer, params (Guid Product, int Quantity)[] lines)
    {
        foreach (var (productId, quantity) in lines)
        {
            using var response = await SendAsync(client, HttpMethod.Post, "/api/v1/cart/items", customer.Token, body: new { productId, quantity });
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        }
    }

    /// <summary>A product of its own for 100 INR, in the shop of the development catalogue. Null: staff have not entered any stock.</summary>
    private async Task<Guid> NewProductAsync(int? units)
    {
        await factory.Services.SeedDevelopmentCatalogAsync();
        var id = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
            var model = await db.Products.AsNoTracking().Where(row => row.IsActive && row.IsAvailable && !row.Sku.StartsWith("C3-")).OrderBy(row => row.Sku).FirstAsync();
            db.Products.Add(new ProductRecord { Id = id, PoojaShopId = model.PoojaShopId, CategoryId = model.CategoryId, Name = "Brass diya", Price = 100m, Sku = $"C3-{id:N}", IsActive = true, IsAvailable = true, CreatedAtUtc = model.CreatedAtUtc, UpdatedAtUtc = model.UpdatedAtUtc });
            await db.SaveChangesAsync();
        }
        if (units is { } count) await OpeningStock.EnterAsync(factory.Services, id, count);
        return id;
    }

    private async Task<int> ReservedAsync(Guid product)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        return await db.InventoryItems.Where(row => row.ProductId == product).Select(row => row.ReservedQuantity).SingleAsync();
    }

    private async Task<Guid[]> CartAsync(Customer customer)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        return await db.CartItems.Where(item => db.Carts.Any(cart => cart.Id == item.CartId && cart.CustomerId == customer.Id)).Select(item => item.ProductId).ToArrayAsync();
    }

    private async Task CheckServerAsync()
    {
        var server = await ScalarAsync("SELECT @@server_uuid");
        output.WriteLine($"database {await ScalarAsync("SELECT DATABASE()")} on server {server}");
        Assert.Equal(Server, server);
    }

    private async Task<string?> ScalarAsync(string sql, int column = 0)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var connection = scope.ServiceProvider.GetRequiredService<DharmaDbContext>().Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync() ? reader.GetValue(column).ToString() : null;
    }

    private async Task SqlAsync(string sql) => await ScalarAsync(sql);

    private WebApplicationFactory<Program> With(Action<IServiceCollection> services) => factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services));

    private static string Mint(Customer customer, string audience, string role) =>
        new JwtTokenService(Options.Create(new AuthPolicyOptions { SigningKey = RedisMySqlWebApplicationFactory.SigningKey, Issuer = AuthPolicyOptions.CustomerIssuer, Audience = audience }))
            .CreateAccessToken(new User { Id = customer.Id, Phone = new PhoneNumber("+919700099999") }, new Session { Id = customer.Session, UserId = customer.Id }, [role]).Token;

    /// <summary>The server has committed a checkout, which is known by its locked cart, and the client does not learn about it.</summary>
    private sealed class LostConfirmations : DbTransactionInterceptor
    {
        public int Left { get; set; }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (Left == 0 || !eventData.Context!.ChangeTracker.Entries<CartRecord>().Any()) return Task.CompletedTask;
            Left--;
            throw new IOException("internal-secret: the connection to MySQL was lost.");
        }
    }

    private sealed record OtpResponse(Guid ChallengeId);
    private sealed record IdResponse(Guid Id);
    private sealed record SessionResponse(Guid SessionId, IdResponse User, string AccessToken);
}
