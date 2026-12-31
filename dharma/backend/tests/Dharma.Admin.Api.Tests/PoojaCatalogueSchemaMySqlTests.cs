using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>The rows that the tests of the schema need, as SQL, so that nothing but the database itself refuses them.</summary>
internal static class PoojaSql
{
    private const string Now = "'2026-12-31 10:00:00'";

    /// <summary>A name that nobody else uses. Only letters: digits of a random id can look like a phone number, which no text may hold.</summary>
    public static string Unique(string name) => $"{name} {string.Concat(Guid.NewGuid().ToString("N").Select(digit => (char)('a' + Convert.ToInt32(digit.ToString(), 16))))}";

    public static string User(Guid id, string phone) => $"INSERT INTO `users` (`Id`, `PhoneNormalized`, `PhoneLookupHash`, `IsActive`, `CreatedAt`, `UpdatedAt`) VALUES ('{id}', '{phone}', '{id:N}', 1, {Now}, {Now})";
    public static string Category(Guid id, string name, Guid user) => $"INSERT INTO `pooja_categories` (`Id`, `Name`, `DisplayOrder`, `IsActive`, `CreatedByUserId`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ('{id}', '{name}', 1, 1, '{user}', {Now}, {Now})";
    public static string Pooja(Guid id) => $"INSERT INTO `poojas` (`Id`, `Publication`, `LiveRevisionNumber`, `LastRevisionNumber`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ('{id}', 'NeverPublished', 0, 1, {Now}, {Now})";
    public static string Revision(Guid id, Guid pooja, int number, Guid category, Guid user) =>
        "INSERT INTO `pooja_revisions` (`Id`, `PoojaId`, `Number`, `Status`, `CategoryId`, `Name`, `ShortDescription`, `Description`, `DurationMinutes`, `RequiredPandits`, `Languages`, `BasePriceMinor`, `Currency`, `SamagriArrangement`, `DisplayOrder`, `CreatedByUserId`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
        $"VALUES ('{id}', '{pooja}', {number}, 'Draft', '{category}', 'Satyanarayan', 'Short', 'Long', 150, 1, 'Marathi|संस्कृत', 210000, 'INR', 'Customer', 1, '{user}', {Now}, {Now})";
    public static string Charge(Guid id, Guid revision, int position) => $"INSERT INTO `pooja_charges` (`Id`, `RevisionId`, `Position`, `Name`, `Description`, `AmountMinor`) VALUES ('{id}', '{revision}', {position}, 'Flowers', 'Fresh', 50000)";
    public static string Item(Guid id, Guid revision, int position, Guid? product = null) =>
        $"INSERT INTO `pooja_samagri_items` (`Id`, `RevisionId`, `Position`, `Name`, `Quantity`, `Unit`, `IsMandatory`, `SuppliedBy`, `ProductId`) VALUES ('{id}', '{revision}', {position}, 'Rice', 1.5, 'kg', 1, 'Customer', {(product is null ? "NULL" : $"'{product}'")})";
    public static string Event(Guid id, Guid pooja, int version, Guid user) => $"INSERT INTO `pooja_events` (`Id`, `PoojaId`, `PoojaVersion`, `RevisionNumber`, `Step`, `ActorUserId`, `CreatedAtUtc`) VALUES ('{id}', '{pooja}', {version}, 1, 'Created', '{user}', {Now})";
}

/// <summary>The migration <c>AddPoojaCatalogue</c> on the isolated MySQL test server: what it adds, what it leaves alone and what the database refuses by itself.</summary>
public sealed class PoojaCatalogueSchemaMySqlTests(ITestOutputHelper output)
{
    private const string PreviousMigration = "20261231064707_AddPanditCreationRequests";
    private const string PoojaMigration = "20261231082716_AddPoojaCatalogue";
    private static readonly string[] NewTables = ["pooja_categories", "pooja_charges", "pooja_events", "pooja_revisions", "pooja_samagri_items", "poojas"];
    private static readonly Guid Admin = Guid.NewGuid();

