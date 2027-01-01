using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;

namespace Dharma.Architecture.Tests;

/// <summary>
/// Pandit providers: Identity owns organisations and memberships, the Pandit module owns the rules, and Infrastructure alone knows the tables.
/// Nothing here depends on food or on the shop, and the customer host does not know any of it.
/// </summary>
public sealed class PanditProviderAccessTests
{
    private const string Application = "Pandit/Application/";
    private const string Persistence = "Dharma.Infrastructure/Persistence/";
    private const string Controllers = "Dharma.Admin.Api/Controllers/";

    [Fact]
    public void ThePanditModuleKnowsNoDatabaseAndNoOtherModule()
    {
        DependencyRulesTests.References(DependencyRulesTests.ProjectPath("Pandit", "Application")).Select(reference => reference.Split('\\', '/')[^1])
            .Should().BeEquivalentTo("Dharma.Pandit.Domain.csproj", "Dharma.Shared.csproj");
        DependencyRulesTests.References(DependencyRulesTests.ProjectPath("Pandit", "Domain")).Should().BeEmpty();
        foreach (var layer in new[] { "Application", "Domain" })
            XDocument.Load(DependencyRulesTests.ProjectPath("Pandit", layer)).Descendants("PackageReference").Should().BeEmpty();
        XDocument.Load(DependencyRulesTests.ProjectPath("Pandit", "Application")).Descendants("InternalsVisibleTo").Select(element => (string?)element.Attribute("Include"))
            .Should().BeEquivalentTo("Dharma.Infrastructure", "Dharma.Admin.Api.Tests", "Dharma.Unit.Tests");
        Files().Where(file => file.StartsWith("Pandit/", StringComparison.Ordinal))
            .Should().NotBeEmpty().And.AllSatisfy(file => CodeOf(file).Should().NotMatchRegex(@"\b(?:EntityFrameworkCore|MySqlConnector|Microsoft\.AspNetCore|Dharma\.(?!Pandit\b|SharedKernel\b)[A-Z]\w+)", file));
    }

    [Fact]
    public void TheTablesAreTouchedByOneStoreOnlyAndNoRecordLeavesInfrastructure()
    {
        FilesMatching(@"\b(?:ServiceProviders|PanditVerifications|PanditVerificationChecks|PanditCreationRequests)\b|\b(?:ServiceProvider|PanditVerification|PanditVerificationCheck|PanditCreationRequest)Record\b|\b(?:service_providers|pandit_verification\w*|pandit_creation_requests)\b")
            .Should().BeEquivalentTo(Persistence + "DharmaDbContext.cs", Persistence + "PanditProviderModel.cs", Persistence + "EfPanditStore.cs");
        Regex.Matches(CodeOf(Persistence + "PanditProviderModel.cs"), @"^(\w+) (?:sealed class|static class|enum) \w+", RegexOptions.Multiline).Select(match => match.Groups[1].Value)
            .Should().HaveCount(6).And.OnlyContain(visibility => visibility == "internal");
        Regex.Matches(CodeOf(Persistence + "DharmaDbContext.cs"), @"^\s*(\w+) DbSet<(?:ServiceProvider|PanditVerification\w*|PanditCreationRequest)Record>", RegexOptions.Multiline).Select(match => match.Groups[1].Value)
            .Should().HaveCount(4).And.OnlyContain(visibility => visibility == "internal");
        CodeOf(Application + "PanditProviderStore.cs").Should().NotMatchRegex(@"\bpublic (?:sealed )?(?:interface|class|record)\b");
        foreach (var type in new[] { "EfPanditStore", "EfPanditTransactions" }) CodeOf(Persistence + type + ".cs").Should().MatchRegex($@"\ninternal sealed (?:partial )?class {type}\(");
    }

    [Fact]
    public void OnlyTheAdminHostUsesTheServicesAndNoAnswerHoldsAnEntity()
    {
        FilesMatching(@"\bIPanditAdministrationService\b").Should().BeEquivalentTo(Application + "PanditProviderContracts.cs", Application + "PanditAdministrationService.cs", "Dharma.Infrastructure/DependencyInjection.cs",
            Controllers + "AdminPanditsController.cs");
        FilesMatching(@"\bIPanditPartnerService\b").Should().BeEquivalentTo(Application + "PanditProviderContracts.cs", Application + "PanditPartnerService.cs", "Dharma.Infrastructure/DependencyInjection.cs",
            Controllers + "PartnerPanditsController.cs");
        // What customers can reach is the old read-only catalogue and free times without a name, and nothing about verification or membership.
        Files().Where(file => file.StartsWith("Dharma.Api/", StringComparison.Ordinal))
            .Should().AllSatisfy(file => CodeOf(file).Should().NotMatchRegex(@"\bPandit(?:Verification|Provider|Overview|Member|Details)\b|\bIPandit(?!QueryService\b|Availability\b)\w+", file));
        // The Pandit's own answer has no reason, note, check, legal name or administrator.
        var own = Regex.Match(CodeOf(Controllers + "PanditModels.cs"), @"record PartnerPanditDto\((.*?)\)\s*\{", RegexOptions.Singleline).Groups[1].Value;
        own.Should().NotBeEmpty().And.NotMatchRegex(@"(?i)reason|note|check|legal|userid|version");
        // A Pandit only reads.
        CodeOf(Controllers + "PartnerPanditsController.cs").Should().NotMatchRegex(@"\[Http(?!Get\b)");
    }

