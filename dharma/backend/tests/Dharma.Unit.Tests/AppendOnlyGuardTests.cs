using Dharma.Identity.Domain;
using Dharma.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Dharma.Unit.Tests;

/// <summary>
/// The application level of the append-only protection: DharmaDbContext refuses to save a changed or deleted audit record or
/// stock movement, count, reservation, order action, order history, checkout key or copy in a food order. The database level (the privileges of the runtime user) is tested in RuntimeGrantsMySqlTests.
/// No database is used: a save that passes the guard stops in an interceptor, before any connection is opened.
/// </summary>
public sealed class AppendOnlyGuardTests
{
    public static TheoryData<string> Tables => new()
    {
        "auth_audit_events", "admin_audit_events", "inventory_movements", "inventory_stock_counts", "inventory_reservations", "order_action_requests", "order_status_history", "order_idempotency_records",
        "food_order_items", "food_order_item_addons", "food_order_contacts", "food_order_events",
        "food_payment_events", "food_payment_notifications",
        "pandit_verifications", "pandit_verification_checks", "pandit_creation_requests", "pooja_events", "pandit_schedule_events",
        "pooja_booking_charges", "pooja_booking_samagri", "pooja_booking_events"
    };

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
        var (property, value) = table switch
        {
            "inventory_reservations" => ("CreatedAtUtc", DateTimeOffset.UtcNow),
            "order_status_history" => ("Actor", (object)"changed"),
            "order_idempotency_records" or "pandit_creation_requests" => ("RequestFingerprint", "changed"),
            "food_order_items" => ("ItemName", "changed"),
            "food_order_item_addons" => ("AddOnName", "changed"),
            "food_order_contacts" => ("ContactPhone", "changed"),
            "food_payment_notifications" => ("Kind", "changed"),
            "pandit_verifications" or "pooja_events" => ("Note", "changed"),
            "pandit_verification_checks" => ("Passed", true),
            "pandit_schedule_events" => ("Summary", "changed"),
            "pooja_booking_charges" or "pooja_booking_samagri" => ("Name", "changed"),
            "pooja_booking_events" => ("PanditId", Guid.NewGuid()),
            _ => ("CorrelationId", "changed")
        };
        entry.Property(property).CurrentValue = value;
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

    /// <summary>MySQL checks no privileges on the rows that a cascade deletes, so a cascade would get around both levels.</summary>
    [Theory, MemberData(nameof(Tables))]
    public void NoForeignKey_DeletesTheseRowsWithTheirParent(string table)
    {
        using var db = CreateContext(new StopBeforeTheDatabase());
        Assert.All(db.Model.GetEntityTypes().Single(type => type.GetTableName() == table).GetForeignKeys(), key => Assert.Equal(DeleteBehavior.Restrict, key.DeleteBehavior));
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
            "inventory_reservations" => new InventoryReservationRecord { OrderItemId = Guid.NewGuid(), OrderId = Guid.NewGuid(), ProductId = Guid.NewGuid(), Quantity = 1 },
            "order_action_requests" => new OrderActionRequestRecord { Id = Guid.NewGuid(), OrderId = Guid.NewGuid(), CorrelationId = "c" },
            "order_status_history" => new OrderStatusHistoryRecord { Id = Guid.NewGuid(), OrderId = Guid.NewGuid(), Actor = "system" },
            "order_idempotency_records" => new OrderIdempotencyRecord { Id = Guid.NewGuid(), CustomerId = Guid.NewGuid(), OrderId = Guid.NewGuid(), Key = "k", RequestFingerprint = "f" },
            "food_order_items" => FoodRecord(table, ("Id", Guid.NewGuid()), ("OrderId", Guid.NewGuid()), ("ItemName", "Samosa")),
            "food_order_item_addons" => FoodRecord(table, ("OrderItemId", Guid.NewGuid()), ("AddOnId", Guid.NewGuid()), ("AddOnName", "Naan")),
            "food_order_contacts" => FoodRecord(table, ("OrderId", Guid.NewGuid()), ("ContactPhone", "+919100000001")),
            "food_order_events" => FoodRecord(table, ("OrderId", Guid.NewGuid()), ("Sequence", 1), ("CorrelationId", "c")),
            "food_payment_events" => FoodRecord(table, ("AttemptId", Guid.NewGuid()), ("Sequence", 1), ("CorrelationId", "c")),
            "food_payment_notifications" => FoodRecord(table, ("Id", Guid.NewGuid()), ("Kind", "payment.captured")),
            "pandit_verifications" => FoodRecord(table, ("Id", Guid.NewGuid()), ("PanditId", Guid.NewGuid()), ("Number", 1)),
            "pandit_verification_checks" => FoodRecord(table, ("VerificationId", Guid.NewGuid()), ("CheckCode", "identity_seen")),
            "pandit_creation_requests" => FoodRecord(table, ("RequestKey", "client:k"), ("RequestFingerprint", "f"), ("PanditId", Guid.NewGuid()), ("CreatedByUserId", Guid.NewGuid())),
            "pooja_events" => FoodRecord(table, ("Id", Guid.NewGuid()), ("PoojaId", Guid.NewGuid()), ("PoojaVersion", 1L)),
            "pandit_schedule_events" => FoodRecord(table, ("Id", Guid.NewGuid()), ("PanditId", Guid.NewGuid()), ("ScheduleVersion", 2L), ("Summary", "none")),
            "pooja_booking_charges" or "pooja_booking_samagri" => FoodRecord(table, ("BookingId", Guid.NewGuid()), ("Position", 1), ("Name", "Flowers")),
            "pooja_booking_events" => FoodRecord(table, ("Id", Guid.NewGuid()), ("BookingId", Guid.NewGuid()), ("BookingVersion", 1L)),
            _ => throw new ArgumentOutOfRangeException(nameof(table), table, null)
        };
        using var db = CreateContext(new StopBeforeTheDatabase());
        Assert.Equal(table, db.Model.FindEntityType(record.GetType())!.GetTableName());
        return record;
    }

    /// <summary>The records of the food orders and of the verifications are internal, so they are made from the model.</summary>
    private static object FoodRecord(string table, params (string Property, object Value)[] values)
    {
        using var db = CreateContext(new StopBeforeTheDatabase());
        var type = db.Model.GetEntityTypes().Single(entity => entity.GetTableName() == table).ClrType;
        var record = Activator.CreateInstance(type)!;
        foreach (var (property, value) in values) type.GetProperty(property)!.SetValue(record, value);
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
