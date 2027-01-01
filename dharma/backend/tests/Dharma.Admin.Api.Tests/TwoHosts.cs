extern alias CustomerApi;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Persistence;
using Dharma.Order.Application;
using Dharma.Order.Domain;
using Dharma.Identity.Infrastructure;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Dharma.Tests.Isolation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The real customer API and the real admin API on one isolated database, as in production (doc 28-C §10, T15 to T17 and T20). Everything that
/// changes a cart, an order or stock goes through HTTP. Only users, shops and products are seeded. The expiry worker's service runs with a
/// clock of its own, so that a deadline passes without waiting a day.
/// </summary>
public sealed class TwoHosts : IAsyncLifetime, IDisposable
{
    private const string Server = "d6dc0ba2-f774-11f1-8877-26da3485ed0e";
    private static int phones;
    private CustomerHost? customerHost;

    internal AdminMySqlFactory Admin { get; } = new();
    internal MigrationDatabase Database { get; private set; } = null!;
    internal ShopApiDriver Staff { get; private set; } = null!;
    internal HttpClient Customers { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await Admin.InitializeAsync();
        await using (var scope = Admin.Services.CreateAsyncScope())
            Database = MigrationDatabase.Existing(scope.ServiceProvider.GetRequiredService<DharmaDbContext>().Database.GetDbConnection().Database);
        customerHost = new CustomerHost(Database.Name);
        Customers = customerHost.CreateClient();
        Staff = new ShopApiDriver(Admin, "+9193");
        await CheckServerAsync();
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await CheckServerAsync();
        await ((IAsyncLifetime)Admin).DisposeAsync();
    }

    /// <summary>After <see cref="IAsyncLifetime.DisposeAsync"/>, which drops the database.</summary>
    public void Dispose()
    {
        customerHost?.Dispose();
        Admin.Dispose();
    }

    private async Task CheckServerAsync()
    {
        await using var connection = await Database.OpenAsync();
        Assert.Equal(Server, await ShopMigrationKit.ScalarAsync(connection, "SELECT @@server_uuid"));
    }

    // ---------------------------------------------------------------- people, shops and products

    internal sealed record Person(Guid Id, string Token, Guid Address);
    internal sealed record Shop(Guid Id, Guid Owner, string Partner, string Admin);

    internal async Task<Shop> NewShopAsync()
    {
        var (owner, partner) = await Staff.SignInAsync(RoleCodes.PoojaShop);
        var (_, admin) = await Staff.SignInAsync(RoleCodes.Admin);
        return new Shop(await Staff.SeedShopAsync(ShopOperatedBy.Partner, owner, true, "Life cycle shop"), owner, partner, admin);
    }

    /// <summary>An approved product for 100 INR. Its opening stock is entered by the owner, over HTTP. Null: none is entered.</summary>
    internal async Task<Guid> NewProductAsync(Shop shop, int? units)
    {
        var id = Guid.NewGuid();
        await Staff.ExecuteAsync(async db =>
        {
            var now = EntityVersion.Truncate(DateTimeOffset.UtcNow.AddMinutes(-1));
            var category = new ProductCategoryRecord { Id = Guid.NewGuid(), Name = $"Category {id:N}", SortOrder = 1, IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now };
            db.ProductCategories.Add(category);
            await db.SaveChangesAsync();
            db.Products.Add(new ProductRecord
            {
                Id = id, PoojaShopId = shop.Id, CategoryId = category.Id, Name = "Brass diya", Sku = $"C6-{id:N}", Price = 100m, Currency = "INR",
                IsActive = true, IsAvailable = true, ApprovalStatus = ProductApprovalStatus.Approved, CreatedAtUtc = now, UpdatedAtUtc = now
            });
            await db.SaveChangesAsync();
        });
        if (units is { } quantity) AssertOk(await StockAsync(shop, id, "opening-stock", new { unit = "piece", quantity }));
        return id;
    }

    internal Task<Person> NewCustomerAsync() => NewCustomerAsync(customerHost!, Customers);

