using System.Text.RegularExpressions;
using FluentAssertions;

namespace Dharma.Architecture.Tests;

/// <summary>
/// An order's status changes only through OrderActionService, which locks, compares versions, recognises repeated requests and audits (doc 28
/// §20.3), and through the system's expiry (doc 28-B §9), which shares its rule with the late confirmation.
/// </summary>
public sealed class OrderActionStoreAccessTests
{
    private const string Persistence = "Dharma.Infrastructure/Persistence/";

    [Fact]
    public void OnlyTheOrderActionsAndTheExpiryUseTheActionStore() =>
        FilesMatching(@"\b(?:IOrderActionStore|EfOrderActionStore)\b").Should().BeEquivalentTo(
            "Order/Application/OrderActionStore.cs", "Order/Application/OrderActions.cs",
            "Order/Application/OrderExpiry.cs", "Order/Application/ReservationExpiry.cs",
            Persistence + "EfOrderActionStore.cs", "Dharma.Infrastructure/DependencyInjection.cs");

    [Fact]
    public void OnlyTheActionStoreTouchesTheRecordedActions() =>
        FilesMatching(@"\b(?:OrderActionRequests|OrderActionRequestRecord)\b|order_action_requests`").Should().BeEquivalentTo(
            Persistence + "DharmaDbContext.cs", Persistence + "OrderRecords.cs", Persistence + "EfOrderActionStore.cs");

    /// <summary>A new reader may be added deliberately. Besides checkout, which creates orders, only the action store may write.</summary>
    [Fact]
    public void NoOtherCodeReachesTheOrdersTable() =>
        FilesMatching(@"\.Orders\b|\bnew OrderRecord\b|`orders`").Should().BeEquivalentTo(
            Persistence + "EfOrderActionStore.cs", Persistence + "EfOrderCheckoutStore.cs", Persistence + "EfOrderHistoryStore.cs",
            Persistence + "EfReservationExpiryStore.cs", // finds the candidates of the expiry worker (doc 28-B §9)
            Persistence + "EfInventoryReadStore.cs"); // the order number in the stock history (doc 28-B §10.4)

    /// <summary>Only checkout creates orders and their idempotency records. Nothing changes such a record: it keeps a retry from ordering twice.</summary>
    [Fact]
    public void OnlyCheckoutTouchesTheIdempotencyRecords()
    {
        FilesMatching(@"\b(?:OrderIdempotencyRecords|OrderIdempotencyRecord)\b|order_idempotency_records`").Should().BeEquivalentTo(
            Persistence + "DharmaDbContext.cs", Persistence + "OrderIdempotencyRecord.cs", Persistence + "EfOrderCheckoutStore.cs");
        Regex.Matches(Code(Persistence + "EfOrderCheckoutStore.cs"), @"dbContext\.OrderIdempotencyRecords\.(\w+)").Select(match => match.Groups[1].Value).Should().BeEquivalentTo("AsNoTracking", "Add");
        FilesMatching(@"\b(?:IOrderCheckoutStore|EfOrderCheckoutStore)\b").Should().BeEquivalentTo(
            "Order/Application/OrderCheckout.cs", Persistence + "EfOrderCheckoutStore.cs", "Dharma.Infrastructure/DependencyInjection.cs");
    }

    /// <summary>The stock history shows which order a movement belongs to, and nothing about who placed it.</summary>
    [Fact]
    public void TheStockHistoryReadsOnlyTheNumberOfAnOrderAndWritesNothing()
    {
        var code = Code(Persistence + "EfInventoryReadStore.cs");
        Regex.Matches(code, @"\border\.(\w+)").Select(match => match.Groups[1].Value).Distinct().Should().BeEquivalentTo("Id", "OrderNumber");
        Regex.Matches(code, @"\buser\.(\w+)").Select(match => match.Groups[1].Value).Distinct().Should().BeEquivalentTo("Id", "DisplayName");
        Regex.Count(code, @"dbContext\.\w+\b").Should().Be(Regex.Count(code, @"dbContext\.\w+\.AsNoTracking\(\)"));
        code.Should().NotMatchRegex(@"\b(?:OrderAddresses|IdentityCustomerProfiles|CustomerId)\b");
        code.Should().NotMatchRegex(@"\b(?:SaveChanges|Add|Update|Remove|Attach|Entry|ExecuteUpdate|ExecuteDelete|ExecuteSql|FromSql|SqlQuery|BeginTransaction)\w*\s*\(");
    }

