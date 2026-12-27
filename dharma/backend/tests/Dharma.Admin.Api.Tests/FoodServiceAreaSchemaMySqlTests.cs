using Dharma.Infrastructure.Persistence;
using Dharma.Restaurant.Domain;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Xunit.Abstractions;
using RowsOf = Dharma.Admin.Api.Tests.FoodPartnerSchemaMySqlTests.RowsOf;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The migration <c>AddFoodOutletServiceAreas</c> (doc 31 §4) on the isolated MySQL test server: one new table and nothing else. The rules of the database are
/// shown with plain SQL, so that the database alone decides. The last test uses the real service.
/// </summary>
public sealed class FoodServiceAreaSchemaMySqlTests(ITestOutputHelper output)
{
    private const string PreviousMigration = "20261227112037_AddFoodMenus";
    private const string AreaMigration = "20261227151044_AddFoodOutletServiceAreas";
    private const string Table = "food_outlet_service_areas";

    private static string Area(Guid outlet, string code, Guid user) =>
        $"INSERT INTO `{Table}` (`OutletId`, `PostalCode`, `CreatedAtUtc`, `CreatedByUserId`) VALUES ('{outlet}', '{code}', '2026-11-01', '{user}')";

    [Fact]
    public async Task UpDownUp_OnRetailPartnerAndMenuData_AddsOneTable_AndChangesNoOther()
    {
        await using var database = MigrationDatabase.CreateNew("foodareamig");
        await ReservationWorld.CreateAsync(database, PreviousMigration);
        await using var connection = await database.OpenAsync();
        await new SqlProof("Area", output).DatabaseAsync(connection);
        await RowsOf.SeedAsync(connection);
        await RowsOf.ExecuteAsync(connection, FoodMenuSchemaMySqlTests.Menu(RowsOf.OutletOfB));
        var before = await DatabaseState.CaptureAsync(connection);

        await database.MigrateToAsync(AreaMigration);
        var up = await DatabaseState.CaptureAsync(connection);
        Assert.Equal([Table], up.Tables.Keys.Except(before.Tables.Keys));
        var others = new SortedDictionary<string, TableState>(up.Tables.Where(table => table.Key != Table).ToDictionary(), StringComparer.Ordinal);
        DatabaseState.AssertSame(before, up with { Tables = others }, "after Up", ["__EFMigrationsHistory"]);
        // No outlet gets the PIN code of its address.
        Assert.Equal(0, up.Tables[Table].Rows);
        Assert.Empty(await ShopMigrationKit.OrphansAsync(connection));
        await using (var db = database.CreateContext())
        {
            var all = db.Database.GetMigrations().ToList();
            Assert.Equal(PreviousMigration, all[all.IndexOf(AreaMigration) - 1]);
            Assert.Equal(AreaMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
            Assert.False(db.Database.HasPendingModelChanges());
        }

        await database.MigrateToAsync(PreviousMigration);
        ReservationMigrationMySqlTests.AssertSameState(before, await DatabaseState.CaptureAsync(connection), "after Down");
        await database.MigrateToAsync(AreaMigration);
        ReservationMigrationMySqlTests.AssertSameState(up, await DatabaseState.CaptureAsync(connection), "after Up again");
    }

    [Fact]
    public async Task Down_IsRefusedAsSoonAsAPinCodeExists_AndChangesNothing()
    {
        await using var database = MigrationDatabase.CreateNew("foodareamig");
        await database.MigrateToAsync(AreaMigration);
        await using var connection = await database.OpenAsync();
        await RowsOf.SeedAsync(connection);
        await RowsOf.ExecuteAsync(connection, Area(RowsOf.OutletOfA, "411001", RowsOf.OwnerUser));
        var before = await DatabaseState.CaptureAsync(connection);
        var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => database.MigrateToAsync(PreviousMigration)));
        new SqlProof("Area", output).Refused("Down with one PIN code", error, MySqlErrors.Check, "Refused_food_service_area_data_exists");
        DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after the refused Down");
    }

    [Fact]
    public async Task TheTable_HasExactlyTheAgreedKeysAndIndexes_AndRefusesWhatIsNoPinCode()
    {
        await using var database = MigrationDatabase.CreateNew("foodareamig");
        await database.MigrateToAsync(AreaMigration);
        await using var connection = await database.OpenAsync();
        await RowsOf.SeedAsync(connection);
        var indexes = await ShopMigrationKit.RowsAsync(connection, "SELECT CONCAT(IF(MAX(`NON_UNIQUE`) = 0, 'unique ', ''), GROUP_CONCAT(`COLUMN_NAME` ORDER BY `SEQ_IN_INDEX`)) FROM information_schema.STATISTICS " +
            $"WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = '{Table}' GROUP BY `INDEX_NAME`");
        Assert.Equal(["CreatedByUserId", "PostalCode,OutletId", "unique OutletId,PostalCode"], indexes.Select(row => row[0]).Order(StringComparer.Ordinal));
        var keys = await ShopMigrationKit.RowsAsync(connection, "SELECT CONCAT(k.`COLUMN_NAME`, ' ', k.`REFERENCED_TABLE_NAME`, ' ', r.`DELETE_RULE`) FROM information_schema.KEY_COLUMN_USAGE k " +
            "JOIN information_schema.REFERENTIAL_CONSTRAINTS r ON r.`CONSTRAINT_SCHEMA` = k.`CONSTRAINT_SCHEMA` AND r.`CONSTRAINT_NAME` = k.`CONSTRAINT_NAME` AND r.`TABLE_NAME` = k.`TABLE_NAME` " +
            $"WHERE k.`TABLE_SCHEMA` = DATABASE() AND k.`TABLE_NAME` = '{Table}'");
        Assert.Equal(["CreatedByUserId users RESTRICT", "OutletId food_outlets RESTRICT"], keys.Select(row => row[0]).Order(StringComparer.Ordinal));
        var columns = await ShopMigrationKit.RowsAsync(connection, $"SELECT CONCAT(`COLUMN_NAME`, ' ', `COLUMN_TYPE`, ' ', `IS_NULLABLE`) FROM information_schema.COLUMNS WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = '{Table}'");
        Assert.Equal(["CreatedAtUtc datetime(6) NO", "CreatedByUserId char(36) NO", "OutletId char(36) NO", "PostalCode varchar(6) NO"], columns.Select(row => row[0]).Order(StringComparer.Ordinal));

        var proof = new SqlProof("Area", output);
        await proof.AcceptedAsync(connection, Area(RowsOf.OutletOfA, "411001", RowsOf.OwnerUser));
        await proof.AcceptedAsync(connection, Area(RowsOf.OutletOfB, "411001", RowsOf.OwnerUser));
        await proof.AcceptedAsync(connection, Area(RowsOf.OutletOfA, "999999", RowsOf.OwnerUser));
        foreach (var wrong in new[] { "", "41100", "011001", "41100a", " 41100", "41100\n", "-41100", "\u0664\u0661\u0661\u0660\u0663\u0668" })
            await proof.RefusedAsync(connection, Area(RowsOf.OutletOfA, wrong, RowsOf.OwnerUser), MySqlErrors.Check, "CK_food_outlet_service_areas_postal_code");
        await proof.RefusedAsync(connection, Area(RowsOf.OutletOfA, "411001", RowsOf.OwnerUser), MySqlErrors.Duplicate);
        await proof.RefusedAsync(connection, Area(Guid.NewGuid(), "411001", RowsOf.OwnerUser), MySqlErrors.NoReferencedRow, "FK_food_outlet_service_areas_food_outlets_OutletId");
        await proof.RefusedAsync(connection, Area(RowsOf.OutletOfB, "411002", Guid.NewGuid()), MySqlErrors.NoReferencedRow, "FK_food_outlet_service_areas_users_CreatedByUserId");
    }
}

