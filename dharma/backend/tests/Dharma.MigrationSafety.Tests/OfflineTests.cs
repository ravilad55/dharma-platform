using Dharma.Infrastructure.Persistence;
using Dharma.Migrator;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using MigrationCommand = Dharma.Migrator.MigrationCommand;

namespace Dharma.MigrationSafety.Tests;

/// <summary>What is refused before any server is contacted. These tests need no database.</summary>
public sealed class OfflineTests
{
    private const string Secret = "s3cret-value";
    private const string Account = "operator_account";
    private const string Isolated = $"Server=127.0.0.1;Port=3307;Database=dharma_it_x;User={Account};Password={Secret};";

    public static TheoryData<string?> UnusableConnections => new()
    {
        null, "", "  ",
        $"not a connection string {Secret}",
        $"Server=127.0.0.1;Port=many;Database=dharma_it_x;User={Account};Password={Secret};",
        $"Port=3307;Database=dharma_it_x;User={Account};Password={Secret};",
        $"Server=127.0.0.1;Database=dharma_it_x;User={Account};Password={Secret};",
        $"Server=127.0.0.1;Port=3307;User={Account};Password={Secret};",
        $"Server=127.0.0.1;Port=3307;Database=dharma_it_x;Password={Secret};",
        $"Server=127.0.0.1;Port=3307;Database=dharma_it_x;User={Account};",
        $"Server=127.0.0.1;Port=3306;Database=dharma_it_x;User={Account};Password={Secret};",
        $"Server=127.0.0.1;Port=3307;Database=dharma;User={Account};Password={Secret};",
        $"Server=127.0.0.1;Port=3307;Database=dharma_it_;User={Account};Password={Secret};",
        $"Server=localhost;Port=3307;Database=dharma_it_x;User={Account};Password={Secret};",
        $"Server=127.0.0.1,db.example.invalid;Port=3307;Database=dharma_it_x;User={Account};Password={Secret};",
        $"Server=db.example.invalid;Port=3307;Database=dharma_it_x;User={Account};Password={Secret};",
        $"Server=127.0.0.1;Port=3307;Database=dharma_it_x;User={Account};Password={Secret};Protocol=Pipe;",
        $"Server=localhost;Port=3306;Database=dharma;User={Account};Password={Secret};"
    };

    [Theory]
    [MemberData(nameof(UnusableConnections))]
    public void DesignTimeFactory_RefusesAMissingIncompleteOrUnexpectedTarget_WithoutPrintingIt(string? connection)
    {
        var error = Assert.Throws<DatabaseTargetException>(() => DatabaseTarget.IsolatedTest.Accept(connection, DharmaDbContextFactory.ConnectionVariable));
        AssertNoSecret(error.ToString());

        // The factory itself, through the environment that the EF tools have.
        WithDesignTimeConnection(connection, () => AssertNoSecret(Assert.Throws<DatabaseTargetException>(() => new DharmaDbContextFactory().CreateDbContext([])).ToString()));
    }

    [Fact]
    public void DesignTimeFactory_IgnoresTheConnectionStringOfTheApis()
    {
        var before = Environment.GetEnvironmentVariable("ConnectionStrings__Default");
        Environment.SetEnvironmentVariable("ConnectionStrings__Default", Isolated);
        try
        {
            WithDesignTimeConnection(null, () => Assert.Throws<DatabaseTargetException>(() => new DharmaDbContextFactory().CreateDbContext([])));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ConnectionStrings__Default", before);
        }
    }

    [Fact]
    public void DesignTimeFactory_AcceptsAnIsolatedDatabase_AndRefusesAReplacedConnection()
    {
        WithDesignTimeConnection(Isolated, () =>
        {
            using var context = new DharmaDbContextFactory().CreateDbContext([]);
            Assert.Equal("dharma_it_x", context.Database.GetDbConnection().Database);

            // This is what "dotnet ef database update --connection ..." does. Port 1 has no server, so a missing check would not reach one either.
            context.Database.SetConnectionString($"Server=127.0.0.1;Port=1;Database=dharma;User={Account};Password={Secret};AllowUserVariables=True;UseAffectedRows=False");
            AssertNoSecret(Assert.Throws<DatabaseTargetException>(() => context.GetService<IMigrator>().Migrate()).ToString());
            AssertNoSecret(Assert.Throws<DatabaseTargetException>(() => context.Database.EnsureDeleted()).ToString());
        });
    }

