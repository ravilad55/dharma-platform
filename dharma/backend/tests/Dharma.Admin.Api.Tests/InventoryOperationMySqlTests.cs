using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;
using Dharma.Infrastructure.Auditing;
using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// What the MySQL tests of the inventory operations (inventory step 2, part 3B) share: the people, the state of a product and a client
/// whose commits and connections a test can disturb. Every test class gets its own database.
/// </summary>
public abstract class InventoryOperationMySqlTests(InventoryTransactionFixture fixture) : IClassFixture<InventoryTransactionFixture>
{
    private protected const string OpeningKey = "opening-1";
    private protected const string ReceiptKey = "receipt-1";
    private protected readonly InventoryTransactionFixture fixture = fixture;

    private protected Guid PartnerShop => fixture.Seeded.PartnerShopId;
    private protected static Guid DharmaShop => Guid.Parse(ShopMigrationKit.SeedShopId);
    private protected ProductAccess AsOwner => ProductAccess.ShopOwner(new AuditActor(fixture.Seeded.PartnerOwnerId, Guid.NewGuid(), "operation"), PartnerShop);
    private protected static ProductAccess AsAdmin => ProductAccess.Administrator(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "operation-admin"));

    private protected static string Json<T>(T answer) => JsonSerializer.Serialize(answer);

    // ---- Database helpers

    private protected async Task<Guid> AddProductAsync(Guid? shop = null)
    {
        await using var db = fixture.Database.CreateContext();
        var template = await db.Products.AsNoTracking().SingleAsync(product => product.Id == fixture.Seeded.PartnerProductId);
        var (id, now) = (Guid.NewGuid(), EntityVersion.Truncate(DateTimeOffset.UtcNow));
        db.Products.Add(new ProductRecord
        {
            Id = id, PoojaShopId = shop ?? PartnerShop, CategoryId = template.CategoryId, Name = "Inventory test", Price = 1, Currency = template.Currency,
            Sku = $"SKU-{id:N}", ApprovalStatus = template.ApprovalStatus, CreatedAtUtc = now, UpdatedAtUtc = now
        });
        await db.SaveChangesAsync();
        return id;
    }

    /// <summary>
    /// Item: on hand/reserved, unit, threshold and last movement, or "none" if not configured. Movements: number, type and change.
    /// Audits in the order they were written.
    /// </summary>
    private protected sealed record State(string Item, string Movements, string Audits);

    private protected async Task<State> StateAsync(Guid product)
    {
        await using var db = fixture.Database.CreateContext();
        var item = await db.InventoryItems.AsNoTracking().SingleOrDefaultAsync(row => row.ProductId == product);
        var movements = await db.InventoryMovements.AsNoTracking().Where(row => row.ProductId == product).OrderBy(row => row.MovementNumber).ToListAsync();
        var target = product.ToString();
        var audits = await db.AdminAuditEvents.AsNoTracking().Where(audit => audit.TargetId == target).OrderBy(audit => audit.OccurredAtUtc).ToListAsync();
        // Doc 28 §5.5: the balance is always the sum of the ledger.
        Assert.Equal((item?.OnHandQuantity ?? 0, item?.LastMovementNumber ?? 0), (movements.Sum(row => row.OnHandDelta), movements.Count));
        return new State(
            item is null ? "none" : $"{item.OnHandQuantity}/{item.ReservedQuantity} {item.Unit} {item.LowStockThreshold?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"} #{item.LastMovementNumber}",
            string.Join(',', movements.Select(row => $"{row.MovementNumber}:{row.Type}+{row.OnHandDelta}")),
            string.Join(',', audits.Select(audit => audit.Outcome == AdminAuditOutcome.Succeeded ? "Succeeded" : $"{audit.Outcome}:{audit.Reason}")));
    }

    private protected static string InsertItem(Guid product) =>
        "INSERT INTO `inventory_items` (`ProductId`, `OnHandQuantity`, `ReservedQuantity`, `Unit`, `LastMovementNumber`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
        $"VALUES ('{product}', 7, 0, 'Pack', 0, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6))";

    private protected static void Execute(MySqlConnection connection, MySqlTransaction? transaction, string sql)
    {
        using var command = new MySqlCommand(sql, connection, transaction);
        command.ExecuteNonQuery();
    }

    private protected async Task ExecuteAsync(string sql)
    {
        await using var connection = await fixture.Database.OpenAsync();
        Execute(connection, null, sql);
    }

    /// <summary>Waits until transactions of this database really wait for a lock, instead of guessing a delay.</summary>
    private protected async Task WaitForLockWaitAsync(int waiting = 1)
    {
        await using var connection = await fixture.Database.OpenAsync();
        for (var watch = Stopwatch.StartNew(); watch.Elapsed < TimeSpan.FromSeconds(30); await Task.Delay(20))
            if (int.Parse(await ShopMigrationKit.ScalarAsync(connection, "SELECT COUNT(DISTINCT `ENGINE_TRANSACTION_ID`) FROM performance_schema.data_locks WHERE `OBJECT_SCHEMA` = DATABASE() AND `LOCK_STATUS` = 'WAITING'"),
                System.Globalization.CultureInfo.InvariantCulture) >= waiting) return;
        throw new TimeoutException($"Fewer than {waiting} transactions waited for a lock.");
    }

    private protected static MySqlErrorCode? MySqlCodeOf(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
            if (current is MySqlException error) return error.ErrorCode;
        return null;
    }

    /// <summary>
    /// One client: the real service, runner, boundary, stores and audit trail, without an API. A test can act just before the inventory
    /// record is inserted and before the commit (each once), and after every commit.
    /// </summary>
    private protected sealed class Host : IAsyncDisposable, ILogger<InventoryTransactionRunner>
    {
        private readonly ServiceProvider provider;
        private int attempts;

        public Host(MigrationDatabase database)
        {
            // A pool of its own, so that a connection that a test has cut is never used by another.
            var connectionString = new MySqlConnectionStringBuilder(database.ConnectionString) { ApplicationName = Guid.NewGuid().ToString("N") }.ConnectionString;
            var version = ServerVersion.AutoDetect(connectionString);
            provider = new ServiceCollection()
                .AddSingleton(TimeProvider.System)
                .AddSingleton<ILogger<InventoryTransactionRunner>>(this)
                .AddDbContext<DharmaDbContext>(options => options.UseMySql(connectionString, version).AddInterceptors(new Statements(this), new Transactions(this), new Connections(this)))
                .AddScoped<ITransactionBoundary, EfTransactionBoundary>()
                .AddScoped<IInventoryStore, EfInventoryStore>()
                .AddScoped<IProductAdminStore, EfProductAdminStore>()
                .AddScoped<IAdminAuditTrail, EfAdminAuditTrail>()
                .AddScoped<InventoryTransactionRunner>()
                .AddScoped<IInventoryAdministrationService, InventoryAdministrationService>()
                .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        }

        public Func<Task>? BeforeInsert { get; set; }
        public Func<DbConnection, Task>? Committing { get; set; }
        public Action? Committed { get; set; }
        public bool ConnectionsFail { get; set; }
        public int Attempts => attempts;
        public ConcurrentQueue<Exception> Repeated { get; } = new();

        public async Task<OpeningStockDto> OpenAsync(ProductAccess access, Guid product, OpeningStockInput input, string key = OpeningKey)
        {
            await using var scope = provider.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IInventoryAdministrationService>().OpenStockAsync(access, product, input, key);
        }

        /// <summary>The answer as JSON, or the code and status of the refusal.</summary>
        public async Task<string> TryOpenAsync(ProductAccess access, Guid product, OpeningStockInput input, string key = OpeningKey)
        {
            try { return Json(await OpenAsync(access, product, input, key)); }
            catch (CatalogAdminException refusal) { return $"{refusal.Code} {refusal.Status}"; }
        }

        public async Task<StockChangeDto> ReceiveAsync(ProductAccess access, Guid product, StockReceiptInput input, string key = ReceiptKey)
        {
            await using var scope = provider.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IInventoryAdministrationService>().ReceiveStockAsync(access, product, input, key);
        }

        /// <summary>The answer as JSON, or the code and status of the refusal.</summary>
        public async Task<string> TryReceiveAsync(ProductAccess access, Guid product, StockReceiptInput input, string key = ReceiptKey)
        {
            try { return Json(await ReceiveAsync(access, product, input, key)); }
            catch (CatalogAdminException refusal) { return $"{refusal.Code} {refusal.Status}"; }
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
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (eventId.Id == 3101) Repeated.Enqueue(exception!);
        }

        private sealed class Statements(Host host) : DbCommandInterceptor
        {
            public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
            {
                if (host.BeforeInsert is { } act && command.CommandText.Contains("INSERT INTO `inventory_items`", StringComparison.Ordinal))
                {
                    host.BeforeInsert = null;
                    await act();
                }
                return result;
            }
        }

        private sealed class Transactions(Host host) : DbTransactionInterceptor
        {
            public override ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
            {
                // Denied and Failed records are written with MySQL's default level. Only inventory transactions count as attempts.
                if (result.IsolationLevel == System.Data.IsolationLevel.ReadCommitted) Interlocked.Increment(ref host.attempts);
                return ValueTask.FromResult(result);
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

        private sealed class Connections(Host host) : DbConnectionInterceptor
        {
            public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
                host.ConnectionsFail ? throw new IOException("The server cannot be reached.") : ValueTask.FromResult(result);
        }
    }
}
