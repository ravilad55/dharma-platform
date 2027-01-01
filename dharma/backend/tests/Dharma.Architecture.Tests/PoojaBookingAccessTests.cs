using System.Text.RegularExpressions;
using FluentAssertions;

namespace Dharma.Architecture.Tests;

/// <summary>
/// The bookings of Poojas: one aggregate, one store, one way into a transaction. They know Pandits and Poojas only by one contract, and nothing of food,
/// the shop, payments or the old booking slots.
/// </summary>
public sealed class PoojaBookingAccessTests
{
    private const string Domain = "Booking/Domain/PoojaBooking.cs";
    private const string Application = "Booking/Application/";
    private const string Service = Application + "BookingService.cs";
    private const string Reads = Application + "BookingReads.cs";
    private const string Persistence = "Dharma.Infrastructure/Persistence/";
    private const string Store = Persistence + "EfBookingStore.cs";
    private const string Model = Persistence + "PoojaBookingModel.cs";
    private const string Registration = "Dharma.Infrastructure/DependencyInjection.cs";
    private static readonly string[] Own = [Domain, Application + "BookingContracts.cs", Application + "BookingStore.cs", Application + "BookingViews.cs", Reads, Service, Store, Model, Persistence + "EfBookingTransactions.cs", "Dharma.Shared/Abstractions/CeremonyPlanning.cs", "Pandit/Application/CeremonyPlanner.cs"];

    [Fact]
    public void TheTablesAreTouchedByOneStoreAndNoRecordLeavesInfrastructure()
    {
        FilesMatching(@"\bPoojaBooking(?:s|Contacts|Charges|Assignments|Quarters|Moves|MoveAnswers|Events)\b|\bPoojaBooking\w*Record\b|\bpooja_booking(?:s|_\w+)\b").Should().BeEquivalentTo(Persistence + "DharmaDbContext.cs", Model, Store);
        Regex.Matches(CodeOf(Model), @"^(\w+) (?:sealed class|static class) \w+", RegexOptions.Multiline).Select(match => match.Groups[1].Value).Should().HaveCount(10).And.OnlyContain(visibility => visibility == "internal");
        Regex.Matches(CodeOf(Persistence + "DharmaDbContext.cs"), @"^\s*(\w+) DbSet<PoojaBooking\w*Record>", RegexOptions.Multiline).Select(match => match.Groups[1].Value).Should().HaveCount(9).And.OnlyContain(visibility => visibility == "internal");
        var store = CodeOf(Store);
        store.Should().MatchRegex(@"\ninternal sealed class EfBookingStore\(").And.NotMatchRegex(@"\b(?:BeginTransaction|SaveChanges|Commit|Rollback|ExecuteUpdate|ExecuteDelete|ExecuteSql)\w*\s*(?:<[^>]*>)?\(");
        // Only quarters are ever given back; assignments, moves and everything else stay.
        Regex.Matches(store, @"\.Remove(?:Range)?\(").Should().ContainSingle();
        store.Should().Contain("dbContext.PoojaBookingQuarters.RemoveRange(");
        CodeOf(Application + "BookingStore.cs").Should().NotMatchRegex(@"\bpublic (?:sealed )?(?:interface|class|record)\b");
    }

