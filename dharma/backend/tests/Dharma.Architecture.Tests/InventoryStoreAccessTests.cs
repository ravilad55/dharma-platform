using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;

namespace Dharma.Architecture.Tests;

/// <summary>
/// Stock changes only through InventoryTransactionRunner, which locks, recognises repeated requests and audits. The compiler keeps other
/// projects away from the store, because it is internal. These tests keep it that way, and cover the two projects that can see it.
/// </summary>
public sealed class InventoryStoreAccessTests
{
    private const string Application = "PoojaSamagri/Application/";
    private const string Infrastructure = "Dharma.Infrastructure/";

    [Fact]
    public void OnlyTheRunnerUsesTheInventoryStore()
    {
        FilesMatching(@"\b(?:IInventoryStore|EfInventoryStore|InventoryBalanceUpdate)\b").Should().BeEquivalentTo(
            [
                Application + "InventoryStore.cs",              // the contract
                Application + "InventoryTransactions.cs",       // the runner
                Infrastructure + "Persistence/EfInventoryStore.cs",
                Infrastructure + "DependencyInjection.cs"
            ],
            "a new operation calls InventoryTransactionRunner.RunAsync and never the store");
        // The runner's file holds nothing else that could use the store.
        Regex.Matches(Read(Application + "InventoryTransactions.cs"), @"^public .*?\b(?:class|record|interface) (\w+)", RegexOptions.Multiline)
            .Select(match => match.Groups[1].Value)
            .Should().BeEquivalentTo("InventoryCommand", "InventoryResult", "InventoryTransaction", "InventoryTransactionRunner");
        // What an operation decides on can only come from the runner, with the values read under the lock.
        FilesMatching(@"\bnew InventoryTransaction\(").Should().Equal(Application + "InventoryTransactions.cs");
        Read(Application + "InventoryTransactions.cs").Should().Contain("    internal InventoryTransaction(InventoryCommand");
    }

    [Fact]
    public void TheStoreIsInternalAndVisibleOnlyToItsImplementationAndTheTests()
    {
        Read(Application + "InventoryStore.cs").Should().Contain("\ninternal interface IInventoryStore");
        Read(Infrastructure + "Persistence/EfInventoryStore.cs").Should().Contain("\ninternal sealed class EfInventoryStore(");
        Friends(Application + "Dharma.PoojaSamagri.Application.csproj").Should().BeEquivalentTo("Dharma.Infrastructure", "Dharma.Unit.Tests", "Dharma.Admin.Api.Tests");
        Friends(Infrastructure + "Dharma.Infrastructure.csproj").Should().BeEquivalentTo("Dharma.Admin.Api.Tests");
        FilesMatching(@"\bInternalsVisibleTo\b").Should().BeEmpty("the project files are the only place for this list");
    }

    /// <summary>
    /// Other infrastructure classes could reach the tables through the context. A query for a new read endpoint may be added to this
    /// list deliberately; a second place that writes may not.
    /// </summary>
    [Fact]
    public void NoOtherCodeTouchesTheInventoryTables()
    {
        FilesMatching(@"\b(?:Inventory(?:Items|Movements|StockCounts)|Inventory(?:Item|Movement|StockCount)Record|inventory_(?:items|movements|stock_counts)`)").Should().BeEquivalentTo(
            Infrastructure + "Persistence/DharmaDbContext.cs",
            Infrastructure + "Persistence/InventoryRecords.cs",
            Infrastructure + "Persistence/EfInventoryStore.cs",
            Infrastructure + "Persistence/EfInventoryReadStore.cs"); // the two GET endpoints of step 2 (doc 28 §19.9)
    }

    /// <summary>The read store of the GET endpoints may query the inventory tables, but never change anything or take a lock.</summary>
    [Fact]
    public void TheReadStoreOnlyReads()
    {
        var code = string.Join('\n', Read(Infrastructure + "Persistence/EfInventoryReadStore.cs").Split('\n')
            .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && !line.TrimStart().StartsWith("///", StringComparison.Ordinal)));
        code.Should().Contain("\ninternal sealed class EfInventoryReadStore(");
        code.Should().NotMatchRegex(@"\b(?:SaveChanges\w*|Add\w*|Update\w*|Remove\w*|Attach\w*|Entry|ExecuteUpdate\w*|ExecuteDelete\w*|ExecuteSql\w*|FromSql\w*|BeginTransaction\w*)\s*\(");
        code.Should().NotContain("FOR UPDATE").And.NotContain("FOR SHARE");
        // Every table it reads is read without tracking.
        Regex.Count(code, @"dbContext\.\w+").Should().Be(Regex.Count(code, @"dbContext\.\w+\.AsNoTracking\(\)"));
    }

    private static string Source => Path.Combine(DependencyRulesTests.BackendRoot(), "src");

    private static string Read(string file) => File.ReadAllText(Path.Combine(Source, file)).ReplaceLineEndings("\n");

    private static string?[] Friends(string project) =>
        XDocument.Load(Path.Combine(Source, project)).Descendants("InternalsVisibleTo").Select(element => (string?)element.Attribute("Include")).ToArray();

    /// <summary>Source files with a match outside comments, relative to src. Migrations and generated files are left out.</summary>
    private static string[] FilesMatching(string pattern) =>
        Directory.EnumerateFiles(Source, "*.cs", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(Source, file).Replace('\\', '/'))
            .Where(file => !Regex.IsMatch(file, @"(?:^|/)(?:obj|bin|Migrations)/"))
            .Where(file => Read(file).Split('\n').Any(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && Regex.IsMatch(line, pattern)))
            .ToArray();
}
