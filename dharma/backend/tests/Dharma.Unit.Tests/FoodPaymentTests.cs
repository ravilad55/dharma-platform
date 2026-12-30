using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Unit.Tests;

/// <summary>Which changes of a payment are possible, how long it may take, and the cash of an outlet (doc 35 §2 and §4).</summary>
public sealed class FoodPaymentTests
{
    /// <summary>Every pair that is not in this list is refused, also staying the same.</summary>
    private static readonly string[] Possible =
    [
        "Pending>Initiated", "Pending>Succeeded", "Pending>Failed", "Pending>Cancelled", "Initiated>Succeeded", "Initiated>Failed", "Initiated>Cancelled", "Failed>Initiated", "Failed>Succeeded", "Failed>Cancelled",
        "Cancelled>Succeeded", "Succeeded>RefundPending", "RefundPending>Refunded"
    ];

    [Fact]
    public void OnlyTheListedChangesArePossible()
    {
        foreach (var from in Enum.GetValues<FoodPaymentStatus>())
        {
            foreach (var to in Enum.GetValues<FoodPaymentStatus>())
            {
                var isPossible = Possible.Contains($"{from}>{to}");
                // A failed attempt is never opened again: the next try is a new one.
                var isPossibleForAttempt = isPossible && (from, to) != (FoodPaymentStatus.Failed, FoodPaymentStatus.Initiated);
                Assert.Equal((isPossible, isPossibleForAttempt), (FoodPaymentRules.CanMove(from, to), FoodPaymentRules.CanMoveAttempt(from, to)));
                if (isPossible) Assert.Equal(to, FoodPaymentRules.Move(from, to));
                else Assert.Throws<InvalidOperationException>(() => FoodPaymentRules.Move(from, to));
                if (isPossibleForAttempt) Assert.Equal(to, FoodPaymentRules.MoveAttempt(from, to));
                else Assert.Throws<InvalidOperationException>(() => FoodPaymentRules.MoveAttempt(from, to));
            }
        }
    }

    [Fact]
    public void TheWindowIsTenMinutes_AndLatePaymentsAreLookedForDuringADay()
    {
        var due = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal((TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(5), 5), (FoodPaymentRules.Window, FoodPaymentRules.LongestUncertainty, FoodPaymentRules.MaxAttempts));
        Assert.Equal((false, true), (FoodPaymentRules.IsOver(due, due.AddTicks(-1)), FoodPaymentRules.IsOver(due, due)));
        foreach (var (now, next) in new (double, double?)[] { (0, 0.25), (0.25, 1), (0.9, 1), (1, 6), (6, 24), (23.9, 24), (24, null), (500, null) })
            Assert.Equal(next is { } hours ? due.AddHours(hours) : null, FoodPaymentRules.NextLateCheck(due, due.AddHours(now)));
        Assert.Equal([FoodPaymentStatus.Pending, FoodPaymentStatus.Initiated, FoodPaymentStatus.Failed, FoodPaymentStatus.Cancelled], Enum.GetValues<FoodPaymentStatus>().Where(FoodPaymentRules.IsUnsettled));
    }

    [Fact]
    public void Cash_IsOffUntilTheOutletTurnsItOn_AndItsLimitIsIncluded()
    {
        Assert.Equal((false, (FoodMoney?)null), (FoodCashTerms.Off.IsEnabled, FoodCashTerms.Off.Maximum));
        Assert.False(FoodOrderTerms.None.Cash.IsEnabled);
        Assert.False(FoodOrderTerms.Create(0, 0, null).Cash.IsEnabled);
        var limited = FoodCashTerms.Create(true, 50_000);
        Assert.Equal((true, true, false), (limited.Allows(FoodMoney.FromMinorUnits(49_999)), limited.Allows(FoodMoney.FromMinorUnits(50_000)), limited.Allows(FoodMoney.FromMinorUnits(50_001))));
        Assert.True(FoodCashTerms.Create(true, null).Allows(FoodMoney.FromMinorUnits(99_999_999)));
        // The limit is kept while cash is off.
        Assert.Equal(1, FoodCashTerms.Create(false, 1).Maximum!.Value.MinorUnits);
        Assert.Equal(5_000_000, FoodCashTerms.Create(true, 5_000_000).Maximum!.Value.MinorUnits);
        foreach (var wrong in new long[] { long.MinValue, -1, 0, 5_000_001, long.MaxValue }) Assert.Equal("cash_maximum_invalid", Assert.Throws<FoodRuleException>(() => FoodCashTerms.Create(true, wrong)).Code);
    }

    [Fact]
    public void EveryStateHasACodeOfItsOwn()
    {
        Assert.Equal(["pending", "initiated", "succeeded", "failed", "cancelled", "refund_pending", "refunded"], Enum.GetValues<FoodPaymentStatus>().Select(FoodCodes.Of));
        Assert.Equal(["pending_payment", "placed", "expired", "cancelled", "accepted", "rejected", "preparing", "ready_for_pickup", "ready_for_dispatch", "dispatched", "completed"], Enum.GetValues<FoodOrderStatus>().Select(FoodCodes.Of));
    }

    [Fact]
    public void ACheckoutNeverShowsItsFieldsInALog() =>
        Assert.Equal("GatewayCheckout { GatewayOrderId = order_1 }", new GatewayCheckout("order_1", new Dictionary<string, string> { ["session"] = "private" }).ToString());
}
