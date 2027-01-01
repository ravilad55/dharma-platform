using System.Text.RegularExpressions;
using FluentAssertions;

namespace Dharma.Architecture.Tests;

/// <summary>
/// The schedules of Pandits: one store, one service, and a check of reserved time in every change. The old booking slots, food and the shop have no
/// part in it, and customers reach only free times without anybody's name.
/// </summary>
public sealed class PanditScheduleAccessTests
{
    private const string Domain = "Pandit/Domain/PanditSchedule.cs";
    private const string Application = "Pandit/Application/";
    private const string Persistence = "Dharma.Infrastructure/Persistence/";
    private const string Controllers = "Dharma.Admin.Api/Controllers/";
    private const string Service = Application + "PanditScheduleService.cs";
    private const string PublicTimes = "Dharma.Api/Controllers/PoojaAvailabilityController.cs";

    [Fact]
    public void TheTablesAreTouchedByOneStoreOnlyAndNoRecordLeavesInfrastructure()
    {
        FilesMatching(@"\bPandit(?:Schedules|WeeklyHours|CalendarEntries|ServiceAreas|Poojas|ScheduleEvents)\b|\bPandit(?:Schedule|WeeklyHours|CalendarEntry|ServiceArea|Pooja|ScheduleEvent)Record\b|\bpandit_(?:schedule\w*|weekly_hours|calendar_entries|service_areas|poojas)\b")
            .Should().BeEquivalentTo(Persistence + "DharmaDbContext.cs", Persistence + "PanditScheduleModel.cs", Persistence + "EfPanditScheduleStore.cs");
        Regex.Matches(CodeOf(Persistence + "PanditScheduleModel.cs"), @"^(\w+) (?:sealed class|static class|enum) \w+", RegexOptions.Multiline).Select(match => match.Groups[1].Value)
            .Should().HaveCount(7).And.OnlyContain(visibility => visibility == "internal");
        Regex.Matches(CodeOf(Persistence + "DharmaDbContext.cs"), @"^\s*(\w+) DbSet<Pandit(?:Schedule|WeeklyHours|CalendarEntry|ServiceArea|Pooja|ScheduleEvent)Record>", RegexOptions.Multiline).Select(match => match.Groups[1].Value)
            .Should().HaveCount(6).And.OnlyContain(visibility => visibility == "internal");
        var store = CodeOf(Persistence + "EfPanditScheduleStore.cs");
        store.Should().MatchRegex(@"\ninternal sealed class EfPanditScheduleStore\(").And.NotMatchRegex(@"\b(?:BeginTransaction|SaveChanges|Commit|Rollback|ExecuteUpdate|ExecuteDelete|ExecuteSql)\w*\s*(?:<[^>]*>)?\(");
        // Only a period of the normal week and a PIN code are ever removed; the history keeps what they were.
        Regex.Matches(store, @"\.Remove(?:Range)?\((?!\()").Should().HaveCount(2);
        store.Should().Contain("dbContext.PanditWeeklyHours.Remove(row)").And.Contain("dbContext.PanditServiceAreas.RemoveRange(");
        store.IndexOf("order.Before(PartnerLock.Outlet)", StringComparison.Ordinal).Should().BeInRange(0, store.IndexOf("FOR UPDATE", StringComparison.Ordinal));
    }

    /// <summary>There is one way to change a schedule, and it locks, compares the version and looks at reserved time, in this order.</summary>
    [Fact]
    public void EveryChangeLocksComparesAndChecksReservedTimeBeforeItIsStaged()
    {
        var service = CodeOf(Service);
        Regex.Matches(service, @"transactions\.RunAsync\(").Should().ContainSingle();
        Regex.Matches(service, @"\.StageAsync\(").Should().ContainSingle();
        string[] steps = ["RequireActiveAdministratorAsync(ct)", "LockActiveMemberAsync(", "Schedules.LockAsync(", "Schedules.GetAsync(", "PanditETag.RequireCurrent(", "await RequireChangesLeftAsync(unit", "await RequireNoReservedTimeOutsideAsync(unit", ".StageAsync(", "unit.Record("];
        steps.Select(step => service.IndexOf(step, StringComparison.Ordinal)).Should().NotContain(-1).And.BeInAscendingOrder();
        FilesMatching(@"\.StageAsync\(before, after").Should().BeEquivalentTo(Service);
    }

