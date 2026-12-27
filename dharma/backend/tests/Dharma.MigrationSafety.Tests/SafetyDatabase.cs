using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Dharma.Migrator;
using Dharma.Tests.Isolation;
using MySqlConnector;

namespace Dharma.MigrationSafety.Tests;

/// <summary>What a run of the command returned and printed.</summary>
internal sealed record Run(int ExitCode, string Output, string Error)
{
    public string All => Output + Error;

    public static async Task<Run> CommandAsync(string? connection, params string[] args)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exitCode = await new MigrationCommand(output, error, name => name == MigrationCommand.ConnectionVariable ? connection : null).RunAsync(args);
        return new Run(exitCode, output.ToString(), error.ToString());
    }
}

/// <summary>
/// A new database on the isolated server, dropped at the end. It is migrated with the command under test, at most up to
/// <see cref="Last"/>: the migrations after that one are pending on Development, and these tests must not apply them anywhere.
/// </summary>
internal sealed class SafetyDatabase : IAsyncDisposable
{
    public const string BeforeLast = "20261214094716_AddProductApprovalStatus";
    public const string Last = "20261214144613_AddShopOperatingModel";

    private SafetyDatabase(string name)
    {
        Name = name;
        ConnectionString = IsolatedTestInfrastructure.Resolve(name).MySql;
    }

    public string Name { get; }
    public string ConnectionString { get; }
    public string ServerUuid { get; private set; } = string.Empty;

    public static async Task<SafetyDatabase> CreateAsync(string? migratedTo = null)
    {
        var database = new SafetyDatabase($"dharma_it_safety_{Guid.NewGuid():N}");
        await database.ServerAsync($"CREATE DATABASE `{database.Name}`");
        database.ServerUuid = (string)(await database.ServerAsync("SELECT @@server_uuid"))!;
        if (migratedTo is not null)
        {
            var run = await database.ApplyAsync(MigrationScript.Empty, migratedTo);
            Assert.True(run.ExitCode == 0, run.All);
        }

        return database;
    }

    public Task<Run> ApplyAsync(string from, string to) => ApplyAsync(from, to, _ => { });

    /// <summary>A correct call, after <paramref name="change"/> has spoiled one argument.</summary>
    public async Task<Run> ApplyAsync(string from, string to, Action<Dictionary<string, string>> change)
    {
        var script = MigrationScript.Generate(from, to);
        var file = Path.Combine(Path.GetTempPath(), $"dharma-safety-{Guid.NewGuid():N}.sql");
        await File.WriteAllBytesAsync(file, script.Content.ToArray());
        try
        {
            var options = new Dictionary<string, string>
            {
                ["--target"] = "isolated-test", ["--database"] = Name, ["--server-uuid"] = ServerUuid,
                ["--from"] = from, ["--to"] = to, ["--script"] = file, ["--script-sha256"] = script.Sha256
            };
            change(options);
            return await Run.CommandAsync(ConnectionString, ["apply", .. options.SelectMany(option => new[] { option.Key, option.Value })]);
        }
        finally
        {
            File.Delete(file);
        }
    }

    public async Task<object?> ExecuteAsync(string sql) => await OnAsync(ConnectionString, sql);

    /// <summary>On the server, without a database.</summary>
    public async Task<object?> ServerAsync(string sql) =>
        await OnAsync(new MySqlConnectionStringBuilder(ConnectionString) { Database = string.Empty }.ConnectionString, sql);

    public async Task<List<string>> ReadAsync(string sql)
    {
        await using var connection = new MySqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync())
            rows.Add(string.Join('|', Enumerable.Range(0, reader.FieldCount).Select(index => Convert.ToString(reader.GetValue(index), CultureInfo.InvariantCulture))));
        return rows;
    }

    /// <summary>Every table with its definition and a checksum of its rows, the migration history included.</summary>
    public async Task<string> FingerprintAsync()
    {
        var text = new StringBuilder();
        foreach (var table in await ReadAsync("SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() ORDER BY TABLE_NAME"))
        {
            text.AppendJoin('\n', await ReadAsync($"SHOW CREATE TABLE `{table}`")).Append('\n');
            text.AppendJoin('\n', await ReadAsync($"CHECKSUM TABLE `{table}`")).Append('\n');
        }

        return text.Length == 0 ? "no tables" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    public Task<List<string>> HistoryAsync() => ReadAsync("SELECT MigrationId FROM `__EFMigrationsHistory` ORDER BY MigrationId");

    public async ValueTask DisposeAsync() => await ServerAsync($"DROP DATABASE IF EXISTS `{Name}`");

    private static async Task<object?> OnAsync(string connectionString, string sql)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }
}
