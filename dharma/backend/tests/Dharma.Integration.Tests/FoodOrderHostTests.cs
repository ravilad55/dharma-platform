using System.Net;
using Dharma.Api.Food;
using Dharma.Restaurant.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Options;

namespace Dharma.Integration.Tests;

/// <summary>Settings and health of the food order worker in the customer host, and the time to accept (doc 38 §4). What it does is tested on MySQL (FoodPartnerOrderMySqlTests).</summary>
public sealed class FoodOrderHostTests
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
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment });
        var settings = new Dictionary<string, string?> { ["ConnectionStrings:Default"] = Unused };
        if (configured is not null) settings["FoodOrders:WorkerEnabled"] = configured;
        Microsoft.Extensions.Configuration.MemoryConfigurationBuilderExtensions.AddInMemoryCollection(builder.Configuration, settings);
        builder.Services.AddFoodOrderWorker();
        await using var provider = builder.Services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<FoodOrderWorkerOptions>>().Value;
        Assert.Equal((enabled, 15, 200), (options.WorkerEnabled, options.IntervalSeconds, options.MaxPerRun));
    }

    [Fact]
    public async Task TheTestHost_HasTheWorkerDisabled_AndNoChannelForNotices()
    {
        await using var factory = new IsolatedWebApplicationFactory();
        using var client = factory.CreateClient();
        Assert.False(factory.Services.GetRequiredService<IOptions<FoodOrderWorkerOptions>>().Value.WorkerEnabled);
        Assert.Single(factory.Services.GetServices<IHostedService>().OfType<FoodOrderWorker>());
        Assert.Empty(factory.Services.GetServices<IFoodNoticeChannel>());
        Assert.Equal((HttpStatusCode.OK, "Healthy"), await ReservationExpiryHostTests.ReadyAsync(client));
    }

    [Theory]
    [InlineData(null, 10)]
    [InlineData("1", 1)]
    [InlineData("120", 120)]
    public async Task AnOutletHasTenMinutesToAccept_UnlessConfigured(string? minutes, int expected)
    {
        await using var isolated = new IsolatedWebApplicationFactory();
        await using var factory = isolated.WithWebHostBuilder(builder => builder.UseSetting("FoodOrdering:AcceptanceMinutes", minutes));
        Assert.Equal(TimeSpan.FromMinutes(expected), factory.Services.GetRequiredService<FoodOrdering>().AcceptanceTime);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("121")]
    [InlineData("-5")]
    public async Task ATimeToAcceptThatMakesNoSense_StopsTheHost(string minutes)
    {
        await using var isolated = new IsolatedWebApplicationFactory();
        await using var factory = isolated.WithWebHostBuilder(builder => builder.UseSetting("FoodOrdering:AcceptanceMinutes", minutes));
        Assert.Contains("FoodOrdering:AcceptanceMinutes", Assert.Throws<InvalidOperationException>(() => factory.CreateClient()).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("IntervalSeconds", "0")]
    [InlineData("IntervalSeconds", "601")]
    [InlineData("MaxPerRun", "0")]
    [InlineData("MaxPerRun", "1001")]
    [InlineData("WorkerEnabled", "true")] // without a database
    public async Task InvalidSettings_StopTheHostFromStarting(string setting, string value)
    {
        await using var isolated = new IsolatedWebApplicationFactory();
        await using var factory = isolated.WithWebHostBuilder(builder => builder.UseSetting($"FoodOrders:{setting}", value));
        var error = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
        Assert.Contains($"FoodOrders:{setting}", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Production", true, HealthStatus.Degraded)]
    [InlineData("Production", false, HealthStatus.Healthy)]
    [InlineData("Development", true, HealthStatus.Healthy)]
    public async Task WithoutTheWorker_OnlyAProductionThatTakesOrdersIsDegraded(string environment, bool takesOrders, HealthStatus expected) =>
        Assert.Equal(expected, await HealthAsync(new FoodOrderWorkerOptions(), environment, takesOrders));

    [Fact]
    public async Task AWorkerThatHasNeverRun_IsDegraded() =>
        Assert.Equal(HealthStatus.Degraded, await HealthAsync(new FoodOrderWorkerOptions { WorkerEnabled = true }, "Production", true));

    private static async Task<HealthStatus> HealthAsync(FoodOrderWorkerOptions options, string environment, bool takesOrders) =>
        (await new FoodOrderWorkerHealthCheck(Options.Create(options), new FoodOrderWorkerState(), new FoodOrdering(takesOrders), TimeProvider.System, new HostingEnvironment { EnvironmentName = environment }).CheckHealthAsync(new HealthCheckContext())).Status;
}