    [Fact]
    public void AdministratorsAndPanditsHaveServicesOfTheirOwnAndCustomersHaveNone()
    {
        string[] shared = [Application + "PanditScheduleContracts.cs", Service, "Dharma.Infrastructure/DependencyInjection.cs"];
        FilesMatching(@"\bIPanditScheduleAdministration\b").Should().BeEquivalentTo([.. shared, Controllers + "AdminPanditScheduleController.cs"]);
        FilesMatching(@"\bIOwnPanditSchedule\b").Should().BeEquivalentTo([.. shared, Controllers + "PartnerPanditScheduleController.cs"]);
        // Time zone, travel pause, area and Poojas belong to administrators.
        var own = Regex.Match(CodeOf(Application + "PanditScheduleContracts.cs"), @"interface IOwnPanditSchedule\s*\{(.*?)\n\}", RegexOptions.Singleline).Groups[1].Value;
        own.Should().Contain("SetHoursAsync").And.NotMatchRegex("(?i)settings|zone|buffer|area|pooja|check");
        CodeOf(Controllers + "PartnerPanditScheduleController.cs").Should().NotMatchRegex("(?i)settings|history|AdminOnly|SetServiceArea|SetPoojas|ScheduleCheck");
        Files().Where(file => file.StartsWith("Dharma.Api/", StringComparison.Ordinal)).Should().AllSatisfy(file => CodeOf(file).Should().NotMatchRegex(@"\b(?:PanditSchedule|IOwnPanditSchedule|IPanditSchedule)\w*\b", file));
        // The answer for both names a side, never an account; and nobody can enter a reason for an absence.
        var models = CodeOf(Controllers + "PanditScheduleModels.cs");
        foreach (var answer in new[] { "PanditScheduleDto", "LastScheduleChangeDto" }) Regex.Match(models, $@"record {answer}\((.*?)\)", RegexOptions.Singleline).Groups[1].Value.Should().NotBeEmpty().And.NotContain("UserId");
        foreach (var file in new[] { Domain, Persistence + "PanditScheduleModel.cs", Controllers + "PanditScheduleModels.cs" }) CodeOf(file).Should().NotMatchRegex(@"\b(?:Reason|Note|Comment|Remark)\b", file);
    }

    /// <summary>
    /// Free times come from one calculation, read in one snapshot. Customers and administrators ask the same one, and nothing reserves:
    /// the calculation cannot write at all.
    /// </summary>
    [Fact]
    public void FreeTimesHaveOneCalculationWithoutLocksOrWrites()
    {
        const string Calculation = Application + "PanditAvailabilityService.cs";
        FilesMatching(@"\bIPanditAvailability\b").Should().BeEquivalentTo(Calculation, "Dharma.Infrastructure/DependencyInjection.cs", PublicTimes);
        FilesMatching(@"\bIPanditScheduleCheck\b").Should().BeEquivalentTo(Calculation, "Dharma.Infrastructure/DependencyInjection.cs", Controllers + "AdminPanditScheduleController.cs");
        FilesMatching(@"\bPanditAvailability\.(?:Starts|StatesOf|Offered)\(").Should().BeEquivalentTo(Calculation);
        var code = CodeOf(Calculation);
        Regex.Matches(code, @"transactions\.ExecuteAsync\(.*Snapshot, cancellationToken\)").Should().HaveCount(2);
        Regex.Matches(code, @"transactions\.").Should().HaveCount(2);
        code.Should().Contain("IsolationLevel.RepeatableRead").And.Contain("PanditReadiness.Missing(").And.NotMatchRegex(@"\b(?:Stage|Lock(?!WaitSeconds)|Record|Save|Reserve)\w*\(|\bIPanditTransactions\b|ProviderStatus|VerificationStatus");
        // What the customer API gets says nothing about Pandits.
        Regex.Match(code, @"record PoojaAvailability\((.*?)\)").Groups[1].Value.Should().Be("PoojaTerms Terms, bool IsAreaServed, IReadOnlyList<AvailableTime> Times");
    }