    /// <summary>Every lock is announced, so a wrong order fails at once and not as a rare deadlock.</summary>
    [Fact]
    public void EveryLockIsAnnouncedAndPanditsAreLockedInOnePlace()
    {
        Regex.Split(CodeOf(Store), @"\n    (?=(?:public|private) )").Where(method => method.Contains("FOR UPDATE", StringComparison.Ordinal)).ToArray()
            .Should().HaveCount(2).And.AllSatisfy(method => method.IndexOf("order.Before(PartnerLock.", StringComparison.Ordinal).Should().BeInRange(0, method.IndexOf("SELECT", StringComparison.Ordinal)));
        var planner = CodeOf("Pandit/Application/CeremonyPlanner.cs");
        Regex.Matches(planner, @"schedules\.LockAsync\(").Should().ContainSingle();
        planner.Should().Contain("panditIds.Distinct().OrderBy(id => id.ToString(), StringComparer.Ordinal)) await schedules.LockAsync(id");
        var service = CodeOf(Service);
        service.Should().NotContain("FOR UPDATE").And.NotMatchRegex(@"\bPanditScheduleStore\b");
        // Each command that locks Pandits locks them once, and asks again afterwards whether they are free.
        foreach (var method in Regex.Split(service, @"\n    (?=(?:public|private) )").Where(method => method.Contains("Planner.LockPanditsAsync(", StringComparison.Ordinal)))
        {
            Regex.Matches(method, @"Planner\.LockPanditsAsync\(").Should().ContainSingle(method);
            method.LastIndexOf("Planner.ListFreeAsync(", StringComparison.Ordinal).Should().BeGreaterThan(method.IndexOf("Planner.LockPanditsAsync(", StringComparison.Ordinal), method);
        }
        Regex.Matches(service, @"Planner\.LockPanditsAsync\(").Should().HaveCount(6);
    }

    /// <summary>A step is stored in one method, with the quarters, one row of the history and one event.</summary>
    [Fact]
    public void EveryStepIsStoredTogetherWithItsHistoryAndItsEvent()
    {
        var store = CodeOf(Store);
        Regex.Matches(store, @"new PoojaBookingEventRecord\b").Should().ContainSingle();
        Regex.Matches(store, @"dbContext\.Outbox\.Add\(").Should().ContainSingle();
        Regex.Matches(store, @"\bStageHistory\(").Should().HaveCount(3, "its declaration, the request and every later step");
        Regex.Matches(CodeOf(Service), @"\.StageStepAsync\(").Should().ContainSingle();
        Regex.Matches(CodeOf(Service), @"\.StageNew\(").Should().ContainSingle();
        FilesMatching(@"\b(?:new PoojaBooking\b|BookingState\.\w+ with|State = BookingState)").Should().BeEquivalentTo(Domain, Store);
        CodeOf(Domain).Should().NotMatchRegex(@"\{ get; set; \}|\bDateTime(?:Offset)?\.(?:UtcNow|Now)\b");
    }

    /// <summary>Contact data and everything that somebody typed stay out of events, history, audit and logs.</summary>
    [Fact]
    public void NothingPersonalIsInEventsHistoryAuditOrLogs()
    {
        var store = CodeOf(Store);
        var history = store[store.IndexOf("private void StageHistory(", StringComparison.Ordinal)..store.IndexOf("private async Task<PoojaBooking> ReadAsync(", StringComparison.Ordinal)];
        history.Should().NotMatchRegex("(?i)contact|phone|address|instruction|reason|name|city|postal");
        Regex.Match(CodeOf(Model), @"class PoojaBookingEventRecord\s*\{(.*?)\n\}", RegexOptions.Singleline).Groups[1].Value.Should().NotBeEmpty().And.NotContain("string");
        var service = CodeOf(Service);
        Regex.Match(service, @"AdminAuditEntry\.Create\(.*?\)\);", RegexOptions.Singleline).Value.Should().NotBeEmpty().And.NotMatchRegex("(?i)contact|reason|phone");
        foreach (var file in Own) CodeOf(file).Should().NotMatchRegex(@"\bLog(?:Information|Warning|Error|Debug|Trace|Critical)\(", file);
        // Messages of the log name an attempt at most.
        Regex.Matches(CodeOf(Persistence + "EfBookingTransactions.cs"), @"\{(\w+)\}""?").Select(match => match.Groups[1].Value).Distinct().Should().BeEquivalentTo("Attempt");
        // Only the store writes contact data, and the booking itself does not hold any.
        CodeOf(Domain).Should().NotMatchRegex("ContactName|ContactPhone|AddressLine|Instructions");
    }

