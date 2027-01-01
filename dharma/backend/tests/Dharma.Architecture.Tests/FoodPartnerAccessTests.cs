using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;

namespace Dharma.Architecture.Tests;

/// <summary>
/// The food partner foundation (doc 29 §11): Identity owns organisations and memberships, Restaurant owns businesses and outlets, and Infrastructure
/// alone knows the tables. Menus (doc 30) belong to Restaurant as well. A file is added to one of these lists only deliberately.
/// </summary>
public sealed class FoodPartnerAccessTests
{
    private const string Application = "Restaurant/Application/";
    private const string Persistence = "Dharma.Infrastructure/Persistence/";

    [Fact]
    public void EachTableIsTouchedByOneStoreOnly()
    {
        FilesMatching(@"\b(?:PartnerOrganizations|PartnerMemberships|PartnerOrganizationRecord|PartnerMembershipRecord)\b|partner_(?:organizations|memberships)\b").Should().BeEquivalentTo(
            Persistence + "DharmaDbContext.cs", Persistence + "FoodPartnerRecords.cs", Persistence + "FoodPartnerModel.cs", Persistence + "EfPartnerMembers.cs",
            // A Pandit provider belongs to an organisation: only the foreign key.
            Persistence + "PanditProviderModel.cs");
        // The mapping of the menu names the outlet once more, for its foreign key.
        FilesMatching(@"\bFood(?:Businesses|Outlets|OutletStaff|OutletHours|OutletClosures|OutletServiceAreas)\b|\bFood(?:Business|Outlet)\w*Record\b|\bfood_(?:businesses|outlets|outlet_\w+)\b").Should().BeEquivalentTo(
            Persistence + "DharmaDbContext.cs", Persistence + "FoodPartnerRecords.cs", Persistence + "FoodPartnerModel.cs", Persistence + "EfFoodStore.cs", Persistence + "FoodMenuModel.cs",
            Persistence + "EfFoodCatalogueReader.cs", Persistence + "FoodCartRecords.cs", Persistence + "EfFoodCartStore.cs", Persistence + "FoodQuoteRecords.cs",
            // An order names its outlet.
            Persistence + "FoodOrderRecords.cs");
        FilesMatching(@"\bdbContext\.Food(?:Menus|MenuCategories|MenuItems|ItemVariants|AddOnGroups|AddOns)\b|\bFood(?:Menu|MenuCategory|MenuItem|ItemVariant|AddOnGroup|AddOn)Record\b|\bfood_(?:menus|menu_(?:categories|items)|item_variants|addon\w*)\b").Should().BeEquivalentTo(
            Persistence + "DharmaDbContext.cs", Persistence + "FoodMenuRecords.cs", Persistence + "FoodMenuModel.cs", Persistence + "EfFoodMenuStore.cs", Persistence + "EfFoodCatalogueReader.cs",
            // The cart refers to dishes, and reads their names.
            Persistence + "FoodCartRecords.cs", Persistence + "EfFoodCartStore.cs");
    }

    [Fact]
    public void NoRecordLeavesInfrastructure()
    {
        var records = Regex.Matches(CodeOf(Persistence + "FoodPartnerRecords.cs"), @"^(\w+) sealed class (\w+)", RegexOptions.Multiline);
        records.Should().HaveCount(8);
        var menuRecords = Regex.Matches(CodeOf(Persistence + "FoodMenuRecords.cs"), @"^(\w+) sealed class (\w+)", RegexOptions.Multiline);
        menuRecords.Should().HaveCount(6);
        records.Concat(menuRecords).Select(match => match.Groups[1].Value).Should().OnlyContain(visibility => visibility == "internal");
        Regex.Matches(CodeOf(Persistence + "DharmaDbContext.cs"), @"^\s*(\w+) DbSet<(?:Partner|Food)\w+Record>", RegexOptions.Multiline).Select(match => match.Groups[1].Value)
            .Should().HaveCount(8 + 6 + 3 + 1 + 5 + 3).And.OnlyContain(visibility => visibility == "internal");
        foreach (var (file, type) in new[] { ("EfPartnerMembers.cs", "EfPartnerMembers"), ("EfFoodStore.cs", "EfFoodStore"), ("EfFoodTransactions.cs", "EfFoodTransactions"), ("PartnerLockOrder.cs", "PartnerLockOrder"),
            ("EfFoodMenuStore.cs", "EfFoodMenuStore"), ("EfFoodMenuReader.cs", "EfFoodMenuReader"), ("EfFoodCatalogueReader.cs", "EfFoodCatalogueReader"), ("CachedFoodCatalogueSource.cs", "CachedFoodCatalogueSource") })
            CodeOf(Persistence + file).Should().MatchRegex($@"\ninternal sealed (?:partial )?class {type}\(");
        foreach (var contracts in new[] { "FoodStore.cs", "FoodMenuStore.cs", "FoodCatalogueSource.cs" }) CodeOf(Application + contracts).Should().NotMatchRegex(@"\bpublic (?:sealed |partial )*(?:interface|class|record)\b");
        Friends(Application + "Dharma.Restaurant.Application.csproj").Should().BeEquivalentTo("Dharma.Infrastructure", "Dharma.Admin.Api.Tests");
    }

