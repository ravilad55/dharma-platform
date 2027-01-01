using System.Text.RegularExpressions;
using FluentAssertions;

namespace Dharma.Architecture.Tests;

/// <summary>
/// The Pooja catalogue belongs to the Pandit module. It knows a product of the shop only by a read-only contract, and nothing of carts, orders, stock
/// or food. Administrators and customers have services and answers of their own.
/// </summary>
public sealed class PoojaCatalogueAccessTests
{
    private const string Application = "Pandit/Application/";
    private const string Persistence = "Dharma.Infrastructure/Persistence/";
    private const string Admin = "Dharma.Admin.Api/Controllers/";
    private const string Customer = "Dharma.Api/Controllers/PoojasController.cs";

    [Fact]
    public void TheTablesAreWrittenByOneStoreAndReadForCustomersByOneClass()
    {
        FilesMatching(@"\bPooja(?:Categories|Revisions|Charges|SamagriItems|Events)\b(?!\()|\bPoojas =>|\bPooja(?:Category|Revision|Charge|SamagriItem|Event)?Record\b|`pooja(?:s|_(?!shops`|booking)\w+)`")
            .Should().BeEquivalentTo(Persistence + "DharmaDbContext.cs", Persistence + "PoojaCatalogueModel.cs", Persistence + "EfPoojaStore.cs", Persistence + "EfPoojaCatalogue.cs", Persistence + "PanditScheduleModel.cs", Persistence + "PoojaBookingModel.cs");
        // The Poojas of a Pandit only have a foreign key to them.
        Regex.Matches(CodeOf(Persistence + "PanditScheduleModel.cs"), @"\bPoojaRecord\b").Should().ContainSingle();
        // And bookings one to the Pooja and one to the revision that the customer saw.
        Regex.Matches(CodeOf(Persistence + "PoojaBookingModel.cs"), @"\bHasOne<Pooja(?:Revision)?Record>").Should().HaveCount(2);
        CodeOf(Persistence + "EfPoojaCatalogue.cs").Should().NotMatchRegex(@"\b(?:SaveChanges|Add|Remove|Update|Attach|ExecuteUpdate|ExecuteDelete|ExecuteSql|FromSql)\w*\(").And.Contain("AsNoTracking");
        Regex.Matches(CodeOf(Persistence + "PoojaCatalogueModel.cs"), @"^(\w+) (?:sealed class|static class|interface) \w+", RegexOptions.Multiline).Select(match => match.Groups[1].Value)
            .Should().HaveCount(8).And.OnlyContain(visibility => visibility == "internal");
        Regex.Matches(CodeOf(Persistence + "DharmaDbContext.cs"), @"^\s*(\w+) DbSet<Pooja(?:Category|Revision|Charge|SamagriItem|Event)?Record>", RegexOptions.Multiline).Select(match => match.Groups[1].Value)
            .Should().HaveCount(6).And.OnlyContain(visibility => visibility == "internal");
        foreach (var type in new[] { "EfPoojaStore", "EfPoojaCatalogue", "EfRetailProductReferences" }) CodeOf(Persistence + type + ".cs").Should().MatchRegex($@"\ninternal sealed class {type}\(");
        CodeOf(Application + "PoojaStore.cs").Should().NotMatchRegex(@"\bpublic (?:sealed )?(?:interface|class|record)\b");
    }

    /// <summary>Everything that customers see begins with the same condition: published, released and in an active category.</summary>
    [Fact]
    public void OneMethodDecidesWhatCustomersSee()
    {
        var code = CodeOf(Persistence + "EfPoojaCatalogue.cs");
        Regex.Matches(code, @"dbContext\.Poojas\b").Should().ContainSingle();
        Regex.Match(code, @"IQueryable<Row> Visible\(\) =>.*?;", RegexOptions.Singleline).Value.Should().Contain("PoojaPublication.Published").And.Contain("PoojaRevisionStatus.Released").And.Contain("category.IsActive");
        Regex.Matches(code, @"\bVisible\(\)").Should().HaveCount(5, "its declaration, the numbers of the categories, the list, the details and the terms for free times");
    }

