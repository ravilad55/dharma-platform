using Dharma.Restaurant.Application;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Dharma.Api.Payments;

/// <summary>Settings of the payment worker, section <c>FoodPayments</c> (doc 35 §5). Checked when the host starts.</summary>
public sealed class FoodPaymentOptions
{
    public const string Section = "FoodPayments";

    /// <summary>If not configured: on, except in Development and Test, like the expiry of reservations.</summary>
    public bool WorkerEnabled { get; set; }
    public int IntervalSeconds { get; set; } = 30;
    public int MaxOrdersPerRun { get; set; } = 100;
}

/// <summary>When the worker of this process has last finished a run.</summary>
public sealed class FoodPaymentWorkerState
{
    private long last;

    public DateTimeOffset? LastAtUtc => Interlocked.Read(ref last) is > 0 and var ticks ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
    internal void Ran(DateTimeOffset at) => Interlocked.Exchange(ref last, at.UtcTicks);
}

/// <summary>
/// Asks the provider about open payments and ends orders that were not paid in time. It only handles the timing: everything is decided in
/// <see cref="IFoodPaymentService"/>. Several instances need no coordination, because each order is locked.
/// </summary>
public sealed partial class FoodPaymentWorker(IServiceScopeFactory scopes, IOptions<FoodPaymentOptions> options, FoodPaymentWorkerState state, TimeProvider clock, ILogger<FoodPaymentWorker> logger) : BackgroundService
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
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var run = await scope.ServiceProvider.GetRequiredService<IFoodPaymentService>().RunDueAsync(options.Value.MaxOrdersPerRun, stoppingToken);
                    if (run.Handled == 0 || run.Failed < run.Handled) state.Ran(clock.GetUtcNow());
                }
                // An exception that leaves a background service would stop the whole API.
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested) { LogRunFailed(logger, exception); }
            }
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested) { }
    }

    [LoggerMessage(EventId = 3331, Level = LogLevel.Error, Message = "A run of the food payment worker failed. The next one follows as usual.")]
    private static partial void LogRunFailed(ILogger logger, Exception exception);
}

/// <summary>Never worse than degraded: a restart would not help, and an order that is not looked at is never treated as paid.</summary>
public sealed class FoodPaymentHealthCheck(IOptions<FoodPaymentOptions> options, FoodPaymentWorkerState state, FoodOrdering ordering, TimeProvider clock, IHostEnvironment environment) : IHealthCheck
{
    public const string Name = "food-payments";
    private const int IntervalsWithoutRun = 10;

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!options.Value.WorkerEnabled) return Task.FromResult(ordering.IsEnabled && environment.IsProduction() ? HealthCheckResult.Degraded("Disabled in Production.") : HealthCheckResult.Healthy("Disabled."));
        var isLate = state.LastAtUtc is not { } last || clock.GetUtcNow() - last > TimeSpan.FromSeconds(options.Value.IntervalSeconds) * IntervalsWithoutRun;
        return Task.FromResult(isLate ? HealthCheckResult.Degraded("No successful run for a while.") : HealthCheckResult.Healthy());
    }
}

public static class FoodPaymentRegistration
{
    public static IServiceCollection AddFoodPayments(this IServiceCollection services)
    {
        services.AddOptions<FoodPaymentOptions>()
            .Configure<IHostEnvironment>((options, environment) => options.WorkerEnabled = !environment.IsDevelopment() && !environment.IsEnvironment("Test"))
            .BindConfiguration(FoodPaymentOptions.Section)
            .Validate(options => options.IntervalSeconds is >= 1 and <= 3600, "FoodPayments:IntervalSeconds must be from 1 to 3600.")
            .Validate(options => options.MaxOrdersPerRun is >= 1 and <= 1000, "FoodPayments:MaxOrdersPerRun must be from 1 to 1000.")
            .Validate<IConfiguration>((options, configuration) => !options.WorkerEnabled || !string.IsNullOrWhiteSpace(configuration.GetConnectionString("Default")), "FoodPayments:WorkerEnabled needs ConnectionStrings:Default.")
            .ValidateOnStart();
        services.AddSingleton<FoodPaymentWorkerState>();
        services.AddHostedService<FoodPaymentWorker>();
        services.AddHealthChecks().AddCheck<FoodPaymentHealthCheck>(FoodPaymentHealthCheck.Name, HealthStatus.Degraded);
        return services;
    }
}
