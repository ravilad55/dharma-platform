using Dharma.Order.Application;
using Microsoft.Extensions.Options;

namespace Dharma.Api.Reservations;

/// <summary>
/// Runs <see cref="IReservationExpiryService"/> again and again (doc 28-B §9). It only handles the timing: what is closed, and how, is decided there.
/// Every instance of the customer API has one; they need no coordination.
/// </summary>
public sealed partial class ReservationExpiryWorker(
    IServiceScopeFactory scopes,
    IOptions<ReservationExpiryOptions> options,
    ReservationExpiryHealthState health,
    TimeProvider clock,
    IHostEnvironment environment,
    ILogger<ReservationExpiryWorker> logger) : BackgroundService
{
    /// <summary>The largest random addition, as a part of the interval.</summary>
    public const double Jitter = 0.1;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            if (environment.IsProduction()) LogDisabledInProduction(logger);
            else LogDisabled(logger, environment.EnvironmentName);
            return;
        }

        LogStarted(logger, settings.IntervalSeconds, settings.PageSize, settings.MaxOrdersPerRun);
        health.Started();
        try
        {
            // After a restart the first run follows almost at once; only the random part is waited for.
            for (var pause = RandomPart(settings.Interval); ; pause = settings.Interval + RandomPart(settings.Interval))
            {
                await Task.Delay(pause, clock, stoppingToken);
                await RunAsync(settings.Limits, stoppingToken);
            }
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            // The host is shutting down. The service has ended the order it was working on, with a commit or a rollback.
        }
    }

    /// <summary>Nothing but the shutdown may leave this method: an exception that ends a background service would stop the whole API.</summary>
    private async Task RunAsync(ReservationExpiryLimits limits, CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            health.Finished(await scope.ServiceProvider.GetRequiredService<IReservationExpiryService>().RunAsync(limits, stoppingToken));
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            health.Failed();
            LogRunFailed(logger, exception);
        }
    }

    private static TimeSpan RandomPart(TimeSpan interval) => interval * (Jitter * Random.Shared.NextDouble());

    [LoggerMessage(EventId = 3221, Level = LogLevel.Information, Message = "Reservation expiry runs every {IntervalSeconds} seconds, {PageSize} orders per page, at most {MaxOrdersPerRun} per query and run.")]
    private static partial void LogStarted(ILogger logger, int intervalSeconds, int pageSize, int maxOrdersPerRun);

    [LoggerMessage(EventId = 3222, Level = LogLevel.Warning, Message = "Reservation expiry is disabled in Production (ReservationExpiry:Enabled). Orders that are not confirmed in time keep their stock reserved, unless another instance closes them.")]
    private static partial void LogDisabledInProduction(ILogger logger);

    [LoggerMessage(EventId = 3223, Level = LogLevel.Information, Message = "Reservation expiry is disabled in {Environment}.")]
    private static partial void LogDisabled(ILogger logger, string environment);

    [LoggerMessage(EventId = 3224, Level = LogLevel.Error, Message = "A run of the reservation expiry failed unexpectedly. The next one follows as usual.")]
    private static partial void LogRunFailed(ILogger logger, Exception exception);
}
