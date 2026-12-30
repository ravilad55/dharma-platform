using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using Dharma.Infrastructure.Auditing;
using Dharma.Infrastructure.Media;
using Dharma.Infrastructure.Persistence;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;
using Dharma.Tests.Food;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace Dharma.Admin.Api.Tests;

/// <summary>One migrated dharma_it_food_* database on the isolated test server (port 3307) for a test class. Dropped at the end.</summary>
public sealed class FoodFixture : IAsyncLifetime
{
    internal MigrationDatabase Database { get; } = MigrationDatabase.CreateNew("food");

    public Task InitializeAsync() => Database.MigrateToAsync(null);

    public async Task DisposeAsync() => await Database.DisposeAsync();
}

/// <summary>The time of the system until a test sets it.</summary>
internal sealed class FoodClock : TimeProvider
{
    public DateTimeOffset? Now { get; set; }

    public override DateTimeOffset GetUtcNow() => Now ?? DateTimeOffset.UtcNow;
}

/// <summary>
/// The real food services, stores, transaction boundary and audit trail on MySQL, without any API. Every call gets a scope of its own, as a
/// request does.
/// </summary>
internal sealed class FoodHost : IAsyncDisposable
{
    private static int phones;
    private readonly ServiceProvider provider;
    private readonly MigrationDatabase database;

