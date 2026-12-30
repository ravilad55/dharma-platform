using Dharma.Restaurant.Domain;

namespace Dharma.Unit.Tests;

/// <summary>The order terms of an outlet, the life of a quote, and the reasons against an order (doc 33 §2 to §4).</summary>
public sealed class FoodCheckoutTests
{
    [Fact]
    public void Terms_AreWholePaiseWithinTheirLimits()
    {
        Assert.Equal((FoodMoney.Zero, FoodMoney.Zero, (string?)null), (FoodOrderTerms.None.MinimumOrder, FoodOrderTerms.None.DeliveryFee, FoodOrderTerms.None.CollectionInstructions));
        var highest = FoodOrderTerms.Create(1_000_000, 100_000, "Ring the bell");
        Assert.Equal((1_000_000L, 100_000L, "Ring the bell"), (highest.MinimumOrder.MinorUnits, highest.DeliveryFee.MinorUnits, highest.CollectionInstructions));
        Assert.Equal(FoodOrderTerms.None, FoodOrderTerms.Create(0, 0, null));
        foreach (var minimum in new[] { -1, 1_000_001, long.MinValue, long.MaxValue })
            Assert.Equal("minimum_order_invalid", Assert.Throws<FoodRuleException>(() => FoodOrderTerms.Create(minimum, 0, null)).Code);
        foreach (var fee in new[] { -1, 100_001, long.MinValue, long.MaxValue })
            Assert.Equal("delivery_fee_invalid", Assert.Throws<FoodRuleException>(() => FoodOrderTerms.Create(0, fee, null)).Code);
    }

    [Fact]
    public void AQuote_LivesTenMinutes_ButNeverLongerThanItsCart()
    {
        var now = new DateTimeOffset(2026, 12, 28, 7, 0, 0, TimeSpan.Zero);
        Assert.Equal(now.AddMinutes(10), FoodQuoteRules.ExpiryOf(now, now));
        Assert.Equal(now.AddMinutes(10), FoodQuoteRules.ExpiryOf(now, now.AddMinutes(-20)));
        Assert.Equal(now.AddMinutes(5), FoodQuoteRules.ExpiryOf(now, now.AddMinutes(-25)));
        Assert.False(FoodQuoteRules.IsExpired(now, now.AddTicks(-1)));
        Assert.True(FoodQuoteRules.IsExpired(now, now));
    }

    /// <summary>A reason that is added later must not count as accepted.</summary>
    [Fact]
    public void EveryReasonAgainstAnOrder_IsABlocker()
    {
        Assert.Null(FoodCheckoutBlockers.Of(OrderAcceptanceReason.Accepted));
        Assert.All(Enum.GetValues<OrderAcceptanceReason>().Where(reason => reason != OrderAcceptanceReason.Accepted), reason => Assert.NotNull(FoodCheckoutBlockers.Of(reason)));
        Assert.Equal("outlet_unavailable", FoodCheckoutBlockers.Of((OrderAcceptanceReason)999));
        Assert.Equal(("outlet_closed", "outlet_closed", "outlet_not_taking_orders", "fulfilment_not_offered"), (FoodCheckoutBlockers.Of(OrderAcceptanceReason.OutsideOpeningHours),
            FoodCheckoutBlockers.Of(OrderAcceptanceReason.TemporarilyClosed), FoodCheckoutBlockers.Of(OrderAcceptanceReason.OutletPaused), FoodCheckoutBlockers.Of(OrderAcceptanceReason.FulfilmentNotOffered)));
    }
}
