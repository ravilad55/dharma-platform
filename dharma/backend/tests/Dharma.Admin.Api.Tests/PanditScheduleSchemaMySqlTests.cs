using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>The rows that the tests of the schema need, as SQL, so that nothing but the database itself refuses them.</summary>
internal static class ScheduleSql
{
    private const string Now = "'2026-12-31 10:00:00'";

    public static string Schedule(Guid pandit) => $"INSERT INTO `pandit_schedules` (`PanditId`, `TimeZoneId`, `TravelBufferMinutes`, `Version`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ('{pandit}', 'Asia/Kolkata', 60, 2, {Now}, {Now})";
    public static string Hours(Guid pandit, string day, int start, int end) => $"INSERT INTO `pandit_weekly_hours` (`PanditId`, `Weekday`, `StartMinute`, `EndMinute`) VALUES ('{pandit}', '{day}', {start}, {end})";
    public static string Entry(Guid id, Guid pandit, Guid user, string kind = "DayOff", string start = "NULL", string end = "NULL") =>
        $"INSERT INTO `pandit_calendar_entries` (`Id`, `PanditId`, `Kind`, `FirstDate`, `LastDate`, `StartMinute`, `EndMinute`, `CreatedByUserId`, `CreatedAtUtc`) VALUES ('{id}', '{pandit}', '{kind}', '2027-01-10', '2027-01-10', {start}, {end}, '{user}', {Now})";
    public static string Event(Guid id, Guid pandit, int version, Guid user) =>
        $"INSERT INTO `pandit_schedule_events` (`Id`, `PanditId`, `ScheduleVersion`, `Action`, `ActorKind`, `ActorUserId`, `Summary`, `CreatedAtUtc`) VALUES ('{id}', '{pandit}', {version}, 'HoursChanged', 'Pandit', '{user}', 'none', {Now})";
}

/// <summary>The migration <c>AddPanditSchedules</c> on the isolated MySQL test server: what it adds, what it leaves alone and what the database refuses by itself.</summary>
public sealed class PanditScheduleSchemaMySqlTests(ITestOutputHelper output)
{
    private const string PreviousMigration = "20261231082716_AddPoojaCatalogue";
    private const string ScheduleMigration = "20261231111744_AddPanditSchedules";
    private static readonly string[] NewTables = ["pandit_calendar_entries", "pandit_schedule_events", "pandit_schedules", "pandit_weekly_hours"];