    private FoodHost(MigrationDatabase database, Guid administrator)
    {
        this.database = database;
        Admin = ActorOf(administrator);
        var connectionString = new MySqlConnectionStringBuilder(database.ConnectionString) { ApplicationName = Guid.NewGuid().ToString("N") }.ConnectionString;
        var version = ServerVersion.AutoDetect(connectionString);
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(Clock);
        services.AddSingleton<ILogger<EfFoodTransactions>>(Log);
        services.AddDbContext<DharmaDbContext>(options => options.UseMySql(connectionString, version).AddInterceptors(new Statements(this), new Commits(this)));
        services.AddScoped<ITransactionBoundary, EfTransactionBoundary>();
        services.AddScoped<IAdminAuditTrail, EfAdminAuditTrail>();
        services.AddScoped<PartnerLockOrder>();
        services.AddScoped<IPartnerMembers, EfPartnerMembers>();
        services.AddScoped<IFoodStore, EfFoodStore>();
        services.AddScoped<IFoodTransactions, EfFoodTransactions>();
        services.AddScoped<IFoodBusinessService, FoodBusinessService>();
        services.AddScoped<IFoodMemberService, FoodMemberService>();
        services.AddScoped<IFoodOutletService, FoodOutletService>();
        services.AddScoped<IFoodPartnerService, FoodPartnerService>();
        services.AddScoped<IFoodMenuStore, EfFoodMenuStore>();
        services.AddScoped<IFoodMenuReader, EfFoodMenuReader>();
        services.AddScoped<IFoodMenuService, FoodMenuService>();
        services.AddSingleton<IFoodImageProcessor, FoodImageProcessor>();
        services.AddSingleton<IFoodImageStorage>(Images);
        // Orders for partners, their time limit and their notices (doc 38).
        services.AddLogging();
        services.AddScoped<IFoodOrderStore, EfFoodOrderStore>();
        services.AddScoped<IFoodPartnerOrderStore, EfFoodPartnerOrderStore>();
        services.AddScoped<IFoodPartnerOrderService, FoodPartnerOrderService>();
        services.AddScoped<IFoodOutletReader, EfFoodCatalogueReader>();
        services.AddScoped<IFoodCartStore, EfFoodCartStore>();
        services.AddScoped<IFoodQuoteStore, EfFoodQuoteStore>();
        services.AddScoped<IFoodCustomerReader, EfFoodCustomerReader>();
        services.AddScoped<IFoodCartTransactions, EfFoodCartTransactions>();
        services.AddSingleton<IFoodPaymentLog, FoodPaymentLog>();
        services.AddScoped<IFoodOrderExpiry, FoodOrderExpiry>();
        provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    public static async Task<FoodHost> CreateAsync(FoodFixture fixture) => new(fixture.Database, await AddUserAsync(fixture.Database));

    public AuditActor Admin { get; }
    public FoodCaller AsAdmin => new(Admin, IsAdministrator: true);
    public FoodClock Clock { get; } = new();
    public EventLog Log { get; } = new();
    public TempDirectoryFoodImageStorage Images { get; } = new();
    public ConcurrentQueue<string> Sql { get; } = new();
    /// <summary>Called before every statement; may wait or throw.</summary>
    public Action<string>? Executing { get; set; }
    /// <summary>Called before a READ COMMITTED transaction commits.</summary>
    public Action<DbConnection>? Committing { get; set; }
    public IServiceProvider Services => provider;

    public Task<T> Business<T>(Func<IFoodBusinessService, Task<T>> call) => CallAsync(call);
    public Task<T> Members<T>(Func<IFoodMemberService, Task<T>> call) => CallAsync(call);
    public Task<T> Outlets<T>(Func<IFoodOutletService, Task<T>> call) => CallAsync(call);
    public Task<T> Menus<T>(Func<IFoodMenuService, Task<T>> call) => CallAsync(call);
    public Task<T> Partner<T>(Func<IFoodPartnerService, Task<T>> call) => CallAsync(call);

    public Task<T> Orders<T>(Func<IFoodPartnerOrderService, Task<T>> call) => CallAsync(call);
    public Task<FoodOrderExpiryRun> ExpireAsync() => CallAsync<IFoodOrderExpiry, FoodOrderExpiryRun>(service => service.RunAsync(1000));

    private async Task<T> CallAsync<TService, T>(Func<TService, Task<T>> call) where TService : notnull
    {
        await using var scope = provider.CreateAsyncScope();
        return await call(scope.ServiceProvider.GetRequiredService<TService>());
    }

    public static AuditActor ActorOf(Guid user) => new(user, Guid.NewGuid(), "food-test");
    public static FoodCaller CallerOf(Guid user) => new(ActorOf(user), IsAdministrator: false);

    public Task<Guid> AddUserAsync(bool active = true) => AddUserAsync(database, active);

    private static async Task<Guid> AddUserAsync(MigrationDatabase database, bool active = true)
    {
        var (id, now, phone) = (Guid.NewGuid(), EntityVersion.Truncate(DateTimeOffset.UtcNow), $"+9170{Interlocked.Increment(ref phones):00000000}");
        await using var db = database.CreateContext();
        db.IdentityUsers.Add(new IdentityUserRecord { Id = id, PhoneNormalized = phone, PhoneLookupHash = id.ToString("N"), DisplayName = "Food test", IsActive = active, CreatedAt = now, UpdatedAt = now });
        await db.SaveChangesAsync();
        return id;
    }

    /// <summary>What the later account deactivation will do to the account.</summary>
    public Task DeactivateAsync(Guid user) => ExecuteAsync($"UPDATE `users` SET `IsActive` = 0 WHERE `Id` = '{user}'");

    public static FoodBusinessProfile Contact { get; } = new("+912012345678", "kitchen@example.com", "27ABCDE1234F1Z5");

    public static FoodOutletProfile Address { get; } = new("Annapurna Kothrud", "+912012345679", "1 Temple Road", "Pune", "MH", "411038", "IN", "Pure vegetarian", "Near the park", 18.507351m, 73.807650m);

    /// <summary>A new application and the membership of its first owner.</summary>
    public async Task<(FoodBusinessDetails Business, FoodMemberDetails Owner)> ApplyAsync(Guid? owner = null)
    {
        var user = owner ?? await AddUserAsync();
        var business = await Business(service => service.CreateAsync(Admin, new FoodApplication("Annapurna Foods LLP", "Annapurna", Contact, user)));
        return (business, Assert.Single(await Members(service => service.ListAsync(business.Business.Id))));
    }

    public async Task<FoodMemberDetails> AddMemberAsync(Guid business, FoodMemberRole role, params Guid[] outlets)
    {
        var user = await AddUserAsync();
        return await Members(service => service.AddAsync(Admin, business, user, role, outlets));
    }

    public Task<FoodOutletDetails> AddOutletAsync(Guid business, OutletKind kind = OutletKind.Restaurant) =>
        Outlets(service => service.CreateAsync(Admin, business, kind, Address, "Asia/Kolkata"));

    /// <summary>An approved business with an owner and an active outlet that is open all day.</summary>
    public async Task<(FoodBusinessDetails Business, FoodMemberDetails Owner, FoodOutletDetails Outlet)> OpenAsync()
    {
        var (applied, owner) = await ApplyAsync();
        var business = await Business(service => service.ApproveAsync(Admin, applied.Business.Id, applied.ETag));
        var outlet = await AddOutletAsync(applied.Business.Id);
        outlet = await Outlets(service => service.SetServicesAsync(Admin, outlet.Id, false, true, true, outlet.ETag));
        outlet = await Outlets(service => service.SetHoursAsync(AsAdmin, outlet.Id, AllWeek, outlet.ETag));
        outlet = await Outlets(service => service.SubmitLicenceAsync(Admin, outlet.Id, "10012345678901", new DateOnly(2040, 12, 31), outlet.ETag));
        outlet = await Outlets(service => service.AcceptLicenceAsync(Admin, outlet.Id, outlet.ETag));
        return (business, owner, await Outlets(service => service.ActivateAsync(Admin, outlet.Id, outlet.ETag)));
    }

    public static OpeningPeriod[] AllWeek { get; } = [.. Enum.GetValues<DayOfWeek>().Select(day => new OpeningPeriod(day, TimeOnly.MinValue, TimeOnly.MinValue))];

    public async Task<List<string[]>> RowsAsync(string sql)
    {
        await using var connection = await database.OpenAsync();
        return await ShopMigrationKit.RowsAsync(connection, sql);
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = await database.OpenAsync();
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>The audit records of a target in order, each as "action outcome reason".</summary>
    public async Task<string[]> AuditAsync(Guid target) =>
        [.. (await RowsAsync($"SELECT `Action`, `Outcome`, COALESCE(`Reason`, '') FROM `admin_audit_events` WHERE `TargetId` = '{target}' ORDER BY `OccurredAtUtc`, `Id`"))
            .Select(row => string.Join(' ', row).TrimEnd())];

    public Task<MySqlConnection> ConnectAsync() => database.OpenAsync();

    /// <summary>
    /// Runs the calls so that they really meet: another session holds the given row until all of them wait for a lock. Returns for each call
    /// "ok" or the code of the refusal.
    /// </summary>
    public async Task<string[]> RaceAsync(string heldRow, params Func<Task>[] calls)
    {
        await using var holder = await ConnectAsync();
        await using var transaction = await holder.BeginTransactionAsync();
        await ShopMigrationKit.ExecuteAsync(holder, transaction, heldRow + " FOR UPDATE");
        var running = calls.Select(call => Task.Run(() => OutcomeAsync(call))).ToArray();
        await WaitForWaitersAsync(calls.Length);
        await transaction.RollbackAsync();
        return await Task.WhenAll(running);
    }

    /// <summary>Until this many statements of this database wait for a lock.</summary>
    public async Task WaitForWaitersAsync(int count)
    {
        await using var observer = await ConnectAsync();
        var watch = Stopwatch.StartNew();
        const string waiting = "SELECT COUNT(DISTINCT w.`REQUESTING_ENGINE_TRANSACTION_ID`) FROM performance_schema.data_lock_waits w " +
            "JOIN performance_schema.data_locks l ON l.`ENGINE_LOCK_ID` = w.`REQUESTING_ENGINE_LOCK_ID` WHERE l.`OBJECT_SCHEMA` = DATABASE()";
        while (int.Parse(await ShopMigrationKit.ScalarAsync(observer, waiting), System.Globalization.CultureInfo.InvariantCulture) < count)
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(4), $"The {count} calls never waited for a lock together.");
            await Task.Delay(5);
        }
    }