    [Fact]
    public void AdministratorsAndCustomersHaveServicesAndAnswersOfTheirOwn()
    {
        FilesMatching(@"\bIPoojaAdministrationService\b").Should().BeEquivalentTo(Application + "PoojaContracts.cs", Application + "PoojaAdministrationService.cs", "Dharma.Infrastructure/DependencyInjection.cs",
            Admin + "AdminPoojasController.cs", Admin + "AdminPoojaCategoriesController.cs");
        FilesMatching(@"\bIPoojaCatalogue\b").Should().BeEquivalentTo(Application + "PoojaContracts.cs", Persistence + "EfPoojaCatalogue.cs", "Dharma.Infrastructure/DependencyInjection.cs", Customer,
            // Free times exist only for what customers see, and with the values of the released revision.
            Application + "PanditProviderStore.cs", Application + "PanditScheduleService.cs", Application + "PanditAvailabilityService.cs", Persistence + "EfPanditTransactions.cs",
            // And a booking copies exactly these values.
            Application + "CeremonyPlanner.cs");
        FilesMatching(@"\bIPoojaStore\b").Should().BeEquivalentTo(Application + "PoojaStore.cs", Application + "PanditProviderStore.cs", Application + "PoojaAdministrationService.cs", Persistence + "EfPoojaStore.cs",
            Persistence + "EfPanditTransactions.cs", "Dharma.Infrastructure/DependencyInjection.cs", Application + "PanditScheduleService.cs", Application + "PanditAvailabilityService.cs", Application + "CeremonyPlanner.cs");
        // Schedules and free times only look names up there.
        foreach (var reader in new[] { "PanditScheduleService.cs", "PanditAvailabilityService.cs" }) Regex.Matches(CodeOf(Application + reader), @"\b[Pp]oojas\.(\w+Async)\(").Select(match => match.Groups[1].Value).Distinct().Should().BeEquivalentTo("ListReferencesAsync");
        Regex.Matches(CodeOf(Application + "CeremonyPlanner.cs"), @"\bpoojas\.(\w+Async)\(").Select(match => match.Groups[1].Value).Should().BeEquivalentTo("LockForBookingAsync");
        var customer = CodeOf(Customer);
        customer.Should().NotMatchRegex(@"\[Http(?!Get\b)", "customers only read");
        Regex.Matches(customer, @"\[Http").Should().HaveCount(3);
        Regex.Matches(customer, @"catalogueSwitch\.IsOn").Should().HaveCount(3, "each of them is off outside Development and Test");
        Regex.Matches(customer, @"if \(!catalogueSwitch\.IsOn\) return Hidden\(\);\s+if \(await guard\.RefuseCatalogueAsync\(this\) is \{ \} refusal\) return refusal;").Should().HaveCount(3, "nobody reads without a counted request");
        foreach (var answer in Regex.Matches(customer, @"public sealed record (Pooja\w+Dto)\((.*?)\)\s*[;\{]", RegexOptions.Singleline).Select(match => match.Groups[2].Value))
            answer.Should().NotBeEmpty().And.NotMatchRegex(@"(?i)status|version|note(?!s\b)|userid|createdby|publication|stock|reject|audit|shopname");
        Regex.Matches(customer, @"public sealed record Pooja\w+Dto").Should().HaveCount(6);
    }

    /// <summary>D11: a checklist refers to a product and never copies, orders, prices or reserves it.</summary>
    [Fact]
    public void TheCatalogueKnowsNothingOfCartsOrdersStockOrFood()
    {
        string[] own = [.. Files().Where(file => Regex.IsMatch(file, @"/\w*Pooja(?:s|Store|Catalogue|Input|Search|Contracts|AdministrationService|Models|CatalogueModel|sController|CategoriesController)\.cs$") && !file.StartsWith("PoojaSamagri/", StringComparison.Ordinal))];
        own.Should().HaveCount(13);
        own.Should().AllSatisfy(file => CodeOf(file).Should().NotMatchRegex(@"\b(?:I?Food\w+|\w*(?:Cart|Checkout|Reservation|Inventory|Payment)\w*|I?Order(?!By\b|\b|ByDescending\b)\w+|Dharma\.(?:Restaurant|PoojaSamagri|Order|Customer|Payment|Booking))\b", file));
        FilesMatching(@"\bIRetailProductReferences\b").Should().BeEquivalentTo("Dharma.Shared/Abstractions/RetailProducts.cs", Persistence + "EfRetailProductReferences.cs", Persistence + "EfPoojaCatalogue.cs",
            Persistence + "EfPanditTransactions.cs", Application + "PanditProviderStore.cs", Application + "PoojaAdministrationService.cs", "Dharma.Infrastructure/DependencyInjection.cs");
        Regex.Match(CodeOf("Dharma.Shared/Abstractions/RetailProducts.cs"), @"record RetailProductReference\((.*?)\)").Groups[1].Value.Should().Be("Guid Id, string Name, string ShopName, bool IsVisibleToCustomers");
        // Nobody of the shop, of the orders or of food knows the catalogue.
        Files().Where(file => Regex.IsMatch(file, @"^(?:Restaurant|PoojaSamagri|Order|Customer|Identity|Payment|Booking)/|/Ef(?:Food|Order|Cart|Inventory|Shop|Product)\w*\.cs$"))
            .Should().AllSatisfy(file => CodeOf(file).Should().NotMatchRegex(@"\bPooja(?:Life|Content|Revision|Samagri(?:Item|Supplier))\w*\b|`pooja_(?!shops`)", file));
    }