    private static async Task ExecuteAsync(MySqlConnection connection, params string[] statements)
    {
        foreach (var sql in statements)
        {
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task UpDownUp_OnExistingData_AddsSixTablesAndNothingElse_AndTheModelAgrees()
    {
        await using var database = MigrationDatabase.CreateNew("poojamig");
        await ReservationWorld.CreateAsync(database, PreviousMigration);
        await using var connection = await database.OpenAsync();
        await new SqlProof("Pooja", output).DatabaseAsync(connection);
        var before = await DatabaseState.CaptureAsync(connection);
        Assert.NotEqual(0, before.Tables["products"].Rows);

        await database.MigrateToAsync(PoojaMigration);
        var up = await DatabaseState.CaptureAsync(connection);
        Assert.Equal(NewTables, up.Tables.Keys.Except(before.Tables.Keys));
        // Nothing is inserted for customers: every category and every Pooja is the work of an administrator.
        Assert.All(NewTables, table => Assert.Equal(0, up.Tables[table].Rows));
        var others = new SortedDictionary<string, TableState>(up.Tables.Where(table => !NewTables.Contains(table.Key)).ToDictionary(), StringComparer.Ordinal);
        DatabaseState.AssertSame(before, up with { Tables = others }, "after Up", ["__EFMigrationsHistory"]);
        Assert.Empty(await ShopMigrationKit.OrphansAsync(connection));
        await using (var db = database.CreateContext())
        {
            Assert.Equal([PreviousMigration, PoojaMigration], db.Database.GetMigrations().SkipWhile(migration => migration != PreviousMigration).Take(2));
            Assert.Equal(PoojaMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
            Assert.False(db.Database.HasPendingModelChanges());
        }

        await database.MigrateToAsync(PreviousMigration);
        ReservationMigrationMySqlTests.AssertSameState(before, await DatabaseState.CaptureAsync(connection), "after Down");
        await database.MigrateToAsync(PoojaMigration);
        ReservationMigrationMySqlTests.AssertSameState(up, await DatabaseState.CaptureAsync(connection), "after Up again");
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Down_IsRefusedAsSoonAsThereIsACategoryOrAPooja_AndChangesNothing(bool category)
    {
        await using var database = MigrationDatabase.CreateNew("poojamig");
        await database.MigrateToAsync(PoojaMigration);
        await using var connection = await database.OpenAsync();
        await ExecuteAsync(connection, PoojaSql.User(Admin, "+917222300001"), category ? PoojaSql.Category(Guid.NewGuid(), "Home", Admin) : PoojaSql.Pooja(Guid.NewGuid()));
        var before = await DatabaseState.CaptureAsync(connection);
        var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => database.MigrateToAsync(PreviousMigration)));
        new SqlProof("Pooja", output).Refused("Down with one row", error, MySqlErrors.Check, "Refused_pooja_catalogue_data_exists");
        DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after the refused Down");
    }

    [Fact]
    public async Task TheDatabaseItself_RefusesWhatContradictsTheRules()
    {
        await using var database = MigrationDatabase.CreateNew("poojamig");
        await ReservationWorld.CreateAsync(database, PreviousMigration);
        await database.MigrateToAsync(PoojaMigration);
        await using var connection = await database.OpenAsync();
        var proof = new SqlProof("Pooja", output);
        var product = Guid.Parse((await ShopMigrationKit.ScalarAsync(connection, "SELECT MIN(`Id`) FROM `products`"))!);
        var (category, pooja, revision, charge, item, entry) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await ExecuteAsync(connection, PoojaSql.User(Admin, "+917222300001"), PoojaSql.Category(category, "Home", Admin), PoojaSql.Pooja(pooja), PoojaSql.Revision(revision, pooja, 1, category, Admin),
            PoojaSql.Charge(charge, revision, 1), PoojaSql.Item(item, revision, 1, product), PoojaSql.Event(entry, pooja, 1, Admin));
        var none = Guid.NewGuid();

        // ---- uniqueness and references ----
        await proof.RefusedAsync(connection, PoojaSql.Category(none, "HOME", Admin), MySqlErrors.Duplicate, "IX_pooja_categories_Name");
        await proof.RefusedAsync(connection, PoojaSql.Revision(none, pooja, 1, category, Admin), MySqlErrors.Duplicate, "IX_pooja_revisions_PoojaId_Number");
        await proof.RefusedAsync(connection, PoojaSql.Charge(none, revision, 1), MySqlErrors.Duplicate, "IX_pooja_charges_RevisionId_Position");
        await proof.RefusedAsync(connection, PoojaSql.Item(none, revision, 1), MySqlErrors.Duplicate, "IX_pooja_samagri_items_RevisionId_Position");
        await proof.RefusedAsync(connection, PoojaSql.Event(none, pooja, 1, Admin), MySqlErrors.Duplicate, "IX_pooja_events_PoojaId_PoojaVersion");
        await proof.RefusedAsync(connection, PoojaSql.Category(none, "Other", none), MySqlErrors.NoReferencedRow, "FK_pooja_categories_users_CreatedByUserId");
        await proof.RefusedAsync(connection, PoojaSql.Revision(none, none, 1, category, Admin), MySqlErrors.NoReferencedRow, "FK_pooja_revisions_poojas_PoojaId");
        await proof.RefusedAsync(connection, PoojaSql.Revision(none, pooja, 2, none, Admin), MySqlErrors.NoReferencedRow, "FK_pooja_revisions_pooja_categories_CategoryId");
        await proof.RefusedAsync(connection, PoojaSql.Revision(none, pooja, 2, category, none), MySqlErrors.NoReferencedRow, "FK_pooja_revisions_users_CreatedByUserId");
        await proof.RefusedAsync(connection, PoojaSql.Charge(none, none, 1), MySqlErrors.NoReferencedRow, "FK_pooja_charges_pooja_revisions_RevisionId");
        await proof.RefusedAsync(connection, PoojaSql.Item(none, none, 1), MySqlErrors.NoReferencedRow, "FK_pooja_samagri_items_pooja_revisions_RevisionId");
        await proof.RefusedAsync(connection, PoojaSql.Item(none, revision, 2, none), MySqlErrors.NoReferencedRow, "FK_pooja_samagri_items_products_ProductId");
        await proof.RefusedAsync(connection, PoojaSql.Event(none, none, 1, Admin), MySqlErrors.NoReferencedRow, "FK_pooja_events_poojas_PoojaId");
        await proof.RefusedAsync(connection, PoojaSql.Event(none, pooja, 2, none), MySqlErrors.NoReferencedRow, "FK_pooja_events_users_ActorUserId");

        // ---- nothing disappears with something else ----
        foreach (var (table, id) in new[] { ("pooja_categories", category), ("poojas", pooja), ("pooja_revisions", revision), ("products", product), ("users", Admin) })
            await proof.RefusedAsync(connection, $"DELETE FROM `{table}` WHERE `Id` = '{id}'", MySqlErrors.RowIsReferenced);
        Assert.Empty(await ShopMigrationKit.RowsAsync(connection, "SELECT `CONSTRAINT_NAME` FROM information_schema.REFERENTIAL_CONSTRAINTS WHERE `CONSTRAINT_SCHEMA` = DATABASE() AND `TABLE_NAME` LIKE 'pooja%' AND `TABLE_NAME` <> 'pooja_shops' AND `DELETE_RULE` <> 'RESTRICT'"));

        // ---- checks ----
        var covered = new HashSet<string>(StringComparer.Ordinal);
        await AcceptAsync("poojas", pooja, "`Publication` = 'Published', `LiveRevisionNumber` = 1", "`Publication` = 'Unpublished', `LiveRevisionNumber` = 1, `LastRevisionNumber` = 2", "`Publication` = 'Archived'", "`Publication` = 'Archived', `LiveRevisionNumber` = 1");
        await RefuseAsync("poojas", pooja, "CK_poojas_publication", "`Publication` = 'published', `LiveRevisionNumber` = 1", "`Publication` = 'Hidden', `LiveRevisionNumber` = 1");
        await RefuseAsync("poojas", pooja, "CK_poojas_live", "`Publication` = 'Published'", "`LiveRevisionNumber` = 1");
        await RefuseAsync("poojas", pooja, "CK_poojas_revisions", "`LastRevisionNumber` = 2", "`LastRevisionNumber` = 0", "`Publication` = 'Published', `LiveRevisionNumber` = 2");
        await RefuseAsync("poojas", pooja, "CK_poojas_version", "`Version` = 0");
        await RefuseAsync("pooja_categories", category, "CK_pooja_categories_name", "`Name` = ' '");
        await RefuseAsync("pooja_categories", category, "CK_pooja_categories_order", "`DisplayOrder` = -1", "`DisplayOrder` = 10001");
        await RefuseAsync("pooja_categories", category, "CK_pooja_categories_version", "`Version` = 0");

        await AcceptAsync("pooja_revisions", revision, "`Status` = 'Released'", "`RequiredPandits` = 100", "`DurationMinutes` = 1440", "`BasePriceMinor` = 100000000", "`SamagriArrangement` = 'Dharma'", "`Languages` = ''");
        await RefuseAsync("pooja_revisions", revision, "CK_pooja_revisions_number", "`Number` = 0");
        await RefuseAsync("pooja_revisions", revision, "CK_pooja_revisions_status", "`Status` = 'Published'", "`Status` = 'draft'");
        await RefuseAsync("pooja_revisions", revision, "CK_pooja_revisions_text", "`Name` = ''", "`ShortDescription` = ' '", "`Description` = ''");
        await RefuseAsync("pooja_revisions", revision, "CK_pooja_revisions_duration", "`DurationMinutes` = 0", "`DurationMinutes` = 1441");
        await RefuseAsync("pooja_revisions", revision, "CK_pooja_revisions_pandits", "`RequiredPandits` = 0", "`RequiredPandits` = 101");
        await RefuseAsync("pooja_revisions", revision, "CK_pooja_revisions_price", "`BasePriceMinor` = 0", "`BasePriceMinor` = -1", "`BasePriceMinor` = 100000001");
        await RefuseAsync("pooja_revisions", revision, "CK_pooja_revisions_currency", "`Currency` = 'USD'", "`Currency` = 'inr'");
        await RefuseAsync("pooja_revisions", revision, "CK_pooja_revisions_samagri", "`SamagriArrangement` = 'Shop'");
        await RefuseAsync("pooja_revisions", revision, "CK_pooja_revisions_order", "`DisplayOrder` = -1");

        await RefuseAsync("pooja_charges", charge, "CK_pooja_charges_position", "`Position` = 0");
        await RefuseAsync("pooja_charges", charge, "CK_pooja_charges_text", "`Name` = ' '", "`Description` = ''");
        await RefuseAsync("pooja_charges", charge, "CK_pooja_charges_amount", "`AmountMinor` = 0", "`AmountMinor` = 100000001");

        await AcceptAsync("pooja_samagri_items", item, "`Unit` = NULL", "`Unit` = NULL, `Quantity` = NULL", "`SuppliedBy` = 'Pandit'", "`ProductId` = NULL");
        await RefuseAsync("pooja_samagri_items", item, "CK_pooja_samagri_items_position", "`Position` = 0");
        await RefuseAsync("pooja_samagri_items", item, "CK_pooja_samagri_items_name", "`Name` = ''");
        await RefuseAsync("pooja_samagri_items", item, "CK_pooja_samagri_items_quantity", "`Quantity` = 0", "`Quantity` = NULL", "`Unit` = ' '");
        await RefuseAsync("pooja_samagri_items", item, "CK_pooja_samagri_items_supplier", "`SuppliedBy` = 'customer'");

        await AcceptAsync("pooja_events", entry, "`Step` = 'Rejected', `Note` = 'x'");
        await RefuseAsync("pooja_events", entry, "CK_pooja_events_step", "`Step` = 'Deleted'");
        await RefuseAsync("pooja_events", entry, "CK_pooja_events_note", "`Step` = 'Rejected'", "`Note` = ' '");
        await RefuseAsync("pooja_events", entry, "CK_pooja_events_numbers", "`PoojaVersion` = 0", "`RevisionNumber` = 0");

        var all = await ShopMigrationKit.RowsAsync(connection, "SELECT `CONSTRAINT_NAME` FROM information_schema.TABLE_CONSTRAINTS WHERE `CONSTRAINT_SCHEMA` = DATABASE() AND `CONSTRAINT_TYPE` = 'CHECK' AND `TABLE_NAME` IN ('" + string.Join("', '", NewTables) + "')");
        Assert.Equal(all.Select(row => row[0]).Order(StringComparer.Ordinal), covered.Order(StringComparer.Ordinal));

        async Task AcceptAsync(string table, Guid id, params string[] changes)
        {
            foreach (var change in changes)
            {
                await ExecuteAsync(connection, "START TRANSACTION");
                await proof.AcceptedAsync(connection, $"UPDATE `{table}` SET {change} WHERE `Id` = '{id}'");
                await ExecuteAsync(connection, "ROLLBACK");
            }
        }
        async Task RefuseAsync(string table, Guid id, string constraint, params string[] changes)
        {
            covered.Add(constraint);
            foreach (var change in changes) await proof.RefusedAsync(connection, $"UPDATE `{table}` SET {change} WHERE `Id` = '{id}'", MySqlErrors.Check, constraint);
        }
    }

    /// <summary>The migrations of phases 1 and 2 are accepted: they must stay as they are, character for character.</summary>
    [Fact]
    public void TheMigrationTouchesNoExistingTable()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "src", "Dharma.Infrastructure"))) folder = folder.Parent;
        var code = File.ReadAllText(Path.Combine(folder!.FullName, "src", "Dharma.Infrastructure", "Persistence", "Migrations", PoojaMigration + ".cs"));
        var up = code[code.IndexOf("void Up(", StringComparison.Ordinal)..code.IndexOf("void Down(", StringComparison.Ordinal)];
        Assert.Equal(["CreateIndex", "CreateTable"], Regex.Matches(up, @"migrationBuilder\.(\w+)").Select(match => match.Groups[1].Value).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(NewTables, Regex.Matches(up, @"CreateTable\(\s*name: ""(\w+)""").Select(match => match.Groups[1].Value).Order(StringComparer.Ordinal));
        Assert.All(Regex.Matches(up, @"\btable: ""(\w+)"""), match => Assert.Contains(match.Groups[1].Value, NewTables));
    }
}