    /// <summary>The late confirmation and the worker cannot diverge: one place compares the deadline and records an expiry.</summary>
    [Fact]
    public void AnExpiryIsDecidedAndRecordedInOnePlace()
    {
        FilesMatching(@"\bOrderExpiry\.CloseAsync\b").Should().BeEquivalentTo("Order/Application/OrderActions.cs", "Order/Application/ReservationExpiry.cs");
        FilesMatching(@"\bOrderCancellationRules\.(?:ReservationExpired|ShopInactive)\b").Should().BeEquivalentTo("Order/Application/OrderExpiry.cs");
        FilesMatching(@"\bOrderStockReleaseReason\.ReservationExpired\b").Should().BeEquivalentTo(
            "Order/Application/OrderExpiry.cs", "PoojaSamagri/Application/OrderInventoryService.cs");
        FilesMatching(@"\bReservationExpiresAtUtc\b").Where(file => file.StartsWith("Order/Application/", StringComparison.Ordinal))
            .Should().BeEquivalentTo("Order/Application/OrderActionStore.cs", "Order/Application/OrderExpiry.cs");
    }

    /// <summary>Finding the candidates takes no lock and changes nothing.</summary>
    [Fact]
    public void TheCandidateStoreOnlyReads()
    {
        var code = Code(Persistence + "EfReservationExpiryStore.cs");
        code.Should().Contain("\ninternal sealed class EfReservationExpiryStore(");
        code.Should().NotMatchRegex(@"\b(?:SaveChanges|Add|Update|Remove|Attach|Entry|ExecuteUpdate|ExecuteDelete|ExecuteSql|FromSql|SqlQuery|BeginTransaction)\w*\s*\(");
        Regex.Count(code, @"dbContext\.Orders\b").Should().Be(Regex.Count(code, @"dbContext\.Orders\.AsNoTracking\(\)"));
    }

    /// <summary>The worker runs only in the customer API, only handles the timing, uses the injected clock and no host-wide lock.</summary>
    [Fact]
    public void TheExpiryWorkerRunsOnlyInTheCustomerApi()
    {
        const string Worker = "Dharma.Api/Reservations/ReservationExpiryWorker.cs";
        const string Registration = "Dharma.Api/Reservations/ReservationExpiryRegistration.cs";
        const string Service = "Order/Application/ReservationExpiry.cs";
        FilesMatching(@"\b(?:BackgroundService|IHostedService|AddHostedService)\b").Should().BeEquivalentTo(Worker, Registration, "Dharma.Api/Payments/FoodPaymentWorker.cs", "Dharma.Api/Food/FoodOrderWorker.cs", "Dharma.Api/Poojas/PoojaBookingWorker.cs");
        FilesMatching(@"\bAddReservationExpiry\b").Should().BeEquivalentTo(Registration, "Dharma.Api/Program.cs");
        FilesMatching(@"\bIReservationExpiryService\b").Should().BeEquivalentTo(Service, "Dharma.Infrastructure/DependencyInjection.cs", Worker);
        foreach (var file in new[] { Worker, Service, "Order/Application/OrderExpiry.cs", "Dharma.Api/Reservations/ReservationExpiryHealth.cs" })
            Code(file).Should().NotMatchRegex(@"\bIDistributedLock\b|\bDateTime(?:Offset)?\.(?:UtcNow|Now)\b|\bTimeProvider\.System\b", file);
    }

    private static string Code(string file) =>
        string.Join('\n', File.ReadAllLines(Path.Combine(DependencyRulesTests.BackendRoot(), "src", file)).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    /// <summary>Source files with a match outside comments, relative to src. Migrations and generated files are left out.</summary>
    private static string[] FilesMatching(string pattern)
    {
        var source = Path.Combine(DependencyRulesTests.BackendRoot(), "src");
        return Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(source, file).Replace('\\', '/'))
            .Where(file => !Regex.IsMatch(file, @"(?:^|/)(?:obj|bin|Migrations)/"))
            .Where(file => File.ReadLines(Path.Combine(source, file)).Any(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && Regex.IsMatch(line, pattern)))
            .ToArray();
    }
}
