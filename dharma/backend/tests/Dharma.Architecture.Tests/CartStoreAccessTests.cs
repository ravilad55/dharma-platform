using System.Text.RegularExpressions;
using FluentAssertions;

namespace Dharma.Architecture.Tests;

/// <summary>
/// Whatever writes a cart locks the cart row first and lets the lock registry confirm it (doc 28-C §8.3). Two stores write: checkout, and the
/// changes that the customer makes. A third may not.
/// </summary>
public sealed class CartStoreAccessTests
{
    private const string Persistence = "Dharma.Infrastructure/Persistence/";
    private const string ChangeStore = Persistence + "EfCartChangeStore.cs";
    private const string CheckoutStore = Persistence + "EfOrderCheckoutStore.cs";
    private const string ReadStore = Persistence + "EfCartStore.cs";
    private const string Service = "Order/Application/CartContracts.cs";
    private const string CartLock = "SELECT * FROM `carts` WHERE `CustomerId` = {customer} FOR UPDATE";
    private static readonly string[] CreationSteps = ["dbContext.Carts.Add(", "dbContext.SaveChangesAsync(", "ReadLockedAsync("];

    /// <summary>Other infrastructure classes could reach the tables through the context, with a set of their own, or with SQL.</summary>
    [Fact]
    public void NoOtherCodeTouchesTheCartTables() =>
        FilesMatching(@"\.(?:Carts|CartItems)\b|\b(?:CartRecord|CartItemRecord)\b|\b(?:carts|cart_items)`|""(?:carts|cart_items)""").Should().BeEquivalentTo(
            Persistence + "DharmaDbContext.cs", Persistence + "CartRecords.cs", ReadStore, ChangeStore, CheckoutStore);

    [Fact]
    public void OnlyTheCartServiceUsesTheChangeStore()
    {
        FilesMatching(@"\b(?:ICartChangeStore|EfCartChangeStore)\b").Should().BeEquivalentTo(Service, ChangeStore, "Dharma.Infrastructure/DependencyInjection.cs");
        Code(ChangeStore).Should().Contain("\ninternal sealed class EfCartChangeStore(");
        // Every use is inside the one method that gives it a transaction with the agreed settings, in a scope of its own.
        var service = Code(Service);
        Regex.Count(service, @"GetRequiredService<ICartChangeStore>").Should().Be(1);
        Regex.Count(service, @"GetRequiredService<ITransactionBoundary>\(\)\.ExecuteAsync\(ct => change\(products, carts, ct\), OrderActionService\.Settings, ").Should().Be(1);
        Regex.Count(service, @"\bITransactionBoundary\b").Should().Be(1);
    }

    [Fact]
    public void TheReadStoreOnlyReads()
    {
        var code = Code(ReadStore);
        code.Should().NotMatchRegex(@"\b(?:SaveChanges|Add|Update|Remove|Attach|Entry|ExecuteUpdate|ExecuteDelete|ExecuteSql|FromSql|SqlQuery|BeginTransaction)\w*\s*(?:<[^>]*>)?\(");
        code.Should().NotContain("FOR UPDATE").And.NotContain("FOR SHARE");
    }

    /// <summary>The registration is worth only what the locking statement before it proves. Both writers use the same one.</summary>
    [Fact]
    public void EveryWriterChecksTheOrderThenLocksThenRegisters()
    {
        foreach (var file in new[] { ChangeStore, CheckoutStore })
        {
            var code = Code(file);
            Regex.Count(code, Regex.Escape(CartLock)).Should().Be(1, file);
            Regex.Count(code, @"`carts`").Should().Be(1, file);
            Regex.Count(code, @"locks\.CartLocked\(").Should().Be(1, file);
            code.IndexOf("locks.CartLocked(", StringComparison.Ordinal).Should().BeGreaterThan(code.IndexOf(CartLock, StringComparison.Ordinal), file);
            Regex.IsMatch(code, @"locks\.RequireReadCommitted\(\);\s+locks\.BeforeCartLock\(\);").Should().BeTrue(file);
        }
        foreach (var method in new[] { "LockCartAsync", "CreateCartAsync" })
            Method(method).Should().MatchRegex(@"^[^{]*\{\s+BeforeCartLock\(\);", method);
        // A new cart is registered by the same locking read, after its insert.
        var create = Method("CreateCartAsync");
        CreationSteps.Select(step => create.IndexOf(step, StringComparison.Ordinal)).Should().BeInAscendingOrder().And.NotContain(-1);
    }

    /// <summary>Lines are read in one place, which asks the registry first. Nothing is written that was not read there.</summary>
    [Fact]
    public void TheChangeStoreReachesLinesOnlyUnderTheLock()
    {
        var code = Code(ChangeStore);
        Regex.Matches(code, @"dbContext\.CartItems\.(\w+)").Select(match => match.Groups[1].Value).Should().BeEquivalentTo("Add", "Remove", "RemoveRange", "Where");
        Regex.Matches(code, @"dbContext\.Carts\.(\w+)").Select(match => match.Groups[1].Value).Should().BeEquivalentTo("Add", "FromSql");
        code[code.IndexOf("IQueryable<CartItemRecord> Lines()", StringComparison.Ordinal)..].Should().MatchRegex(@"^[^;]+!locks\.HoldsCart\(cart\)\) throw [^;]+;\s+return dbContext\.CartItems\.Where\(line => line\.CartId == cart\);");
        var methods = new[] { "GetItemProductIdAsync", "TryBindEmptyCartAsync", "AddOrIncreaseItemAsync", "UpdateItemAsync", "AcceptPriceAsync", "RemoveItemAsync", "ClearItemsAsync" };
        foreach (var method in methods) Method(method).Should().Contain("Lines()", method);
        // A new method is added deliberately.
        Regex.Matches(code, @"^    public .*?(\w+)\(", RegexOptions.Multiline).Select(match => match.Groups[1].Value).Should().BeEquivalentTo([.. methods, "LockCartAsync", "CreateCartAsync"]);
        // Only the new cart is saved here, so that its row is locked. The caller's transaction saves and ends everything else.
        Regex.Count(code, @"SaveChanges").Should().Be(1);
        code.Should().NotMatchRegex(@"\b(?:BeginTransaction|UseTransaction|Commit|Rollback|CreateExecutionStrategy|ExecuteUpdate|ExecuteDelete|ExecuteSql|Attach)\w*\s*(?:<[^>]*>)?\(|\.Update(?:Range)?\s*(?:<[^>]*>)?\(");
    }

    /// <summary>One method of the change store, from its name to the next member.</summary>
    private static string Method(string name)
    {
        var code = Code(ChangeStore);
        var match = Regex.Match(code, $@"^    public [^\n]*\b{name}\(.*?(?=^    (?:public|private) |\z)", RegexOptions.Multiline | RegexOptions.Singleline);
        match.Success.Should().BeTrue(name);
        return match.Value;
    }

    private static string Code(string file) =>
        string.Join('\n', File.ReadAllLines(Path.Combine(Source, file)).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private static string Source => Path.Combine(DependencyRulesTests.BackendRoot(), "src");

    /// <summary>Source files with a match outside comments, relative to src. Migrations and generated files are left out.</summary>
    private static string[] FilesMatching(string pattern) =>
        Directory.EnumerateFiles(Source, "*.cs", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(Source, file).Replace('\\', '/'))
            .Where(file => !Regex.IsMatch(file, @"(?:^|/)(?:obj|bin|Migrations)/"))
            .Where(file => File.ReadLines(Path.Combine(Source, file)).Any(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && Regex.IsMatch(line, pattern)))
            .ToArray();
}
