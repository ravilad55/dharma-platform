using System.Text.RegularExpressions;
using FluentAssertions;

namespace Dharma.Architecture.Tests;

/// <summary>
/// The append-only tables are protected twice: by the guard in DharmaDbContext and by the database privileges in the grants
/// script. These tests only read the files, so that the two lists cannot drift apart. What the guard does is tested in
/// AppendOnlyGuardTests (unit tests), and what MySQL does in RuntimeGrantsMySqlTests.
/// </summary>
public sealed class LedgerProtectionTests
{
    private static readonly string[] AppendOnlyTables = ["admin_audit_events", "auth_audit_events", "inventory_movements"];

    [Fact]
    public void TheGrantsScriptProtectsEveryAppendOnlyTableAndTheMigrationHistory()
    {
        var script = File.ReadAllText(Path.Combine(DependencyRulesTests.BackendRoot(), "..", "scripts", "db", "runtime-user-grants.sql"));
        var code = string.Join('\n', script.Split('\n').Where(line => !line.TrimStart().StartsWith("--", StringComparison.Ordinal)));

        // Each list is declared once; granting, revoking and checking all use it.
        ListedIn(code, "v_append_only").Should().BeEquivalentTo(AppendOnlyTables);
        ListedIn(code, "v_history").Should().BeEquivalentTo("__efmigrationshistory");
        foreach (var table in AppendOnlyTables)
            Regex.Matches(code, table).Should().ContainSingle("{0} must not be listed a second time", table);
        code.Should().Contain("SQL SECURITY INVOKER", "calling the procedure must not lend anybody its creator's privileges");
    }

    [Fact]
    public void TheDbContextGuardCoversExactlyTheAppendOnlyTablesOfTheGrantsScript()
    {
        var code = File.ReadAllText(Path.Combine(DependencyRulesTests.BackendRoot(), "src", "Dharma.Infrastructure", "Persistence", "DharmaDbContext.cs"));

        var guarded = Regex.Matches(code, @"if \(HasModifiedOrDeleted<(\w+)>\(\)\)").Select(match => match.Groups[1].Value)
            .Select(record => Regex.Match(code, $@"Entity<{record}>\(entity =>\s*\{{[^}}]*?ToTable\(""(\w+)""").Groups[1].Value);

        guarded.Should().BeEquivalentTo(AppendOnlyTables);
    }

    private static string[] ListedIn(string code, string variable) =>
        Regex.Matches(code, $@"DECLARE {variable} .* DEFAULT '([^']*)';").Should().ContainSingle().Which.Groups[1].Value.Split(',');
}
