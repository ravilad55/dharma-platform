using System.Net;
using Dharma.Api.Poojas;
using Dharma.Booking.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Options;

namespace Dharma.Integration.Tests;

/// <summary>Switch, settings and health of the bookings in the customer host. What they do is tested on MySQL (PoojaBookingStepsMySqlTests).</summary>
public sealed class PoojaBookingHostTests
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
        if (configured is not null) settings["PoojaBooking:WorkerEnabled"] = configured;
        Microsoft.Extensions.Configuration.MemoryConfigurationBuilderExtensions.AddInMemoryCollection(builder.Configuration, settings);
        builder.Services.AddPoojaBookingWorker();
        await using var provider = builder.Services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<PoojaBookingWorkerOptions>>().Value;
        Assert.Equal((enabled, 30, 200), (options.WorkerEnabled, options.IntervalSeconds, options.MaxPerRun));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("1", false)]
    [InlineData("yes", false)]
    [InlineData("false", false)]
    [InlineData("true", true)]
    public async Task BookingsAreOff_UnlessTheSettingIsTrue(string? setting, bool isOn)
    {
        await using var isolated = new IsolatedWebApplicationFactory();
        await using var factory = isolated.WithWebHostBuilder(builder => builder.UseSetting("PoojaBooking:Enabled", setting));
        using var client = factory.CreateClient();
        Assert.Equal(isOn, factory.Services.GetRequiredService<PoojaBookingSwitch>().IsOn);
        Assert.Single(factory.Services.GetServices<IHostedService>().OfType<PoojaBookingWorker>());
        Assert.Equal((HttpStatusCode.OK, "Healthy"), await ReservationExpiryHostTests.ReadyAsync(client));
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
        await using var factory = isolated.WithWebHostBuilder(builder => builder.UseSetting($"PoojaBooking:{setting}", value));
        Assert.Contains($"PoojaBooking:{setting}", Assert.Throws<OptionsValidationException>(() => factory.CreateClient()).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Production", true, false, HealthStatus.Degraded)]
    [InlineData("Production", false, false, HealthStatus.Healthy)]
    [InlineData("Development", true, false, HealthStatus.Healthy)]
    [InlineData("Production", true, true, HealthStatus.Degraded)] // it has never run
    public async Task AProductionThatTakesBookingsNeedsTheWorker(string environment, bool takesBookings, bool worker, HealthStatus expected) =>
        Assert.Equal(expected, (await new PoojaBookingWorkerHealthCheck(Options.Create(new PoojaBookingWorkerOptions { WorkerEnabled = worker }), new PoojaBookingWorkerState(), new PoojaBookingSwitch(takesBookings), TimeProvider.System,
            new HostingEnvironment { EnvironmentName = environment }).CheckHealthAsync(new HealthCheckContext())).Status);
}
