using System.Globalization;
using Dharma.Restaurant.Domain;

namespace Dharma.Unit.Tests;

/// <summary>The list of PIN codes to which an outlet delivers.</summary>
public sealed class FoodDeliveryAreaTests
{
    private static string[] Codes(int count) => [.. Enumerable.Range(0, count).Select(number => (560001 + number).ToString(CultureInfo.InvariantCulture))];

    [Fact]
    public void AnArea_IsSorted_AndServesExactlyItsPinCodes()
    {
        var area = DeliveryArea.Create(["560002", "110001", "560001"]);
        Assert.Equal(["110001", "560001", "560002"], area.PostalCodes);
        Assert.True(area.Serves("560001"));
        Assert.False(area.Serves("560003"));
        Assert.False(area.Serves("5600"));
        Assert.Equal(area.PostalCodes, DeliveryArea.Restore(area.PostalCodes.Reverse()).PostalCodes);
    }

    [Fact]
    public void WithoutPinCodes_ItServesNobody()
    {
        Assert.Empty(DeliveryArea.Create([]).PostalCodes);
        Assert.Empty(DeliveryArea.None.PostalCodes);
        Assert.False(DeliveryArea.None.Serves("560001"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("56000")]
    [InlineData("5600011")]
    [InlineData("060001")]
    [InlineData("56000 ")]
    [InlineData("5600O1")]
    [InlineData("-60001")]
    [InlineData("\u0665\u0666\u0660\u0660\u0660\u0661")]
    public void WhatIsNoPinCode_IsRefusedByItsPosition(string? wrong)
    {
        var refusal = Assert.Throws<FoodRuleException>(() => DeliveryArea.Create(["110001", wrong]));
        Assert.Equal("pin_code_invalid", refusal.Code);
        Assert.StartsWith("Entry 2 ", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ARepeatedPinCode_AndMoreThan200_AreRefused()
    {
        Assert.Equal("pin_code_repeated", Assert.Throws<FoodRuleException>(() => DeliveryArea.Create(["110001", "560001", "110001"])).Code);
        Assert.Equal(200, DeliveryArea.Create(Codes(200)).PostalCodes.Count);
        Assert.Equal("delivery_area_too_large", Assert.Throws<FoodRuleException>(() => DeliveryArea.Create(Codes(201))).Code);
    }
}