    internal static async Task<Person> NewCustomerAsync(CustomerHost host, HttpClient client)
    {
        var number = Interlocked.Increment(ref phones);
        var (phone, deviceId) = ($"+9192000{number:D5}", $"c6-{number}");
        var challenge = (await RequestAsync(client, HttpMethod.Post, "/api/v1/auth/request-otp", null, new { phoneNumber = phone, deviceId })).Body.GetProperty("challengeId").GetGuid();
        Assert.True(host.Otp.TryGetOtp(phone, out var otp));
        var session = AssertOk(await RequestAsync(client, HttpMethod.Post, "/api/v1/auth/verify-otp", null, new { challengeId = challenge, phoneNumber = phone, otp, deviceId })).Body;
        var token = session.GetProperty("accessToken").GetString()!;
        var address = await RequestAsync(client, HttpMethod.Post, "/api/v1/addresses", token, new
        {
            label = "Home", contactName = "Asha Rao", contactPhone = "+919876543210", addressLine1 = "Flat 101", city = "Thane", state = "Maharashtra", postalCode = "400601", country = "IN",
            latitude = 19.2, longitude = 72.9, isDefault = true
        });
        Assert.True((int)address.Status is 200 or 201, address.ToString());
        return new Person(session.GetProperty("user").GetProperty("id").GetGuid(), token, address.Body.GetProperty("id").GetGuid());
    }

    // ---------------------------------------------------------------- requests of customers

    internal Task<ApiReply> AddToCartAsync(Person customer, Guid productId, int quantity) =>
        RequestAsync(Customers, HttpMethod.Post, "/api/v1/cart/items", customer.Token, new { productId, quantity });

    internal Task<ApiReply> CheckoutAsync(Person customer, string key) =>
        RequestAsync(Customers, HttpMethod.Post, "/api/v1/orders", customer.Token, new { addressId = customer.Address }, key);

    internal Task<ApiReply> CancelAsync(Person customer, Guid order, string key) =>
        RequestAsync(Customers, HttpMethod.Post, $"/api/v1/orders/{order}/cancel", customer.Token, key: key);

    internal Task<ApiReply> OrderAsync(Person customer, Guid order) => RequestAsync(Customers, HttpMethod.Get, $"/api/v1/orders/{order}", customer.Token);

    internal async Task<Guid> PlaceOrderAsync(Person customer, params (Guid Product, int Quantity)[] lines)
    {
        foreach (var (product, quantity) in lines) AssertOk(await AddToCartAsync(customer, product, quantity));
        var reply = await CheckoutAsync(customer, NewKey());
        Assert.True(reply.Status == HttpStatusCode.Created, reply.ToString());
        return reply.Body.GetProperty("id").GetGuid();
    }

    // ---------------------------------------------------------------- requests of staff

    internal static string OrderUrl(Shop shop, Guid order, bool admin = false) => admin ? $"/api/v1/admin/orders/{order}" : $"{ShopApiDriver.PartnerShops}/{shop.Id}/orders/{order}";

    internal static string StockUrl(Shop shop, Guid product, bool admin = false) => admin ? $"/api/v1/admin/inventory/{product}" : $"{ShopApiDriver.PartnerShops}/{shop.Id}/inventory/{product}";

    /// <summary>One stock operation. A count is based on the version that this reads first, unless one is given.</summary>
    internal async Task<ApiReply> StockAsync(Shop shop, Guid product, string operation, object body, string? ifMatch = null, bool admin = false, string? key = null)
    {
        var token = admin ? shop.Admin : shop.Partner;
        if (operation == "stock-count") ifMatch ??= (await RequestAsync(Staff.Client, HttpMethod.Get, StockUrl(shop, product, admin), token)).ETag;
        return await RequestAsync(Staff.Client, HttpMethod.Post, $"{StockUrl(shop, product, admin)}/{operation}", token, body, key ?? NewKey(), ifMatch);
    }

    /// <summary>One action on the order, based on the version that this reads first, unless one is given.</summary>
    internal async Task<ApiReply> ActAsync(Shop shop, Guid order, string action, string? ifMatch = null, bool admin = false, string? key = null)
    {
        var (url, token) = (OrderUrl(shop, order, admin), admin ? shop.Admin : shop.Partner);
        ifMatch ??= (await RequestAsync(Staff.Client, HttpMethod.Get, url, token)).ETag;
        return await RequestAsync(Staff.Client, HttpMethod.Post, $"{url}/{action}", token, action == "cancel" ? new { reason = "out_of_stock" } : null, key ?? NewKey(), ifMatch);
    }

    internal async Task AdvanceAsync(Shop shop, Guid order, params string[] actions)
    {
        foreach (var action in actions) AssertOk(await ActAsync(shop, order, action));
    }

