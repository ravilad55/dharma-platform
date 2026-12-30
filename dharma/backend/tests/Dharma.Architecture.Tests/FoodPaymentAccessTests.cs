using System.Text.RegularExpressions;
using FluentAssertions;

namespace Dharma.Architecture.Tests;

/// <summary>Payments of food orders (doc 35): one place that says "paid", no chosen provider, no secret and no word of a client about money.</summary>
public sealed class FoodPaymentAccessTests
{
    private const string Application = "Restaurant/Application/";
    private const string Persistence = "Dharma.Infrastructure/Persistence/";
    private const string Registration = "Dharma.Infrastructure/DependencyInjection.cs";
    private const string Service = Application + "FoodPaymentService.cs";
    private const string Store = Persistence + "EfFoodPaymentStore.cs";
    private const string Controller = "Dharma.Api/Controllers/FoodPaymentsController.cs";
    private const string Contract = "Dharma.Shared/Abstractions/PaymentGateway.cs";
    private const string Worker = "Dharma.Api/Payments/FoodPaymentWorker.cs";
    private static readonly string[] Files = ["Restaurant/Domain/FoodPayment.cs", Application + "FoodPaymentContracts.cs", Application + "FoodPaymentStore.cs", Application + "FoodPaymentLog.cs", Service,
        Persistence + "FoodPaymentRecords.cs", Persistence + "FoodPaymentLog.cs", Store, Controller, Contract, Worker];

    private static readonly string[] LockSteps = ["LockBusinessAsync(order.BusinessId, forChange: false", "LockAccountAsync(", "LockOutletsForAssignmentAsync(", "FindListedAsync("];

    [Fact]
    public void OneStoreTouchesTheTablesAndTheServiceHasTwoCallers()
    {
        FilesMatching(@"\.FoodPayment(?:Attempts|Events|Notifications)\b|\bFoodPayment(?:Attempt|Event|Notification)Record\b|\bfood_payment_(?:attempts|events|notifications)\b")
            .Should().BeEquivalentTo(Persistence + "DharmaDbContext.cs", Persistence + "FoodPaymentRecords.cs", Store);
        FilesMatching(@"\bIFoodPaymentStore\b").Should().BeEquivalentTo(Application + "FoodPaymentStore.cs", Service, Store, Persistence + "EfFoodCartTransactions.cs", Registration);
        FilesMatching(@"\bIFoodPaymentService\b").Should().BeEquivalentTo(Application + "FoodPaymentContracts.cs", Service, Registration, Controller, Worker);
        CodeOf(Application + "FoodPaymentStore.cs").Should().NotMatchRegex(@"\bpublic (?:sealed |partial )*(?:interface|class|record)\b");
        CodeOf(Persistence + "FoodPaymentRecords.cs").Should().NotMatchRegex(@"\bpublic (?:sealed |static )*class\b");
        CodeOf(Store).Should().NotMatchRegex(@"\b(?:BeginTransaction|SaveChanges|Commit|Rollback|ExecuteUpdate|ExecuteDelete|ExecuteSql|ITransactionBoundary)\w*|\.(?:Update|Remove)(?:Range)?\(");
        CodeOf(Store).Should().NotMatchRegex(@"dbContext\.Food(?!Payment)\w+");
    }

    /// <summary>An online order becomes ready for the outlet in one line of code, and that line has an answer of the provider in its hands.</summary>
    [Fact]
    public void OnlyAnAnswerOfTheProviderMakesAnOrderPaid()
    {
        var code = CodeOf(Service);
        Regex.Count(code, @"FoodOrderStatus\.Placed").Should().Be(1);
        FilesMatching(@"FoodOrderStatus\.Placed\b").Should().BeEquivalentTo("Restaurant/Domain/FoodOrder.cs", Application + "FoodQueries.cs", Service);
        var apply = code[code.IndexOf("ApplyAsync(Guid orderId", StringComparison.Ordinal)..code.IndexOf("Task<string?> JudgeAsync", StringComparison.Ordinal)];
        apply.IndexOf("answer.State == GatewayPaymentState.Succeeded", StringComparison.Ordinal).Should().BePositive().And.BeLessThan(apply.IndexOf("FoodOrderStatus.Placed", StringComparison.Ordinal));
        FilesMatching(@"PaymentStatus = FoodPaymentStatus\.Succeeded").Should().BeEquivalentTo(Service);
        // The provider is asked in one place, never while a transaction is open.
        Regex.Count(code, @"\.FetchAsync\(").Should().Be(1);
        Regex.Count(code, @"\.CreateAsync\(").Should().Be(1);
        foreach (var method in new[] { "OpenAsync(Guid", "RefuseAsync(Guid", "HandOverAsync(Guid", "ApplyAsync(Guid", "JudgeAsync(FoodOrderPayment" })
        {
            var start = code.IndexOf(method, StringComparison.Ordinal);
            start.Should().BePositive(method);
            code[start..code.IndexOf("\n    }", start, StringComparison.Ordinal)].Should().NotMatchRegex(@"\b(?:CallAsync|AskAsync|FetchAsync|CreateAsync)\(", method);
        }
    }

