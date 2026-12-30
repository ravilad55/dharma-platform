using System.Text.RegularExpressions;
using FluentAssertions;

namespace Dharma.Architecture.Tests;

/// <summary>Food orders (doc 34): one way to place them, no amount from a client, no payment, and nothing in common with the orders of Pooja Samagri.</summary>
public sealed class FoodOrderAccessTests
{
    private const string Application = "Restaurant/Application/";
    private const string Persistence = "Dharma.Infrastructure/Persistence/";
    private const string Registration = "Dharma.Infrastructure/DependencyInjection.cs";
    private const string Service = Application + "FoodOrderService.cs";
    private const string Store = Persistence + "EfFoodOrderStore.cs";
    private const string Transactions = Persistence + "EfFoodCartTransactions.cs";
    private const string Controller = "Dharma.Api/Controllers/FoodOrdersController.cs";
    private static readonly string[] Files = ["Restaurant/Domain/FoodOrder.cs", Application + "FoodOrderContracts.cs", Application + "FoodOrderStore.cs", Application + "FoodCartPricing.cs", Service,
        Persistence + "FoodOrderRecords.cs", Store, Controller];

    private static readonly string[] SellerLocks = ["LockBusinessAsync(businessId, forChange: false", "LockAccountAsync(", "LockOutletsForAssignmentAsync("];

    [Fact]
    public void OneStoreTouchesTheTablesAndOneControllerUsesTheService()
    {
        FilesMatching(@"\.FoodOrder(?:s|Contacts|Items|ItemAddOns|Events)\b|\bFoodOrder(?:Contact|Item|ItemAddOn|Event)?Record\b|\bfood_order(?:s|_contacts|_items|_item_addons|_events)\b").Should().BeEquivalentTo(Persistence + "DharmaDbContext.cs", Persistence + "FoodOrderRecords.cs", Persistence + "FoodPaymentRecords.cs", Store,
            Persistence + "EfFoodPartnerOrderStore.cs");
        // The payments only point to their order.
        CodeOf(Persistence + "FoodPaymentRecords.cs").Should().NotMatchRegex(@"\.FoodOrder(?:s|Contacts|Items|ItemAddOns|Events)\b");
        FilesMatching(@"\bIFoodOrderService\b").Should().BeEquivalentTo(Application + "FoodOrderContracts.cs", Service, Registration, Controller, "Dharma.Api/Controllers/FoodPaymentsController.cs");
        FilesMatching(@"\bIFoodOrderStore\b").Should().BeEquivalentTo(Application + "FoodOrderStore.cs", Service, Application + "FoodPaymentService.cs", Application + "FoodPartnerOrderService.cs", Store, Transactions, Registration);
        CodeOf(Application + "FoodOrderStore.cs").Should().NotMatchRegex(@"\bpublic (?:sealed |partial )*(?:interface|class|record)\b");
        CodeOf(Persistence + "FoodOrderRecords.cs").Should().NotMatchRegex(@"\bpublic (?:sealed |static )*class\b");
        CodeOf(Store).Should().NotMatchRegex(@"\b(?:BeginTransaction|SaveChanges|Commit|Rollback|ExecuteUpdate|ExecuteDelete|ExecuteSql|ITransactionBoundary)\w*|\.(?:Update|Remove)(?:Range)?\(");
        // What an order says is read from its own tables. Menu and outlet are never asked again.
        CodeOf(Store).Should().NotMatchRegex(@"dbContext\.Food(?!Order)\w+");
    }

    /// <summary>First the lock on the cart, then the key, then business, account and outlet. Prices are read after the locks, and the clock again after the prices.</summary>
    [Fact]
    public void AnOrderIsPlacedInOneTransactionInThisOrder()
    {
        var code = CodeOf(Service);
        Regex.Count(code, @"\btransactions\.").Should().Be(1);
        Regex.Count(code, @"\.Stage\(").Should().Be(1);
        string[] steps = ["Store.LockAsync(", "Placed.FindByKeyAsync(", "ordering.IsEnabled", "FoodCheckoutService.Require(", "quote.NeedsConfirmation && quote.ConfirmedAt is null", "LockSellerAsync(", "PriceAsync(",
            "IsWhatWasQuoted(quote)", "clock.GetUtcNow());\n        FoodCheckoutService.Require(quote", "Placed.Stage(", "ConsumedAt = now", "StageReset(null, now)"];
        var work = code[code.IndexOf("Task<StoredFoodOrder> ExecuteAsync", StringComparison.Ordinal)..].ReplaceLineEndings("\n");
        var places = steps.Select(step => work.IndexOf(step, StringComparison.Ordinal)).ToArray();
        places.Should().OnlyContain(place => place >= 0).And.BeInAscendingOrder();
        var locks = SellerLocks.Select(step => code.IndexOf(step, StringComparison.Ordinal)).ToArray();
        locks.Should().OnlyContain(place => place >= 0).And.BeInAscendingOrder();
    }