    private static async Task ExecuteAsync(MySqlConnection connection, params string[] statements)
    {
        foreach (var sql in statements)
        {
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }

    /// <summary>The only Pandits that a schema without the application has are those of the old catalogue. For the rules of the tables they are as good.</summary>
    private static async Task<(Guid Pandit, Guid User)> SeedAsync(MySqlConnection connection)
    {
        var (pandit, user) = (Guid.NewGuid(), Guid.NewGuid());
        await ExecuteAsync(connection, PoojaSql.User(user, "+917222300002"), PanditProviderSchemaMySqlTests.OldPandit(pandit));
        return (pandit, user);
    }

    [Fact]
    public async Task UpDownUp_OnExistingData_AddsFourTablesAndNothingElse_AndTheModelAgrees()
    {
        await using var database = MigrationDatabase.CreateNew("schedulemig");
        await ReservationWorld.CreateAsync(database, PreviousMigration);
        await using var connection = await database.OpenAsync();
        await new SqlProof("Schedule", output).DatabaseAsync(connection);
        await SeedAsync(connection);
        var before = await DatabaseState.CaptureAsync(connection);
        Assert.NotEqual(0, before.Tables["products"].Rows);

        await database.MigrateToAsync(ScheduleMigration);
        var up = await DatabaseState.CaptureAsync(connection);
        Assert.Equal(NewTables, up.Tables.Keys.Except(before.Tables.Keys));
        Assert.All(NewTables, table => Assert.Equal(0, up.Tables[table].Rows));
        var others = new SortedDictionary<string, TableState>(up.Tables.Where(table => !NewTables.Contains(table.Key)).ToDictionary(), StringComparer.Ordinal);
        DatabaseState.AssertSame(before, up with { Tables = others }, "after Up", ["__EFMigrationsHistory"]);
        Assert.Empty(await ShopMigrationKit.OrphansAsync(connection));
        await using (var db = database.CreateContext())
        {
            // The newest migration is the subject of PanditServicesSchemaMySqlTests.
            var all = db.Database.GetMigrations().ToList();
            Assert.Equal(PreviousMigration, all[all.IndexOf(ScheduleMigration) - 1]);
        }

        await database.MigrateToAsync(PreviousMigration);
        ReservationMigrationMySqlTests.AssertSameState(before, await DatabaseState.CaptureAsync(connection), "after Down");
        await database.MigrateToAsync(ScheduleMigration);
        ReservationMigrationMySqlTests.AssertSameState(up, await DatabaseState.CaptureAsync(connection), "after Up again");
    }

    [Fact]
    public async Task Down_IsRefusedAsSoonAsThereIsASchedule_AndChangesNothing()
    {
        await using var database = MigrationDatabase.CreateNew("schedulemig");
        await database.MigrateToAsync(ScheduleMigration);
        await using var connection = await database.OpenAsync();
        var (pandit, _) = await SeedAsync(connection);
        await ExecuteAsync(connection, ScheduleSql.Schedule(pandit));
        var before = await DatabaseState.CaptureAsync(connection);
        var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => database.MigrateToAsync(PreviousMigration)));
        new SqlProof("Schedule", output).Refused("Down with one row", error, MySqlErrors.Check, "Refused_pandit_schedule_data_exists");
        DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after the refused Down");
    }

    [Fact]
    public async Task TheDatabaseItself_RefusesWhatContradictsTheRules()
    {
        await using var database = MigrationDatabase.CreateNew("schedulemig");
        await database.MigrateToAsync(ScheduleMigration);
        await using var connection = await database.OpenAsync();
        var proof = new SqlProof("Schedule", output);
        var (pandit, user) = await SeedAsync(connection);
        var (entry, change, none) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await ExecuteAsync(connection, ScheduleSql.Schedule(pandit), ScheduleSql.Hours(pandit, "Monday", 540, 720), ScheduleSql.Entry(entry, pandit, user), ScheduleSql.Event(change, pandit, 2, user));

        await proof.RefusedAsync(connection, ScheduleSql.Schedule(pandit), MySqlErrors.Duplicate);
        await proof.RefusedAsync(connection, ScheduleSql.Hours(pandit, "Monday", 540, 600), MySqlErrors.Duplicate);
        await proof.RefusedAsync(connection, ScheduleSql.Event(none, pandit, 2, user), MySqlErrors.Duplicate, "IX_pandit_schedule_events_PanditId_ScheduleVersion");
        await proof.RefusedAsync(connection, ScheduleSql.Schedule(none), MySqlErrors.NoReferencedRow, "FK_pandit_schedules_pandits_PanditId");
        await proof.RefusedAsync(connection, ScheduleSql.Hours(none, "Monday", 0, 60), MySqlErrors.NoReferencedRow, "FK_pandit_weekly_hours_pandit_schedules_PanditId");
        await proof.RefusedAsync(connection, ScheduleSql.Entry(none, none, user), MySqlErrors.NoReferencedRow, "FK_pandit_calendar_entries_pandit_schedules_PanditId");
        await proof.RefusedAsync(connection, ScheduleSql.Entry(none, pandit, none), MySqlErrors.NoReferencedRow, "FK_pandit_calendar_entries_users_CreatedByUserId");
        await proof.RefusedAsync(connection, ScheduleSql.Event(none, none, 3, user), MySqlErrors.NoReferencedRow, "FK_pandit_schedule_events_pandit_schedules_PanditId");
        await proof.RefusedAsync(connection, ScheduleSql.Event(none, pandit, 3, none), MySqlErrors.NoReferencedRow, "FK_pandit_schedule_events_users_ActorUserId");
        foreach (var sql in new[] { $"DELETE FROM `pandit_schedules` WHERE `PanditId` = '{pandit}'", $"DELETE FROM `pandits` WHERE `Id` = '{pandit}'", $"DELETE FROM `users` WHERE `Id` = '{user}'" }) await proof.RefusedAsync(connection, sql, MySqlErrors.RowIsReferenced);
        Assert.Empty(await ShopMigrationKit.RowsAsync(connection, $"SELECT `CONSTRAINT_NAME` FROM information_schema.REFERENTIAL_CONSTRAINTS WHERE `CONSTRAINT_SCHEMA` = DATABASE() AND `TABLE_NAME` IN ('{string.Join("', '", NewTables)}') AND `DELETE_RULE` <> 'RESTRICT'"));

        var covered = new HashSet<string>(StringComparer.Ordinal);
        await AcceptAsync("pandit_schedules", "`TravelBufferMinutes` = 0", "`TravelBufferMinutes` = 240");
        await RefuseAsync("pandit_schedules", "CK_pandit_schedules_travel_buffer", "`TravelBufferMinutes` = -15", "`TravelBufferMinutes` = 255", "`TravelBufferMinutes` = 50");
        await RefuseAsync("pandit_schedules", "CK_pandit_schedules_time_zone", "`TimeZoneId` = ' '");
        await RefuseAsync("pandit_schedules", "CK_pandit_schedules_version", "`Version` = 1");
        await AcceptAsync("pandit_weekly_hours", "`StartMinute` = 0, `EndMinute` = 1440", "`Weekday` = 'Sunday'");
        await RefuseAsync("pandit_weekly_hours", "CK_pandit_weekly_hours_weekday", "`Weekday` = 'monday'", "`Weekday` = 'Funday'");
        await RefuseAsync("pandit_weekly_hours", "CK_pandit_weekly_hours_period", "`EndMinute` = 540", "`EndMinute` = 1455", "`StartMinute` = -15", "`StartMinute` = 545", "`EndMinute` = 725");
        await AcceptAsync("pandit_calendar_entries", "`Kind` = 'Holiday', `LastDate` = '2027-01-20'", "`Kind` = 'Unavailable', `StartMinute` = 0, `EndMinute` = 60", "`Kind` = 'SpecialHours', `StartMinute` = 0, `EndMinute` = 1440", $"`CancelledAtUtc` = '2026-12-31', `CancelledByUserId` = '{user}'");
        await RefuseAsync("pandit_calendar_entries", "CK_pandit_calendar_entries_kind", "`Kind` = 'dayoff'", "`Kind` = 'Festival'");
        await RefuseAsync("pandit_calendar_entries", "CK_pandit_calendar_entries_days", "`LastDate` = '2027-01-09'");
        await RefuseAsync("pandit_calendar_entries", "CK_pandit_calendar_entries_times", "`StartMinute` = 0, `EndMinute` = 60", "`StartMinute` = 0", "`Kind` = 'Unavailable'", "`Kind` = 'SpecialHours', `StartMinute` = 0", "`Kind` = 'Unavailable', `EndMinute` = 60",
            "`Kind` = 'Unavailable', `StartMinute` = 60, `EndMinute` = 60", "`Kind` = 'Unavailable', `StartMinute` = 5, `EndMinute` = 60", "`Kind` = 'Unavailable', `StartMinute` = 0, `EndMinute` = 60, `LastDate` = '2027-01-11'");
        await RefuseAsync("pandit_calendar_entries", "CK_pandit_calendar_entries_cancelled", "`CancelledAtUtc` = '2026-12-31'", $"`CancelledByUserId` = '{user}'");
        await AcceptAsync("pandit_schedule_events", "`Action` = 'SettingsChanged', `ActorKind` = 'Administrator'", "`Action` = 'EntryCancelled'");
        await RefuseAsync("pandit_schedule_events", "CK_pandit_schedule_events_action", "`Action` = 'Deleted'", "`Action` = 'hourschanged'");
        await RefuseAsync("pandit_schedule_events", "CK_pandit_schedule_events_actor", "`ActorKind` = 'System'");
        await RefuseAsync("pandit_schedule_events", "CK_pandit_schedule_events_settings", "`Action` = 'SettingsChanged'");
        await RefuseAsync("pandit_schedule_events", "CK_pandit_schedule_events_version", "`ScheduleVersion` = 1");
        await RefuseAsync("pandit_schedule_events", "CK_pandit_schedule_events_summary", "`Summary` = ''");
        var all = await ShopMigrationKit.RowsAsync(connection, "SELECT `CONSTRAINT_NAME` FROM information_schema.TABLE_CONSTRAINTS WHERE `CONSTRAINT_SCHEMA` = DATABASE() AND `CONSTRAINT_TYPE` = 'CHECK' AND `TABLE_NAME` IN ('" + string.Join("', '", NewTables) + "')");
        Assert.Equal(all.Select(row => row[0]).Order(StringComparer.Ordinal), covered.Order(StringComparer.Ordinal));

        // Each table has exactly one row.
        async Task AcceptAsync(string table, params string[] changes)
        {
            foreach (var sql in changes)
            {
                await ExecuteAsync(connection, "START TRANSACTION");
                await proof.AcceptedAsync(connection, $"UPDATE `{table}` SET {sql}");
                await ExecuteAsync(connection, "ROLLBACK");
            }
        }
        async Task RefuseAsync(string table, string constraint, params string[] changes)
        {
            covered.Add(constraint);
            foreach (var sql in changes) await proof.RefusedAsync(connection, $"UPDATE `{table}` SET {sql}", MySqlErrors.Check, constraint);
        }
    }

    [Fact]
    public void TheMigrationTouchesNoExistingTable()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "src", "Dharma.Infrastructure"))) folder = folder.Parent;
        var code = File.ReadAllText(Path.Combine(folder!.FullName, "src", "Dharma.Infrastructure", "Persistence", "Migrations", ScheduleMigration + ".cs"));
        var up = code[code.IndexOf("void Up(", StringComparison.Ordinal)..code.IndexOf("void Down(", StringComparison.Ordinal)];
        Assert.Equal(["CreateIndex", "CreateTable"], Regex.Matches(up, @"migrationBuilder\.(\w+)").Select(match => match.Groups[1].Value).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(NewTables, Regex.Matches(up, @"CreateTable\(\s*name: ""(\w+)""").Select(match => match.Groups[1].Value).Order(StringComparer.Ordinal));
        Assert.All(Regex.Matches(up, @"\btable: ""(\w+)"""), match => Assert.Contains(match.Groups[1].Value, NewTables));
    }
}

