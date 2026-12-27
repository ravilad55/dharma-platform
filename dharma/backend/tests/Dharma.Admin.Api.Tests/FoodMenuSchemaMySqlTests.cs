using Dharma.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Xunit.Abstractions;
using RowsOf = Dharma.Admin.Api.Tests.FoodPartnerSchemaMySqlTests.RowsOf;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The migration <c>AddFoodMenus</c> (doc 30) on the isolated MySQL test server: six new tables and nothing else. The rules of the database are shown
/// with plain SQL, so that the database alone decides.
/// </summary>
public sealed class FoodMenuSchemaMySqlTests(ITestOutputHelper output)
{
    private const string PreviousMigration = "20261226185543_AddFoodPartnerFoundation";
    private const string MenuMigration = "20261227112037_AddFoodMenus";
    private static readonly string[] Tables = ["food_addon_groups", "food_addons", "food_item_variants", "food_menu_categories", "food_menu_items", "food_menus"];
    private static readonly string TableList = string.Join(", ", Tables.Select(table => $"'{table}'"));

    [Fact]
    public async Task UpDownUp_OnRetailAndPartnerData_AddsSixTables_AndChangesNoOther()
    {
        await using var database = MigrationDatabase.CreateNew("foodmenumig");
        await ReservationWorld.CreateAsync(database, PreviousMigration);
        await using var connection = await database.OpenAsync();
        await new SqlProof("Menu", output).DatabaseAsync(connection);
        await RowsOf.SeedAsync(connection);
        var before = await DatabaseState.CaptureAsync(connection);

        await database.MigrateToAsync(MenuMigration);
        var up = await DatabaseState.CaptureAsync(connection);
        Assert.Equal(Tables, up.Tables.Keys.Except(before.Tables.Keys));
        var others = new SortedDictionary<string, TableState>(up.Tables.Where(table => !Tables.Contains(table.Key)).ToDictionary(), StringComparer.Ordinal);
        DatabaseState.AssertSame(before, up with { Tables = others }, "after Up", ["__EFMigrationsHistory"]);
        Assert.All(Tables, table => Assert.Equal(0, up.Tables[table].Rows));
        Assert.Empty(await ShopMigrationKit.OrphansAsync(connection));
        await using (var db = database.CreateContext())
        {
            var all = db.Database.GetMigrations().ToList();
            Assert.Equal(PreviousMigration, all[all.IndexOf(MenuMigration) - 1]);
            Assert.Equal(MenuMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
            Assert.False(db.Database.HasPendingModelChanges());
        }

        await database.MigrateToAsync(PreviousMigration);
        ReservationMigrationMySqlTests.AssertSameState(before, await DatabaseState.CaptureAsync(connection), "after Down");
        await database.MigrateToAsync(MenuMigration);
        ReservationMigrationMySqlTests.AssertSameState(up, await DatabaseState.CaptureAsync(connection), "after Up again");
    }

    [Fact]
    public async Task Down_IsRefusedAsSoonAsAMenuExists_AndChangesNothing()
    {
        var proof = new SqlProof("Menu", output);
        await using var database = MigrationDatabase.CreateNew("foodmenumig");
        await database.MigrateToAsync(MenuMigration);
        await using var connection = await database.OpenAsync();
        await RowsOf.SeedAsync(connection);
        await RowsOf.ExecuteAsync(connection, Menu(RowsOf.OutletOfB));
        await RefusedAsync("one empty menu");
        await SeedMenuAsync(connection);
        await RefusedAsync("all six tables");

        async Task RefusedAsync(string what)
        {
            var before = await DatabaseState.CaptureAsync(connection);
            var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => database.MigrateToAsync(PreviousMigration)));
            proof.Refused($"Down with {what}", error, MySqlErrors.Check, "Refused_food_menu_data_exists");
            DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after the refused Down");
        }
    }

    [Fact]
    public async Task TheSchema_HasExactlyTheAgreedKeysAndIndexes()
    {
        await using var database = MigrationDatabase.CreateNew("foodmenumig");
        await database.MigrateToAsync(MenuMigration);
        await using var connection = await database.OpenAsync();
        var indexes = await ShopMigrationKit.RowsAsync(connection,
            "SELECT CONCAT(`TABLE_NAME`, IF(MAX(`NON_UNIQUE`) = 0, ' unique ', ' '), GROUP_CONCAT(`COLUMN_NAME` ORDER BY `SEQ_IN_INDEX`)) FROM information_schema.STATISTICS " +
            $"WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` IN ({TableList}) GROUP BY `TABLE_NAME`, `INDEX_NAME`");
        string[] expectedIndexes =
        [
            "food_menus unique OutletId", "food_menu_categories unique Id", "food_menu_categories unique Id,OutletId", "food_menu_categories unique OutletId,NameKey",
            "food_menu_items unique Id", "food_menu_items unique CategoryId,NameKey", "food_menu_items CategoryId,OutletId", "food_menu_items DietaryConfirmedByUserId", "food_menu_items OutletId",
            "food_item_variants unique Id", "food_item_variants unique SinglePriceKey", "food_item_variants ItemId,SortOrder",
            "food_addon_groups unique Id", "food_addon_groups ItemId,SortOrder", "food_addons unique Id", "food_addons GroupId,SortOrder"
        ];
        Assert.Equal(expectedIndexes.Order(StringComparer.Ordinal), indexes.Select(row => row[0]).Order(StringComparer.Ordinal));

        var keys = await ShopMigrationKit.RowsAsync(connection,
            "SELECT CONCAT(k.`TABLE_NAME`, '(', GROUP_CONCAT(k.`COLUMN_NAME` ORDER BY k.`ORDINAL_POSITION`), ') ', k.`REFERENCED_TABLE_NAME`, ' ', MAX(r.`DELETE_RULE`)) " +
            "FROM information_schema.KEY_COLUMN_USAGE k JOIN information_schema.REFERENTIAL_CONSTRAINTS r ON r.`CONSTRAINT_SCHEMA` = k.`CONSTRAINT_SCHEMA` AND r.`CONSTRAINT_NAME` = k.`CONSTRAINT_NAME` AND r.`TABLE_NAME` = k.`TABLE_NAME` " +
            $"WHERE k.`TABLE_SCHEMA` = DATABASE() AND k.`TABLE_NAME` IN ({TableList}) GROUP BY k.`TABLE_NAME`, k.`CONSTRAINT_NAME`, k.`REFERENCED_TABLE_NAME`");
        string[] expectedKeys =
        [
            "food_menus(OutletId) food_outlets RESTRICT", "food_menu_categories(OutletId) food_menus RESTRICT", "food_menu_items(CategoryId,OutletId) food_menu_categories RESTRICT",
            "food_menu_items(DietaryConfirmedByUserId) users RESTRICT", "food_item_variants(ItemId) food_menu_items RESTRICT", "food_addon_groups(ItemId) food_menu_items RESTRICT",
            "food_addons(GroupId) food_addon_groups RESTRICT"
        ];
        Assert.Equal(expectedKeys.Order(StringComparer.Ordinal), keys.Select(row => row[0]).Order(StringComparer.Ordinal));
        // Prices are whole paise: nothing in these tables can hold a fraction.
        Assert.Empty(await ShopMigrationKit.RowsAsync(connection,
            $"SELECT `COLUMN_NAME` FROM information_schema.COLUMNS WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` IN ({TableList}) AND `DATA_TYPE` IN ('float', 'double', 'decimal')"));
    }

    [Fact]
    public async Task EveryCheck_AcceptsWhatIsMeant_AndRefusesTheRest()
    {
        await using var database = MigrationDatabase.CreateNew("foodmenumig");
        await database.MigrateToAsync(MenuMigration);
        await using var connection = await database.OpenAsync();
        await RowsOf.SeedAsync(connection);
        await SeedMenuAsync(connection);
        var proof = new SqlProof("Menu", output);
        var covered = new HashSet<string>(StringComparer.Ordinal);
        async Task CheckAsync(string table, string constraint, string[] accepted, string[] refused)
        {
            covered.Add(constraint);
            foreach (var change in accepted) await proof.AcceptedAsync(connection, $"UPDATE `{table}` SET {change}");
            foreach (var change in refused) await proof.RefusedAsync(connection, $"UPDATE `{table}` SET {change}", MySqlErrors.Check, constraint);
        }

        await CheckAsync("food_menus", "CK_food_menus_status", ["`Status` = 'Published'", "`Status` = 'Draft'"], ["`Status` = 'published'", "`Status` = 'Live'", "`Status` = ''"]);
        await CheckAsync("food_menus", "CK_food_menus_version", ["`Version` = 2"], ["`Version` = 0"]);
        await CheckAsync("food_menu_categories", "CK_food_menu_categories_version", ["`Version` = 2"], ["`Version` = 0"]);
        await CheckAsync("food_menu_items", "CK_food_menu_items_versions", ["`Version` = 2, `AvailabilityVersion` = 3"], ["`Version` = 0", "`AvailabilityVersion` = 0"]);
        foreach (var table in new[] { "food_menu_categories", "food_menu_items", "food_addon_groups", "food_addons" })
            await CheckAsync(table, $"CK_{table}_name", ["`Name` = 'Thali'"], ["`Name` = ''", "`Name` = '   '"]);
        foreach (var table in new[] { "food_menu_categories", "food_menu_items", "food_item_variants", "food_addon_groups", "food_addons" })
            await CheckAsync(table, $"CK_{table}_order", ["`SortOrder` = 7"], ["`SortOrder` = -1"]);
        foreach (var table in new[] { "food_menu_items", "food_addons" })
            await CheckAsync(table, $"CK_{table}_dietary", [], ["`DietaryMark` = 'Vegetarian'", "`DietaryMark` = 'egg'", "`DietaryMark` = ''", "`DietaryMark` = 'vegetarian '"]);
        await CheckAsync("food_item_variants", "CK_food_item_variants_name", ["`Name` = 'Half'", "`Name` = NULL"], ["`Name` = ''", "`Name` = ' '"]);
        await CheckAsync("food_item_variants", "CK_food_item_variants_price", ["`PriceMinor` = 1", "`PriceMinor` = 10000000"], ["`PriceMinor` = 0", "`PriceMinor` = -1", "`PriceMinor` = 10000001"]);
        await CheckAsync("food_addons", "CK_food_addons_price", ["`PriceMinor` = 0", "`PriceMinor` = 10000000"], ["`PriceMinor` = -1", "`PriceMinor` = 10000001"]);
        await CheckAsync("food_addon_groups", "CK_food_addon_groups_choices", ["`MinChoices` = 0, `MaxChoices` = 1", "`MinChoices` = 30, `MaxChoices` = 30"],
            ["`MinChoices` = -1, `MaxChoices` = 1", "`MinChoices` = 2, `MaxChoices` = 1", "`MinChoices` = 0, `MaxChoices` = 0", "`MinChoices` = 0, `MaxChoices` = 31"]);

        var all = await ShopMigrationKit.RowsAsync(connection, $"SELECT `CONSTRAINT_NAME` FROM information_schema.TABLE_CONSTRAINTS WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` IN ({TableList}) AND `CONSTRAINT_TYPE` = 'CHECK'");
        Assert.Equal(all.Select(row => row[0]).Order(StringComparer.Ordinal), covered.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task EveryKey_RefusesForeignUnknownAndRepeatedRows_AndNothingWithContentCanBeDeleted()
    {
        await using var database = MigrationDatabase.CreateNew("foodmenumig");
        await database.MigrateToAsync(MenuMigration);
        await using var connection = await database.OpenAsync();
        await RowsOf.SeedAsync(connection);
        await SeedMenuAsync(connection);
        await RowsOf.ExecuteAsync(connection, Menu(RowsOf.OutletOfB));
        var proof = new SqlProof("Menu", output);
        Task Refused(string sql, int code, string constraint) => proof.RefusedAsync(connection, sql, code, constraint);

        await Refused(Menu(RowsOf.OutletOfA), MySqlErrors.Duplicate, "PRIMARY");
        await Refused(Menu(Guid.NewGuid()), MySqlErrors.NoReferencedRow, "FK_food_menus_food_outlets_OutletId");
        await Refused(Category(Guid.NewGuid(), Guid.NewGuid(), "X"), MySqlErrors.NoReferencedRow, "FK_food_menu_categories_food_menus_OutletId");
        // A category of outlet A, claimed for a dish of outlet B: the isolation of the outlets does not depend on the application.
        await Refused(Item(Guid.NewGuid(), RowsOf.OutletOfB, CategoryId, "X"), MySqlErrors.NoReferencedRow, "FK_food_menu_items_food_menu_categories_Category");
        await Refused($"UPDATE `food_menu_items` SET `OutletId` = '{RowsOf.OutletOfB}'", MySqlErrors.NoReferencedRow, "FK_food_menu_items_food_menu_categories_Category");
        await Refused($"UPDATE `food_menu_items` SET `DietaryConfirmedByUserId` = '{Guid.NewGuid()}'", MySqlErrors.NoReferencedRow, "FK_food_menu_items_users_DietaryConfirmedByUserId");
        await Refused(Variant(Guid.NewGuid(), "Half"), MySqlErrors.NoReferencedRow, "FK_food_item_variants_food_menu_items_ItemId");
        await Refused(Group(Guid.NewGuid(), Guid.NewGuid()), MySqlErrors.NoReferencedRow, "FK_food_addon_groups_food_menu_items_ItemId");
        await Refused(AddOn(Guid.NewGuid()), MySqlErrors.NoReferencedRow, "FK_food_addons_food_addon_groups_GroupId");

        // Names, also in another spelling; the name of a deleted record is free, and so is that in another outlet or category.
        await Refused(Category(Guid.NewGuid(), RowsOf.OutletOfA, "STARTERS"), MySqlErrors.Duplicate, "IX_food_menu_categories_OutletId_NameKey");
        await proof.AcceptedAsync(connection, Category(Guid.NewGuid(), RowsOf.OutletOfB, "Starters"));
        await Refused(Item(Guid.NewGuid(), RowsOf.OutletOfA, CategoryId, "samosa"), MySqlErrors.Duplicate, "IX_food_menu_items_CategoryId_NameKey");
        await proof.AcceptedAsync(connection, $"UPDATE `food_menu_items` SET `DeletedAtUtc` = '2026-12-01' WHERE `Id` = '{ItemId}'");
        await proof.AcceptedAsync(connection, Item(Guid.NewGuid(), RowsOf.OutletOfA, CategoryId, "Samosa"));
        await Refused("UPDATE `food_menu_items` SET `DeletedAtUtc` = NULL", MySqlErrors.Duplicate, "IX_food_menu_items_CategoryId_NameKey");
        // One single price for a dish, but any number of sizes and of deleted prices.
        await Refused(Variant(ItemId, null), MySqlErrors.Duplicate, "IX_food_item_variants_SinglePriceKey");
        await proof.AcceptedAsync(connection, $"UPDATE `food_item_variants` SET `DeletedAtUtc` = '2026-12-01' WHERE `ItemId` = '{ItemId}'");
        foreach (var name in new[] { null, "Half", "Full" }) await proof.AcceptedAsync(connection, Variant(ItemId, name));

        foreach (var (table, column, id) in new[]
                 {
                     ("food_outlets", "Id", RowsOf.OutletOfB), ("food_menus", "OutletId", RowsOf.OutletOfA), ("food_menu_categories", "Id", CategoryId), ("food_menu_items", "Id", ItemId), ("food_addon_groups", "Id", GroupId)
                 })
            await proof.RefusedAsync(connection, $"DELETE FROM `{table}` WHERE `{column}` = '{id}'", MySqlErrors.RowIsReferenced);
    }

    private static readonly Guid CategoryId = Guid.NewGuid(), ItemId = Guid.NewGuid(), GroupId = Guid.NewGuid();
    private const string Times = "'2026-11-01', '2026-11-01'";

    /// <summary>One row in each table, for the outlet of business A.</summary>
    private static async Task SeedMenuAsync(MySqlConnection connection)
    {
        foreach (var sql in new[]
                 {
                     Menu(RowsOf.OutletOfA), Category(CategoryId, RowsOf.OutletOfA, "Starters"), Item(ItemId, RowsOf.OutletOfA, CategoryId, "Samosa"), Variant(ItemId, null), Group(GroupId, ItemId), AddOn(GroupId)
                 })
            await RowsOf.ExecuteAsync(connection, sql);
    }

    internal static string Menu(Guid outlet) => $"INSERT INTO `food_menus` (`OutletId`, `Status`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ('{outlet}', 'Draft', {Times})";
    internal static string Category(Guid id, Guid outlet, string name) =>
        $"INSERT INTO `food_menu_categories` (`Id`, `OutletId`, `Name`, `IsActive`, `SortOrder`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ('{id}', '{outlet}', '{name}', 1, 0, {Times})";
    internal static string Item(Guid id, Guid outlet, Guid category, string name, Guid? user = null) =>
        "INSERT INTO `food_menu_items` (`Id`, `OutletId`, `CategoryId`, `Name`, `DietaryMark`, `DietaryConfirmedAtUtc`, `DietaryConfirmedByUserId`, `SortOrder`, `IsActive`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
        $"VALUES ('{id}', '{outlet}', '{category}', '{name}', 'vegetarian', '2026-11-01', '{user ?? RowsOf.OwnerUser}', 0, 1, {Times})";
    internal static string Variant(Guid item, string? name) =>
        $"INSERT INTO `food_item_variants` (`Id`, `ItemId`, `Name`, `PriceMinor`, `SortOrder`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ('{Guid.NewGuid()}', '{item}', {(name is null ? "NULL" : $"'{name}'")}, 100, 0, {Times})";
    internal static string Group(Guid id, Guid item) =>
        $"INSERT INTO `food_addon_groups` (`Id`, `ItemId`, `Name`, `MinChoices`, `MaxChoices`, `SortOrder`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ('{id}', '{item}', 'Dips', 0, 1, 0, {Times})";
    internal static string AddOn(Guid group) =>
        $"INSERT INTO `food_addons` (`Id`, `GroupId`, `Name`, `DietaryMark`, `PriceMinor`, `SortOrder`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ('{Guid.NewGuid()}', '{group}', 'Mint', 'vegetarian', 0, 0, {Times})";
}