    [Fact]
    public void NoAmountComesFromAClientOrFromACopy()
    {
        var request = Regex.Match(CodeOf(Application + "FoodOrderContracts.cs"), @"record PlaceFoodOrder\(([^)]*)\)").Groups[1].Value;
        request.Split(',').Select(parameter => parameter.Trim().Split(' ')[^1]).Should().BeEquivalentTo("QuoteId", "PaymentMethod");
        Regex.Matches(CodeOf(Controller), @"\[From\w+\([^)]*\)\]").Select(match => match.Value).Should().BeEquivalentTo("[FromHeader(Name = \"Idempotency-Key\")]");
        foreach (var file in Files) CodeOf(file).Should().NotMatchRegex(@"\b(?:IFoodCatalogue|IFoodCatalogueSource|CachedFoodCatalogueSource|ShortLivedCopies|ICache|double|float|decimal)\b", file);
        // Quote and order are priced by the same code.
        FilesMatching(@"\bnew PricedFoodCart\(").Should().BeEquivalentTo(Application + "FoodCartPricing.cs");
        FilesMatching(@"\bFoodCartPricing\b").Should().BeEquivalentTo(Application + "FoodCartPricing.cs", Application + "FoodCheckoutService.cs", Service);
    }

    /// <summary>Placing an order takes no money and knows no provider: that is the matter of the payments (FoodPaymentAccessTests). Every order begins unpaid.</summary>
    [Fact]
    public void NothingHereTouchesAPayment()
    {
        // The table names every state that an order may have, also the two of a future refund. Nobody sets them (FoodPaymentAccessTests).
        foreach (var file in Files) CodeOf(file).Replace("'RefundPending', 'Refunded'", "", StringComparison.Ordinal).Should().NotMatchRegex(@"(?i)\b(?:Razorpay|HttpClient|IPayment\w*|Webhook\w*|Refund\w*|CardNumber|Cvv|Captured|Paid)\b", file);
        Regex.Matches(CodeOf(Service), @"\bFoodPaymentStatus\.\w+").Select(match => match.Value).Should().BeEquivalentTo("FoodPaymentStatus.Pending");
    }

    [Fact]
    public void FoodAndPoojaSamagriKnowNothingOfEachOthersOrders()
    {
        foreach (var file in Files)
            CodeOf(file).Should().NotMatchRegex(@"\bDharma\.(?:Order|PoojaSamagri|Payment)\b|\b(?:ICart\w+|CartService|ICheckout\w+|CheckoutService|CheckoutQuote\w*|OrderRecord|IOrder\w+|IInventory\w+)\b", file);
        foreach (var module in new[] { "Order", "PoojaSamagri", "Payment" })
            FilesMatching(@"\bI?FoodOrder\w*").Should().NotContain(file => file.StartsWith(module + "/", StringComparison.Ordinal));
        // The admin API has its own contract for them (FoodPartnerOrderAccessTests).
        FilesMatching(@"\bI?FoodOrder(?:Service|View|Store)\b").Should().NotContain(file => file.StartsWith("Dharma.Admin.Api/", StringComparison.Ordinal));
    }

    /// <summary>Without a setting, no server outside Development and Test takes a food order.</summary>
    [Fact]
    public void OrderingIsOffUnlessSomebodyTurnsItOn()
    {
        CodeOf(Registration).Should().Contain("new FoodOrdering(configuration.GetValue<bool?>(\"FoodOrdering:Enabled\") ?? (environment.IsDevelopment() || environment.IsEnvironment(\"Test\")))");
        Directory.EnumerateFiles(Source, "appsettings*.json", SearchOption.AllDirectories).Where(file => !Regex.IsMatch(file, @"[\\/](?:bin|obj)[\\/]"))
            .Should().NotContain(file => File.ReadAllText(file).Contains("FoodOrdering", StringComparison.Ordinal));
    }

    private static string Source => Path.Combine(DependencyRulesTests.BackendRoot(), "src");

    private static string CodeOf(string file) => string.Join('\n', File.ReadAllLines(Path.Combine(Source, file)).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private static string[] FilesMatching(string pattern) =>
        [.. Directory.EnumerateFiles(Source, "*.cs", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(Source, file).Replace('\\', '/'))
            .Where(file => !Regex.IsMatch(file, "(?:^|/)(?:obj|bin|Migrations)/")).Where(file => Regex.IsMatch(CodeOf(file), pattern))];
}
