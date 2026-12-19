using Dharma.Order.Application;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Dharma.Api.Reservations;

/// <param name="StartedAtUtc">When the worker of this process began; null while it has not.</param>
/// <param name="CompletedAtUtc">The end of the last run that was finished.</param>
/// <param name="FailedRuns">Runs in a row that were not finished.</param>
/// <param name="FailingOrderId">The order that has failed most often in a row.</param>
/// <param name="OrderFailures">How often.</param>
/// <param name="OldestOverdueAtUtc">The earliest deadline that was still open after the last finished run.</param>
public sealed record ReservationExpiryHealth(DateTimeOffset? StartedAtUtc, DateTimeOffset? CompletedAtUtc, int FailedRuns, Guid? FailingOrderId, int OrderFailures, DateTimeOffset? OldestOverdueAtUtc);

/// <summary>What the worker of this process has achieved. One instance per host, written by the worker and read by the health check.</summary>
public sealed class ReservationExpiryHealthState(TimeProvider clock)
{
    private readonly object gate = new();
    private Dictionary<Guid, int> failures = [];
    private DateTimeOffset? startedAtUtc;
    private DateTimeOffset? completedAtUtc;
    private DateTimeOffset? oldestOverdueAtUtc;
    private int failedRuns;

    public void Started()
    {
        lock (gate) startedAtUtc = clock.GetUtcNow();
    }

    public void Finished(ReservationExpiryRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        lock (gate)
        {
            if (!run.Completed)
            {
                failedRuns++;
                foreach (var order in run.Failed) failures[order] = failures.GetValueOrDefault(order) + 1;
                return;
            }
            // Only what failed again goes on counting. An order that someone else held was not tried: its count stays. All others were closed, by
            // whomever, or are no longer to be closed.
            var next = new Dictionary<Guid, int>();
            foreach (var order in run.Failed) next[order] = failures.GetValueOrDefault(order) + 1;
            foreach (var order in run.Locked)
                if (failures.TryGetValue(order, out var count)) next[order] = count;
            failures = next;
            failedRuns = 0;
            completedAtUtc = clock.GetUtcNow();
            oldestOverdueAtUtc = run.OldestOverdueAtUtc;
        }
    }

    /// <summary>A run that gave no result at all.</summary>
    public void Failed()
    {
        lock (gate) failedRuns++;
    }

    public ReservationExpiryHealth Read()
    {
        lock (gate)
        {
            var worst = failures.Count == 0 ? default : failures.MaxBy(entry => entry.Value);
            return new ReservationExpiryHealth(startedAtUtc, completedAtUtc, failedRuns, failures.Count == 0 ? null : worst.Key, worst.Value, oldestOverdueAtUtc);
        }
    }
}

/// <summary>
/// Never worse than <see cref="HealthStatus.Degraded"/>: a late worker holds stock longer, but breaks no rule, because confirmation checks the
/// deadline itself (doc 28-B §9).
/// </summary>
public sealed class ReservationExpiryHealthCheck(IOptions<ReservationExpiryOptions> options, ReservationExpiryHealthState state, TimeProvider clock, IHostEnvironment environment) : IHealthCheck
{
    public const int IntervalsWithoutRun = 5;
    public const int FailedRunsInARow = 3;
    public const int OrderFailuresInARow = 5;
    public static readonly TimeSpan Overdue = TimeSpan.FromMinutes(15);

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!options.Value.Enabled)
            return Task.FromResult(environment.IsProduction() ? HealthCheckResult.Degraded("Disabled in Production.") : HealthCheckResult.Healthy("Disabled."));

        var now = clock.GetUtcNow();
        var health = state.Read();
        var problems = new List<string>();
        if ((health.CompletedAtUtc ?? health.StartedAtUtc) is not { } last)
            problems.Add("The worker has not started.");
        else if (now - last >= options.Value.Interval * IntervalsWithoutRun)
            problems.Add($"No completed run within {IntervalsWithoutRun} intervals.");
        if (health.FailedRuns >= FailedRunsInARow)
            problems.Add($"{health.FailedRuns} runs in a row have failed.");
        if (health.OrderFailures >= OrderFailuresInARow)
            problems.Add($"Order {health.FailingOrderId} has failed {health.OrderFailures} times in a row.");
        if (health.OldestOverdueAtUtc is { } oldest && now - oldest > Overdue)
            problems.Add($"An order is more than {Overdue.TotalMinutes:0} minutes overdue.");
        return Task.FromResult(problems.Count == 0 ? HealthCheckResult.Healthy() : HealthCheckResult.Degraded(string.Join(' ', problems)));
    }
}