    /// <summary>What the shop sees: units on hand and reserved.</summary>
    internal async Task<(int OnHand, int Reserved)> BalanceAsync(Shop shop, Guid product)
    {
        var body = AssertOk(await RequestAsync(Staff.Client, HttpMethod.Get, StockUrl(shop, product), shop.Partner)).Body;
        return (body.GetProperty("onHand").GetInt32(), body.GetProperty("reserved").GetInt32());
    }

    /// <summary>The product's movements as "type onHandDelta/reservedDelta", oldest first.</summary>
    internal async Task<string[]> LedgerAsync(Shop shop, Guid product)
    {
        var body = AssertOk(await RequestAsync(Staff.Client, HttpMethod.Get, $"{StockUrl(shop, product)}/movements?pageSize=100&includeReservations=true", shop.Partner)).Body;
        return [.. body.GetProperty("items").EnumerateArray().Reverse().Select(row => $"{row.GetProperty("type").GetString()} {row.GetProperty("onHandDelta").GetInt32()}/{row.GetProperty("reservedDelta").GetInt32()}")];
    }

    /// <summary>One run of the expiry worker as it would happen <paramref name="later"/> from now.</summary>
    internal async Task<ReservationExpiryRun> ExpireAsync(TimeSpan later, int maxOrders = 500)
    {
        await using var worker = new ExpiryHost(Database, DateTimeOffset.UtcNow + later);
        return await worker.RunAsync(new ReservationExpiryLimits(Math.Min(maxOrders, 100), maxOrders));
    }

    /// <summary>Another customer host on the same database, with the Pooja catalogue switched as given. It signs tokens with a key of its own.</summary>
    internal CustomerHost OtherCustomerHost(string poojaCatalogue) => new CustomerHost(Database.Name, poojaCatalogue);

    /// <summary>Another customer host on the same database and Redis, with these settings. A request can name its address in <see cref="CustomerHost.AddressHeader"/>.</summary>
    internal CustomerHost OtherCustomerHost(Dictionary<string, string?> settings) => new(Database.Name) { Settings = settings };

    // ---------------------------------------------------------------- HTTP

    internal static string NewKey() => Guid.NewGuid().ToString("N");

    internal static ApiReply AssertOk(ApiReply reply)
    {
        Assert.True(reply.Status == HttpStatusCode.OK, reply.ToString());
        return reply;
    }

    internal static async Task<ApiReply> RequestAsync(HttpClient client, HttpMethod method, string url, string? token, object? body = null, string? key = null, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is string json) request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        else if (body is not null) request.Content = JsonContent.Create(body);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (key is not null) request.Headers.TryAddWithoutValidation("Idempotency-Key", key);
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        var parsed = text.Length > 0 && mediaType?.EndsWith("json", StringComparison.Ordinal) == true ? JsonDocument.Parse(text).RootElement.Clone() : default;
        return new ApiReply(response.StatusCode, parsed, response.Headers.ETag?.ToString(), response.Headers.TryGetValues("X-Correlation-ID", out var ids) ? ids.Single() : string.Empty, mediaType);
    }

    internal sealed class CustomerHost(string database, string? poojaCatalogue = null) : WebApplicationFactory<CustomerApi::Program>
    {
        /// <summary>Stands for the connection, which a test server does not have. Only test hosts know it.</summary>
        public const string AddressHeader = "X-Test-Connection-Address";

        public CapturingOtpProvider Otp { get; } = new();
        public Dictionary<string, string?> Settings { get; init; } = [];
        public ILoggerProvider? Log { get; init; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            var (mySql, redis) = IsolatedTestInfrastructure.Resolve(database);
            builder.UseEnvironment("Test");
            if (poojaCatalogue is not null) builder.UseSetting("PoojaCatalogue:Enabled", poojaCatalogue);
            builder.UseSetting("ConnectionStrings:Default", mySql);
            builder.UseSetting("Redis:ConnectionString", redis);
            foreach (var (key, value) in Settings) builder.UseSetting(key, value);
            if (Log is not null) builder.ConfigureLogging(logging => logging.AddProvider(Log));
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IOtpProvider>(Otp);
                services.AddSingleton<IStartupFilter, ConnectionAddress>();
                services.AddSingleton<IAuthRateLimiter, NoOpAuthRateLimiter>();
            });
        }
    }

    private sealed class ConnectionAddress : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, following) =>
            {
                if (context.Request.Headers.TryGetValue(CustomerHost.AddressHeader, out var address)) context.Connection.RemoteIpAddress = IPAddress.Parse(address.ToString());
                return following(context);
            });
            next(app);
        };
    }
}