    public static async Task<string> OutcomeAsync(Func<Task> call)
    {
        try
        {
            await call();
            return "ok";
        }
        catch (FoodException refusal)
        {
            return refusal.Code;
        }
    }

    public static async Task<FoodException> RefusedAsync(string code, int status, Func<Task> call)
    {
        var refusal = await Assert.ThrowsAsync<FoodException>(call);
        Assert.Equal((code, status), (refusal.Code, refusal.Status));
        return refusal;
    }

    public async ValueTask DisposeAsync()
    {
        await using (var scope = provider.CreateAsyncScope())
            await MySqlConnection.ClearPoolAsync((MySqlConnection)scope.ServiceProvider.GetRequiredService<DharmaDbContext>().Database.GetDbConnection());
        await provider.DisposeAsync();
        Images.Dispose();
    }

    internal sealed class EventLog : ILogger<EfFoodTransactions>
    {
        public ConcurrentQueue<int> Events { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Events.Enqueue(eventId.Id);
    }

    private sealed class Statements(FoodHost host) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            host.Sql.Enqueue(command.CommandText);
            host.Executing?.Invoke(command.CommandText);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            host.Sql.Enqueue(command.CommandText);
            host.Executing?.Invoke(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }

    private sealed class Commits(FoodHost host) : DbTransactionInterceptor
    {
        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (transaction.IsolationLevel == System.Data.IsolationLevel.ReadCommitted) host.Committing?.Invoke(transaction.Connection!);
            return ValueTask.FromResult(result);
        }
    }
}
