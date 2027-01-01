using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>The migration <c>AddPanditServicesAndAreas</c> on the isolated MySQL test server, on a database that already has schedules of phase 4A.</summary>
public sealed class PanditServicesSchemaMySqlTests(ITestOutputHelper output)
{
    private const string PreviousMigration = "20261231111744_AddPanditSchedules";
    private static readonly string[] NewTables = ["pandit_poojas", "pandit_service_areas"];
    private const string History = "pandit_schedule_events";
    private const string Now = "'2026-12-31 10:00:00'";

    internal static string Area(Guid pandit, string code, Guid user) => $"INSERT INTO `pandit_service_areas` (`PanditId`, `PostalCode`, `CreatedByUserId`, `CreatedAtUtc`) VALUES ('{pandit}', '{code}', '{user}', {Now})";
    internal static string Performed(Guid pandit, Guid pooja, Guid user) => $"INSERT INTO `pandit_poojas` (`PanditId`, `PoojaId`, `IsActive`, `UpdatedByUserId`, `UpdatedAtUtc`) VALUES ('{pandit}', '{pooja}', 1, '{user}', {Now})";
    private static string Event(Guid pandit, int version, Guid user, string action, string side) => ScheduleSql.Event(Guid.NewGuid(), pandit, version, user).Replace("'HoursChanged', 'Pandit'", $"'{action}', '{side}'", StringComparison.Ordinal);