    /// <summary>The rules of a module know neither the database nor another module; what they share is a contract in Dharma.Shared.</summary>
    [Fact]
    public void TheRestaurantModuleKnowsNoDatabaseAndNoOtherModule()
    {
        DependencyRulesTests.References(DependencyRulesTests.ProjectPath("Restaurant", "Application")).Select(reference => reference.Split('\\', '/')[^1])
            .Should().BeEquivalentTo("Dharma.Restaurant.Domain.csproj", "Dharma.Shared.csproj");
        DependencyRulesTests.References(DependencyRulesTests.ProjectPath("Restaurant", "Domain")).Should().BeEmpty();
        XDocument.Load(DependencyRulesTests.ProjectPath("Restaurant", "Application")).Descendants("PackageReference").Should().BeEmpty();
        Directory.EnumerateFiles(Path.Combine(Source, "Restaurant"), "*.cs", SearchOption.AllDirectories).Where(file => !Regex.IsMatch(file, @"[\\/](?:obj|bin)[\\/]"))
            .Should().AllSatisfy(file => File.ReadAllText(file).Should().NotMatchRegex(@"\b(?:EntityFrameworkCore|MySqlConnector|Microsoft\.AspNetCore|Dharma\.(?!Restaurant\b|SharedKernel\b)[A-Z]\w+)"));
    }

    /// <summary>
    /// Only the food controllers of the admin host call the services; the customer host does not. A controller added here also needs its policy in
    /// FoodEndpointPolicyTests of the admin API.
    /// </summary>
    [Fact]
    public void OnlyTheFoodControllersOfTheAdminHostUseTheServices()
    {
        const string controllers = "Dharma.Admin.Api/Controllers/";
        FilesMatching(@"\bIFood(?:Business|Member|Outlet|Partner|Menu)Service\b").Should().BeEquivalentTo(
            Application + "FoodBusinessService.cs", Application + "FoodMemberService.cs", Application + "FoodOutletService.cs", Application + "FoodPartnerService.cs",
            Application + "FoodMenuService.cs", controllers + "AdminFoodMenuController.cs", controllers + "PartnerFoodMenuController.cs",
            "Dharma.Infrastructure/DependencyInjection.cs", controllers + "AdminFoodBusinessesController.cs", controllers + "AdminFoodMembersController.cs",
            controllers + "AdminFoodOutletsController.cs", controllers + "PartnerFoodBusinessesController.cs", controllers + "PartnerFoodOutletsController.cs");
    }