    [Fact]
    public async Task DesignTimeFactory_Offline_GeneratesSql_ButOpensNoConnection()
    {
        await using var context = new DharmaDbContextFactory().CreateDbContext([DharmaDbContextFactory.OfflineArgument]);
        Assert.Contains("CREATE TABLE", context.GetService<IMigrator>().GenerateScript(), StringComparison.Ordinal);
        await Assert.ThrowsAsync<DatabaseTargetException>(() => context.Database.MigrateAsync());
        Assert.Throws<DatabaseTargetException>(() => context.Database.OpenConnection());
        Assert.Throws<DatabaseTargetException>(() => new DharmaDbContextFactory().CreateDbContext(["--ofline"]));
    }

    [Theory]
    [MemberData(nameof(UnusableConnections))]
    public async Task Command_RefusesAMissingIncompleteOrUnexpectedConnection_WithoutPrintingIt(string? connection)
    {
        foreach (var command in new[] { "status", "seed" })
        {
            string[] identity = command == "seed" ? ["--server-uuid", "any"] : [];
            var run = await Run.CommandAsync(connection, [command, "--target", "isolated-test", "--database", "dharma_it_x", .. identity]);
            AssertRefused(run);
        }

        AssertRefused(await Run.CommandAsync(connection, Apply("isolated-test")));
    }

    [Theory]
    [InlineData("production")]
    [InlineData("staging")]
    [InlineData("Development")]
    [InlineData("isolated-test ")]
    public async Task Command_RefusesAnUnknownOrUnconfiguredTarget(string target)
    {
        AssertRefused(await Run.CommandAsync(Isolated, Apply(target)));
        AssertRefused(await Run.CommandAsync(Isolated, "status", "--target", target, "--database", "dharma_it_x"));
    }

    [Fact]
    public async Task Command_RefusesTheIsolatedServerAsDevelopment() => AssertRefused(await Run.CommandAsync(Isolated, Apply("development")));

    [Fact]
    public async Task Command_NeedsEveryOption_AndNoOther()
    {
        AssertRefused(await Run.CommandAsync(Isolated));
        AssertRefused(await Run.CommandAsync(Isolated, "migrate"));
        var complete = Apply("isolated-test");
        for (var option = 1; option < complete.Length; option += 2)
        {
            var run = await Run.CommandAsync(Isolated, [.. complete[..option], .. complete[(option + 2)..]]);
            AssertRefused(run);
            Assert.Contains($"Missing: {complete[option]}", run.Error, StringComparison.Ordinal);
        }

        AssertRefused(await Run.CommandAsync(Isolated, [.. complete, "--force", "yes"]));
        AssertRefused(await Run.CommandAsync(Isolated, [.. complete, "--target", "isolated-test"]));
        AssertRefused(await Run.CommandAsync(Isolated, [.. complete, Isolated, "x"]));
        AssertRefused(await Run.CommandAsync(Isolated, "status", "--target", "--database", "dharma_it_x"));
    }