    [Fact]
    public void PricesAreWholePaiseAndNeverFloatingPoint()
    {
        string[] files = ["Pandit/Domain/PoojaCatalogue.cs", Application + "PoojaContracts.cs", Application + "PoojaInput.cs", Persistence + "PoojaCatalogueModel.cs", Persistence + "EfPoojaStore.cs", Admin + "PoojaModels.cs", Customer];
        files.Should().AllSatisfy(file => CodeOf(file).Should().NotMatchRegex(@"\b(?:double|float)\b", file));
        files.SelectMany(file => Regex.Matches(CodeOf(file), @"\b(\w+\??) (?:BasePriceMinor|AmountMinor)\b").Select(match => match.Groups[1].Value)).Should().NotBeEmpty().And.OnlyContain(type => type == "long" || type == "long?");
        files.SelectMany(file => Regex.Matches(CodeOf(file), @"\bdecimal\?? (\w+)").Select(match => match.Groups[1].Value)).Distinct().Should().BeEquivalentTo("Quantity", "MaxQuantity");
    }

    /// <summary>D20: whoever is only an administrator writes drafts. Deciding, publishing and every change of a category need the second policy.</summary>
    [Fact]
    public void EveryDecisionNeedsTheContentApprover()
    {
        static string[] Methods(string file, bool approver) =>
        [
            .. Regex.Matches(CodeOf(file), @"((?:^    \[[^\n]*\]\n)+)    public Task<IActionResult> (\w+)\(", RegexOptions.Multiline).Where(match => match.Groups[1].Value.Contains("AdminAuthorization.ContentApprover", StringComparison.Ordinal) == approver).Select(match => match.Groups[2].Value)
        ];
        Methods(Admin + "AdminPoojasController.cs", approver: true).Should().BeEquivalentTo("Approve", "Reject", "Publish", "Unpublish", "Archive");
        Methods(Admin + "AdminPoojasController.cs", approver: false).Should().BeEquivalentTo("List", "Create", "Get", "ListRevisions", "ListHistory", "StartRevision", "UpdateDraft", "Submit", "Withdraw");
        Methods(Admin + "AdminPoojaCategoriesController.cs", approver: true).Should().BeEquivalentTo("Create", "Update", "Activate", "Deactivate");
        Methods(Admin + "AdminPoojaCategoriesController.cs", approver: false).Should().BeEquivalentTo("List");
        foreach (var file in new[] { "AdminPoojasController.cs", "AdminPoojaCategoriesController.cs" }) CodeOf(Admin + file).Should().NotContain("[HttpDelete").And.Contain("[Authorize(Policy = AdminAuthorization.AdminOnly)]");
    }

    [Fact]
    public void EveryLockIsAnnouncedAndTheStoreOwnsNoTransaction()
    {
        var store = CodeOf(Persistence + "EfPoojaStore.cs");
        Regex.Split(store, @"\n    (?=(?:public|private) )").Where(method => method.Contains("FOR UPDATE", StringComparison.Ordinal) || method.Contains("FOR SHARE", StringComparison.Ordinal)).ToArray()
            .Should().HaveCount(3, "a category, a Pooja, and a Pooja that is being booked").And.AllSatisfy(method => method.IndexOf("order.Before(PartnerLock.", StringComparison.Ordinal).Should().BeInRange(0, method.IndexOf("SELECT", StringComparison.Ordinal)));
        store.Should().NotMatchRegex(@"\b(?:BeginTransaction|SaveChanges|Commit|Rollback|ExecuteUpdate|ExecuteDelete|ExecuteSql)\w*\s*(?:<[^>]*>)?\(");
        // Three ways into a transaction: a new category, a new Pooja, and one shared method for each kind of change, which locks and compares first.
        var service = CodeOf(Application + "PoojaAdministrationService.cs");
        Regex.Matches(service, @"transactions\.RunAsync\(").Should().HaveCount(4);
        Regex.Matches(service, @"PanditETag\.RequireCurrent\(").Should().HaveCount(2);
        Regex.Matches(service, @"unit\.RequireActiveAdministratorAsync\(").Should().HaveCount(4);
    }

    private static string Source => Path.Combine(DependencyRulesTests.BackendRoot(), "src");

    private static string CodeOf(string file) => string.Join('\n', File.ReadAllLines(Path.Combine(Source, file)).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private static IEnumerable<string> Files() => Directory.EnumerateFiles(Source, "*.cs", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(Source, file).Replace('\\', '/'))
        .Where(file => !Regex.IsMatch(file, @"(?:^|/)(?:obj|bin|Migrations)/"));

    private static string[] FilesMatching(string pattern) => [.. Files().Where(file => Regex.IsMatch(CodeOf(file), pattern))];
}
