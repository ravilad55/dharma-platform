using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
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

/// <summary>
/// One customer API process without HTTP: the checkout and cart services with the real stores, stock service, lock registry and transaction boundary, and
/// the places where a test can step in. The Redis lock is switched off, so that only the database decides between simultaneous requests.
/// </summary>
internal sealed class CheckoutHost : IAsyncDisposable, ILogger<OrderCheckoutService>, ILogger<CartService>, IDistributedLock
{
    private readonly ServiceProvider provider;
    private int redisHeld;
    private int commits;

    public CheckoutHost(MigrationDatabase database, DateTimeOffset now, string? connection = null)
    {
        Clock = new TestClock(now);
        // A pool of its own, so that a connection that a test has cut is never used by another.
        var connectionString = new MySqlConnectionStringBuilder(connection ?? database.ConnectionString) { ApplicationName = Guid.NewGuid().ToString("N"), DefaultCommandTimeout = 40 }.ConnectionString;
        var version = ServerVersion.AutoDetect(database.ConnectionString);
        provider = new ServiceCollection()
            .AddSingleton<TimeProvider>(Clock)
            .AddLogging()
            .AddSingleton<ILogger<OrderCheckoutService>>(this)
            .AddSingleton<ILogger<CartService>>(this)
            .AddSingleton<IDistributedLock>(this)
            .AddDbContext<DharmaDbContext>(options => options.UseMySql(connectionString, version).AddInterceptors(new Commands(this), new Transactions(this), new Connections(this)))
            .AddScoped<ITransactionBoundary, EfTransactionBoundary>()
            .AddScoped<TransactionLockRegistry>()
            .AddScoped<IOrderInventoryStore, EfOrderInventoryStore>()
            .AddScoped<IOrderInventory, OrderInventoryService>()
            .AddScoped<ICartStore, EfCartStore>()
            .AddScoped<ICartChangeStore, EfCartChangeStore>()
            .AddScoped<ICartService, CartService>()
            .AddScoped<IOrderCartRevalidationStore, EfCartStore>()
            .AddScoped<IOrderCartRevalidationService, OrderCartRevalidationService>()
            .AddScoped<IOrderCheckoutStore, EfOrderCheckoutStore>()
            .AddScoped<IOrderAddressSnapshotSource, EfOrderCheckoutStore>()
            .AddScoped<IOrderCheckoutService, OrderCheckoutService>()
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    /// <summary>What the API would pass as the id of the HTTP request.</summary>
    public const string CorrelationId = "checkout-request";

    public TestClock Clock { get; }
    /// <summary>Before every statement that EF reads an answer from, saves included. It may change the statement.</summary>
    public Func<DbCommand, Task>? Executing { get; set; }
    /// <summary>With all changes sent and all locks held. The argument counts the commits, from 1.</summary>
    public Func<DbConnection, int, Task>? Committing { get; set; }
    /// <summary>After the server has confirmed a commit. An exception stands for a lost confirmation.</summary>
    public Action<int>? Committed { get; set; }
    public bool ConnectionsFail { get; set; }
    public bool RedisRefuses { get; set; }
    public bool RedisReleaseFails { get; set; }
    public int RedisHeld => redisHeld;

    /// <summary>The context and isolation level of every transaction, one per attempt.</summary>
    public ConcurrentQueue<(Guid Context, IsolationLevel Isolation)> Attempts { get; } = new();
    public ConcurrentQueue<(string Sql, object?[] Values)> Statements { get; } = new();
    public ConcurrentQueue<LogEntry> Entries { get; } = new();
    public List<LogEntry> Logged(int id) => Entries.Where(entry => entry.Id == id).ToList();

    /// <summary>The client key of every lookup; the other parameter is the customer.</summary>
    public string[] KeysLookedUp => Statements.Where(statement => statement.Sql.Contains("FROM `order_idempotency_records`", StringComparison.Ordinal))
        .Select(statement => statement.Values.OfType<string>().Single(value => !Guid.TryParse(value, out _))).ToArray();

    public async Task<OrderCreatedDto> CreateAsync(Guid customer, Guid address, string key, CancellationToken cancellationToken = default)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IOrderCheckoutService>().CreateAsync(customer, new CreateOrderRequest(address), key, CorrelationId, cancellationToken);
    }

    public async Task<CartDto> CartAsync(Func<ICartService, Task<CartDto>> use)
    {
        await using var scope = provider.CreateAsyncScope();
        return await use(scope.ServiceProvider.GetRequiredService<ICartService>());
    }

    public Task<IAsyncDisposable?> TryAcquireAsync(string key, TimeSpan expiry, CancellationToken cancellationToken = default)
    {
        if (RedisRefuses) return Task.FromResult<IAsyncDisposable?>(null);
        Interlocked.Increment(ref redisHeld);
        return Task.FromResult<IAsyncDisposable?>(new Lease(this));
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

    private sealed class Lease(CheckoutHost host) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            Interlocked.Decrement(ref host.redisHeld);
            return host.RedisReleaseFails ? throw new IOException("Redis cannot be reached.") : ValueTask.CompletedTask;
        }
    }

    private sealed class Commands(CheckoutHost host) : DbCommandInterceptor
    {
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            host.Statements.Enqueue((command.CommandText, command.Parameters.Cast<DbParameter>().Select(parameter => parameter.Value is Guid id ? id.ToString() : parameter.Value).ToArray()));
            if (host.Executing is { } act) await act(command);
            return result;
        }
    }

    private sealed class Transactions(CheckoutHost host) : DbTransactionInterceptor
    {
        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            host.Attempts.Enqueue((eventData.Context!.ContextId.InstanceId, eventData.IsolationLevel));
            return ValueTask.FromResult(result);
        }

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            var number = Interlocked.Increment(ref host.commits);
            if (host.Committing is { } act) await act(transaction.Connection!, number);
            return result;
        }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            host.Committed?.Invoke(host.commits);
            return Task.CompletedTask;
        }
    }

    private sealed class Connections(CheckoutHost host) : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
            host.ConnectionsFail ? throw new IOException("The server cannot be reached.") : ValueTask.FromResult(result);
    }
}