    [Fact]
    public void ThePanditCodeAndTheFoodAndShopCodeDoNotKnowEachOther()
    {
        string[] own = [Persistence + "EfPanditStore.cs", Persistence + "EfPanditTransactions.cs", Persistence + "PanditProviderModel.cs", Controllers + "AdminPanditsController.cs", Controllers + "PartnerPanditsController.cs",
            Controllers + "PanditEndpoint.cs", Controllers + "PanditModels.cs"];
        own.Should().AllSatisfy(file => CodeOf(file).Should().NotMatchRegex(@"\b(?:I?Food\w+|Ef(?:Food|Shop|Order|Cart)\w+|Dharma\.(?:Restaurant|PoojaSamagri|Order|Customer))\b", file));
        Files().Where(file => Regex.IsMatch(file, @"^(?:Restaurant|PoojaSamagri|Order|Customer|Identity)/|/\w*Food\w*\.cs$"))
            .Should().AllSatisfy(file => CodeOf(file).Should().NotMatchRegex(@"\bDharma\.Pandit\b|\bservice_providers\b", file));
        // A membership is enough: there is no account role for Pandits.
        FilesMatching(@"""PANDIT""|\bRole(?:Codes)?\.Pandit\b").Should().BeEmpty();
    }

    /// <summary>Every locking statement is announced to the guard of the lock order first, and only EfPanditTransactions begins a transaction.</summary>
    [Fact]
    public void EveryLockIsAnnouncedTheStoreOwnsNoTransactionAndNothingIsDeleted()
    {
        var store = CodeOf(Persistence + "EfPanditStore.cs");
        Regex.Split(store, @"\n    (?=(?:public|private) )").Where(method => method.Contains("FOR UPDATE", StringComparison.Ordinal)).ToArray()
            .Should().HaveCount(3).And.AllSatisfy(method => method.IndexOf("order.Before(PartnerLock.", StringComparison.Ordinal).Should().BeInRange(0, method.IndexOf("SELECT", StringComparison.Ordinal)));
        store.Should().NotMatchRegex(@"\b(?:BeginTransaction|SaveChanges|Commit|Rollback|ExecuteUpdate|ExecuteDelete|ExecuteSql|Remove)\w*\s*(?:<[^>]*>)?\(");
        FilesMatching(@"\bIPanditTransactions\b").Should().BeEquivalentTo(Application + "PanditProviderStore.cs", Application + "PanditAdministrationService.cs", Persistence + "EfPanditTransactions.cs", "Dharma.Infrastructure/DependencyInjection.cs",
            // The catalogue of Poojas uses the same runner (PoojaCatalogueAccessTests).
            Application + "PoojaAdministrationService.cs",
            // So do the schedules (PanditScheduleAccessTests).
            Application + "PanditScheduleService.cs");
        // Nothing is decided on a state that was not locked.
        Regex.Matches(CodeOf(Application + "PanditAdministrationService.cs"), @"transactions\.RunAsync\(").Should().HaveCount(7);
        Regex.Matches(CodeOf(Application + "PanditAdministrationService.cs"), @"= await LockAsync\(unit, panditId").Should().HaveCount(6, "only creating a Pandit has nothing to lock");
    }

    /// <summary>D13: no document, no copy of one and no number of one is stored.</summary>
    [Fact]
    public void NothingAboutIdentityDocumentsCanBeStored()
    {
        CodeOf(Persistence + "PanditProviderModel.cs").Should().NotMatchRegex(@"(?i)aadhaar|document(?!s? *\.)\w*\s*\{ get|\bpan(?:number)?\b|FileKey|ImageKey|Url|byte\[\]|blob");
    }

    private static string Source => Path.Combine(DependencyRulesTests.BackendRoot(), "src");

    private static string CodeOf(string file) => string.Join('\n', File.ReadAllLines(Path.Combine(Source, file)).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private static IEnumerable<string> Files() => Directory.EnumerateFiles(Source, "*.cs", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(Source, file).Replace('\\', '/'))
        .Where(file => !Regex.IsMatch(file, @"(?:^|/)(?:obj|bin|Migrations)/"));

    private static string[] FilesMatching(string pattern) => [.. Files().Where(file => Regex.IsMatch(CodeOf(file), pattern))];
}
