using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;

namespace Dharma.Architecture.Tests;

/// <summary>
/// Staff change stock only through InventoryTransactionRunner, which locks, recognises repeated requests and audits. The compiler keeps other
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
    /// list deliberately. Two places write: staff operations and the stock of orders. A third may not.
    /// </summary>
    [Fact]
    public void NoOtherCodeTouchesTheInventoryTables()
    {
        FilesMatching(@"\b(?:Inventory(?:Items|Movements|StockCounts|Reservations)|Inventory(?:Item|Movement|StockCount|Reservation)Record|inventory_(?:items|movements|stock_counts|reservations)`)").Should().BeEquivalentTo(
            Infrastructure + "Persistence/DharmaDbContext.cs",
            Infrastructure + "Persistence/InventoryRecords.cs",
            Infrastructure + "Persistence/EfInventoryStore.cs",
            Infrastructure + "Persistence/EfOrderInventoryStore.cs", // the stock of orders (doc 28-B §7.2)
            Infrastructure + "Persistence/EfInventoryReadStore.cs"); // the two GET endpoints of step 2 (doc 28 §19.9)
    }

    /// <summary>
    /// The stock of orders (doc 28-B §7.2) is the second place that writes. The compiler keeps its store internal; only the service uses it.
    /// Only checkout, the order actions and the system's expiry call the service.
    /// </summary>
    [Fact]
    public void TheStockOfOrdersIsReachedOnlyThroughItsServiceAndOnlyByTheOrderActions()
    {
        FilesMatching(@"\bIOrderInventory\b").Should().BeEquivalentTo(
            "Dharma.Shared/Abstractions/OrderInventory.cs", Application + "OrderInventoryService.cs", Infrastructure + "DependencyInjection.cs", "Order/Application/OrderActions.cs",
            "Order/Application/OrderCheckout.cs", // reserves (doc 28-C)
            "Order/Application/OrderExpiry.cs", "Order/Application/ReservationExpiry.cs");
        FilesMatching(@"\b(?:IOrderInventoryStore|EfOrderInventoryStore|OrderStockEntry)\b").Should().BeEquivalentTo(
            Application + "OrderInventoryStore.cs", Application + "OrderInventoryService.cs", Infrastructure + "Persistence/EfOrderInventoryStore.cs", Infrastructure + "DependencyInjection.cs");
        FilesMatching(@"\bTransactionLockRegistry\b").Should().BeEquivalentTo(
            [
                Infrastructure + "Persistence/TransactionLockRegistry.cs",
                Infrastructure + "Persistence/EfOrderActionStore.cs",    // locks shop and order
                Infrastructure + "Persistence/EfOrderCheckoutStore.cs",  // locks cart, shop and new order
                Infrastructure + "Persistence/EfCartChangeStore.cs",     // locks the cart (doc 28-C §8.3)
                Infrastructure + "Persistence/EfOrderInventoryStore.cs", // locks inventory records
                Infrastructure + "DependencyInjection.cs"
            ],
            "only a store that takes a lock may register it");
        Read(Application + "OrderInventoryStore.cs").Should().Contain("\ninternal interface IOrderInventoryStore");
        Read(Application + "OrderInventoryService.cs").Should().Contain("\ninternal sealed partial class OrderInventoryService(");
        Read(Infrastructure + "Persistence/EfOrderInventoryStore.cs").Should().Contain("\ninternal sealed class EfOrderInventoryStore(");
        Read(Infrastructure + "Persistence/TransactionLockRegistry.cs").Should().Contain("\ninternal sealed class TransactionLockRegistry(");
        Read(Infrastructure + "DependencyInjection.cs").Should().Contain("AddScoped<TransactionLockRegistry>()", "lock evidence never outlives the scope");
    }

    /// <summary>They work in the caller's transaction: they neither begin, save, end nor repeat one, and what was recorded is only added to.</summary>
    [Fact]
    public void TheStockOfOrdersNeverOwnsATransactionAndNeverChangesWhatWasRecorded()
    {
        foreach (var file in new[]
                 {
                     Application + "OrderInventoryService.cs", Application + "OrderInventoryStore.cs", Application + "OrderStockLedger.cs",
                     Infrastructure + "Persistence/EfOrderInventoryStore.cs", Infrastructure + "Persistence/TransactionLockRegistry.cs"
                 })
        {
            var code = CodeOf(file);
            code.Should().NotMatchRegex(@"\b(?:BeginTransaction|UseTransaction|SaveChanges|Commit|Rollback|CreateSavepoint|CreateExecutionStrategy|ExecuteUpdate|ExecuteDelete|ExecuteSql|Remove|RemoveRange|Update|UpdateRange|Attach)\w*\s*(?:<[^>]*>)?\(", file);
            code.Should().NotMatchRegex(@"\b(?:ITransactionBoundary|IServiceScopeFactory|IServiceProvider|IDbContextFactory|TransactionScope|while|catch|goto)\b", file);
        }
        Regex.Matches(CodeOf(Infrastructure + "Persistence/EfOrderInventoryStore.cs"), @"dbContext\.Inventory(?:Reservations|Movements)\.(\w+)").Select(match => match.Groups[1].Value)
            .Should().BeEquivalentTo("AsNoTracking", "AsNoTracking", "Add", "Add");
    }

    private static string CodeOf(string file) =>
        string.Join('\n', Read(file).Split('\n').Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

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