    [Fact]
    public void MembershipsAreReachedOnlyThroughTheirContractAndMakeNobodyAnAdministrator()
    {
        FilesMatching(@"\bIPartnerMembers\b").Should().BeEquivalentTo(
            "Dharma.Shared/Abstractions/PartnerMembers.cs", "Identity/Application/AuthService.cs", Application + "FoodStore.cs", Application + "FoodBusinessService.cs", Application + "FoodMemberService.cs",
            Application + "FoodOutletService.cs", Application + "FoodPartnerService.cs", Application + "FoodMenuService.cs", Persistence + "EfPartnerMembers.cs", Persistence + "EfFoodTransactions.cs", "Dharma.Infrastructure/DependencyInjection.cs",
            // An order takes the lock on the customer's account through it, and nothing else (FoodOrderAccessTests).
            Application + "FoodOrderStore.cs", Persistence + "EfFoodCartTransactions.cs", Application + "FoodPartnerOrderService.cs",
            // Pandit providers are partner organisations too (PanditProviderAccessTests).
            "Pandit/Application/PanditProviderStore.cs", "Pandit/Application/PanditAdministrationService.cs", "Pandit/Application/PanditPartnerService.cs", "Pandit/Application/PanditScheduleService.cs", "Pandit/Application/PanditAvailabilityService.cs", Persistence + "EfPanditTransactions.cs",
            // A Pandit answers a booking as a member of the provider (PoojaBookingAccessTests).
            "Booking/Application/BookingStore.cs", "Booking/Application/BookingService.cs", Persistence + "EfBookingTransactions.cs");
        // A membership admits to the sign-in (AuthService), but there is no account role for it.
        FilesMatching(@"""RESTAURANT""|Role\.Restaurant\b").Should().BeEmpty();
    }

    /// <summary>Every locking statement is announced to the guard of the lock order first, and nothing but EfFoodTransactions begins a transaction.</summary>
    [Fact]
    public void EveryLockIsAnnouncedAndTheStoresOwnNoTransaction()
    {
        foreach (var file in new[] { "EfPartnerMembers.cs", "EfFoodStore.cs" })
        {
            var code = CodeOf(Persistence + file);
            var methods = Regex.Split(code, @"\n    (?=(?:public|private) )").Where(method => Regex.IsMatch(method, @"FOR (?:UPDATE|SHARE)")).ToArray();
            methods.Should().NotBeEmpty().And.AllSatisfy(method => method.IndexOf("order.Before(PartnerLock.", StringComparison.Ordinal).Should().BeInRange(0, method.IndexOf("SELECT", StringComparison.Ordinal)));
            code.Should().NotMatchRegex(@"\b(?:BeginTransaction|UseTransaction|SaveChanges|Commit|Rollback|CreateExecutionStrategy|ExecuteUpdate|ExecuteDelete|ExecuteSql)\w*\s*(?:<[^>]*>)?\(", file);
            code.Should().NotMatchRegex(@"\b(?:ITransactionBoundary|IServiceScopeFactory|IServiceProvider)\b", file);
        }
        // Menus have no lock of their own: whoever changes one holds the lock on the outlet. Nothing of a menu is ever removed.
        CodeOf(Persistence + "EfFoodMenuStore.cs").Should().NotMatchRegex(@"FOR (?:UPDATE|SHARE)|FromSql|\.Remove\w*\(|\b(?:BeginTransaction|SaveChanges|ExecuteUpdate|ExecuteDelete|ExecuteSql|ITransactionBoundary)");
        Regex.Matches(CodeOf(Application + "FoodMenuService.cs"), @"\btransactions\.RunAsync\(").Should().ContainSingle();
        CodeOf(Application + "FoodMenuService.cs").Should().MatchRegex(@"transactions\.RunAsync\([^;]+;\s*var \(locked, now\) = await FoodOutletService\.LockAsync\(");
        // A statement that locks several rows names its index. Otherwise MySQL may read the whole table and wait for other businesses.
        var several = Regex.Matches(CodeOf(Persistence + "EfPartnerMembers.cs"), @"\$""SELECT [^""]*WHERE (?:m\.)?`OrganizationId` = \{organizationId\} ORDER BY[^""]*""").Select(match => match.Value).ToArray();
        several.Should().HaveCount(3).And.OnlyContain(sql => sql.Contains("FORCE INDEX (`IX_partner_memberships_OrganizationId_UserId`)", StringComparison.Ordinal));
        // Only the assignments, the weekly hours and PIN codes of the delivery area are ever deleted; the audit log keeps the old ones. Everything else is kept.
        Regex.Matches(CodeOf(Persistence + "EfFoodStore.cs") + CodeOf(Persistence + "EfPartnerMembers.cs"), @"(\w+)\.Remove\w*\(").Select(match => match.Groups[1].Value)
            .Should().BeEquivalentTo("FoodOutletHours", "FoodOutletStaff", "FoodOutletServiceAreas");
        FilesMatching(@"\bIFoodTransactions\b").Should().BeEquivalentTo(Application + "FoodStore.cs", Application + "FoodPartnerOrderService.cs", Application + "FoodBusinessService.cs", Application + "FoodMemberService.cs",
            Application + "FoodOutletService.cs", Application + "FoodPartnerService.cs", Application + "FoodMenuService.cs", Persistence + "EfFoodTransactions.cs", "Dharma.Infrastructure/DependencyInjection.cs");
    }

