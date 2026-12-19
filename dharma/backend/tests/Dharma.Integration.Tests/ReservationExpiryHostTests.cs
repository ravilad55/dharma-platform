using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using Dharma.Api.Reservations;
using Dharma.Infrastructure.Persistence;
using Dharma.Order.Domain;
using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.Tests.Isolation;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Dharma.Integration.Tests;

/// <summary>The settings of the expiry worker in the real customer host, per environment, and what stops the host from starting.</summary>
public sealed class ReservationExpiryHostTests
{
    private const string Unused = "Server=unused.invalid;Database=unused;User=unused;Password=unused;";

    [Theory]
    [InlineData("Test", null, false)]
    [InlineData("Test", "true", true)]
    [InlineData("Development", null, false)]
    [InlineData("Staging", null, true)]
    [InlineData("Production", null, true)]
    [InlineData("Production", "false", false)]
    public async Task TheWorkerIsOn_ExceptInDevelopmentAndTest_UnlessConfigured(string environment, string? configured, bool enabled)
    {
        await using var provider = Services(environment, ("ReservationExpiry:Enabled", configured), ("ConnectionStrings:Default", Unused));
        var options = provider.GetRequiredService<IOptions<ReservationExpiryOptions>>().Value;
        Assert.Equal((enabled, 60, 100, 500), (options.Enabled, options.IntervalSeconds, options.PageSize, options.MaxOrdersPerRun));
    }

    /// <summary>In the host as it is started, with its own appsettings files.</summary>
    [Fact]
    public async Task TheTestHost_HasTheWorkerDisabled_AndIsReady()
    {
        await using var factory = new IsolatedWebApplicationFactory();
        using var client = factory.CreateClient();
        Assert.False(factory.Services.GetRequiredService<IOptions<ReservationExpiryOptions>>().Value.Enabled);
        Assert.Single(factory.Services.GetServices<IHostedService>().OfType<ReservationExpiryWorker>());
        Assert.Equal((HttpStatusCode.OK, "Healthy"), await ReadyAsync(client));
    }

    [Theory]
    [InlineData("IntervalSeconds", "0")]
    [InlineData("IntervalSeconds", "3601")]
    [InlineData("PageSize", "0")]
    [InlineData("PageSize", "1001")]
    [InlineData("MaxOrdersPerRun", "0")]
    [InlineData("MaxOrdersPerRun", "10001")]
    [InlineData("Enabled", "true")] // without a database
    public async Task InvalidSettings_StopTheHostFromStarting(string setting, string value)
    {
        await using var isolated = new IsolatedWebApplicationFactory();
        await using var factory = isolated.WithWebHostBuilder(builder => builder.UseSetting($"ReservationExpiry:{setting}", value));
        var error = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
        Assert.Contains($"ReservationExpiry:{setting}", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSettingsAreRead_FromTheSection()
    {
        await using var provider = Services("Production", ("ReservationExpiry:IntervalSeconds", "30"), ("ReservationExpiry:PageSize", "7"), ("ReservationExpiry:MaxOrdersPerRun", "70"), ("ConnectionStrings:Default", Unused));
        var options = provider.GetRequiredService<IOptions<ReservationExpiryOptions>>().Value;
        Assert.Equal((TimeSpan.FromSeconds(30), 7, 70), (options.Interval, options.Limits.PageSize, options.Limits.MaxOrdersPerRun));
    }

    internal static async Task<(HttpStatusCode, string)> ReadyAsync(HttpClient client, string path = "/health/ready")
    {
        using var response = await client.GetAsync(path);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static ServiceProvider Services(string environment, params (string Key, string? Value)[] settings)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment });
        Microsoft.Extensions.Configuration.MemoryConfigurationBuilderExtensions.AddInMemoryCollection(builder.Configuration,
            settings.Where(setting => setting.Value is not null).Select(setting => KeyValuePair.Create(setting.Key, setting.Value)));
        builder.Services.AddReservationExpiry();
        return builder.Services.BuildServiceProvider();
    }
}

/// <summary>
/// The customer host in the Production environment with the isolated MySQL and Redis: the worker starts with it, closes orders of its own accord, and
/// reports on <c>/health/ready</c>. The database is created and dropped here.
/// </summary>
public sealed class ReservationExpiryProductionHostTests : IAsyncLifetime
{
    private readonly string databaseName = $"dharma_it_expiry_{Guid.NewGuid():N}";
    private string connectionString = null!;
    private string redis = null!;

    public async Task InitializeAsync()
    {
        (connectionString, redis) = IsolatedTestInfrastructure.Resolve(databaseName);
        await using var db = Open();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = Open();
        await db.Database.EnsureDeletedAsync();
    }