/// <summary>The delivery area with the real service on MySQL.</summary>
public sealed class FoodDeliveryAreaMySqlTests(FoodFixture fixture) : IClassFixture<FoodFixture>
{
    private static async Task<string[]> RowsAsync(FoodHost host, Guid outlet) =>
        [.. (await host.RowsAsync($"SELECT CONCAT(`PostalCode`, ' ', `CreatedByUserId`) FROM `food_outlet_service_areas` WHERE `OutletId` = '{outlet}' ORDER BY `PostalCode`")).Select(row => row[0])];

    [Fact]
    public async Task AReplacement_WritesOnlyWhatChanged_AndTheAuditRecordTogether()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (_, owner, outlet) = await host.OpenAsync();
        var manager = await host.AddMemberAsync(outlet.BusinessId, FoodMemberRole.Manager, outlet.Id);
        string[] all = [.. Enumerable.Range(411001, 200).Select(code => $"{code}")];
        var first = await host.Outlets(service => service.SetDeliveryAreaAsync(FoodHost.ActorOf(owner.UserId), outlet.Id, all, outlet.ETag));
        Assert.Equal(all, (await host.Outlets(service => service.GetAsync(host.AsAdmin, outlet.Id)))!.DeliveryArea.PostalCodes);
        await host.Outlets(service => service.SetDeliveryAreaAsync(FoodHost.ActorOf(manager.UserId), outlet.Id, ["411200", "560001"], first.ETag));
        // What stays keeps who added it.
        Assert.Equal([$"411200 {owner.UserId}", $"560001 {manager.UserId}"], await RowsAsync(host, outlet.Id));
        var changes = (await host.RowsAsync($"SELECT `Changes` FROM `admin_audit_events` WHERE `TargetId` = '{outlet.Id}' AND `Action` = 'food.outlet.delivery_area' AND `ActorUserId` = '{manager.UserId}'")).Single()[0];
        Assert.All(all, code => Assert.Contains(code, changes, StringComparison.Ordinal));
        Assert.Contains("560001", changes, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARefusalOrAFailedCommit_LeavesTheOldList()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (_, owner, outlet) = await host.OpenAsync();
        var cook = await host.AddMemberAsync(outlet.BusinessId, FoodMemberRole.KitchenStaff, outlet.Id);
        var current = await host.Outlets(service => service.SetDeliveryAreaAsync(FoodHost.ActorOf(owner.UserId), outlet.Id, ["411001"], outlet.ETag));
        Task SetAsync(Guid user, string etag, params string[] codes) => host.Outlets(service => service.SetDeliveryAreaAsync(FoodHost.ActorOf(user), outlet.Id, codes, etag));
        await FoodHost.RefusedAsync("version_mismatch", 412, () => SetAsync(owner.UserId, outlet.ETag, "411002"));
        await FoodHost.RefusedAsync("permission_denied", 403, () => SetAsync(cook.UserId, current.ETag, "411002"));
        await FoodHost.RefusedAsync("outlet_not_found", 404, () => SetAsync(host.Admin.UserId, current.ETag, "411002"));
        await FoodHost.RefusedAsync("pin_code_repeated", 400, () => SetAsync(owner.UserId, current.ETag, "411002", "411002"));
        host.Executing = sql =>
        {
            if (sql.Contains("INSERT INTO `admin_audit_events`", StringComparison.Ordinal)) throw new InvalidOperationException("The audit record cannot be written.");
        };
        await Assert.ThrowsAnyAsync<Exception>(() => SetAsync(owner.UserId, current.ETag, "411002"));
        host.Executing = null;
        Assert.Equal([$"411001 {owner.UserId}"], await RowsAsync(host, outlet.Id));
        Assert.Equal(current.Version, (await host.Outlets(service => service.GetAsync(host.AsAdmin, outlet.Id)))!.Version);
    }
}
