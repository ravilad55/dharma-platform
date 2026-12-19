using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using Dharma.Infrastructure.Persistence;
using Dharma.Order.Application;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace Dharma.Admin.Api.Tests;

internal sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

internal sealed record LogEntry(LogLevel Level, int Id, string Message, Exception? Exception);

/// <summary>One worker process: the expiry service with the real stores, and the places where a test can step in.</summary>
internal sealed class ExpiryHost : IAsyncDisposable, ILogger<ReservationExpiryService>
{
    private readonly ServiceProvider provider;

    public ExpiryHost(MigrationDatabase database, DateTimeOffset now, string? connection = null)
    {
        Clock = new TestClock(now);
        // A pool of its own, so that a connection that a test has cut is never used by another.
        var connectionString = new MySqlConnectionStringBuilder(connection ?? database.ConnectionString) { ApplicationName = Guid.NewGuid().ToString("N") }.ConnectionString;
        var version = ServerVersion.AutoDetect(connectionString);
        provider = new ServiceCollection()
            .AddSingleton<TimeProvider>(Clock)
            .AddLogging()
            .AddSingleton<ILogger<ReservationExpiryService>>(this)
            .AddDbContext<DharmaDbContext>(options => options.UseMySql(connectionString, version).AddInterceptors(new StatementLog(this), new Transactions(this), new Connections(this)))
            .AddScoped<ITransactionBoundary, EfTransactionBoundary>()
            .AddScoped<TransactionLockRegistry>()
            .AddScoped<IOrderActionStore, EfOrderActionStore>()
            .AddScoped<IOrderInventoryStore, EfOrderInventoryStore>()
            .AddScoped<IOrderInventory, OrderInventoryService>()
            .AddScoped<IReservationExpiryStore, EfReservationExpiryStore>()
            .AddScoped<IReservationExpiryService, ReservationExpiryService>()
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    public TestClock Clock { get; }
    /// <summary>Once, before the next transaction: after the list was read, before the first lock.</summary>
    public Func<Task>? Starting { get; set; }
    /// <summary>Once, with all changes sent and all locks held.</summary>
    public Func<DbConnection, Task>? Committing { get; set; }
    /// <summary>After every commit.</summary>
    public Action? Committed { get; set; }
    public bool ConnectionsFail { get; set; }
    public List<string> Statements { get; } = [];
    public List<Guid> LockedProducts { get; } = [];
    public ConcurrentQueue<LogEntry> Entries { get; } = new();
    public List<LogEntry> Logged(int id) => Entries.Where(entry => entry.Id == id).ToList();

    public async Task<ReservationExpiryRun> RunAsync(ReservationExpiryLimits? limits = null, CancellationToken cancellationToken = default)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IReservationExpiryService>().RunAsync(limits ?? new ReservationExpiryLimits(100, 500), cancellationToken);
    }

    public async Task WaitForLogAsync(int id)
    {
        for (var watch = Stopwatch.StartNew(); Logged(id).Count == 0; await Task.Delay(20))
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"Event {id} was never logged.");
    }

    public async ValueTask DisposeAsync()
    {
        ConnectionsFail = false;
        await using (var scope = provider.CreateAsyncScope())
            await MySqlConnection.ClearPoolAsync((MySqlConnection)scope.ServiceProvider.GetRequiredService<DharmaDbContext>().Database.GetDbConnection());
        await provider.DisposeAsync();
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Enqueue(new LogEntry(logLevel, eventId.Id, formatter(state, exception), exception));

    private sealed class StatementLog(ExpiryHost host) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            host.Statements.Add(command.CommandText);
            if (command.CommandText.Contains("FROM `inventory_items`", StringComparison.Ordinal) && command.CommandText.Contains("FOR UPDATE", StringComparison.Ordinal))
                host.LockedProducts.Add(Guid.Parse(command.Parameters[0].Value!.ToString()!));
            return ValueTask.FromResult(result);
        }
    }

    private sealed class Transactions(ExpiryHost host) : DbTransactionInterceptor
    {
        public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            if (host.Starting is { } act)
            {
                host.Starting = null;
                await act();
            }
            return result;
        }

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (host.Committing is { } act)
            {
                host.Committing = null;
                await act(transaction.Connection!);
            }
            return result;
        }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            host.Committed?.Invoke();
            return Task.CompletedTask;
        }
    }

    private sealed class Connections(ExpiryHost host) : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
            host.ConnectionsFail ? throw new IOException("The server cannot be reached.") : ValueTask.FromResult(result);
    }
}
