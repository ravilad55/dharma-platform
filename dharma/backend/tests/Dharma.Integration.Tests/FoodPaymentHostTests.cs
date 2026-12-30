using System.Net;
using Dharma.Api.Payments;
using Dharma.Restaurant.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Options;

namespace Dharma.Integration.Tests;

/// <summary>Settings and health of the food payment worker in the customer host (doc 35 §5). What it does is tested on MySQL with the other payments.</summary>
public sealed class FoodPaymentHostTests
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
        if (configured is not null) settings["FoodPayments:WorkerEnabled"] = configured;
        Microsoft.Extensions.Configuration.MemoryConfigurationBuilderExtensions.AddInMemoryCollection(builder.Configuration, settings);
        builder.Services.AddFoodPayments();
        await using var provider = builder.Services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<FoodPaymentOptions>>().Value;
        Assert.Equal((enabled, 30, 100), (options.WorkerEnabled, options.IntervalSeconds, options.MaxOrdersPerRun));
    }

    [Fact]
    public async Task TheTestHost_HasTheWorkerDisabled_AndNoProvider()
    {
        await using var factory = new IsolatedWebApplicationFactory();
        using var client = factory.CreateClient();
        Assert.False(factory.Services.GetRequiredService<IOptions<FoodPaymentOptions>>().Value.WorkerEnabled);
        Assert.Single(factory.Services.GetServices<IHostedService>().OfType<FoodPaymentWorker>());
        Assert.Empty(factory.Services.GetServices<Dharma.SharedKernel.Abstractions.IPaymentGateway>());
        Assert.Equal((HttpStatusCode.OK, "Healthy"), await ReservationExpiryHostTests.ReadyAsync(client));
    }

    [Theory]
    [InlineData("IntervalSeconds", "0")]
    [InlineData("IntervalSeconds", "3601")]
    [InlineData("MaxOrdersPerRun", "0")]
    [InlineData("MaxOrdersPerRun", "1001")]
    [InlineData("WorkerEnabled", "true")] // without a database
    public async Task InvalidSettings_StopTheHostFromStarting(string setting, string value)
    {
        await using var isolated = new IsolatedWebApplicationFactory();
        await using var factory = isolated.WithWebHostBuilder(builder => builder.UseSetting($"FoodPayments:{setting}", value));
        var error = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
        Assert.Contains($"FoodPayments:{setting}", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Production", true, HealthStatus.Degraded)]
    [InlineData("Production", false, HealthStatus.Healthy)]
    [InlineData("Development", true, HealthStatus.Healthy)]
    public async Task WithoutTheWorker_OnlyAProductionThatTakesOrdersIsDegraded(string environment, bool takesOrders, HealthStatus expected) =>
        Assert.Equal(expected, await HealthAsync(new FoodPaymentOptions(), environment, takesOrders));

    [Fact]
    public async Task AWorkerThatHasNeverRun_IsDegraded() =>
        Assert.Equal(HealthStatus.Degraded, await HealthAsync(new FoodPaymentOptions { WorkerEnabled = true }, "Production", true));

    private static async Task<HealthStatus> HealthAsync(FoodPaymentOptions options, string environment, bool takesOrders) =>
        (await new FoodPaymentHealthCheck(Options.Create(options), new FoodPaymentWorkerState(), new FoodOrdering(takesOrders), TimeProvider.System, new HostingEnvironment { EnvironmentName = environment }).CheckHealthAsync(new HealthCheckContext())).Status;
}
