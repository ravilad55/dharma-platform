using System.Text.RegularExpressions;
using FluentAssertions;

namespace Dharma.Architecture.Tests;

/// <summary>What outlets do with food orders (doc 38): one table of steps, one place that writes them, an event for every change, and nothing that could change what was ordered or paid.</summary>
public sealed class FoodPartnerOrderAccessTests
{
    private const string Domain = "Restaurant/Domain/FoodOrder.cs";
    private const string Application = "Restaurant/Application/";
    private const string Persistence = "Dharma.Infrastructure/Persistence/";
    private const string Registration = "Dharma.Infrastructure/DependencyInjection.cs";
    private const string Service = Application + "FoodPartnerOrderService.cs";
    private const string Store = Persistence + "EfFoodPartnerOrderStore.cs";
    private const string Partner = "Dharma.Admin.Api/Controllers/PartnerFoodOrdersController.cs";
    private const string Administrator = "Dharma.Admin.Api/Controllers/AdminFoodOrdersController.cs";
    private const string Worker = "Dharma.Api/Food/FoodOrderWorker.cs";
    private const string Dispatcher = "Dharma.Infrastructure/Messaging/FoodNoticeDispatcher.cs";

    [Fact]
    public void TheServiceHasTwoCallersAndTheStoreOne()
    {
        FilesMatching(@"\bIFoodPartnerOrderService\b").Should().BeEquivalentTo(Application + "FoodPartnerOrderContracts.cs", Service, Registration, Partner, Administrator);
        FilesMatching(@"\bIFoodPartnerOrderStore\b").Should().BeEquivalentTo(Application + "FoodPartnerOrderStore.cs", Service, Application + "FoodStore.cs", Application + "FoodOrderStore.cs", Store, Persistence + "EfFoodTransactions.cs",
            Persistence + "EfFoodCartTransactions.cs", Registration);
        FilesMatching(@"\bIFoodOrderExpiry\b").Should().BeEquivalentTo(Application + "FoodPartnerOrderContracts.cs", Service, Registration, Worker);
        CodeOf(Application + "FoodPartnerOrderStore.cs").Should().NotMatchRegex(@"\bpublic (?:sealed |partial )*(?:interface|class|record)\b");
        CodeOf(Store).Should().NotMatchRegex(@"\b(?:BeginTransaction|SaveChanges|Commit|Rollback|ExecuteUpdate|ExecuteDelete|ExecuteSql|ITransactionBoundary)\w*|\.(?:Update|Remove)(?:Range)?\(");
        // Not one word of the menu, of the outlet or of the money tables.
        CodeOf(Store).Should().NotMatchRegex(@"dbContext\.Food(?!Order)\w+");
    }

    /// <summary>Nobody sends a state. Each step has its own address, and administrators have none.</summary>
    [Fact]
    public void EveryStepHasItsOwnEndpointAndAdministratorsOnlyRead()
    {
        var code = CodeOf(Partner);
        Regex.Matches(code, @"\[HttpPost\(Order \+ ""/([\w-]+)""\)\]").Select(match => match.Groups[1].Value)
            .Should().Equal("accept", "reject", "start-preparing", "ready-for-pickup", "ready-for-dispatch", "dispatch", "complete", "cancel");
        code.Should().NotMatchRegex(@"\[Http(?:Put|Patch|Delete)\b").And.Contain("[Authorize(Policy = AdminAuthorization.FoodPartner)]");
        CodeOf(Administrator).Should().NotMatchRegex(@"\[Http(?!Get\b)\w+");
        // A client sends a reason and a note, and nothing else.
        var request = Regex.Match(CodeOf(Application + "FoodPartnerOrderContracts.cs"), @"record FoodOrderStepRequest\(([^)]*)\)").Groups[1].Value;
        request.Split(',').Select(parameter => Regex.Match(parameter, @"\? (\w+)").Groups[1].Value).Should().Equal("Reason", "Note");
    }

