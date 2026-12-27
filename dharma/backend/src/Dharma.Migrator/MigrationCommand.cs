using System.Globalization;
using Dharma.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;

namespace Dharma.Migrator;

/// <summary>
/// <c>dharma-migrate</c>. Every check comes before the first change; one that fails ends the command with <see cref="Refused"/> and an
/// unchanged database. Nothing is guessed: there is no default target, and the settings of the APIs are not read.
/// </summary>
public sealed class MigrationCommand(TextWriter output, TextWriter error, Func<string, string?> readVariable)
{
    public const string ConnectionVariable = "DHARMA_MIGRATION_CONNECTION";

    public const int Succeeded = 0;
    /// <summary>It failed while it was changing the database.</summary>
    public const int Failed = 1;
    /// <summary>Refused before any change.</summary>
    public const int Refused = 2;

    // Schema changes on large tables take far longer than the driver's 30 seconds, and stopping one midway is worse than waiting.
    private const uint CommandTimeoutSeconds = 4 * 60 * 60;

    // Access denied (names the account), and errors that quote stored values.
    private static readonly int[] ErrorsWithSensitiveText = [1044, 1045, 1062, 1142, 1143, 1292, 1366, 1370];

    private const string Usage = """
        dharma-migrate status --target <name> --database <name>
        dharma-migrate script --from <migration> --to <migration> --output <new file>
        dharma-migrate apply  --target <name> --database <name> --server-uuid <uuid>
                              --from <migration> --to <migration> --script <file> --script-sha256 <hash>
        dharma-migrate seed   --target <name> --database <name> --server-uuid <uuid>

        Targets: isolated-test, development. "--from empty" is a database without tables.
        All commands except script read the connection string from DHARMA_MIGRATION_CONNECTION.
        """;

    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        var options = args.Skip(1).ToArray();
        try
        {
            switch (args.Count == 0 ? null : args[0])
            {
                case "status": await StatusAsync(new CommandLine(options, "--target", "--database"), cancellationToken); return Succeeded;
                case "script": await ScriptAsync(new CommandLine(options, "--from", "--to", "--output"), cancellationToken); return Succeeded;
                case "apply":
                    return await ApplyAsync(new CommandLine(options, "--target", "--database", "--server-uuid", "--from", "--to", "--script", "--script-sha256"), cancellationToken);
                case "seed": return await SeedAsync(new CommandLine(options, "--target", "--database", "--server-uuid"), cancellationToken);
                default: throw new MigrationRefusedException($"No command given, or an unknown one.\n\n{Usage}");
            }
        }
        catch (Exception exception) when (exception is MigrationRefusedException or DatabaseTargetException)
        {
            await error.WriteLineAsync($"REFUSED, nothing was changed: {exception.Message}");
        }
        catch (MySqlException exception)
        {
            await error.WriteLineAsync($"REFUSED, nothing was changed: {Describe(exception)}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync($"REFUSED, nothing was changed: the script file could not be read or written ({exception.GetType().Name}). An existing file is never overwritten.");
        }

        return Refused;
    }

    private async Task StatusAsync(CommandLine options, CancellationToken cancellationToken)
    {
        await using var connection = await ConnectAsync(options, expectedServer: null, cancellationToken);
        await ExecuteAsync(connection, "SET SESSION TRANSACTION READ ONLY", cancellationToken);
        await using var context = CreateContext(connection);
        var applied = await HistoryAsync(context, cancellationToken);
        var known = context.Database.GetMigrations().ToArray();

        await output.WriteLineAsync($"Applied: {applied.Length}, last: {applied.LastOrDefault() ?? MigrationScript.Empty}");
        foreach (var id in known.Except(applied)) await output.WriteLineAsync($"  pending     {id}");
        foreach (var id in applied.Except(known)) await output.WriteLineAsync($"  UNEXPECTED  {id}");
        if (!applied.SequenceEqual(known.Take(applied.Length)))
            await output.WriteLineAsync("The history has gaps or migrations that this build does not know. apply will refuse it.");
    }

