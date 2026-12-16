using Dharma.Identity.Domain;
using Dharma.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Dharma.Unit.Tests;

/// <summary>
/// The application level of the append-only protection: DharmaDbContext refuses to save a changed or deleted audit record or
/// stock movement or count. The database level (the privileges of the runtime user) is tested in RuntimeGrantsMySqlTests.
/// No database is used: a save that passes the guard stops in an interceptor, before any connection is opened.
/// </summary>
public sealed class AppendOnlyGuardTests
{
    public static TheoryData<string> Tables => new() { "auth_audit_events", "admin_audit_events", "inventory_movements", "inventory_stock_counts" };

    [Fact]
    public async Task AuthenticationAuditEvent_IsStillWrittenByThePublisher()
    {
        var saves = new StopBeforeTheDatabase();
        await using var db = CreateContext(saves);
        var auditEvent = new AuthAuditEvent { Id = Guid.NewGuid(), EventType = "AdminAuthenticated", Outcome = "Succeeded", CorrelationId = "c", OccurredAt = DateTimeOffset.UtcNow };

        await new EfAuditPublisher(db).PublishAsync(auditEvent);

        Assert.Equal([EntityState.Added], saves.States);
        Assert.Equal(auditEvent.Id, Assert.Single(db.ChangeTracker.Entries<AuthAuditEventRecord>()).Entity.Id);
    }

    [Theory, MemberData(nameof(Tables))]
    public async Task NewRecord_PassesTheGuard(string table)
    {
        var saves = new StopBeforeTheDatabase();
        await using var db = CreateContext(saves);
        db.Add(NewRecord(table));

        db.SaveChanges();
        await db.SaveChangesAsync();

        Assert.Equal([EntityState.Added, EntityState.Added], saves.States);
    }

    [Theory, MemberData(nameof(Tables))]
    public async Task ChangedRecord_IsRefused(string table)
    {
        var saves = new StopBeforeTheDatabase();
        await using var db = CreateContext(saves);
        var entry = db.Attach(NewRecord(table));
        // A normal change of a loaded record, found by change detection.
        entry.Property("CorrelationId").CurrentValue = "changed";
        Assert.Equal(EntityState.Modified, entry.State);

        await AssertRefusedAsync(db, saves);
    }

    [Theory, MemberData(nameof(Tables))]
    public async Task DeletedRecord_IsRefused(string table)
    {
        var saves = new StopBeforeTheDatabase();
        await using var db = CreateContext(saves);
        var record = NewRecord(table);
        db.Attach(record);
        db.Remove(record);

        await AssertRefusedAsync(db, saves);
    }

    private static async Task AssertRefusedAsync(DharmaDbContext db, StopBeforeTheDatabase saves)
    {
        Assert.Contains("append-only", Assert.Throws<InvalidOperationException>(() => db.SaveChanges()).Message, StringComparison.Ordinal);
        Assert.Contains("append-only", (await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync())).Message, StringComparison.Ordinal);
        Assert.Empty(saves.States);
    }

    private static object NewRecord(string table)
    {
        object record = table switch
        {
            "auth_audit_events" => new AuthAuditEventRecord { Id = Guid.NewGuid(), CorrelationId = "c" },
            "admin_audit_events" => new AdminAuditEventRecord { Id = Guid.NewGuid(), CorrelationId = "c" },
            "inventory_movements" => new InventoryMovementRecord { Id = Guid.NewGuid(), ProductId = Guid.NewGuid(), ShopId = Guid.NewGuid(), MovementNumber = 1, CorrelationId = "c" },
            "inventory_stock_counts" => new InventoryStockCountRecord { Id = Guid.NewGuid(), ProductId = Guid.NewGuid(), ShopId = Guid.NewGuid(), ActorUserId = Guid.NewGuid(), CorrelationId = "c" },
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, null)
        };
        using var db = CreateContext(new StopBeforeTheDatabase());
        Assert.Equal(table, db.Model.FindEntityType(record.GetType())!.GetTableName());
        return record;
    }

    private static DharmaDbContext CreateContext(StopBeforeTheDatabase saves) =>
        new(new DbContextOptionsBuilder<DharmaDbContext>()
            .UseMySql("Server=127.0.0.1;Port=1;", new MySqlServerVersion(new Version(8, 4, 0)))
            .AddInterceptors(saves).Options);

    /// <summary>Records the states that reach EF's save after the guard, and ends the save there.</summary>
    private sealed class StopBeforeTheDatabase : SaveChangesInterceptor
    {
        public List<EntityState> States { get; } = [];

        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            States.AddRange(eventData.Context!.ChangeTracker.Entries().Select(entry => entry.State));
            return InterceptionResult<int>.SuppressWithResult(1);
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(SavingChanges(eventData, result));
    }
}