    /// <summary>The public endpoints: reading only, behind the switch and a counted request, and without a word about Pandits or reasons.</summary>
    [Fact]
    public void ThePublicTimesAreSwitchedCountedAndSilentAboutPandits()
    {
        var code = CodeOf(PublicTimes);
        Regex.Matches(code, @"\[Http\w+").Select(match => match.Value).Should().Equal("[HttpGet", "[HttpGet");
        Regex.Matches(code, @"AnswerAsync\(poojaId,").Should().HaveCount(2);
        string[] steps = ["!catalogueSwitch.IsOn || !availabilitySwitch.IsOn", "guard.RefuseAvailabilityAsync(", "availability.FindAsync("];
        steps.Select(step => code.IndexOf(step, StringComparison.Ordinal)).Should().NotContain(-1).And.BeInAscendingOrder();
        Regex.Matches(code, @"availability\.\w+\(").Should().ContainSingle();
        code.Should().NotMatchRegex(@"IsAreaServed|RequiredPandits|IPanditScheduleCheck|ScheduleCheck|PanditReadiness|ILogger");
        foreach (var answer in Regex.Matches(code, @"public sealed record (Available\w+Dto)\((.*?)\);").Select(match => match.Groups[2].Value)) answer.Should().NotMatchRegex("(?i)pandit|missing|reason|count|area|name");
        Regex.Matches(code, @"public sealed record Available\w+Dto").Should().HaveCount(3);
    }

    [Fact]
    public void SchedulesDoNotUseTheOldSlotsNorFoodNorTheShop()
    {
        string[] own = [Domain, "Pandit/Domain/PanditServices.cs", "Pandit/Domain/PanditAvailability.cs", Application + "PanditAvailabilityService.cs", Application + "PanditScheduleContracts.cs", Service, Persistence + "PanditScheduleModel.cs", Persistence + "EfPanditScheduleStore.cs", Controllers + "AdminPanditScheduleController.cs", Controllers + "PartnerPanditScheduleController.cs", Controllers + "PanditScheduleModels.cs"];
        own.Should().AllSatisfy(file => CodeOf(file).Should().NotMatchRegex(@"\b(?:I?Food\w+|OutletTimeZone|BookingSlot\w*|booking_slots|pandit_services|Ef(?:Food|Shop|Order|Cart)\w+|Dharma\.(?:Restaurant|PoojaSamagri|Order|Customer))\b", file));
        // The time of the server plays no part.
        own.Should().AllSatisfy(file => CodeOf(file).Should().NotMatchRegex(@"\bDateTime(?:Offset)?\.(?:UtcNow|Now|Today)\b|TimeZoneInfo\.Local", file));
    }

    /// <summary>
    /// The rule for confirmed ceremonies is only as good as the answer about reserved time. Before there are bookings it is empty. The first table
    /// for them must come with an implementation that reads it: this test then fails until NoPanditReservedTimes is gone.
    /// </summary>
    [Fact]
    public void ReservedTimeIsEmptyOnlyAsLongAsThereAreNoBookingsOfPandits()
    {
        var tables = Files().Where(file => file.StartsWith(Persistence, StringComparison.Ordinal)).SelectMany(file => Regex.Matches(CodeOf(file), @"ToTable\(""(\w+)""")).Select(match => match.Groups[1].Value).ToArray();
        tables.Should().Contain("pandit_schedules").And.Contain("booking_slots");
        // booking_slots is the old catalogue, which nothing can book.
        var bookings = tables.Where(table => table != "booking_slots" && Regex.IsMatch(table, "booking|ceremon|pandit_\\w*(?:reserv|hold)|pooja_\\w*(?:reserv|hold|order)")).ToArray();
        var empty = FilesMatching(@"\bNoPanditReservedTimes\b");
        if (bookings.Length > 0) empty.Should().BeEmpty("a change of a schedule must respect {0}", string.Join(", ", bookings));
        else empty.Should().BeEquivalentTo(Persistence + "EfPanditScheduleStore.cs", "Dharma.Infrastructure/DependencyInjection.cs");
    }

    private static string Source => Path.Combine(DependencyRulesTests.BackendRoot(), "src");

    private static string CodeOf(string file) => string.Join('\n', File.ReadAllLines(Path.Combine(Source, file)).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private static IEnumerable<string> Files() => Directory.EnumerateFiles(Source, "*.cs", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(Source, file).Replace('\\', '/'))
        .Where(file => !Regex.IsMatch(file, @"(?:^|/)(?:obj|bin|Migrations)/"));

    private static string[] FilesMatching(string pattern) => [.. Files().Where(file => Regex.IsMatch(CodeOf(file), pattern))];
}