    private async Task ScriptAsync(CommandLine options, CancellationToken cancellationToken)
    {
        var script = MigrationScript.Generate(options["--from"], options["--to"]);
        await using (var file = new FileStream(options["--output"], FileMode.CreateNew, FileAccess.Write))
            await file.WriteAsync(script.Content, cancellationToken);

        foreach (var id in script.Applied) await output.WriteLineAsync($"  contains {id}");
        await output.WriteLineAsync($"SHA-256: {script.Sha256}");
        await output.WriteLineAsync("Review the file, then record this hash. No database was contacted.");
    }

    private async Task<int> ApplyAsync(CommandLine options, CancellationToken cancellationToken)
    {
        // Everything that needs no server comes first.
        var target = DatabaseTarget.Find(options["--target"]);
        target.Accept(readVariable(ConnectionVariable), ConnectionVariable);
        var script = MigrationScript.Generate(options["--from"], options["--to"]);
        script.RequireReviewed(await File.ReadAllBytesAsync(options["--script"], cancellationToken), options["--script-sha256"]);

        await using var connection = await ConnectAsync(options, options["--server-uuid"], cancellationToken);
        await LockAsync(connection, cancellationToken);
        await using var context = CreateContext(connection);
        await RequireHistoryAsync(context, script.Before, cancellationToken);
        if (script.Before.Count == 0 && await CountTablesAsync(connection, cancellationToken) > 0)
            throw new MigrationRefusedException("The database has tables but no migration history. It is not empty.");

        await output.WriteLineAsync($"Applying {script.Applied.Count} migration(s), script {script.Sha256}.");
        string? problem = null;
        try
        {
            // Not cancellable: MySQL commits every schema statement at once, so an interrupted migration stays half done.
            // The history was compared above and the lock is held, so EF runs exactly the statements of the reviewed script.
            await context.GetService<IMigrator>().MigrateAsync(options["--to"], CancellationToken.None);
        }
#pragma warning disable CA1031 // Whatever went wrong, the operator must learn that the database may be half migrated.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            problem = exception is MySqlException mySql ? Describe(mySql) : exception.GetType().Name;
        }

        problem ??= await VerifyAsync(context, [.. script.Before, .. script.Applied]);
        if (problem is not null)
        {
            await error.WriteLineAsync($"FAILED while changing the database: {problem}");
            await error.WriteLineAsync("The schema may be half migrated. Do not repeat the command and do not repair by hand. Restore the backup into an empty database.");
            return Failed;
        }