    /// <summary>
    /// The public catalogue (doc 31) reads and never changes anything. Together with the food cart, its checkout, the orders and their payments (FoodCartAccessTests, FoodCheckoutAccessTests, FoodOrderAccessTests, FoodPaymentAccessTests) it is all that the customer host knows about
    /// food, and only its controller uses it. The reader does not even name the columns that customers must not see.
    /// </summary>
    [Fact]
    public void TheCustomerHostKnowsOnlyTheReadOnlyCatalogueTheCartItsCheckoutItsOrdersAndTheirPayments()
    {
        FilesMatching(@"\bIFoodCatalogue\b").Should().BeEquivalentTo(Application + "FoodCatalogueContracts.cs", Application + "FoodCatalogue.cs", "Dharma.Infrastructure/DependencyInjection.cs",
            "Dharma.Api/Controllers/FoodOutletsController.cs");
        FilesMatching(@"\bDharma\.Restaurant\b").Where(file => file.StartsWith("Dharma.Api/", StringComparison.Ordinal)).Should().BeEquivalentTo("Dharma.Api/Controllers/FoodOutletsController.cs", "Dharma.Api/Controllers/FoodCartController.cs",
            "Dharma.Api/Controllers/FoodCheckoutController.cs", "Dharma.Api/Controllers/FoodOrdersController.cs", "Dharma.Api/Controllers/FoodPaymentsController.cs", "Dharma.Api/Payments/FoodPaymentWorker.cs", "Dharma.Api/Food/FoodOrderWorker.cs");
        CodeOf("Dharma.Api/Controllers/FoodOutletsController.cs").Should().NotMatchRegex(@"\[Http(?!Get\b)\w+|\bIFood(?!Catalogue\b)\w+");
        var reader = CodeOf(Persistence + "EfFoodCatalogueReader.cs");
        reader.Should().NotMatchRegex(@"FOR (?:UPDATE|SHARE)|FromSql|dbContext(?:\.\w+)?\.(?:Add|Remove|Update|Attach)\w*\(|SaveChanges|Execute(?:Update|Delete|Sql)");
        reader.Should().NotMatchRegex(@"\b(?:ContactPhone|ContactEmail|Gstin|Latitude|Longitude|Submitted\w*|FssaiRefus\w*|FssaiSubmitted\w*|\w*Note|Reason|ImageKey|PartnerMemberships|PartnerOrganizations|FoodOutletStaff)\b");
        // Of the delivery area it reads the outlets of one PIN code, and never the PIN codes of an outlet. No public type has a list of them.
        Regex.Matches(reader, @"FoodOutletServiceAreas[^;]*;").Should().ContainSingle().Which.Value.Should().MatchRegex(@"Where\(area => area\.PostalCode == postalCode\)\.Select\(area => area\.OutletId\)");
        FilesMatching(@"\bDeliveryArea\.PostalCodes\b").Should().BeEquivalentTo(Application + "FoodOutletService.cs", "Dharma.Admin.Api/Controllers/FoodResponses.cs");
        // Pictures: customers get an address in the API. The storage is behind the catalogue, and nothing in the customer host processes or stores anything.
        Regex.Matches(CodeOf(Application + "FoodCatalogueContracts.cs"), @"string\?? \w*(?i:image|key)\w*").Select(match => match.Value).Should().BeEquivalentTo("string? ImageUrl");
        FilesMatching(@"\bIFoodImageProcessor\b").Should().BeEquivalentTo(Application + "FoodMenuContracts.cs", Application + "FoodMenuService.cs", "Dharma.Infrastructure/Media/FoodImageProcessor.cs",
            "Dharma.Infrastructure/DependencyInjection.cs");
        FilesMatching(@"\bSkiaSharp\b").Should().BeEquivalentTo("Dharma.Infrastructure/Media/FoodImageProcessor.cs");
        FilesMatching(@"\bIFoodImageStorage\b").Should().BeEquivalentTo(Application + "FoodMenuContracts.cs", Application + "FoodPictures.cs", Application + "FoodMenuService.cs", Application + "FoodCatalogue.cs",
            "Dharma.Infrastructure/Media/FoodImageStorage.cs");
        CodeOf(Application + "FoodCatalogue.cs").Should().NotMatchRegex(@"\bimages\.(?!IsAvailable\b|ReadPictureAsync\b)");
        CodeOf(Application + "FoodCatalogueContracts.cs").Should().NotMatchRegex(@"(?i)\b\w*(?:phone|email|latitude|longitude|gstin)\w*\b");
    }

    private static string Source => Path.Combine(DependencyRulesTests.BackendRoot(), "src");

    private static string CodeOf(string file) => string.Join('\n', File.ReadAllLines(Path.Combine(Source, file)).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private static string?[] Friends(string project) =>
        XDocument.Load(Path.Combine(Source, project)).Descendants("InternalsVisibleTo").Select(element => (string?)element.Attribute("Include")).ToArray();

    /// <summary>Source files with a match outside comments, relative to src. Migrations and generated files are left out.</summary>
    private static string[] FilesMatching(string pattern) =>
        Directory.EnumerateFiles(Source, "*.cs", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(Source, file).Replace('\\', '/'))
            .Where(file => !Regex.IsMatch(file, @"(?:^|/)(?:obj|bin|Migrations)/"))
            .Where(file => File.ReadLines(Path.Combine(Source, file)).Any(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && Regex.IsMatch(line, pattern)))
            .ToArray();
}
