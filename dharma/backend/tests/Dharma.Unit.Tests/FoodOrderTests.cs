using Dharma.Restaurant.Domain;

namespace Dharma.Unit.Tests;

/// <summary>How a food order begins, what it is called, and which idempotency keys are accepted (doc 34 §3 and §5).</summary>
public sealed class FoodOrderTests
{
    [Fact]
    public void AnOnlineOrderWaitsForItsPayment_AndCashIsPaidLater()
    {
        Assert.Equal(FoodOrderStatus.Placed, FoodOrderRules.InitialStatus(FoodPaymentMethod.Cod));
        Assert.Equal(FoodOrderStatus.PendingPayment, FoodOrderRules.InitialStatus(FoodPaymentMethod.Online));
        foreach (var unknown in new[] { 0, 3 }) Assert.Throws<ArgumentOutOfRangeException>(() => FoodOrderRules.InitialStatus((FoodPaymentMethod)unknown));
    }

    [Fact]
    public void AReference_IsRandomAndEasyToRead()
    {
        var references = Enumerable.Range(0, 2000).Select(_ => FoodOrderReference.Create()).ToArray();
        Assert.Equal(references.Length, references.Distinct().Count());
        Assert.All(references, reference => Assert.Matches("^FOOD-[0-9A-HJKMNP-TV-Z]{10}$", reference));
        Assert.Equal(FoodOrderReference.Alphabet.Order(), references.SelectMany(reference => reference[FoodOrderReference.Prefix.Length..]).Distinct().Order());
    }

    [Fact]
    public void AKey_IsVisibleAsciiWithoutSpaceAndComma()
    {
        foreach (var key in new[] { "a", "7f0c-4d", "~!\"'{}", new string('k', 250), Guid.NewGuid().ToString() }) Assert.True(FoodOrderKey.IsValid(key), key);
        foreach (var key in new[] { null, "", " ", "a b", "a,b", "a\n", "a\t", "é", "\u007f", new string('k', 251) }) Assert.False(FoodOrderKey.IsValid(key), key);
    }
}