        await output.WriteLineAsync($"Done. The last migration is {options["--to"]}.");
        await output.WriteLineAsync("Next: run dharma_grant_runtime_privileges (scripts/db/runtime-user-grants.sql) for the runtime accounts.");
        return Succeeded;
    }

    private async Task<int> SeedAsync(CommandLine options, CancellationToken cancellationToken)
    {
        await using var connection = await ConnectAsync(options, options["--server-uuid"], cancellationToken);
        await LockAsync(connection, cancellationToken);
        await using var context = CreateContext(connection);
        await RequireHistoryAsync(context, context.Database.GetMigrations().ToArray(), cancellationToken);

        var services = new ServiceCollection();
        services.AddDbContext<DharmaDbContext>(builder => builder.UseMySql(connection, DharmaDbContextFactory.ServerVersion));
        await using var provider = services.BuildServiceProvider();
        try
        {
            await provider.SeedDevelopmentCatalogAsync(cancellationToken);
            await provider.SeedDevelopmentPanditsAsync(cancellationToken);
        }
#pragma warning disable CA1031 // As in ApplyAsync: rows may have been written.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            await error.WriteLineAsync($"FAILED while writing the development data ({exception.GetType().Name}). The schema was not touched.");
            return Failed;
        }

        await output.WriteLineAsync("Done. The development data is present; existing data was kept.");
        return Succeeded;
    }

    /// <summary>One open connection to the named database on the named server. It lives as long as the command and holds the lock.</summary>
    private async Task<MySqlConnection> ConnectAsync(CommandLine options, string? expectedServer, CancellationToken cancellationToken)
    {
        var target = DatabaseTarget.Find(options["--target"]);
        var settings = target.Accept(readVariable(ConnectionVariable), ConnectionVariable);
        if (settings.Database != options["--database"])
            throw new MigrationRefusedException($"--database is not the database in {ConnectionVariable}.");
        settings.DefaultCommandTimeout = CommandTimeoutSeconds;

        var connection = new MySqlConnection(settings.ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            var server = await ScalarAsync(connection, "SELECT @@server_uuid", cancellationToken);
            var database = await ScalarAsync(connection, "SELECT DATABASE()", cancellationToken);
            if (expectedServer is not null && !string.Equals(server, expectedServer, StringComparison.OrdinalIgnoreCase))
                throw new MigrationRefusedException("The server does not have the identity in --server-uuid. It is another server.");
            if (database != options["--database"])
                throw new MigrationRefusedException("The server opened another database than --database.");

            await output.WriteLineAsync($"Target {target.Name}, database {database}, server {server}");
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>MySQL frees the lock when the connection ends, also after a crash.</summary>
    private static async Task LockAsync(MySqlConnection connection, CancellationToken cancellationToken)
    {
        if (await ScalarAsync(connection, "SELECT GET_LOCK(CONCAT('dharma-migrate:', LEFT(SHA2(DATABASE(), 256), 32)), 0)", cancellationToken) != "1")
            throw new MigrationRefusedException("Another dharma-migrate is working on this database.");
    }

    private static async Task RequireHistoryAsync(DharmaDbContext context, IReadOnlyList<string> expected, CancellationToken cancellationToken)
    {
        var applied = await HistoryAsync(context, cancellationToken);
        if (applied.SequenceEqual(expected)) return;
        var unknown = applied.Except(context.Database.GetMigrations()).Count();
        throw new MigrationRefusedException(
            $"Unexpected migration history. Expected {expected.Count} migration(s) up to {(expected.Count == 0 ? MigrationScript.Empty : expected[^1])}, " +
            $"found {applied.Length} up to {applied.LastOrDefault() ?? MigrationScript.Empty}, {unknown} of them unknown to this build. See dharma-migrate status.");
    }

    private static async Task<string?> VerifyAsync(DharmaDbContext context, string[] expected)
    {
        try
        {
            return (await HistoryAsync(context, CancellationToken.None)).SequenceEqual(expected) ? null : "the migration history is not the expected one afterwards.";
        }
        catch (MySqlException exception)
        {
            return $"the result could not be checked. {Describe(exception)}";
        }
    }

    private static async Task<string[]> HistoryAsync(DharmaDbContext context, CancellationToken cancellationToken) =>
        [.. await context.Database.GetAppliedMigrationsAsync(cancellationToken)];

    private static async Task<long> CountTablesAsync(MySqlConnection connection, CancellationToken cancellationToken) =>
        long.Parse((await ScalarAsync(connection, "SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE()", cancellationToken))!, CultureInfo.InvariantCulture);

    private static DharmaDbContext CreateContext(MySqlConnection connection) =>
        new(new DbContextOptionsBuilder<DharmaDbContext>().UseMySql(connection, DharmaDbContextFactory.ServerVersion).Options);

    private static async Task<string?> ScalarAsync(MySqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new MySqlCommand(sql, connection);
        return Convert.ToString(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
    }

    private static async Task ExecuteAsync(MySqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>MySQL's message only where it cannot name the account, the host or stored data.</summary>
    private static string Describe(MySqlException exception) =>
        exception.Number is > 1000 and < 2000 && !ErrorsWithSensitiveText.Contains(exception.Number) ? $"MySQL error {exception.Number}: {exception.Message}"
        : exception.Number == 1045 ? "MySQL error 1045: the login was refused."
        : exception.Number is > 1000 and < 2000 ? $"MySQL error {exception.Number}."
        : exception.Number >= 3000 ? $"MySQL error {exception.Number}: {exception.Message}"
        : "The server could not be reached, or the connection was lost.";
}
