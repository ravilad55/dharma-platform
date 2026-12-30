using Dharma.Restaurant.Application;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Dharma.Api.Food;

/// <summary>Settings of the order worker, section <c>FoodOrders</c> (doc 38 §4). Checked when the host starts.</summary>
public sealed class FoodOrderWorkerOptions
{
    public const string Section = "FoodOrders";

    /// <summary>If not configured: on, except in Development and Test, like the worker of the payments.</summary>
    public bool WorkerEnabled { get; set; }
    public int IntervalSeconds { get; set; } = 15;
    public int MaxPerRun { get; set; } = 200;
}

/// <summary>When the worker of this process has last finished a run.</summary>
public sealed class FoodOrderWorkerState
{
    private long last;

    public DateTimeOffset? LastAtUtc => Interlocked.Read(ref last) is > 0 and var ticks ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
    internal void Ran(DateTimeOffset at) => Interlocked.Exchange(ref last, at.UtcTicks);
}

/// <summary>Ends orders that no outlet has accepted in time, then hands over notices. It only handles the timing, and several instances need no coordination.</summary>
public sealed partial class FoodOrderWorker(IServiceScopeFactory scopes, IOptions<FoodOrderWorkerOptions> options, FoodOrderWorkerState state, TimeProvider clock, ILogger<FoodOrderWorker> logger) : BackgroundService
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
                await TryAsync(async services =>
                {
                    var run = await services.GetRequiredService<IFoodOrderExpiry>().RunAsync(options.Value.MaxPerRun, stoppingToken);
                    if (run.Failed == 0 || run.Ended > 0) state.Ran(clock.GetUtcNow());
                }, stoppingToken);
                // On its own: orders end in time also if no notice can be sent.
                await TryAsync(services => services.GetRequiredService<IFoodNoticeDispatcher>().RunAsync(options.Value.MaxPerRun, stoppingToken), stoppingToken);
            }
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested) { }
    }

    /// <summary>An exception that leaves a background service would stop the whole API.</summary>
    private async Task TryAsync(Func<IServiceProvider, Task> work, CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await work(scope.ServiceProvider);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested) { LogRunFailed(logger, exception); }
    }

    [LoggerMessage(EventId = 3351, Level = LogLevel.Error, Message = "A run of the food order worker failed. The next one follows as usual.")]
    private static partial void LogRunFailed(ILogger logger, Exception exception);
}

/// <summary>Never worse than degraded: a restart would not help, and a late acceptance is refused also without the worker.</summary>
public sealed class FoodOrderWorkerHealthCheck(IOptions<FoodOrderWorkerOptions> options, FoodOrderWorkerState state, FoodOrdering ordering, TimeProvider clock, IHostEnvironment environment) : IHealthCheck
{
    public const string Name = "food-orders";
    private const int IntervalsWithoutRun = 10;

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!options.Value.WorkerEnabled) return Task.FromResult(ordering.IsEnabled && environment.IsProduction() ? HealthCheckResult.Degraded("Disabled in Production.") : HealthCheckResult.Healthy("Disabled."));
        var isLate = state.LastAtUtc is not { } last || clock.GetUtcNow() - last > TimeSpan.FromSeconds(options.Value.IntervalSeconds) * IntervalsWithoutRun;
        return Task.FromResult(isLate ? HealthCheckResult.Degraded("No successful run for a while.") : HealthCheckResult.Healthy());
    }
}

public static class FoodOrderWorkerRegistration
{
    public static IServiceCollection AddFoodOrderWorker(this IServiceCollection services)
    {
        services.AddOptions<FoodOrderWorkerOptions>()
            .Configure<IHostEnvironment>((options, environment) => options.WorkerEnabled = !environment.IsDevelopment() && !environment.IsEnvironment("Test"))
            .BindConfiguration(FoodOrderWorkerOptions.Section)
            .Validate(options => options.IntervalSeconds is >= 1 and <= 600, "FoodOrders:IntervalSeconds must be from 1 to 600.")
            .Validate(options => options.MaxPerRun is >= 1 and <= 1000, "FoodOrders:MaxPerRun must be from 1 to 1000.")
            .Validate<IConfiguration>((options, configuration) => !options.WorkerEnabled || !string.IsNullOrWhiteSpace(configuration.GetConnectionString("Default")), "FoodOrders:WorkerEnabled needs ConnectionStrings:Default.")
            .ValidateOnStart();
        services.AddSingleton<FoodOrderWorkerState>();
        services.AddHostedService<FoodOrderWorker>();
        services.AddHealthChecks().AddCheck<FoodOrderWorkerHealthCheck>(FoodOrderWorkerHealthCheck.Name, HealthStatus.Degraded);
        return services;
    }
}
