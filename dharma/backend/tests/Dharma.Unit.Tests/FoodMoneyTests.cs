using System.Globalization;
using Dharma.Restaurant.Domain;

namespace Dharma.Unit.Tests;

public sealed class FoodMoneyTests
{
    [Theory]
    [InlineData(0L)]
    [InlineData(1L)]
    [InlineData(24900L)]
    [InlineData(long.MaxValue)]
    public void FromMinorUnits_KeepsZeroAndPositiveAmounts(long minorUnits) =>
        Assert.Equal(minorUnits, FoodMoney.FromMinorUnits(minorUnits).MinorUnits);

    [Theory]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    public void FromMinorUnits_RefusesNegativeAmounts(long minorUnits) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => FoodMoney.FromMinorUnits(minorUnits));

    [Fact]
    public void DefaultValue_IsZero()
    {
        Assert.Equal(FoodMoney.Zero, default);
        Assert.Equal(0L, FoodMoney.Zero.MinorUnits);
    }

    [Fact]
    public void FromMinorUnits_WithCurrency_AcceptsInr() =>
        Assert.Equal(FoodMoney.FromMinorUnits(500), FoodMoney.FromMinorUnits(500, "INR"));

    [Theory]
    [InlineData("USD")]
    [InlineData("inr")]
    [InlineData("")]
    [InlineData(null)]
    public void FromMinorUnits_RefusesEveryOtherCurrency(string? currency) =>
        Assert.Throws<ArgumentException>(() => FoodMoney.FromMinorUnits(500, currency!));

    [Theory]
    [InlineData("0", 0L)]
    [InlineData("0.01", 1L)]
    [InlineData("249", 24900L)]
    [InlineData("249.00", 24900L)]
    [InlineData("249.50000", 24950L)]
    [InlineData("92233720368547758.07", long.MaxValue)]
    public void FromRupees_ConvertsExactly(string rupees, long expected) =>
        Assert.Equal(expected, FoodMoney.FromRupees(Parse(rupees)).MinorUnits);

    [Theory]
    [InlineData("0.001")]
    [InlineData("249.005")]
    public void FromRupees_RefusesFractionsOfAPaisa_InsteadOfRounding(string rupees) =>
        Assert.Throws<ArgumentException>(() => FoodMoney.FromRupees(Parse(rupees)));

    [Fact]
    public void FromRupees_RefusesNegativeAmounts() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => FoodMoney.FromRupees(-0.01m));

    [Theory]
    [InlineData("92233720368547758.08")]
    [InlineData("79228162514264337593543950335")]
    public void FromRupees_RefusesAmountsThatDoNotFit(string rupees) =>
        Assert.Throws<OverflowException>(() => FoodMoney.FromRupees(Parse(rupees)));

    [Theory]
    [InlineData(0L, "0.00")]
    [InlineData(5L, "0.05")]
    [InlineData(24900L, "249.00")]
    [InlineData(4294967296L, "42949672.96")]
    [InlineData(long.MaxValue, "92233720368547758.07")]
    public void ToRupees_HasTwoDecimals_AndConvertsBack(long minorUnits, string expected)
    {
        var amount = FoodMoney.FromMinorUnits(minorUnits);

        Assert.Equal(expected, amount.ToRupees().ToString(CultureInfo.InvariantCulture));
        Assert.Equal(amount, FoodMoney.FromRupees(amount.ToRupees()));
    }

    [Fact]
    public void Arithmetic_IsExact()
    {
        var price = FoodMoney.FromMinorUnits(24900);
        var fee = FoodMoney.FromMinorUnits(1);

        Assert.Equal(24901, (price + fee).MinorUnits);
        Assert.Equal(24899, (price - fee).MinorUnits);
        Assert.Equal(FoodMoney.Zero, price - price);
        Assert.Equal(74700, (price * 3).MinorUnits);
        Assert.Equal(FoodMoney.Zero, price * 0);
    }

    [Fact]
    public void Subtract_RefusesANegativeResult() =>
        Assert.Throws<InvalidOperationException>(() => FoodMoney.FromMinorUnits(100) - FoodMoney.FromMinorUnits(101));

    [Fact]
    public void Multiply_RefusesANegativeQuantity() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => FoodMoney.FromMinorUnits(100) * -1);

    [Fact]
    public void Overflow_IsRefused_InsteadOfWrappingAround()
    {
        var largest = FoodMoney.FromMinorUnits(long.MaxValue);

        Assert.Throws<OverflowException>(() => largest + FoodMoney.FromMinorUnits(1));
        Assert.Throws<OverflowException>(() => largest * 2);
    }

    [Fact]
    public void Comparison_FollowsTheAmount()
    {
        var small = FoodMoney.FromMinorUnits(99);
        var large = FoodMoney.FromMinorUnits(100);
        var sameAsLarge = FoodMoney.FromRupees(1m);

        Assert.True(small < large && large > small);
        Assert.False(large < small || small > large);
        Assert.True(large <= sameAsLarge && large >= sameAsLarge);
        Assert.False(large <= small || small >= large);
        Assert.Equal(large, sameAsLarge);
        Assert.True(small.CompareTo(large) < 0);
    }

    [Fact]
    public void ToString_IsTheSameInEveryCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal("INR 1249.05", FoodMoney.FromMinorUnits(124905).ToString());
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void NoConversionOperator_MixesPaiseWithRupees() =>
        Assert.DoesNotContain(typeof(FoodMoney).GetMethods(), method => method.Name is "op_Implicit" or "op_Explicit");

    private static decimal Parse(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);
}
