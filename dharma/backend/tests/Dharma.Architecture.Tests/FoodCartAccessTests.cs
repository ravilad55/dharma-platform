using System.Text.RegularExpressions;
using FluentAssertions;

namespace Dharma.Architecture.Tests;

/// <summary>The food cart (doc 32): one store, one lock, one controller, and nothing in common with the cart, checkout, orders and stock of Pooja Samagri.</summary>
public sealed class FoodCartAccessTests
{
    private const string Application = "Restaurant/Application/";
    private const string Persistence = "Dharma.Infrastructure/Persistence/";
    private const string Store = Persistence + "EfFoodCartStore.cs";
    private const string Transactions = Persistence + "EfFoodCartTransactions.cs";
    private const string Registration = "Dharma.Infrastructure/DependencyInjection.cs";
    private const string Controller = "Dharma.Api/Controllers/FoodCartController.cs";
    private static readonly string[] Files =
        ["Restaurant/Domain/FoodCart.cs", Application + "FoodCartContracts.cs", Application + "FoodCartStore.cs", Application + "FoodCartService.cs", Persistence + "FoodCartRecords.cs", Store, Transactions, Controller];

    [Fact]
    public void OneStoreTouchesTheTablesAndOneControllerUsesTheService()
    {
        FilesMatching(@"\bdbContext\.FoodCart\w*|\bFoodCart(?:Item|ItemAddOn)?Record\b|\bfood_cart(?:s|_items|_item_addons)\b").Should().BeEquivalentTo(Persistence + "DharmaDbContext.cs", Persistence + "FoodCartRecords.cs", Store);
        FilesMatching(@"\bIFoodCartStore\b").Should().BeEquivalentTo(Application + "FoodCartStore.cs", Store, Transactions, Registration);
        // The checkout reads the cart and locks it, but changes nothing in it.
        FilesMatching(@"\bIFoodCartTransactions\b").Should().BeEquivalentTo(Application + "FoodCartStore.cs", Application + "FoodCartService.cs", Application + "FoodCheckoutService.cs", Application + "FoodOrderService.cs", Application + "FoodPaymentService.cs",
            // Orders that nobody has accepted in time end in such a transaction (doc 38 §4).
            Application + "FoodPartnerOrderService.cs", Transactions, Registration);
        CodeOf(Application + "FoodCheckoutService.cs").Should().NotMatchRegex(@"\bcarts\.(?!LockAsync\b)\w+");
        FilesMatching(@"\bIFoodCartService\b").Should().BeEquivalentTo(Application + "FoodCartContracts.cs", Application + "FoodCartService.cs", Registration, Controller);
        CodeOf(Application + "FoodCartStore.cs").Should().NotMatchRegex(@"\bpublic (?:sealed |partial )*(?:interface|class|record)\b");
        CodeOf(Persistence + "FoodCartRecords.cs").Should().NotMatchRegex(@"\bpublic (?:sealed |static )*class\b");
    }

    /// <summary>Every change goes through the one locking statement. The store saves nothing itself, and reads no price or availability of a menu.</summary>
    [Fact]
    public void EveryChangeHoldsTheLockOnTheCart()
    {
        var store = CodeOf(Store);
        Regex.Count(store, "FOR UPDATE").Should().Be(1);
        store.Should().NotMatchRegex(@"\b(?:BeginTransaction|SaveChanges|Commit|Rollback|ExecuteUpdate|ExecuteDelete|ExecuteSql|ITransactionBoundary)\w*");
        foreach (Match method in Regex.Matches(store, @"^    public void (Stage(?!NewCart)\w+)\(.*?(?=^    (?:public|private|///) )", RegexOptions.Multiline | RegexOptions.Singleline))
            method.Value.Should().Contain("Changed(now)", method.Groups[1].Value);
        store.Should().MatchRegex(@"private FoodCartRecord Changed\(DateTimeOffset now\)\s*\{\s*var cart = locked \?\? throw ");
        store.Should().NotMatchRegex(@"\b(?:PriceMinor|SoldOutAtUtc|IsActive|DeletedAtUtc)\b");
        // What is read before the lock is thrown away with its context.
        Regex.Count(CodeOf(Transactions), @"scopes\.CreateAsyncScope\(\)").Should().Be(2);
    }

    /// <summary>The copies of the catalogue may be 30 seconds old (doc 31 §6).</summary>
    [Fact]
    public void TheCartNeverUsesTheCopiesOfTheCatalogue()
    {
        foreach (var file in Files) CodeOf(file).Should().NotMatchRegex(@"\b(?:IFoodCatalogue|IFoodCatalogueSource|CachedFoodCatalogueSource|ShortLivedCopies|ICache)\b", file);
    }

    /// <summary>Whatever a client could send about money, names or other customers has no place to arrive.</summary>
    [Fact]
    public void ARequestCarriesNoPriceNoNameAndNoCustomer()
    {
        var request = Regex.Match(CodeOf(Application + "FoodCartContracts.cs"), @"record AddFoodCartItem\(([^)]*)\)").Groups[1].Value;
        request.Split(',').Select(parameter => parameter.Trim().Split(' ')[^1]).Should().BeEquivalentTo("OutletId", "ItemId", "SizeId", "AddOnIds", "Quantity", "ReplaceVersion");
        CodeOf(Controller).Should().Contain("record FoodCartQuantityRequest(int Quantity);").And.NotMatchRegex(@"\[From(?:Query|Header|Body)");
    }

    [Fact]
    public void FoodAndPoojaSamagriKnowNothingOfEachOthersCarts()
    {
        foreach (var file in Files)
            CodeOf(file).Should().NotMatchRegex(@"\bDharma\.(?:Order|PoojaSamagri|Payment)\b|\b(?:ICart\w+|CartService|CartRecord|CartItemRecord|OrderRecord|IOrder\w+|IInventory\w+|TransactionLockRegistry)\b", file);
        foreach (var module in new[] { "Order", "PoojaSamagri" })
            FilesMatching(@"\bI?FoodCart\w*").Should().NotContain(file => file.StartsWith(module + "/", StringComparison.Ordinal));
    }

    private static string Source => Path.Combine(DependencyRulesTests.BackendRoot(), "src");

    private static string CodeOf(string file) => string.Join('\n', File.ReadAllLines(Path.Combine(Source, file)).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private static string[] FilesMatching(string pattern) =>
        [.. Directory.EnumerateFiles(Source, "*.cs", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(Source, file).Replace('\\', '/'))
            .Where(file => !Regex.IsMatch(file, "(?:^|/)(?:obj|bin|Migrations)/")).Where(file => Regex.IsMatch(CodeOf(file), pattern))];
}