    [Fact]
    public void BookingsKnowPanditsAndPoojasByOneContract()
    {
        foreach (var file in Files().Where(file => file.StartsWith("Booking/", StringComparison.Ordinal))) CodeOf(file).Should().NotMatchRegex(@"\bDharma\.(?:Pandit|Restaurant|PoojaSamagri|Order|Customer|Payment|Identity|Infrastructure)\b", file);
        FilesMatching(@"\bICeremonyPlanner\b").Should().BeEquivalentTo("Dharma.Shared/Abstractions/CeremonyPlanning.cs", "Pandit/Application/CeremonyPlanner.cs", Application + "BookingStore.cs", Service, Persistence + "EfBookingTransactions.cs", Registration);
        Files().Where(file => file.StartsWith("Pandit/", StringComparison.Ordinal)).Should().AllSatisfy(file => CodeOf(file).Should().NotMatchRegex(@"\bDharma\.Booking\b", file));
        Own.Should().AllSatisfy(file => CodeOf(file).Should().NotMatchRegex(@"\b(?:I?Food\w+|BookingSlot\w*|booking_slots|pandit_services|\w*Payment\w*|IDistributedLock|Ef(?:Food|Shop|Order|Cart)\w+)\b", file));
    }

    /// <summary>
    /// Contact data leave the store by one method with three callers: the customer's own booking, a Pandit for whom the rule of the booking allows it, and
    /// an administrator with the permission, whose access is recorded in the same transaction. No other answer has a place for them.
    /// </summary>
    [Fact]
    public void ContactDataAreReadInThreePlacesOnlyEachAfterItsCheck()
    {
        FilesMatching(@"\bFindContactAsync\b").Should().BeEquivalentTo(Application + "BookingStore.cs", Store, Reads);
        var methods = Regex.Split(CodeOf(Reads), @"\n    (?=(?:public|private) )").Where(method => method.Contains("FindContactAsync(", StringComparison.Ordinal)).ToArray();
        methods.Should().HaveCount(3);
        void InOrder(string method, params string[] steps) => steps.Select(step => method.IndexOf(step, StringComparison.Ordinal)).Should().NotContain(-1).And.BeInAscendingOrder();
        InOrder(methods[0], "GetAsync(Guid customerUserId", "record.Booking.CustomerUserId != customerUserId) throw", "FindContactAsync(");
        InOrder(methods[1], "RequireMemberAsync(", "booking.ShowsContactTo(panditId, now)", "showsContact ? await reads.FindContactAsync(");
        InOrder(methods[2], "if (!isPermitted) throw", "transactions.RunAsync(", "LockAccountAsync(", "FindContactAsync(", "unit.Audit.Stage(", "return contact;");
        var views = CodeOf(Application + "BookingViews.cs");
        Regex.Matches(views, @"record (\w+)(?:<T>)?\([^;]*?\bBookingContact\?? ", RegexOptions.Singleline).Select(match => match.Groups[1].Value).Should().Equal("CustomerBookingView", "PanditBookingView");
        // What customers read says nothing about Pandits except their number, and what Pandits read nothing about price, reasons and each other.
        string FieldsOf(string record) => Regex.Match(views, $@"record {record}\((.*?)\);", RegexOptions.Singleline).Groups[1].Value;
        foreach (var record in new[] { "CustomerBookingSummary", "CustomerBookingView" }) FieldsOf(record).Replace("RequiredPandits", "", StringComparison.Ordinal).Should().NotBeEmpty().And.NotMatchRegex("(?i)pandit|unavailable|assignment|history");
        foreach (var record in new[] { "PanditBookingSummary", "PanditBookingView" }) FieldsOf(record).Should().NotBeEmpty().And.NotMatchRegex("(?i)price|customer|reason|PanditId|history|absen");
        FieldsOf("AdminBookingSummary").Should().NotBeEmpty().And.NotMatchRegex("(?i)contact|phone|address|displayname|instruction");
    }