    [Fact]
    public async Task Script_NeedsNoConnection_IsTheSameEveryTime_AndNeverOverwritesAFile()
    {
        var file = Path.Combine(Path.GetTempPath(), $"dharma-safety-{Guid.NewGuid():N}.sql");
        try
        {
            string[] args = ["script", "--from", MigrationScript.Empty, "--to", Migrations()[^1], "--output", file];
            var run = await Run.CommandAsync(null, args);
            Assert.True(run.ExitCode == MigrationCommand.Succeeded, run.All);
            var content = await File.ReadAllBytesAsync(file);
            await Task.Delay(1100); // Longer than the resolution of a time stamp in SQL.
            var again = MigrationScript.Generate(MigrationScript.Empty, Migrations()[^1]);
            Assert.Equal(content, again.Content.ToArray());
            Assert.Contains(again.Sha256, run.Output, StringComparison.Ordinal);
            Assert.DoesNotContain((byte)'\r', content);

            AssertRefused(await Run.CommandAsync(null, args));
            Assert.Equal(content, await File.ReadAllBytesAsync(file));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Script_RefusesUnknownMigrations_AndGoingBack()
    {
        var all = Migrations();
        Assert.Throws<MigrationRefusedException>(() => MigrationScript.Generate(all[3], all[3]));
        Assert.Throws<MigrationRefusedException>(() => MigrationScript.Generate(all[3], all[2]));
        Assert.Throws<MigrationRefusedException>(() => MigrationScript.Generate("AddShopOperatingModel", all[^1]));
        Assert.Throws<MigrationRefusedException>(() => MigrationScript.Generate(all[0], "latest"));
        Assert.Throws<MigrationRefusedException>(() => MigrationScript.Generate(all[0], MigrationScript.Empty));
    }

    /// <summary>EF runs statements, a person reviews a script. For every migration, also the ones no test may apply, both must be the same.</summary>
    [Fact]
    public void Script_ContainsExactlyTheStatementsThatEfRuns()
    {
        using var context = DharmaDbContextFactory.CreateOffline();
        var assembly = context.GetService<IMigrationsAssembly>();
        var generator = context.GetService<IMigrationsSqlGenerator>();
        var initializer = context.GetService<IModelRuntimeInitializer>();
        var previous = MigrationScript.Empty;
        foreach (var (id, type) in assembly.Migrations)
        {
            var migration = assembly.CreateMigration(type, context.Database.ProviderName!);
            var model = initializer.Initialize(((IModel?)migration.TargetModel is IMutableModel mutable ? mutable.FinalizeModel() : migration.TargetModel), designTime: true, validationLogger: null);
            var script = Compact(System.Text.Encoding.UTF8.GetString(MigrationScript.Generate(previous, id).Content.Span));
            foreach (var command in generator.Generate(migration.UpOperations, model, MigrationsSqlGenerationOptions.Default))
            {
                var statement = Compact(command.CommandText);
                var at = script.IndexOf(statement, StringComparison.Ordinal);
                Assert.True(at >= 0, $"{id} runs a statement that its script does not contain:\n{command.CommandText}");
                script = script.Remove(at, statement.Length);
            }

            // What is left: the comments, the history table and row, and the transaction around them.
            Assert.DoesNotContain("ALTERTABLE", script, StringComparison.Ordinal);
            Assert.DoesNotContain("UPDATE`", script, StringComparison.Ordinal);
            Assert.DoesNotContain("DROP", script, StringComparison.Ordinal);
            Assert.Equal(1, script.Split("INSERTINTO").Length - 1);
            previous = id;
        }
    }

    private static string Compact(string sql) => string.Concat(sql.Where(character => !char.IsWhiteSpace(character)));

    private static string[] Migrations()
    {
        using var context = DharmaDbContextFactory.CreateOffline();
        return [.. context.Database.GetMigrations()];
    }

    private static string[] Apply(string target) =>
    [
        "apply", "--target", target, "--database", "dharma_it_x", "--server-uuid", "any",
        "--from", SafetyDatabase.BeforeLast, "--to", SafetyDatabase.Last, "--script", "missing.sql", "--script-sha256", "any"
    ];

    private static void AssertRefused(Run run)
    {
        Assert.Equal(MigrationCommand.Refused, run.ExitCode);
        Assert.StartsWith("REFUSED, nothing was changed:", run.Error, StringComparison.Ordinal);
        Assert.Empty(run.Output);
        AssertNoSecret(run.All);
    }

    private static void AssertNoSecret(string text)
    {
        Assert.DoesNotContain(Secret, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Account, text, StringComparison.OrdinalIgnoreCase);
    }

    // The tests of one class run one after the other, and no other class reads this variable.
    private static void WithDesignTimeConnection(string? value, Action action)
    {
        var before = Environment.GetEnvironmentVariable(DharmaDbContextFactory.ConnectionVariable);
        Environment.SetEnvironmentVariable(DharmaDbContextFactory.ConnectionVariable, value);
        try
        {
            action();
        }
        finally
        {
            Environment.SetEnvironmentVariable(DharmaDbContextFactory.ConnectionVariable, before);
        }
    }
}
