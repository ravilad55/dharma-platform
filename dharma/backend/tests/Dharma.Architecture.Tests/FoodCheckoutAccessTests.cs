using System.Text.RegularExpressions;
using FluentAssertions;

namespace Dharma.Architecture.Tests;

/// <summary>The checkout of the food cart (doc 33): amounts come from the server only, and it has nothing in common with the checkout of Pooja Samagri.</summary>
public sealed class FoodCheckoutAccessTests
{
    private const string Application = "Restaurant/Application/";
    private const string Persistence = "Dharma.Infrastructure/Persistence/";
    private const string Registration = "Dharma.Infrastructure/DependencyInjection.cs";
    private const string Service = Application + "FoodCheckoutService.cs";
    private const string Store = Persistence + "EfFoodQuoteStore.cs";
    private const string Controller = "Dharma.Api/Controllers/FoodCheckoutController.cs";
    private static readonly string[] Files = ["Restaurant/Domain/FoodQuote.cs", "Restaurant/Domain/FoodOrderTerms.cs", Application + "FoodCheckoutContracts.cs", Application + "FoodQuoteStore.cs",
        Application + "FoodTaxes.cs", Application + "FoodCartPricing.cs", Service, Persistence + "FoodQuoteRecords.cs", Store, Controller];

    [Fact]
    public void OneStoreTouchesTheTableAndOneControllerUsesTheService()
    {
        FilesMatching(@"\bFoodQuotes\b|\bFoodQuoteRecord\b|\bfood_quotes\b").Should().BeEquivalentTo(Persistence + "DharmaDbContext.cs", Persistence + "FoodQuoteRecords.cs", Store);
        FilesMatching(@"\bIFoodCheckoutService\b").Should().BeEquivalentTo(Application + "FoodCheckoutContracts.cs", Service, Registration, Controller);
        FilesMatching(@"\bIFoodCustomerReader\b").Should().BeEquivalentTo(Application + "FoodQuoteStore.cs", Application + "FoodCartStore.cs", Store, Persistence + "EfFoodCartTransactions.cs", Registration);
        CodeOf(Application + "FoodQuoteStore.cs").Should().NotMatchRegex(@"\bpublic (?:sealed |partial )*(?:interface|class|record)\b");
        CodeOf(Persistence + "FoodQuoteRecords.cs").Should().NotMatchRegex(@"\bpublic (?:sealed |static )*class\b");
        CodeOf(Store).Should().NotMatchRegex(@"\b(?:BeginTransaction|SaveChanges|Commit|Rollback|ExecuteUpdate|ExecuteDelete|ExecuteSql|ITransactionBoundary)\w*");
        // Of a customer it reads whether the account is active, and what the delivery area needs. Nothing personal.
        CodeOf(Store).Should().NotMatchRegex(@"\b(?:PhoneNormalized|ContactPhone|ContactName|DisplayName|AddressLine\d|Latitude|Longitude)\b");
    }

    /// <summary>Whoever saves a quote holds the lock on the cart, so that no change of the cart can come between.</summary>
    [Fact]
    public void AQuoteIsSavedOnlyUnderTheLockOnTheCart()
    {
        var saving = Regex.Matches(CodeOf(Service), @"transactions\.CheckoutAsync\(async \(carts, quotes, ct\) =>\s*\{\s*(.*?)\}, cancellationToken\);", RegexOptions.Singleline).Select(match => match.Groups[1].Value).ToArray();
        saving.Should().HaveCount(2).And.OnlyContain(work => work.StartsWith("var cart = await carts.LockAsync(customerId, ct);", StringComparison.Ordinal) && work.Contains("quotes.StageAsync(", StringComparison.Ordinal));
        Regex.Count(CodeOf(Service), @"\.StageAsync\(").Should().Be(2);
    }

    /// <summary>A client cannot send an amount, and the copies of the catalogue may be 30 seconds old.</summary>
    [Fact]
    public void NoAmountComesFromAClientOrFromACopy()
    {
        var request = Regex.Match(CodeOf(Application + "FoodCheckoutContracts.cs"), @"record FoodQuoteRequest\(([^)]*)\)").Groups[1].Value;
        request.Split(',').Select(parameter => parameter.Trim().Split(' ')[^1]).Should().BeEquivalentTo("Fulfilment", "AddressId");
        CodeOf(Controller).Should().NotMatchRegex(@"\[From(?:Query|Header|Body)");
        foreach (var file in Files) CodeOf(file).Should().NotMatchRegex(@"\b(?:IFoodCatalogue|IFoodCatalogueSource|CachedFoodCatalogueSource|ShortLivedCopies|ICache|double|float|decimal)\b", file);
    }

    [Fact]
    public void FoodAndPoojaSamagriKnowNothingOfEachOthersCheckout()
    {
        foreach (var file in Files)
            CodeOf(file).Should().NotMatchRegex(@"\bDharma\.(?:Order|PoojaSamagri|Payment)\b|\b(?:ICart\w+|CartService|ICheckout\w+|CheckoutService|CheckoutQuote\w*|OrderRecord|IOrder\w+|IInventory\w+)\b", file);
        foreach (var module in new[] { "Order", "PoojaSamagri", "Payment" })
            FilesMatching(@"\bI?Food(?:Checkout|Quote)\w*").Should().NotContain(file => file.StartsWith(module + "/", StringComparison.Ordinal));
    }

    private static string Source => Path.Combine(DependencyRulesTests.BackendRoot(), "src");

    private static string CodeOf(string file) => string.Join('\n', File.ReadAllLines(Path.Combine(Source, file)).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private static string[] FilesMatching(string pattern) =>
        [.. Directory.EnumerateFiles(Source, "*.cs", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(Source, file).Replace('\\', '/'))
            .Where(file => !Regex.IsMatch(file, "(?:^|/)(?:obj|bin|Migrations)/")).Where(file => Regex.IsMatch(CodeOf(file), pattern))];
}