    /// <summary>The order is locked first, then business, account and outlet, as when an order is placed.</summary>
    [Fact]
    public void EveryTransactionLocksTheOrderFirst()
    {
        var code = CodeOf(Service);
        foreach (var method in new[] { "OpenAsync(Guid", "RefuseAsync(Guid", "HandOverAsync(Guid", "ApplyAsync(Guid" })
        {
            var body = code[code.IndexOf(method, StringComparison.Ordinal)..];
            Regex.Match(body, @"\bawait (?:unit\.[\w.]+)\(|\(await (unit\.[\w.]+)\(").Value.Should().Contain("LockPaymentAsync(", method);
        }
        var locks = LockSteps.Select(step => code.IndexOf(step, StringComparison.Ordinal)).ToArray();
        locks.Should().OnlyContain(place => place > 0).And.BeInAscendingOrder();
    }

    /// <summary>The app sends no body, so it cannot claim anything. A notification is checked before it is read.</summary>
    [Fact]
    public void NobodyCanSendAnAmountOrAResult()
    {
        var code = CodeOf(Controller);
        code.Should().NotMatchRegex(@"\[From\w+");
        Regex.Matches(code, @"public Task<IActionResult> (\w+)\(([^)]*)\)").Select(match => match.Groups[2].Value)
            .Should().BeEquivalentTo("Guid orderId, CancellationToken cancellationToken", "Guid orderId, CancellationToken cancellationToken", "string provider, CancellationToken cancellationToken");
        Regex.Count(code, @"\[AllowAnonymous\]").Should().Be(1);
        Regex.Count(code, @"\[Authorize\(Policy = AuthorizationPolicies\.CustomerOnly\)\]").Should().Be(2);
        code.Should().Contain("[RequestSizeLimit(LargestNotification)]");
        var notify = CodeOf(Service)[CodeOf(Service).IndexOf("Task NotifyAsync(", StringComparison.Ordinal)..];
        notify.IndexOf("gateway.ReadNotification(", StringComparison.Ordinal).Should().BePositive().And.BeLessThan(notify.IndexOf("payments.FindAsync(", StringComparison.Ordinal));
    }

    /// <summary>The product owner has not chosen a provider. When that changes, this test must change with it.</summary>
    [Fact]
    public void NoProviderIsChosenAndNoneIsPartOfTheProduct()
    {
        FilesMatching(@":[^{]*\bIPaymentGateway\b").Should().BeEmpty();
        FilesMatching(@"\bIPaymentGateway\b").Should().BeEquivalentTo(Contract, Application + "FoodPaymentContracts.cs");
        FilesMatching(@"(?i)\b(?:razorpay|stripe|cashfree|payu|phonepe|paytm|ccavenue|juspay|easebuzz)\b").Should().BeEmpty();
        Directory.EnumerateFiles(Source, "appsettings*.json", SearchOption.AllDirectories).Where(file => !Regex.IsMatch(file, @"[\\/](?:bin|obj)[\\/]"))
            .Should().NotContain(file => Regex.IsMatch(File.ReadAllText(file), "(?i)payment|webhook"));
    }

    /// <summary>Refunds are no part of this phase. The two states are prepared, and no code moves anything to them.</summary>
    [Fact]
    public void NobodySetsAStateOfARefund() =>
        FilesMatching(@"(?:Status = |,\s*)FoodPaymentStatus\.Refund\w+\s*[,})]").Should().BeSubsetOf(["Restaurant/Domain/FoodPayment.cs"]);

    [Fact]
    public void NothingSensitiveHasAPlace()
    {
        foreach (var file in Files)
        {
            CodeOf(file).Should().NotMatchRegex(@"(?i)\b\w*(?:cardnumber|cvv|cvc|cardholder|accountnumber|ifsc|upiid|vpa|secretkey|apikey|password)\w*\b", file);
            CodeOf(file).Should().NotMatchRegex(@"\b(?:double|float|decimal)\b", file);
        }
        // What the app gets for the provider's component is passed on and forgotten.
        foreach (var file in new[] { Application + "FoodPaymentStore.cs", Application + "FoodPaymentLog.cs", Persistence + "FoodPaymentRecords.cs", Persistence + "FoodPaymentLog.cs", Store }) CodeOf(file).Should().NotContain("ClientFields", file);
        CodeOf(Persistence + "FoodPaymentRecords.cs").Should().NotMatchRegex(@"(?i)\b(?:body|payload|raw)\b");
        CodeOf(Persistence + "FoodPaymentLog.cs").Should().NotMatchRegex(@"\.Message\b");
    }

    [Fact]
    public void FoodAndPoojaSamagriKnowNothingOfEachOthersPayments()
    {
        foreach (var file in Files) CodeOf(file).Should().NotMatchRegex(@"\bDharma\.(?:Order|PoojaSamagri)\b|\b(?:ICart\w+|CartService|ICheckout\w+|CheckoutService|OrderRecord|IOrder\w+|IInventory\w+)\b", file);
        foreach (var module in new[] { "Order", "PoojaSamagri", "Dharma.Admin.Api" })
            FilesMatching(@"\b(?:I?FoodPayment\w*|IPaymentGateway)\b").Should().NotContain(file => file.StartsWith(module + "/", StringComparison.Ordinal));
    }

    private static string Source => Path.Combine(DependencyRulesTests.BackendRoot(), "src");

    private static string CodeOf(string file) => string.Join('\n', File.ReadAllLines(Path.Combine(Source, file)).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private static string[] FilesMatching(string pattern) =>
        [.. Directory.EnumerateFiles(Source, "*.cs", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(Source, file).Replace('\\', '/'))
            .Where(file => !Regex.IsMatch(file, "(?:^|/)(?:obj|bin|Migrations)/")).Where(file => Regex.IsMatch(CodeOf(file), pattern))];
}