    /// <summary>The state is written in the store of the partners, in the store of the payments and when an order is placed. Every one of them saves an event and a notice with it.</summary>
    [Fact]
    public void EveryChangeOfAStateSavesItsEventAndItsNotice()
    {
        FilesMatching(@"\bStageFoodOrderEvent(?:Async)?\(").Should().BeEquivalentTo(Store, Persistence + "EfFoodOrderStore.cs");
        FilesMatching(@"\bnew FoodOrderEventRecord\b").Should().BeEquivalentTo(Store);
        FilesMatching(@"\bdbContext\.Outbox\.Add\(").Should().BeEquivalentTo(Store, "Dharma.Infrastructure/Messaging/EfOutboxStore.cs", Persistence + "EfBookingStore.cs");
        // Events are only added.
        FilesMatching(@"FoodOrderEvents\.(?:Remove|Update|ExecuteUpdate|ExecuteDelete)").Should().BeEmpty();
        FilesMatching(@"\bFoodOrderLifecycle\.Next\(").Should().BeEquivalentTo(Service);
        CodeOf(Domain).Should().NotMatchRegex(@"\b(?:DateTime(?:Offset)?\.(?:Utc)?Now)\b");
    }

    /// <summary>Business, account and outlet are locked and checked first, then the order, then the clock is read and everything is decided again.</summary>
    [Fact]
    public void AStepIsDecidedUnderTheLocks()
    {
        var code = CodeOf(Service);
        var step = code[code.IndexOf("Task<PartnerFoodOrder> TakeStepAsync", StringComparison.Ordinal)..code.IndexOf("FoodOrderProgress Expire(", StringComparison.Ordinal)];
        string[] order = ["member.IsAdministrator", "FoodETag.Require(", "transactions.RunAsync(", "FoodOutletService.LockAsync(", "Received.LockAsync(", "current.OutletId != outletId", "unit.Now", "FoodOrderEnd.IsValid(", "IsRepetitionAsync(", "FoodETag.RequireCurrent(",
            "IsAnswerOverdue(", "FoodOrderLifecycle.Next(", "PaymentAllows(", "IsDiscoverable(", "Received.StageAsync(changed", "unit.Record("];
        order.Select(part => step.IndexOf(part, StringComparison.Ordinal)).Should().OnlyContain(place => place >= 0).And.BeInAscendingOrder();
    }

    [Fact]
    public void NothingHereChangesWhatWasOrderedOrPaid()
    {
        foreach (var file in new[] { Service, Store, Partner, Administrator, Application + "FoodPartnerOrderStore.cs", Worker, Dispatcher })
        {
            CodeOf(file).Should().NotMatchRegex(@"\bPaymentStatus = |\bTotalMinor = |\bItemsMinor = |FoodOrder(?:Items|ItemAddOns|Contacts)\.(?:Add|Remove|Update|Attach)", file);
            CodeOf(file).Should().NotMatchRegex(@"(?i)\brefund\w*|\bHttpClient\b|\b(?:double|float|decimal)\b", file);
            CodeOf(file).Should().NotMatchRegex(@"\bDharma\.(?:Order|PoojaSamagri|Payment)\b", file);
        }
    }

    /// <summary>The product owner has chosen no way to reach people. When that changes, this test must change with it.</summary>
    [Fact]
    public void NobodySendsANoticeAndANoticeHoldsNothingPersonal()
    {
        FilesMatching(@":\s*(?:\w+,\s*)*IFoodNoticeChannel\b").Should().BeEmpty();
        FilesMatching(@"\bIFoodNoticeChannel\b").Should().BeEquivalentTo(Application + "FoodNotices.cs", Dispatcher);
        FilesMatching(@"\bIFoodNoticeDispatcher\b").Should().BeEquivalentTo(Application + "FoodNotices.cs", Dispatcher, Registration, Worker);
        FilesMatching(@"(?i)\b(?:firebase|fcm|onesignal|twilio|sendgrid|amazonsns|amazonsqs|eventbridge)\b").Should().BeEmpty();
        var notice = Regex.Match(CodeOf(Application + "FoodNotices.cs"), @"record FoodNotice\(([^)]*)\)").Groups[1].Value;
        notice.Split(',').Select(parameter => parameter.Trim().Split(' ')[^1]).Should().Equal("Id", "Type", "Audience", "OrderId", "Reference", "OutletId", "Status", "Reason", "OccurredAt");
        CodeOf(Dispatcher).Should().NotMatchRegex(@"\.Message\b");
    }

    private static string Source => Path.Combine(DependencyRulesTests.BackendRoot(), "src");

    private static string CodeOf(string file) => string.Join('\n', File.ReadAllLines(Path.Combine(Source, file)).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private static string[] FilesMatching(string pattern) =>
        [.. Directory.EnumerateFiles(Source, "*.cs", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(Source, file).Replace('\\', '/'))
            .Where(file => !Regex.IsMatch(file, "(?:^|/)(?:obj|bin|Migrations)/")).Where(file => Regex.IsMatch(CodeOf(file), pattern))];
}
