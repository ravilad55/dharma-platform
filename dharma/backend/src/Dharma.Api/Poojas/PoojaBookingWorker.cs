using Dharma.Booking.Application;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Dharma.Api.Poojas;

/// <summary>Settings of the worker of the bookings, section <c>PoojaBooking</c>. Checked when the host starts.</summary>
public sealed class PoojaBookingWorkerOptions
{
    public const string Section = "PoojaBooking";

    /// <summary>If not configured: on, except in Development and Test, like the other workers. It also runs while new bookings are switched off, because older ones still have deadlines.</summary>
    public bool WorkerEnabled { get; set; }
    public int IntervalSeconds { get; set; } = 30;
    public int MaxPerRun { get; set; } = 200;
}

/// <summary>When the worker of this process has last finished a run.</summary>
public sealed class PoojaBookingWorkerState
{
    private long last;

    public DateTimeOffset? LastAtUtc => Interlocked.Read(ref last) is > 0 and var ticks ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
    internal void Ran(DateTimeOffset at) => Interlocked.Exchange(ref last, at.UtcTicks);
}

/// <summary>Ends requests and moves that nobody has answered in time. It only handles the timing, and several instances need no coordination.</summary>
public sealed partial class PoojaBookingWorker(IServiceScopeFactory scopes, IOptions<PoojaBookingWorkerOptions> options, PoojaBookingWorkerState state, TimeProvider clock, ILogger<PoojaBookingWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.WorkerEnabled) return;
        state.Ran(clock.GetUtcNow());
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(options.Value.IntervalSeconds) * (1 + Random.Shared.NextDouble() / 10), clock, stoppingToken);
                await TryRunAsync(stoppingToken);
            }
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested) { }
    }

    /// <summary>An exception that leaves a background service would stop the whole API.</summary>
    private async Task TryRunAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var run = await scope.ServiceProvider.GetRequiredService<IBookingExpiry>().RunAsync(options.Value.MaxPerRun, stoppingToken);
            if (run.Failed == 0 || run.Ended > 0) state.Ran(clock.GetUtcNow());
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested) { LogRunFailed(logger, exception); }
    }

    [LoggerMessage(EventId = 3511, Level = LogLevel.Error, Message = "A run of the worker of the bookings failed. The next one follows as usual.")]
    private static partial void LogRunFailed(ILogger logger, Exception exception);
}

/// <summary>Never worse than degraded: a restart would not help, and a late answer is refused also without the worker. But the time of the Pandits stays held.</summary>
public sealed class PoojaBookingWorkerHealthCheck(IOptions<PoojaBookingWorkerOptions> options, PoojaBookingWorkerState state, PoojaBookingSwitch bookings, TimeProvider clock, IHostEnvironment environment) : IHealthCheck
{
    public const string Name = "pooja-bookings";
    private const int IntervalsWithoutRun = 10;

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!options.Value.WorkerEnabled) return Task.FromResult(bookings.IsOn && environment.IsProduction() ? HealthCheckResult.Degraded("Disabled in Production.") : HealthCheckResult.Healthy("Disabled."));
        var isLate = state.LastAtUtc is not { } last || clock.GetUtcNow() - last > TimeSpan.FromSeconds(options.Value.IntervalSeconds) * IntervalsWithoutRun;
        return Task.FromResult(isLate ? HealthCheckResult.Degraded("No successful run for a while.") : HealthCheckResult.Healthy());
    }
}

public static class PoojaBookingWorkerRegistration
{
    public static IServiceCollection AddPoojaBookingWorker(this IServiceCollection services)
    {
        services.AddOptions<PoojaBookingWorkerOptions>()
            .Configure<IHostEnvironment>((options, environment) => options.WorkerEnabled = !environment.IsDevelopment() && !environment.IsEnvironment("Test"))
            .BindConfiguration(PoojaBookingWorkerOptions.Section)
            .Validate(options => options.IntervalSeconds is >= 1 and <= 600, "PoojaBooking:IntervalSeconds must be from 1 to 600.")
            .Validate(options => options.MaxPerRun is >= 1 and <= 1000, "PoojaBooking:MaxPerRun must be from 1 to 1000.")
            .Validate<IConfiguration>((options, configuration) => !options.WorkerEnabled || !string.IsNullOrWhiteSpace(configuration.GetConnectionString("Default")), "PoojaBooking:WorkerEnabled needs ConnectionStrings:Default.")
            .ValidateOnStart();
        services.AddSingleton<PoojaBookingWorkerState>();
        services.AddHostedService<PoojaBookingWorker>();
        services.AddHealthChecks().AddCheck<PoojaBookingWorkerHealthCheck>(PoojaBookingWorkerHealthCheck.Name, HealthStatus.Degraded);
        return services;
    }
}
