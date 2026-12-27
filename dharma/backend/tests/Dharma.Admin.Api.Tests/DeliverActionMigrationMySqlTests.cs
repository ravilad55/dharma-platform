using Dharma.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The migration <c>AddDeliverOrderAction</c> (doc 28 §20.8) on the isolated MySQL test server: it changes one check constraint and no row, and
/// going back is refused as soon as a delivery is recorded. Every test creates and drops its own dharma_it_* database.
/// </summary>
public sealed class DeliverActionMigrationMySqlTests(ITestOutputHelper output)
{
    private const string PreviousMigration = "20261219050736_AddInventoryReservations";
    private const string DeliverMigration = "20261221114921_AddDeliverOrderAction";
    private const string DownRefusal = "Refused_recorded_deliveries_exist";
    private const string Actions = "order_action_requests";
    private static readonly string[] EarlierOperations = ["confirm", "start_processing", "ready", "dispatch", "cancel"];

    [Fact]
    public async Task UpDownUp_OnExistingData_ChangesOneCheck_AndNoRow()
    {
        var proof = new SqlProof("Deliver", output);
        await using var database = MigrationDatabase.CreateNew("deliver");
        var world = await ReservationWorld.CreateAsync(database, PreviousMigration);
        await using var connection = await database.OpenAsync();
        await proof.DatabaseAsync(connection);
        await RecordEarlierActionsAsync(proof, connection, world);
        await RefusedAsync(proof, connection, world, "deliver", "Admin");
        var before = await DatabaseState.CaptureAsync(connection);

        await database.MigrateToAsync(DeliverMigration);
        var up = await DatabaseState.CaptureAsync(connection);
        DatabaseState.AssertSame(before, up, "after Up", [Actions, "__EFMigrationsHistory"]);
        Assert.Equal((before.Tables[Actions].Rows, before.Tables[Actions].Digest), (up.Tables[Actions].Rows, up.Tables[Actions].Digest));
        Assert.Equal(Lines(before, "'dispatch', 'cancel'", "'dispatch', 'deliver', 'cancel'"), Lines(up));
        await using (var db = database.CreateContext())
        {
            // AddDeliverOrderAction directly follows the reservations and is the last one applied here; later migrations may exist, and only they are pending.
            var all = db.Database.GetMigrations().ToList();
            var deliver = all.IndexOf(DeliverMigration);
            Assert.True(deliver > 0, "The deliver migration does not exist.");
            Assert.Equal(PreviousMigration, all[deliver - 1]);
            Assert.Equal(all.Take(deliver + 1), await db.Database.GetAppliedMigrationsAsync());
            Assert.Equal(all.Skip(deliver + 1), await db.Database.GetPendingMigrationsAsync());
            Assert.False(db.Database.HasPendingModelChanges());
        }

        await database.MigrateToAsync(PreviousMigration);
        ReservationMigrationMySqlTests.AssertSameState(before, await DatabaseState.CaptureAsync(connection), "after Down");
        await RefusedAsync(proof, connection, world, "deliver", "Admin");
        await database.MigrateToAsync(DeliverMigration);
        ReservationMigrationMySqlTests.AssertSameState(up, await DatabaseState.CaptureAsync(connection), "after Up again");
        proof.Note("one check constraint changed; every row of every table is the same after Up, Down and Up");
    }

    [Fact]
    public async Task TheDatabase_AcceptsExactlyTheNewOperation_AndKeepsTheOtherRules()
    {
        var proof = new SqlProof("Deliver", output);
        await using var database = MigrationDatabase.CreateNew("deliver");
        var world = await ReservationWorld.CreateAsync(database);
        await using var connection = await database.OpenAsync();
        await RecordEarlierActionsAsync(proof, connection, world);
        await proof.AcceptedAsync(connection, ReservationWorld.Action(world.O1, "deliver", "Admin", "client:d1"));
        await proof.AcceptedAsync(connection, ReservationWorld.Action(world.O1, "deliver", "Partner", "client:d2"));
        foreach (var operation in new[] { "Deliver", "DELIVER", "delivered", "deliver ", "delivery_failed" })
            await RefusedAsync(proof, connection, world, operation, "Admin");
        await RefusedAsync(proof, connection, world, "expire", "Admin");
        await proof.RefusedAsync(connection, ReservationWorld.Action(world.O1, "deliver", "Admin", "client:d1"), MySqlErrors.Duplicate, "IX_order_action_requests_OrderId_RequestKey");
    }

    [Fact]
    public async Task Down_IsRefusedOnceADeliveryIsRecorded_AndChangesNothing()
    {
        var proof = new SqlProof("Deliver", output);
        await using var database = MigrationDatabase.CreateNew("deliver");
        var world = await ReservationWorld.CreateAsync(database, DeliverMigration);
        await using var connection = await database.OpenAsync();
        await proof.AcceptedAsync(connection, ReservationWorld.Action(world.O1, "deliver", "Admin", "client:1"));
        var before = await DatabaseState.CaptureAsync(connection);

        var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => database.MigrateToAsync(PreviousMigration)));
        proof.Refused("Down with one recorded delivery", error, MySqlErrors.Check, DownRefusal);
        DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after the refused Down");
        await using var db = database.CreateContext();
        Assert.Equal(DeliverMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
    }

    private static async Task RecordEarlierActionsAsync(SqlProof proof, MySqlConnection connection, ReservationWorld world)
    {
        foreach (var operation in EarlierOperations)
            await proof.AcceptedAsync(connection, ReservationWorld.Action(world.O1, operation, "Partner", $"client:{operation}"));
        await proof.AcceptedAsync(connection, ReservationWorld.Action(world.O2, "expire", "System", "system:expire"));
    }

    private static Task RefusedAsync(SqlProof proof, MySqlConnection connection, ReservationWorld world, string operation, string actor) =>
        proof.RefusedAsync(connection, ReservationWorld.Action(world.O1, operation, actor, "client:refused"), MySqlErrors.Check, OrderPersistenceRules.ActionOperationConstraint);

    /// <summary>The definition of the table, line by line in a fixed order. MySQL stores the texts of a check with escaped quotes and a character set.</summary>
    private static string[] Lines(DatabaseState state, string? replace = null, string with = "")
    {
        var definition = state.Tables[Actions].Definition.Replace("_utf8mb4", "", StringComparison.Ordinal).Replace("\\'", "'", StringComparison.Ordinal).Replace("','", "', '", StringComparison.Ordinal);
        if (replace is not null)
        {
            Assert.Contains(replace, definition, StringComparison.Ordinal);
            definition = definition.Replace(replace, with, StringComparison.Ordinal);
        }
        return definition.Split('\n').Select(line => line.TrimEnd(',')).Order(StringComparer.Ordinal).ToArray();
    }
}
