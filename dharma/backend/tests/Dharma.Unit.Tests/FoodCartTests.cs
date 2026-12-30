using Dharma.Restaurant.Domain;

namespace Dharma.Unit.Tests;

/// <summary>Which choices of a dish can go into the food cart, at which price, and when a cart expires (doc 32 §2 and §3).</summary>
public sealed class FoodCartTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 7, 0, 0, TimeSpan.Zero);
    private static readonly MenuVariant Half = new(Guid.NewGuid(), "Half", FoodMoney.FromMinorUnits(15050));
    private static readonly MenuVariant Full = new(Guid.NewGuid(), "Full", FoodMoney.FromMinorUnits(26000));
    private static readonly MenuVariant Single = new(Guid.NewGuid(), null, FoodMoney.FromMinorUnits(9000));
    private static readonly MenuAddOn Roti = new(Guid.NewGuid(), "Roti", FoodMoney.Zero);
    private static readonly MenuAddOn Naan = new(Guid.NewGuid(), "Naan", FoodMoney.FromMinorUnits(4000));
    private static readonly MenuAddOn Curd = new(Guid.NewGuid(), "Curd", FoodMoney.FromMinorUnits(2005));
    private static readonly MenuAddOn Papad = new(Guid.NewGuid(), "Papad", FoodMoney.FromMinorUnits(1000));
    private static readonly MenuAddOn Pickle = new(Guid.NewGuid(), "Pickle", FoodMoney.FromMinorUnits(500));

    private static MenuItem Dish(MenuVariant[] variants, params MenuAddOnGroup[] groups) =>
        MenuItem.Create(Guid.NewGuid(), Guid.NewGuid(), "Thali", null, VegetarianDeclaration.Confirm(true, Guid.NewGuid(), Now), variants, groups);

    private static MenuAddOnGroup Bread(params MenuAddOn[] addOns) => new(Guid.NewGuid(), "Bread", 1, 1, addOns);
    private static MenuAddOnGroup Extras(params MenuAddOn[] addOns) => new(Guid.NewGuid(), "Extras", 0, 2, addOns);
    private static MenuItem Thali => Dish([Half, Full], Bread(Roti, Naan), Extras(Curd, Papad, Pickle));

    [Fact]
    public void ThePrice_IsTheSizePlusEachAddOnOnce()
    {
        Assert.Equal(new DishSelection(null, Full, FoodMoney.FromMinorUnits(32005)), DishSelection.OfRequest(Thali, Full.Id, [Naan.Id, Curd.Id]));
        Assert.Equal(15050, DishSelection.OfRequest(Thali, Half.Id, [Roti.Id]).UnitPrice.MinorUnits);
        Assert.Equal(new DishSelection(null, Single, FoodMoney.FromMinorUnits(9000)), DishSelection.OfRequest(Dish([Single]), null, []));
    }

    [Fact]
    public void ARequest_NamesExactlyOneSize_IfTheDishHasSizes()
    {
        Assert.Equal("size_required", DishSelection.OfRequest(Thali, null, [Roti.Id]).Problem);
        Assert.Equal("size_unavailable", DishSelection.OfRequest(Thali, Guid.NewGuid(), [Roti.Id]).Problem);
        // Not even the right id: the public menu does not name it.
        Assert.Equal("size_unavailable", DishSelection.OfRequest(Dish([Single]), Single.Id, []).Problem);
        Assert.Null(DishSelection.OfVariant(Dish([Single]), Single.Id, []).Problem);
    }

    [Fact]
    public void EachGroup_KeepsItsLeastAndMostChoices()
    {
        string? With(params MenuAddOn[] chosen) => DishSelection.OfRequest(Thali, Full.Id, [.. chosen.Select(addOn => addOn.Id)]).Problem;
        Assert.Equal("choices_invalid", With());
        Assert.Equal("choices_invalid", With(Curd));
        Assert.Equal("choices_invalid", With(Roti, Naan));
        Assert.Equal("choices_invalid", With(Roti, Roti));
        Assert.Equal("choices_invalid", With(Roti, Curd, Papad, Pickle));
        Assert.Null(With(Roti, Curd, Papad));
        Assert.Equal("add_on_unavailable", With(Roti, new MenuAddOn(Guid.NewGuid(), "Of another dish", FoodMoney.Zero)));
    }

    [Fact]
    public void WhatIsGoneOrSoldOut_IsNamed()
    {
        Assert.Equal("dish_unavailable", DishSelection.OfRequest(null, null, []).Problem);
        Assert.Equal("dish_unavailable", DishSelection.OfRequest(Thali with { IsActive = false }, Full.Id, [Roti.Id]).Problem);
        Assert.Equal("dish_sold_out", DishSelection.OfRequest(Thali with { SoldOutAtUtc = Now }, Full.Id, [Roti.Id]).Problem);
        Assert.Equal("dish_sold_out", DishSelection.OfRequest(Thali with { SoldOutAtUtc = Now }, null, []).Problem);
        Assert.Equal("size_sold_out", DishSelection.OfRequest(Dish([Half with { SoldOutAtUtc = Now }, Full]), Half.Id, []).Problem);
        Assert.Equal("add_on_sold_out", DishSelection.OfRequest(Dish([Single], Bread(Roti with { SoldOutAtUtc = Now }, Naan)), null, [Roti.Id]).Problem);
        // Nothing is left of what the group demands, so nobody can order the dish.
        Assert.Equal("dish_sold_out", DishSelection.OfRequest(Dish([Single], Bread(Roti with { SoldOutAtUtc = Now })), null, [Roti.Id]).Problem);
    }

    [Fact]
    public void AStoredLine_FollowsTheMenu()
    {
        // The partner has replaced the single price by sizes, or has made the bread obligatory.
        Assert.Equal("size_unavailable", DishSelection.OfVariant(Thali, Single.Id, []).Problem);
        Assert.Equal("choices_invalid", DishSelection.OfVariant(Dish([Single], Bread(Roti)), Single.Id, []).Problem);
        Assert.Equal(9900, DishSelection.OfVariant(Dish([Single with { Price = FoodMoney.FromMinorUnits(9900) }]), Single.Id, []).UnitPrice.MinorUnits);
    }

    [Fact]
    public void ACart_ExpiresExactly30MinutesAfterTheLastChange()
    {
        Assert.False(FoodCartLimits.IsExpired(Now, Now.AddMinutes(30).AddTicks(-1)));
        Assert.True(FoodCartLimits.IsExpired(Now, Now.AddMinutes(30)));
        Assert.False(FoodCartLimits.IsExpired(Now, Now));
    }
}
