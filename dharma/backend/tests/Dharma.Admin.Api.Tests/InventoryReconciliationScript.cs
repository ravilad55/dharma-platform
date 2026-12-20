using System.Text.RegularExpressions;
using MySqlConnector;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>Runs the file that operators use before a release, <c>scripts/db/inventory-reconciliation.sql</c>, on a test database.</summary>
internal static partial class InventoryReconciliationScript
{
    public const int Checks = 13;

    public static async Task AssertCleanAsync(MigrationDatabase database, ITestOutputHelper output)
    {
        var found = await FindAsync(database);
        output.WriteLine($"Reconciliation of {database.Name}: {Checks} checks, {found.Count} difference(s).");
        Assert.True(found.Count == 0, string.Join('\n', found));
    }

    /// <summary>Every difference, as "number detail". All checks read the same snapshot.</summary>
    public static async Task<List<string>> FindAsync(MigrationDatabase database)
    {
        await using var connection = await database.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead);
        return await FindAsync(connection, transaction);
    }

    public static async Task<List<string>> FindAsync(MySqlConnection connection, MySqlTransaction transaction)
    {
        var found = new List<string>();
        foreach (var sql in Statements())
        {
            await using var command = new MySqlCommand(sql, connection, transaction);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync()) found.Add($"{reader.GetString(0)} {reader.GetString(1)}");
        }
        return found;
    }

    private static List<string> Statements()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "scripts", "db", "inventory-reconciliation.sql"))) folder = folder.Parent;
        var text = File.ReadAllText(Path.Combine(folder!.FullName, "scripts", "db", "inventory-reconciliation.sql"));
        var statements = Regex.Replace(text, "^--.*$", string.Empty, RegexOptions.Multiline).Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        Assert.Equal(Checks, statements.Count);
        Assert.All(statements, sql => Assert.StartsWith("SELECT", sql, StringComparison.Ordinal));
        return statements;
    }
}