/// <summary>What a runtime account can do with the catalogue after scripts/db/runtime-user-grants.sql, and what it cannot.</summary>
[Collection(RuntimeGrantsTestGroup.Name)]
public sealed class PoojaCatalogueGrantsMySqlTests(RuntimeGrantsFixture fixture, ITestOutputHelper output) : IClassFixture<RuntimeGrantsFixture>, IAsyncLifetime
{
    public async Task InitializeAsync() => fixture.Root = await fixture.OpenRootAsync();

    public async Task DisposeAsync() => await fixture.Root.DisposeAsync();

    [Fact]
    public async Task TheRuntimeAccount_WritesTheCatalogue_ButOnlyAddsToItsHistory()
    {
        await using var account = await fixture.CreateAccountAsync();
        await fixture.CallAsync(account);
        await using var app = await account.OpenAsync();
        var proof = new SqlProof("Pooja grants", output);
        var (category, pooja, revision, charge, item, user) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), fixture.Seeded.PartnerOwnerId);
        await proof.AcceptedAsync(app, "START TRANSACTION", 0);
        foreach (var sql in new[]
                 {
                     PoojaSql.Category(category, "Home", user), PoojaSql.Pooja(pooja), PoojaSql.Revision(revision, pooja, 1, category, user), PoojaSql.Charge(charge, revision, 1), PoojaSql.Item(item, revision, 1), PoojaSql.Event(Guid.NewGuid(), pooja, 1, user),
                     $"UPDATE `pooja_categories` SET `Version` = 2 WHERE `Id` = '{category}'", $"UPDATE `poojas` SET `Version` = 2 WHERE `Id` = '{pooja}'", $"UPDATE `pooja_revisions` SET `Status` = 'PendingApproval' WHERE `Id` = '{revision}'",
                     // A shorter list of a draft removes rows.
                     $"DELETE FROM `pooja_charges` WHERE `Id` = '{charge}'", $"DELETE FROM `pooja_samagri_items` WHERE `Id` = '{item}'"
                 }) await proof.AcceptedAsync(app, sql);
        foreach (var sql in new[] { "UPDATE `pooja_events` SET `Note` = 'x'", "DELETE FROM `pooja_events`", "TRUNCATE TABLE `pooja_events`", "DROP TABLE `poojas`", "ALTER TABLE `pooja_revisions` ADD COLUMN `x` int" })
            await proof.RefusedAsync(app, sql, MySqlErrors.NoPrivilege);
        await proof.AcceptedAsync(app, "ROLLBACK", 0);
    }
}