    private static async Task ExecuteAsync(MySqlConnection connection, params string[] statements)
    {
        foreach (var sql in statements)
        {
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }

    /// <summary>A schedule with hours, an exception and two entries in the history, as phase 4A writes them, and a Pooja.</summary>
    private static async Task<(Guid Pandit, Guid User, Guid Pooja)> SeedAsync(MySqlConnection connection)
    {
        var (pandit, user, pooja) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await ExecuteAsync(connection, PoojaSql.User(user, "+917222300003"), PanditProviderSchemaMySqlTests.OldPandit(pandit), PoojaSql.Pooja(pooja), ScheduleSql.Schedule(pandit), ScheduleSql.Hours(pandit, "Monday", 540, 720),
            ScheduleSql.Entry(Guid.NewGuid(), pandit, user), ScheduleSql.Event(Guid.NewGuid(), pandit, 2, user), Event(pandit, 3, user, "SettingsChanged", "Administrator"));
        return (pandit, user, pooja);
    }

    private const string ServicesMigration = "20261231135538_AddPanditServicesAndAreas";

    private static string NewMigration(MigrationDatabase database)
    {
        using var db = database.CreateContext();
        var all = db.Database.GetMigrations().ToList();
        Assert.Equal(PreviousMigration, all[all.IndexOf(ServicesMigration) - 1]);
        return ServicesMigration;
    }

    [Fact]
    public async Task UpDownUp_KeepsEverySchedule_AddsTwoTables_AndOnlyWidensTwoRulesOfTheHistory()
    {
        await using var database = MigrationDatabase.CreateNew("servicesmig");
        await ReservationWorld.CreateAsync(database, PreviousMigration);
        await using var connection = await database.OpenAsync();
        await new SqlProof("Services", output).DatabaseAsync(connection);
        await SeedAsync(connection);
        var before = await DatabaseState.CaptureAsync(connection);
        var migration = NewMigration(database);

        await database.MigrateToAsync(migration);
        var up = await DatabaseState.CaptureAsync(connection);
        Assert.Equal(NewTables, up.Tables.Keys.Except(before.Tables.Keys));
        Assert.All(NewTables, table => Assert.Equal(0, up.Tables[table].Rows));
        var others = new SortedDictionary<string, TableState>(up.Tables.Where(table => !NewTables.Contains(table.Key)).ToDictionary(), StringComparer.Ordinal);
        DatabaseState.AssertSame(before, up with { Tables = others }, "after Up", ["__EFMigrationsHistory", History]);
        // The history: the same rows, and the same definition except for its two rules.
        Assert.Equal((2, before.Tables[History].Digest), (up.Tables[History].Rows, up.Tables[History].Digest));
        static string[] LinesOf(TableState table) => [.. table.Definition.Split('\n').Select(line => line.Trim().TrimEnd(',')).Where(line => !Regex.IsMatch(line, "CK_pandit_schedule_events_(?:action|settings)`")).Order(StringComparer.Ordinal)];
        Assert.Equal(LinesOf(before.Tables[History]), LinesOf(up.Tables[History]));
        Assert.Equal(2, before.Tables[History].Definition.Split('\n').Length - LinesOf(before.Tables[History]).Length);
        Assert.Empty(await ShopMigrationKit.OrphansAsync(connection));
        // Whether the model agrees is checked with the newest migration, in PoojaBookingSchemaMySqlTests.

        await database.MigrateToAsync(PreviousMigration);
        ReservationMigrationMySqlTests.AssertSameState(before, await DatabaseState.CaptureAsync(connection), "after Down");
        await database.MigrateToAsync(migration);
        ReservationMigrationMySqlTests.AssertSameState(up, await DatabaseState.CaptureAsync(connection), "after Up again");
    }

    [Theory]
    [InlineData("area"), InlineData("pooja"), InlineData("history")]
    public async Task Down_IsRefusedAsSoonAsThereIsAnythingNew_AndChangesNothing(string what)
    {
        await using var database = MigrationDatabase.CreateNew("servicesmig");
        await database.MigrateToAsync(NewMigration(database));
        await using var connection = await database.OpenAsync();
        var (pandit, user, pooja) = await SeedAsync(connection);
        await ExecuteAsync(connection, what switch { "area" => Area(pandit, "411001", user), "pooja" => Performed(pandit, pooja, user), _ => Event(pandit, 4, user, "ServiceAreaChanged", "Administrator") });
        var before = await DatabaseState.CaptureAsync(connection);
        var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => database.MigrateToAsync(PreviousMigration)));
        new SqlProof("Services", output).Refused("Down with " + what, error, MySqlErrors.Check, "Refused_pandit_service_data_exists");
        DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after the refused Down");
    }

    [Fact]
    public async Task TheDatabaseItself_RefusesWhatContradictsTheRules()
    {
        await using var database = MigrationDatabase.CreateNew("servicesmig");
        await database.MigrateToAsync(NewMigration(database));
        await using var connection = await database.OpenAsync();
        var proof = new SqlProof("Services", output);
        var (pandit, user, pooja) = await SeedAsync(connection);
        var none = Guid.NewGuid();
        await proof.AcceptedAsync(connection, Area(pandit, "411001", user));
        await proof.AcceptedAsync(connection, Performed(pandit, pooja, user));
        await proof.RefusedAsync(connection, Area(pandit, "411001", user), MySqlErrors.Duplicate);
        await proof.RefusedAsync(connection, Performed(pandit, pooja, user), MySqlErrors.Duplicate);
        await proof.RefusedAsync(connection, Area(none, "411001", user), MySqlErrors.NoReferencedRow, "FK_pandit_service_areas_pandit_schedules_PanditId");
        await proof.RefusedAsync(connection, Area(pandit, "411002", none), MySqlErrors.NoReferencedRow, "FK_pandit_service_areas_users_CreatedByUserId");
        await proof.RefusedAsync(connection, Performed(none, pooja, user), MySqlErrors.NoReferencedRow, "FK_pandit_poojas_pandit_schedules_PanditId");
        await proof.RefusedAsync(connection, Performed(pandit, none, user), MySqlErrors.NoReferencedRow, "FK_pandit_poojas_poojas_PoojaId");
        await proof.RefusedAsync(connection, $"UPDATE `pandit_poojas` SET `UpdatedByUserId` = '{none}'", MySqlErrors.NoReferencedRow, "FK_pandit_poojas_users_UpdatedByUserId");
        await proof.RefusedAsync(connection, $"DELETE FROM `poojas` WHERE `Id` = '{pooja}'", MySqlErrors.RowIsReferenced);
        foreach (var code in new[] { "011001", "41100", "41100a", "", "41 001", "४११००१" }) await proof.RefusedAsync(connection, Area(pandit, code, user), MySqlErrors.Check, "CK_pandit_service_areas_postal_code");
        // The new kinds of changes belong to administrators, and the old rules still hold.
        await proof.AcceptedAsync(connection, Event(pandit, 4, user, "ServiceAreaChanged", "Administrator"));
        await proof.AcceptedAsync(connection, Event(pandit, 5, user, "PoojasChanged", "Administrator"));
        foreach (var action in new[] { "ServiceAreaChanged", "PoojasChanged", "SettingsChanged" }) await proof.RefusedAsync(connection, Event(pandit, 6, user, action, "Pandit"), MySqlErrors.Check, "CK_pandit_schedule_events_settings");
        foreach (var action in new[] { "poojaschanged", "Deleted" }) await proof.RefusedAsync(connection, Event(pandit, 6, user, action, "Administrator"), MySqlErrors.Check, "CK_pandit_schedule_events_action");
    }

    [Fact]
    public void TheMigrationTouchesNoColumnAndNoRowOfAnExistingTable()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "src", "Dharma.Infrastructure"))) folder = folder.Parent;
        var file = Directory.GetFiles(Path.Combine(folder!.FullName, "src", "Dharma.Infrastructure", "Persistence", "Migrations"), "*_AddPanditServicesAndAreas.cs").Single();
        var code = File.ReadAllText(file);
        var up = code[code.IndexOf("void Up(", StringComparison.Ordinal)..code.IndexOf("void Down(", StringComparison.Ordinal)];
        Assert.Equal(["AddCheckConstraint", "CreateIndex", "CreateTable", "DropCheckConstraint"], Regex.Matches(up, @"migrationBuilder\.(\w+)").Select(match => match.Groups[1].Value).Distinct().Order(StringComparer.Ordinal));
        Assert.All(Regex.Matches(up, @"CheckConstraint\(\s*name: ""\w+"",\s*table: ""(\w+)"""), match => Assert.Equal(History, match.Groups[1].Value));
        Assert.All(Regex.Matches(up, @"CreateIndex\(\s*name: ""\w+"",\s*table: ""(\w+)"""), match => Assert.Contains(match.Groups[1].Value, NewTables));
    }
}

