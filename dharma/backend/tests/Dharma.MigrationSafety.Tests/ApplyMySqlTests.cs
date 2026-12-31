using Dharma.Infrastructure.Persistence;
using Dharma.Migrator;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace Dharma.MigrationSafety.Tests;

/// <summary><c>dharma-migrate</c> on the isolated server.</summary>
public sealed class ApplyMySqlTests
{
    [Fact]
    public async Task Apply_RunsTheReviewedRange_Once()
    {
        await using var database = await SafetyDatabase.CreateAsync(SafetyDatabase.BeforeLast);
        Assert.Equal(SafetyDatabase.BeforeLast, (await database.HistoryAsync())[^1]);

        var run = await database.ApplyAsync(SafetyDatabase.BeforeLast, SafetyDatabase.Last);
        Assert.True(run.ExitCode == MigrationCommand.Succeeded, run.All);
        Assert.Equal(14, (await database.HistoryAsync()).Count);
        Assert.Single(await database.ReadAsync("SHOW COLUMNS FROM pooja_shops LIKE 'OperatedBy'"));

        await AssertRefusedAsync(database, "Unexpected migration history", () => database.ApplyAsync(SafetyDatabase.BeforeLast, SafetyDatabase.Last));
    }

    [Fact]
    public async Task Apply_RefusesEveryUnexpectedTargetHistoryAndScript_WithoutAChange()
    {
        await using var database = await SafetyDatabase.CreateAsync(SafetyDatabase.BeforeLast);
        await using var other = await SafetyDatabase.CreateAsync();
        Task<Run> Apply(Action<Dictionary<string, string>> change) => database.ApplyAsync(SafetyDatabase.BeforeLast, SafetyDatabase.Last, change);

        // Another server, another database.
        await AssertRefusedAsync(database, "It is another server", () => Apply(options => options["--server-uuid"] = Guid.NewGuid().ToString()));
        await AssertRefusedAsync(database, "--database is not the database", () => Apply(options => options["--database"] = other.Name));

        // A script that was altered, replaced, or never reviewed.
        await AssertRefusedAsync(database, "changed after the review", () => Apply(options => File.AppendAllText(options["--script"], "\nDROP TABLE users;")));
        await AssertRefusedAsync(database, "changed after the review", () => Apply(options => options["--script-sha256"] = new string('0', 64)));
        await AssertRefusedAsync(database, "not the SQL that this build would run", () => Apply(options =>
        {
            File.AppendAllText(options["--script"], "\nDROP TABLE users;");
            options["--script-sha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(options["--script"])));
        }));
        await AssertRefusedAsync(database, "not the SQL that this build would run", () => Apply(options => options["--from"] = "20261214085603_AddAdminAuditEvents"));
        await AssertRefusedAsync(database, "script file could not be read", () => Apply(options => options["--script"] += ".missing"));

        // A correct script for another starting point.
        await AssertRefusedAsync(database, "Unexpected migration history", () => database.ApplyAsync("20261214085603_AddAdminAuditEvents", SafetyDatabase.Last));
        await AssertRefusedAsync(database, "Unexpected migration history", () => database.ApplyAsync(MigrationScript.Empty, SafetyDatabase.Last));

        // A history that this build does not know, and one with a gap.
        await database.ExecuteAsync("INSERT INTO `__EFMigrationsHistory` VALUES ('20261214100000_Unknown', '8.0.20')");
        await AssertRefusedAsync(database, "1 of them unknown to this build", () => Apply(_ => { }));
        await database.ExecuteAsync("DELETE FROM `__EFMigrationsHistory` WHERE MigrationId = '20261214100000_Unknown'");
        await database.ExecuteAsync("DELETE FROM `__EFMigrationsHistory` WHERE MigrationId LIKE '%AddBookingSlots'");
        await AssertRefusedAsync(database, "Unexpected migration history", () => Apply(_ => { }));
    }

    [Fact]
    public async Task Apply_RefusesTablesWithoutAHistory_AndADatabaseThatDoesNotExist()
    {
        await using var database = await SafetyDatabase.CreateAsync();
        await database.ExecuteAsync("CREATE TABLE something (Id int)");
        await AssertRefusedAsync(database, "It is not empty", () => database.ApplyAsync(MigrationScript.Empty, SafetyDatabase.Last));

        await database.ServerAsync($"DROP DATABASE `{database.Name}`");
        Assert.Equal(MigrationCommand.Refused, (await database.ApplyAsync(MigrationScript.Empty, SafetyDatabase.Last)).ExitCode);
        Assert.Equal(0L, await database.ServerAsync($"SELECT COUNT(*) FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = '{database.Name}'"));
    }

    [Fact]
    public async Task Apply_AtTheSameTime_RunsExactlyOnce()
    {
        await using var database = await SafetyDatabase.CreateAsync(SafetyDatabase.BeforeLast);

        // Certain: another session holds the lock.
        await using (var holder = new MySqlConnection(new MySqlConnectionStringBuilder(database.ConnectionString) { Pooling = false }.ConnectionString))
        {
            await holder.OpenAsync();
            await using var command = new MySqlCommand("SELECT GET_LOCK(CONCAT('dharma-migrate:', LEFT(SHA2(DATABASE(), 256), 32)), 0)", holder);
            Assert.Equal(1L, await command.ExecuteScalarAsync());
            await AssertRefusedAsync(database, "Another dharma-migrate is working", () => database.ApplyAsync(SafetyDatabase.BeforeLast, SafetyDatabase.Last));

            // The lock belongs to one database only.
            await using var other = await SafetyDatabase.CreateAsync();
            Assert.Equal(MigrationCommand.Succeeded, (await other.ApplyAsync(MigrationScript.Empty, "20260910110046_InitialFoundation")).ExitCode);
        }

        // Real: six commands start together.
        var runs = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => database.ApplyAsync(SafetyDatabase.BeforeLast, SafetyDatabase.Last))));
        Assert.Single(runs, run => run.ExitCode == MigrationCommand.Succeeded);
        Assert.Equal(5, runs.Count(run => run.ExitCode == MigrationCommand.Refused));
        Assert.Equal(14, (await database.HistoryAsync()).Count);
    }

    [Fact]
    public async Task Apply_ThatFailsMidway_SaysSo_AndIsNotCalledRefused()
    {
        await using var database = await SafetyDatabase.CreateAsync(SafetyDatabase.BeforeLast);
        await database.ExecuteAsync("ALTER TABLE pooja_shops ADD COLUMN City int NULL");
        var run = await database.ApplyAsync(SafetyDatabase.BeforeLast, SafetyDatabase.Last);
        Assert.Equal(MigrationCommand.Failed, run.ExitCode);
        Assert.Contains("MySQL error 1060", run.Error, StringComparison.Ordinal);
        Assert.Contains("Restore the backup", run.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("Done.", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Status_ReportsTheHistory_AndChangesNothing()
    {
        await using var database = await SafetyDatabase.CreateAsync(SafetyDatabase.Last);
        var before = await database.FingerprintAsync();
        var run = await Run.CommandAsync(database.ConnectionString, "status", "--target", "isolated-test", "--database", database.Name);
        Assert.Equal(MigrationCommand.Succeeded, run.ExitCode);
        Assert.Contains(database.ServerUuid, run.Output, StringComparison.Ordinal);
        Assert.Contains($"Applied: 14, last: {SafetyDatabase.Last}", run.Output, StringComparison.Ordinal);
        Assert.Contains("pending     20261216070847_AddInventoryItemsAndMovements", run.Output, StringComparison.Ordinal);
        Assert.Equal(before, await database.FingerprintAsync());
    }

    [Fact]
    public async Task Seed_NeedsACompleteHistory_AndWritesOnlyRows()
    {
        await using var database = await SafetyDatabase.CreateAsync(SafetyDatabase.Last);
        Task<Run> Seed(string uuid) => Run.CommandAsync(database.ConnectionString, "seed", "--target", "isolated-test", "--database", database.Name, "--server-uuid", uuid);
        await AssertRefusedAsync(database, "Unexpected migration history", () => Seed(database.ServerUuid));

        await PretendToBeCompleteAsync(database);
        await AssertRefusedAsync(database, "It is another server", () => Seed("another"));
        var definitions = await DefinitionsAsync(database);
        for (var repeat = 0; repeat < 2; repeat++)
        {
            var run = await Seed(database.ServerUuid);
            Assert.True(run.ExitCode == MigrationCommand.Succeeded, run.All);
            Assert.Equal(["1"], await database.ReadAsync("SELECT COUNT(*) FROM pooja_shops"));
        }

        Assert.Equal(definitions, await DefinitionsAsync(database));
    }

    [Fact]
    public async Task ARefusedLogin_PrintsNeitherAccountNorPassword()
    {
        await using var database = await SafetyDatabase.CreateAsync();
        var wrong = new MySqlConnectionStringBuilder(database.ConnectionString) { UserID = "nobody_here", Password = "wrong-pass-123" }.ConnectionString;
        var run = await Run.CommandAsync(wrong, "status", "--target", "isolated-test", "--database", database.Name);
        Assert.Equal(MigrationCommand.Refused, run.ExitCode);
        Assert.DoesNotContain("nobody_here", run.All, StringComparison.Ordinal);
        Assert.DoesNotContain("wrong-pass-123", run.All, StringComparison.Ordinal);
    }

    /// <summary>
    /// Adds the ids of the missing migrations to the history without running them: these tests must not apply them. The seeders and the
    /// schema check need only the history and tables that already exist, and the columns that AddPanditProviders adds to one of them.
    /// </summary>
    internal static async Task PretendToBeCompleteAsync(SafetyDatabase database)
    {
        await using var context = DharmaDbContextFactory.CreateOffline();
        foreach (var id in context.Database.GetMigrations().Except(await database.HistoryAsync()))
            await database.ExecuteAsync($"INSERT INTO `__EFMigrationsHistory` VALUES ('{id}', '8.0.20')");
        await database.ExecuteAsync("ALTER TABLE `pandits` ADD `OrganizationId` char(36) NULL, ADD `VerificationStatus` varchar(20) NULL, ADD `VerificationNumber` int NOT NULL DEFAULT 0, " +
            "ADD `VerifiedAtUtc` datetime(6) NULL, ADD `VerifiedByUserId` char(36) NULL, ADD `Version` bigint NOT NULL DEFAULT 1");
    }

    private static async Task<List<string>> DefinitionsAsync(SafetyDatabase database) =>
        await database.ReadAsync("SELECT TABLE_NAME, COLUMN_NAME, COLUMN_TYPE, IS_NULLABLE, COLUMN_DEFAULT FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() ORDER BY 1, 2");

    private static async Task AssertRefusedAsync(SafetyDatabase database, string reason, Func<Task<Run>> command)
    {
        var before = await database.FingerprintAsync();
        var run = await command();
        Assert.True(run.ExitCode == MigrationCommand.Refused, run.All);
        Assert.Contains(reason, run.Error, StringComparison.Ordinal);
        Assert.Equal(before, await database.FingerprintAsync());
    }
}
