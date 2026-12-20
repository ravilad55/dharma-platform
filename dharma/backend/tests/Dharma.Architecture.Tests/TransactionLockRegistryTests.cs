using System.Text.RegularExpressions;
using FluentAssertions;

namespace Dharma.Architecture.Tests;

/// <summary>
/// The lock registry of doc 28-C §5.3. Which files may use it at all is checked in <see cref="InventoryStoreAccessTests"/>. These tests
/// cover the cart and the new order.
/// </summary>
public sealed class TransactionLockRegistryTests
{
    private const string Registry = "Dharma.Infrastructure/Persistence/TransactionLockRegistry.cs";

    private const string CheckoutStore = "Dharma.Infrastructure/Persistence/EfOrderCheckoutStore.cs";

    private const string CartChangeStore = "Dharma.Infrastructure/Persistence/EfCartChangeStore.cs";

    /// <summary>Besides checkout, only the store of cart changes locks a cart (stage C4). Nothing but checkout creates an order.</summary>
    [Fact]
    public void OnlyTheCheckoutStoreUsesTheLocksOfCartsAndNewOrders()
    {
        FilesMatching(@"\b(?:BeforeOrderInsert|OrderInserted)\b").Should().BeEquivalentTo(Registry, CheckoutStore);
        FilesMatching(@"\b(?:BeforeCartLock|CartLocked|HoldsCart)\b").Should().BeEquivalentTo(Registry, CheckoutStore, CartChangeStore);
    }

    /// <summary>The registration is worth only what the locking read before it proves, so these steps stay together and in this order.</summary>
    [Fact]
    public void ANewOrderIsRegisteredOnceAfterItsLockingRead()
    {
        var code = string.Join('\n', File.ReadAllLines(Path.Combine(Source, CheckoutStore)).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
        code.Should().Contain("\ninternal sealed class EfOrderCheckoutStore(");
        var steps = new[] { "locks.BeforeOrderInsert(", "Add(order);", "dbContext.SaveChangesAsync(", "FROM `orders` WHERE `Id` = {key} FOR UPDATE", "throw new InvalidOperationException(\"The new order was saved, but", "locks.OrderInserted(" };
        steps.Should().AllSatisfy(step => Regex.Count(code, Regex.Escape(step)).Should().Be(1, step));
        steps.Select(step => code.IndexOf(step, StringComparison.Ordinal)).Should().BeInAscendingOrder();
        // One save here; the rest is saved by the caller's transaction. Nothing else is written or repeated.
        code.Should().NotMatchRegex(@"\b(?:BeginTransaction|UseTransaction|Commit|Rollback|CreateExecutionStrategy|ExecuteUpdate|ExecuteDelete|ExecuteSql|Update|UpdateRange|Attach)\w*\s*(?:<[^>]*>)?\(");
        Regex.Matches(code, @"\.(Remove\w*)\(").Select(match => match.Groups[1].Value).Should().Equal("RemoveRange");
    }

    /// <summary>An unnoticed return to a savepoint would take a registered order back. EF makes and uses its own for each save.</summary>
    [Fact]
    public void OnlyEfUsesSavepoints() =>
        FilesMatching(@"(?i:\b(?:Create|RollbackTo|Release)Savepoint)|\bSAVEPOINT\b|\bROLLBACK\b|AutoSavepointsEnabled").Should().BeEmpty();

    /// <summary>A new method is added deliberately: every one of them is a way to claim or to rely on a lock.</summary>
    [Fact]
    public void TheRegistryOffersOnlyTheAgreedMethods()
    {
        var code = File.ReadAllText(Path.Combine(Source, Registry)).ReplaceLineEndings("\n");
        code.Should().Contain("\ninternal sealed class TransactionLockRegistry(DharmaDbContext dbContext) : IDisposable\n").And.Contain("\n    private sealed class ServerEvents");
        Regex.Matches(code, @"^    (?:public|internal|protected) .*?(\w+)\(", RegexOptions.Multiline).Select(match => match.Groups[1].Value).Should().BeEquivalentTo(
            "RequireReadCommitted", "BeforeCartLock", "CartLocked", "HoldsCart", "BeforeShopLock", "ShopLocked", "HoldsShop", "BeforeOrderLock", "OrderLocked", "HoldsOrder",
            "BeforeOrderInsert", "OrderInserted", "RequireOrderWithShop", "BeforeInventoryLock", "InventoryLocked", "HoldsInventory", "Dispose");
    }

    private static string Source => Path.Combine(DependencyRulesTests.BackendRoot(), "src");

    /// <summary>Source files with a match outside comments, relative to src. Migrations and generated files are left out.</summary>
    private static string[] FilesMatching(string pattern) =>
        Directory.EnumerateFiles(Source, "*.cs", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(Source, file).Replace('\\', '/'))
            .Where(file => !Regex.IsMatch(file, @"(?:^|/)(?:obj|bin|Migrations)/"))
            .Where(file => File.ReadLines(Path.Combine(Source, file)).Any(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && Regex.IsMatch(line, pattern)))
            .ToArray();
}