/// <summary>What a runtime account can do with areas and Poojas after scripts/db/runtime-user-grants.sql, and what it cannot.</summary>
[Collection(RuntimeGrantsTestGroup.Name)]
public sealed class PanditServicesGrantsMySqlTests(RuntimeGrantsFixture fixture, ITestOutputHelper output) : IClassFixture<RuntimeGrantsFixture>, IAsyncLifetime
{
    public async Task InitializeAsync() => fixture.Root = await fixture.OpenRootAsync();

    public async Task DisposeAsync() => await fixture.Root.DisposeAsync();

    [Fact]
    public async Task TheRuntimeAccount_WritesAreasAndPoojas_AndTheHistoryStaysProtected()
    {
        await using var account = await fixture.CreateAccountAsync();
        await fixture.CallAsync(account);
        await using var app = await account.OpenAsync();
        var proof = new SqlProof("Services grants", output);
        var (pandit, pooja, user) = (Guid.NewGuid(), Guid.NewGuid(), fixture.Seeded.PartnerOwnerId);
        await proof.AcceptedAsync(app, "START TRANSACTION", 0);
        foreach (var sql in new[]
                 {
                     PanditProviderSchemaMySqlTests.OldPandit(pandit), PoojaSql.Pooja(pooja), ScheduleSql.Schedule(pandit), PanditServicesSchemaMySqlTests.Area(pandit, "411001", user), PanditServicesSchemaMySqlTests.Performed(pandit, pooja, user),
                     ScheduleSql.Event(Guid.NewGuid(), pandit, 2, user), $"UPDATE `pandit_poojas` SET `IsActive` = 0 WHERE `PanditId` = '{pandit}'", $"DELETE FROM `pandit_service_areas` WHERE `PanditId` = '{pandit}'"
                 }) await proof.AcceptedAsync(app, sql);
        foreach (var sql in new[] { "UPDATE `pandit_schedule_events` SET `Summary` = 'x'", "DELETE FROM `pandit_schedule_events`", "DROP TABLE `pandit_poojas`", "TRUNCATE TABLE `pandit_service_areas`" })
            await proof.RefusedAsync(app, sql, MySqlErrors.NoPrivilege);
        await proof.AcceptedAsync(app, "ROLLBACK", 0);
    }
}