    [Fact]
    public async Task TheWorker_ClosesAnOverdueOrder_AndTheHostIsReady_AlsoAfterARestart()
    {
        var first = await NewOrderAsync(DateTimeOffset.UtcNow.AddMinutes(-1));
        var future = await NewOrderAsync(DateTimeOffset.UtcNow.AddHours(2));
        await using (var host = new ProductionHost(connectionString, redis, enabled: null))
        {
            using var client = host.CreateClient();
            await WaitUntilClosedAsync(first);
            Assert.Equal((HttpStatusCode.OK, "Healthy"), await ReservationExpiryHostTests.ReadyAsync(client));
            Assert.DoesNotContain(host.Messages, message => message.Contains("disabled in Production", StringComparison.Ordinal));
        }
        await AssertClosedOnceAsync(first);

        var second = await NewOrderAsync(DateTimeOffset.UtcNow.AddMinutes(-1));
        await using (var host = new ProductionHost(connectionString, redis, enabled: null))
        {
            using var client = host.CreateClient();
            await WaitUntilClosedAsync(second);
        }
        await AssertClosedOnceAsync(first);
        await AssertClosedOnceAsync(second);
        await using var db = Open();
        Assert.Equal(OrderStatus.Pending, (await db.Orders.AsNoTracking().SingleAsync(row => row.Id == future)).Status);
    }

    [Fact]
    public async Task DisabledInProduction_TheHostWarns_AndIsDegraded_ButAlive()
    {
        var order = await NewOrderAsync(DateTimeOffset.UtcNow.AddMinutes(-1));
        await using var host = new ProductionHost(connectionString, redis, enabled: false);
        using var client = host.CreateClient();
        await host.Services.GetServices<IHostedService>().OfType<ReservationExpiryWorker>().Single().ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Contains(host.Messages, message => message.StartsWith("Warning: Reservation expiry is disabled in Production", StringComparison.Ordinal));
        // Degraded is not a failure: the answer stays 200, so no load balancer takes the host out.
        Assert.Equal((HttpStatusCode.OK, "Degraded"), await ReservationExpiryHostTests.ReadyAsync(client));
        Assert.Equal((HttpStatusCode.OK, "Healthy"), await ReservationExpiryHostTests.ReadyAsync(client, "/health/live"));
        var report = await host.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync();
        Assert.Equal((HealthStatus.Degraded, "Disabled in Production."), (report.Entries[ReservationExpiryRegistration.HealthCheckName].Status, report.Entries[ReservationExpiryRegistration.HealthCheckName].Description));
        await using var db = Open();
        Assert.Equal(OrderStatus.Pending, (await db.Orders.AsNoTracking().SingleAsync(row => row.Id == order)).Status);
    }

    // ---------------------------------------------------------------- helpers

    private DharmaDbContext Open() => new(new DbContextOptionsBuilder<DharmaDbContext>().UseMySql(connectionString, ServerVersion.Create(8, 4, 11, Pomelo.EntityFrameworkCore.MySql.Infrastructure.ServerType.MySql)).Options);

    private async Task WaitUntilClosedAsync(Guid order)
    {
        for (var watch = Stopwatch.StartNew(); watch.Elapsed < TimeSpan.FromSeconds(60); await Task.Delay(100))
        {
            await using var db = Open();
            if ((await db.Orders.AsNoTracking().SingleAsync(row => row.Id == order)).Status == OrderStatus.Cancelled) return;
        }
        throw new TimeoutException("The worker did not close the order.");
    }

    private async Task AssertClosedOnceAsync(Guid order)
    {
        await using var db = Open();
        var row = await db.Orders.AsNoTracking().SingleAsync(item => item.Id == order);
        Assert.Equal((OrderStatus.Cancelled, 2L), (row.Status, row.Version));
        Assert.Equal("system:expire", (await db.OrderActionRequests.AsNoTracking().SingleAsync(item => item.OrderId == order)).RequestKey);
        var released = await db.InventoryMovements.AsNoTracking().SingleAsync(item => item.OrderId == order && item.Type == InventoryMovementType.Released);
        Assert.Equal((InventoryActorType.System, "reservation_expired"), (released.ActorType, released.ReasonCode));
        Assert.Equal(0, (await db.InventoryItems.AsNoTracking().SingleAsync(item => item.ProductId == released.ProductId)).ReservedQuantity);
    }