/// <summary>What a runtime account can do with the schedules after scripts/db/runtime-user-grants.sql, and what it cannot.</summary>
[Collection(RuntimeGrantsTestGroup.Name)]
public sealed class PanditScheduleGrantsMySqlTests(RuntimeGrantsFixture fixture, ITestOutputHelper output) : IClassFixture<RuntimeGrantsFixture>, IAsyncLifetime
{
    public async Task InitializeAsync() => fixture.Root = await fixture.OpenRootAsync();

    public async Task DisposeAsync() => await fixture.Root.DisposeAsync();

    [Fact]
    public async Task TheRuntimeAccount_WritesSchedules_ButOnlyAddsToTheirHistory()
    {
        await using var account = await fixture.CreateAccountAsync();
        await fixture.CallAsync(account);
        await using var app = await account.OpenAsync();
        var proof = new SqlProof("Schedule grants", output);
        var (pandit, entry, user) = (Guid.NewGuid(), Guid.NewGuid(), fixture.Seeded.PartnerOwnerId);
        await proof.AcceptedAsync(app, "START TRANSACTION", 0);
        foreach (var sql in new[]
                 {
                     PanditProviderSchemaMySqlTests.OldPandit(pandit), ScheduleSql.Schedule(pandit), ScheduleSql.Hours(pandit, "Monday", 540, 720), ScheduleSql.Entry(entry, pandit, user), ScheduleSql.Event(Guid.NewGuid(), pandit, 2, user),
                     $"UPDATE `pandit_schedules` SET `Version` = 3 WHERE `PanditId` = '{pandit}'", $"UPDATE `pandit_calendar_entries` SET `CancelledAtUtc` = '2026-12-31', `CancelledByUserId` = '{user}' WHERE `Id` = '{entry}'",
                     $"UPDATE `pandit_weekly_hours` SET `EndMinute` = 780 WHERE `PanditId` = '{pandit}'", $"DELETE FROM `pandit_weekly_hours` WHERE `PanditId` = '{pandit}'"
                 }) await proof.AcceptedAsync(app, sql);
        foreach (var sql in new[] { "UPDATE `pandit_schedule_events` SET `Summary` = 'x'", "DELETE FROM `pandit_schedule_events`", "TRUNCATE TABLE `pandit_schedule_events`", "DROP TABLE `pandit_schedules`" })
            await proof.RefusedAsync(app, sql, MySqlErrors.NoPrivilege);
        await proof.AcceptedAsync(app, "ROLLBACK", 0);
    }
}
