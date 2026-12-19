using System.Collections.Concurrent;
using System.Threading.Channels;
using Dharma.Api.Reservations;
using Dharma.Order.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Dharma.Integration.Tests;

/// <summary>
/// Phase 6 stage B, step B4 (28-stage-b-reservation-design.md §9): when the worker runs, what stops it, and what the health check says about it. The
/// clock is moved by the test and the expiry service is replaced; what the service does in MySQL is in ReservationExpiryMySqlTests.
/// </summary>
public sealed class ReservationExpiryWorkerTests
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan LongestPause = Interval * (1 + ReservationExpiryWorker.Jitter);

    // ---------------------------------------------------------------- timing

    [Fact]
    public async Task TheFirstRunComesAtOnce_AndEachFurtherOneAfterTheInterval_WithARandomPart()
    {
        await using var world = new World();
        await world.Worker.StartAsync(default);

        var first = await world.Clock.NextPauseAsync();
        Assert.InRange(first, TimeSpan.Zero, Interval * ReservationExpiryWorker.Jitter);
        Assert.Equal(0, world.Service.Runs);
        world.Clock.Advance(first);
        var pauses = new List<TimeSpan>();
        for (var run = 1; run <= 5; run++)
        {
            // The worker rests again only once the run is over.
            pauses.Add(await world.Clock.NextPauseAsync());
            Assert.Equal(run, world.Service.Runs);
            Assert.InRange(pauses[^1], Interval, LongestPause);
            world.Clock.Advance(pauses[^1]);
        }
        Assert.True(pauses.Distinct().Count() > 1, "The pauses are not random.");
        Assert.All(world.Service.Limits, limits => Assert.Equal(new ReservationExpiryLimits(100, 500), limits));
    }

    [Theory]
    [InlineData("Development", LogLevel.Information)]
    [InlineData("Test", LogLevel.Information)]
    [InlineData("Production", LogLevel.Warning)]
    public async Task ADisabledWorker_NeverRuns_AndWarnsInProduction(string environment, LogLevel level)
    {
        await using var world = new World(environment, enabled: false);
        await world.Worker.StartAsync(default);
        await world.Worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(30));
        world.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal((0, 0), (world.Service.Runs, world.Clock.Timers));
        Assert.Equal(level, Assert.Single(world.Log).Level);
        Assert.Contains("disabled", world.Log.Single().Message, StringComparison.Ordinal);
        Assert.Equal(environment == "Production" ? HealthStatus.Degraded : HealthStatus.Healthy, (await world.CheckAsync()).Status);
    }

    // ---------------------------------------------------------------- failures and shutdown

    [Fact]
    public async Task FailedRuns_DoNotEndTheWorker_AndTheNextOneWaitsForTheInterval()
    {
        await using var world = new World();
        world.Service.Next = [() => throw new InvalidOperationException("Not expected."), () => throw new OperationCanceledException("A timeout, not the shutdown."), () => Run(error: new IOException("No database."))];
        await world.Worker.StartAsync(default);
        world.Clock.Advance(await world.Clock.NextPauseAsync());
        for (var run = 1; run <= 3; run++)
        {
            var pause = await world.Clock.NextPauseAsync();
            Assert.Equal(run, world.Service.Runs);
            Assert.InRange(pause, Interval, LongestPause);
            Assert.Equal(run == 3 ? HealthStatus.Degraded : HealthStatus.Healthy, (await world.CheckAsync()).Status);
            world.Clock.Advance(pause);
        }
        await world.Clock.NextPauseAsync();
        Assert.Equal(4, world.Service.Runs);
        Assert.Equal(HealthStatus.Healthy, (await world.CheckAsync()).Status);
        Assert.False(world.Worker.ExecuteTask!.IsCompleted);
        Assert.Equal(2, world.Log.Count(entry => entry.Level == LogLevel.Error));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AShutdown_EndsTheWorkerQuietly(bool duringARun)
    {
        await using var world = new World();
        var running = new TaskCompletionSource();
        if (duringARun) world.Service.Waiting = running;
        await world.Worker.StartAsync(default);
        var pause = await world.Clock.NextPauseAsync();
        if (duringARun)
        {
            world.Clock.Advance(pause);
            await running.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
        await world.Worker.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(world.Worker.ExecuteTask!.IsCompletedSuccessfully);
        world.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(duringARun ? 1 : 0, world.Service.Runs);
        Assert.Equal(0, world.State.Read().FailedRuns);
        Assert.DoesNotContain(world.Log, entry => entry.Level >= LogLevel.Warning);
    }

    // ---------------------------------------------------------------- health

    [Fact]
    public async Task Health_WithoutACompletedRunForFiveIntervals_IsDegraded_UntilOneCompletes()
    {
        await using var world = new World();
        Assert.Contains("not started", (await world.CheckAsync(HealthStatus.Degraded)).Description!, StringComparison.Ordinal);
        world.State.Started();
        await world.AssertTurnsAsync(Interval * 5, "No completed run");
        world.State.Finished(Run());
        await world.CheckAsync(HealthStatus.Healthy);
        // A failed run is not a completed one.
        world.Clock.Advance(Interval * 4);
        world.State.Finished(Run(error: new IOException()));
        await world.AssertTurnsAsync(Interval, "No completed run");
        world.State.Finished(Run());
        await world.CheckAsync(HealthStatus.Healthy);
    }

    [Fact]
    public async Task Health_AfterThreeFailedRunsInARow_IsDegraded_UntilOneCompletes()
    {
        await using var world = new World();
        world.State.Started();
        world.State.Failed();
        world.State.Finished(Run(error: new IOException()));
        await world.CheckAsync(HealthStatus.Healthy);
        world.State.Finished(Run());
        world.State.Failed();
        world.State.Failed();
        await world.CheckAsync(HealthStatus.Healthy);
        world.State.Finished(Run(error: new IOException()));
        Assert.Contains("3 runs in a row", (await world.CheckAsync(HealthStatus.Degraded)).Description!, StringComparison.Ordinal);
        world.State.Finished(Run());
        await world.CheckAsync(HealthStatus.Healthy);
    }

    [Fact]
    public async Task Health_AfterTheSameOrderFailedFiveTimesInARow_IsDegraded_UntilItNoLongerFails()
    {
        await using var world = new World();
        world.State.Started();
        var (order, other) = (Guid.NewGuid(), Guid.NewGuid());
        for (var i = 0; i < 4; i++) world.State.Finished(Run([order, other]));
        // Closed, by whomever: counting starts again.
        world.State.Finished(Run([other]));
        Assert.Contains(other.ToString(), (await world.CheckAsync(HealthStatus.Degraded)).Description!, StringComparison.Ordinal);
        for (var i = 0; i < 4; i++) world.State.Finished(Run([order]));
        await world.CheckAsync(HealthStatus.Healthy);
        // Held by someone else: not tried, so neither a failure nor a success. A run that was not finished counts what it tried.
        world.State.Finished(Run(locked: [order]));
        await world.CheckAsync(HealthStatus.Healthy);
        world.State.Finished(Run([order], error: new IOException()));
        Assert.Contains(order.ToString(), (await world.CheckAsync(HealthStatus.Degraded)).Description!, StringComparison.Ordinal);
        world.State.Finished(Run());
        await world.CheckAsync(HealthStatus.Healthy);
    }

    [Fact]
    public async Task Health_WithAnOrderMoreThanFifteenMinutesOverdue_IsDegraded_UntilItIsClosed()
    {
        await using var world = new World();
        world.State.Started();
        world.State.Finished(Run(oldest: world.Clock.GetUtcNow() - ReservationExpiryHealthCheck.Overdue));
        await world.CheckAsync(HealthStatus.Healthy);
        world.Clock.Advance(TimeSpan.FromTicks(10));
        Assert.Contains("15 minutes overdue", (await world.CheckAsync(HealthStatus.Degraded)).Description!, StringComparison.Ordinal);
        world.State.Finished(Run());
        await world.CheckAsync(HealthStatus.Healthy);
    }

    // ---------------------------------------------------------------- helpers

    private static ReservationExpiryRun Run(Guid[]? failed = null, Guid[]? locked = null, DateTimeOffset? oldest = null, Exception? error = null) =>
        new("run", 0, 0, 0, locked ?? [], failed ?? [], oldest, error);

    /// <summary>The worker with the health state and check of one process.</summary>
    private sealed class World : IAsyncDisposable, ILogger<ReservationExpiryWorker>
    {
        private readonly ServiceProvider provider;
        private readonly ReservationExpiryHealthCheck check;

        public World(string environment = "Production", bool enabled = true)
        {
            var options = Options.Create(new ReservationExpiryOptions { Enabled = enabled });
            var env = new Env(environment);
            provider = new ServiceCollection().AddScoped<IReservationExpiryService>(_ => Service).BuildServiceProvider(validateScopes: true);
            State = new ReservationExpiryHealthState(Clock);
            check = new ReservationExpiryHealthCheck(options, State, Clock, env);
            Worker = new ReservationExpiryWorker(provider.GetRequiredService<IServiceScopeFactory>(), options, State, Clock, env, this);
        }

        public ManualClock Clock { get; } = new();
        public StubService Service { get; } = new();
        public ReservationExpiryHealthState State { get; }
        public ReservationExpiryWorker Worker { get; }
        public ConcurrentQueue<(LogLevel Level, string Message)> Log { get; } = new();

        public Task<HealthCheckResult> CheckAsync() => check.CheckHealthAsync(new HealthCheckContext());

        public async Task<HealthCheckResult> CheckAsync(HealthStatus expected)
        {
            var result = await CheckAsync();
            Assert.Equal(expected, result.Status);
            return result;
        }

        /// <summary>Healthy until just before <paramref name="after"/>, then degraded.</summary>
        public async Task AssertTurnsAsync(TimeSpan after, string problem)
        {
            Clock.Advance(after - TimeSpan.FromTicks(1));
            await CheckAsync(HealthStatus.Healthy);
            Clock.Advance(TimeSpan.FromTicks(1));
            Assert.Contains(problem, (await CheckAsync(HealthStatus.Degraded)).Description!, StringComparison.Ordinal);
        }

        public async ValueTask DisposeAsync()
        {
            await Worker.StopAsync(default);
            Worker.Dispose();
            await provider.DisposeAsync();
        }

        IDisposable? ILogger.BeginScope<TState>(TState state) => null;
        bool ILogger.IsEnabled(LogLevel logLevel) => true;
        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Log.Enqueue((logLevel, formatter(state, exception)));
    }

    private sealed class StubService : IReservationExpiryService
    {
        private int runs;
        public int Runs => runs;
        public Func<ReservationExpiryRun>[] Next { get; set; } = [];
        public ConcurrentQueue<ReservationExpiryLimits> Limits { get; } = new();
        /// <summary>If set, a run lasts until the shutdown.</summary>
        public TaskCompletionSource? Waiting { get; set; }

        public async Task<ReservationExpiryRun> RunAsync(ReservationExpiryLimits limits, CancellationToken cancellationToken = default)
        {
            var run = Interlocked.Increment(ref runs);
            Limits.Enqueue(limits);
            if (Waiting is { } waiting)
            {
                waiting.SetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            return run <= Next.Length ? Next[run - 1]() : Run();
        }
    }

    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "test";
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    /// <summary>Time passes only with <see cref="Advance"/>. The test learns of each pause from the timer that the worker sets for it.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private readonly object gate = new();
        private readonly List<ManualTimer> timers = [];
        private readonly Channel<TimeSpan> pauses = Channel.CreateUnbounded<TimeSpan>();
        private DateTimeOffset now = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

        public int Timers { get; private set; }

        public override DateTimeOffset GetUtcNow() { lock (gate) return now; }

        public Task<TimeSpan> NextPauseAsync() => pauses.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));

        public void Advance(TimeSpan by)
        {
            List<ManualTimer> due;
            lock (gate)
            {
                now += by;
                due = timers.Where(timer => timer.DueAt <= now).ToList();
                timers.RemoveAll(due.Contains);
            }
            foreach (var timer in due) timer.Fire();
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ManualTimer timer;
            lock (gate)
            {
                timer = new ManualTimer(this, now + dueTime, () => callback(state));
                timers.Add(timer);
                Timers++;
            }
            pauses.Writer.TryWrite(dueTime);
            return timer;
        }

        private sealed class ManualTimer(ManualClock clock, DateTimeOffset dueAt, Action fire) : ITimer
        {
            public DateTimeOffset DueAt => dueAt;
            public void Fire() => fire();
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() { lock (clock.gate) clock.timers.Remove(this); }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