    /// <summary>A pending order for two units of a product of its own, reserved as checkout will do in stage C.</summary>
    private async Task<Guid> NewOrderAsync(DateTimeOffset deadline)
    {
        await using var db = Open();
        var now = DateTimeOffset.UtcNow.AddHours(-1);
        var (customer, shop, category, product, order, line) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var phone = $"+91{customer.ToByteArray().Take(5).Aggregate(0L, (sum, part) => sum * 256 + part) % 10_000_000_000:D10}";
        db.IdentityUsers.Add(new IdentityUserRecord { Id = customer, PhoneNormalized = phone, PhoneLookupHash = phone, DisplayName = "Expiry", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.PoojaShops.Add(new PoojaShopRecord { Id = shop, OperatedBy = ShopOperatedBy.Dharma, Name = "Expiry shop", IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now });
        db.ProductCategories.Add(new ProductCategoryRecord { Id = category, Name = $"Expiry {category:N}", SortOrder = 1, IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now });
        await db.SaveChangesAsync();
        db.Products.Add(new ProductRecord
        {
            Id = product, PoojaShopId = shop, CategoryId = category, Name = "Diya", Sku = $"SKU-{product:N}", Price = 100m, Currency = "INR", IsActive = true, IsAvailable = true,
            ApprovalStatus = ProductApprovalStatus.Approved, CreatedAtUtc = now, UpdatedAtUtc = now
        });
        db.Orders.Add(new OrderRecord
        {
            Id = order, OrderNumber = $"OH-{order:N}"[..32], CustomerId = customer, ShopId = shop, Status = OrderStatus.Pending, Currency = "INR", Subtotal = 200m, TotalAmount = 200m,
            CreatedAtUtc = now, UpdatedAtUtc = now, Version = 1, ReservationExpiresAtUtc = deadline
        });
        await db.SaveChangesAsync();
        db.OrderItems.Add(new OrderItemRecord { Id = line, OrderId = order, ProductId = product, ProductNameSnapshot = "Diya", SkuSnapshot = "SKU", Quantity = 2, UnitPrice = 100m, LineTotal = 200m });
        db.OrderStatusHistory.Add(new OrderStatusHistoryRecord { Id = Guid.NewGuid(), OrderId = order, ToStatus = OrderStatus.Pending, Actor = "customer", CreatedAtUtc = now });
        await db.SaveChangesAsync();
        db.InventoryItems.Add(new InventoryItemRecord { ProductId = product, OnHandQuantity = 5, ReservedQuantity = 2, Unit = InventoryUnit.Piece, LastMovementNumber = 2, CreatedAtUtc = now, UpdatedAtUtc = now });
        db.InventoryReservations.Add(new InventoryReservationRecord { OrderItemId = line, OrderId = order, ProductId = product, Quantity = 2, CreatedAtUtc = now });
        db.InventoryMovements.AddRange(
            new InventoryMovementRecord
            {
                Id = Guid.NewGuid(), ProductId = product, ShopId = shop, MovementNumber = 1, Type = InventoryMovementType.OpeningStock, OnHandDelta = 5, OnHandAfter = 5,
                ActorType = InventoryActorType.System, RequestKey = "seed", RequestLine = 1, RequestFingerprint = "f", CorrelationId = "seed", OccurredAtUtc = now
            },
            new InventoryMovementRecord
            {
                Id = Guid.NewGuid(), ProductId = product, ShopId = shop, MovementNumber = 2, Type = InventoryMovementType.Reserved, OnHandBefore = 5, OnHandAfter = 5, ReservedDelta = 2, ReservedAfter = 2,
                ActorType = InventoryActorType.Customer, ActorUserId = customer, RequestKey = $"order:{order:N}:reserve", RequestLine = 1, RequestFingerprint = "f", CorrelationId = "seed", OccurredAtUtc = now,
                OrderId = order, OrderQuantity = 2
            });
        await db.SaveChangesAsync();
        return order;
    }

    private sealed class ProductionHost(string mySql, string redis, bool? enabled) : WebApplicationFactory<Program>, ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("ConnectionStrings:Default", mySql);
            builder.UseSetting("Redis:ConnectionString", redis);
            builder.UseSetting("Authentication:SigningKey", "isolated-expiry-tests-signing-key-0123456789");
            builder.UseSetting("Authentication:SigningKeyId", "isolated-expiry-tests");
            builder.UseSetting("ReservationExpiry:IntervalSeconds", "1");
            if (enabled is { } value) builder.UseSetting("ReservationExpiry:Enabled", value ? "true" : "false");
            builder.ConfigureLogging(logging => logging.AddProvider(this));
        }

        public ILogger CreateLogger(string categoryName) => new Logger(Messages);

        private sealed class Logger(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                messages.Enqueue($"{logLevel}: {formatter(state, exception)}");
        }
    }
}