    /// <summary>Each host offers its own side only, and the permission for contact data is asked where a refusal can be recorded.</summary>
    [Fact]
    public void EachControllerKnowsOneSideOnly()
    {
        const string Customer = "Dharma.Api/Controllers/PoojaBookingsController.cs";
        const string Pandit = "Dharma.Admin.Api/Controllers/PartnerPanditBookingsController.cs";
        const string Administrator = "Dharma.Admin.Api/Controllers/AdminPoojaBookingsController.cs";
        string[] shared = [Application + "BookingContracts.cs", Service, Registration];
        FilesMatching(@"\bICustomerBookings\b").Should().BeEquivalentTo([.. shared, Customer]);
        FilesMatching(@"\bIPanditBookings\b").Should().BeEquivalentTo([.. shared, Pandit]);
        FilesMatching(@"\bIBookingAdministration\b").Should().BeEquivalentTo([.. shared, Administrator]);
        CodeOf(Customer).Should().Contain("[Authorize(Policy = AuthorizationPolicies.CustomerOnly)]").And.NotMatchRegex("AllowAnonymous|ILogger");
        CodeOf(Pandit).Should().Contain("[Authorize(Policy = AdminAuthorization.PanditPartner)]").And.NotMatchRegex("AllowAnonymous|ILogger|AdminOnly");
        CodeOf(Administrator).Should().Contain("[Authorize(Policy = AdminAuthorization.AdminOnly)]").And.NotMatchRegex("AllowAnonymous|ILogger");
        FilesMatching(@"AdminAuthorization\.BookingContact\b").Should().BeEquivalentTo(Administrator);
        // Every new booking and move is switched and counted before anything is done.
        string[] steps = ["!catalogueSwitch.IsOn || !bookingSwitch.IsOn", "guard.RefuseBookingAsync(this) ?? await AnswerStepAsync("];
        var code = CodeOf(Customer);
        steps.Select(step => code.IndexOf(step, StringComparison.Ordinal)).Should().NotContain(-1).And.BeInAscendingOrder();
        Regex.Matches(code, @"AnswerNewAsync\(user => bookings\.(\w+)\(").Select(match => match.Groups[1].Value).Should().Equal("RequestAsync", "RequestMoveAsync");
        // Records print their content, so those with personal data or free text must not.
        foreach (var (file, records) in new[] { (Customer, new[] { "PoojaBookingRequest", "PoojaBookingContactRequest", "CancelBookingRequest" }), (Administrator, ["ExchangePanditRequest"]), ("Dharma.Admin.Api/Controllers/BookingEndpoint.cs", ["BookingReasonRequest"]), (Application + "BookingContracts.cs", ["BookingContact"]) })
            foreach (var record in records) CodeOf(file).Should().Contain($"public override string ToString() => nameof({record});");
    }

    /// <summary>The worker only asks the service, and the switch is off unless somebody writes true.</summary>
    [Fact]
    public void TheWorkerOnlyHandlesTheTiming()
    {
        const string Worker = "Dharma.Api/Poojas/PoojaBookingWorker.cs";
        FilesMatching(@"\bIBookingExpiry\b").Should().BeEquivalentTo(Application + "BookingContracts.cs", Service, Registration, Worker);
        CodeOf(Worker).Should().NotMatchRegex(@"\bIDistributedLock\b|\bDateTime(?:Offset)?\.(?:UtcNow|Now)\b|\bTimeProvider\.System\b|\bIBookingStore\b");
        FilesMatching(@"PoojaBookingSwitch\.From\(").Should().BeEquivalentTo(Registration);
        Directory.EnumerateFiles(Source, "appsettings*.json", SearchOption.AllDirectories).Where(file => !Regex.IsMatch(file, @"[\\/](?:bin|obj)[\\/]")).Should().AllSatisfy(file => File.ReadAllText(file).Should().NotContain("PoojaBooking", file));
    }

    private static string Source => Path.Combine(DependencyRulesTests.BackendRoot(), "src");

    private static string CodeOf(string file) => string.Join('\n', File.ReadAllLines(Path.Combine(Source, file)).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private static IEnumerable<string> Files() => Directory.EnumerateFiles(Source, "*.cs", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(Source, file).Replace('\\', '/'))
        .Where(file => !Regex.IsMatch(file, @"(?:^|/)(?:obj|bin|Migrations)/"));

    private static string[] FilesMatching(string pattern) => [.. Files().Where(file => Regex.IsMatch(CodeOf(file), pattern))];
}
