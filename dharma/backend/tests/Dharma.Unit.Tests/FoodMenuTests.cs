using Dharma.Restaurant.Domain;

namespace Dharma.Unit.Tests;

/// <summary>The rules of a menu (doc 30): prices, sizes, add-ons, what can be ordered, publishing and copying.</summary>
public sealed class FoodMenuTests
{
    private static readonly Guid Partner = Guid.NewGuid();
    private static readonly VegetarianDeclaration Confirmed = VegetarianDeclaration.Confirm(true, Partner, Food.Noon);

    private static MenuVariant Single(long price = 12000) => new(Guid.NewGuid(), null, FoodMoney.FromMinorUnits(price));
    private static MenuVariant Size(string name, long price = 12000) => new(Guid.NewGuid(), name, FoodMoney.FromMinorUnits(price));
    private static MenuAddOn AddOn(string name, long price = 1000) => new(Guid.NewGuid(), name, FoodMoney.FromMinorUnits(price));
    private static MenuAddOnGroup Group(int min, int max, params string[] addOns) => new(Guid.NewGuid(), "Extras", min, max, [.. addOns.Select(name => AddOn(name))]);
    private static MenuItem Dish(MenuVariant[] variants, params MenuAddOnGroup[] groups) => MenuItem.Create(Guid.NewGuid(), Guid.NewGuid(), "Paneer Tikka", "Smoky", Confirmed, variants, groups);

    private static void Refused(string code, Action act) => Assert.Equal(code, Assert.Throws<FoodRuleException>(act).Code);

    [Theory]
    [InlineData(1, true)]
    [InlineData(10_000_000, true)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(10_000_001, false)]
    public void ADishPrice_IsMoreThanZero_AndAtMostOneLakhRupees(long paise, bool allowed)
    {
        if (allowed) Assert.Equal(paise, MenuRules.DishPrice(paise).MinorUnits);
        else Refused(MenuRules.InvalidPrice, () => MenuRules.DishPrice(paise));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(10_000_000, true)]
    [InlineData(-1, false)]
    [InlineData(10_000_001, false)]
    public void AnAddOnPrice_MayBeZero(long paise, bool allowed)
    {
        if (allowed) Assert.Equal(paise, MenuRules.AddOnPrice(paise).MinorUnits);
        else Refused(MenuRules.InvalidPrice, () => MenuRules.AddOnPrice(paise));
    }

    [Fact]
    public void ADish_HasEitherOnePriceOrOneToTenSizes()
    {
        Assert.False(Dish([Single()]).HasSizes);
        Assert.True(Dish([Size("Half")]).HasSizes);
        Assert.Equal(10, Dish([.. Enumerable.Range(1, 10).Select(number => Size($"Size {number}"))]).Variants.Count);
        Refused(MenuRules.InvalidVariants, () => Dish([]));
        Refused(MenuRules.InvalidVariants, () => Dish([Single(), Single()]));
        Refused(MenuRules.InvalidVariants, () => Dish([Single(), Size("Half")]));
        Refused(MenuRules.InvalidVariants, () => Dish([Size(" ")]));
        Refused(MenuRules.InvalidVariants, () => Dish([.. Enumerable.Range(1, 11).Select(number => Size($"Size {number}"))]));
        Refused(MenuRules.InvalidVariants, () => Dish([Size("Half"), Size("HALF")]));
        Refused(MenuRules.InvalidPrice, () => Dish([Size("Half", 0)]));
    }

    [Theory]
    [InlineData(0, 1, true)]
    [InlineData(0, 2, true)]
    [InlineData(2, 2, true)]
    [InlineData(-1, 1, false)]
    [InlineData(0, 0, false)]
    [InlineData(2, 1, false)]
    [InlineData(0, 3, false)]
    [InlineData(3, 3, false)]
    public void AGroupOfTwo_AllowsOnlyChoicesThatExist(int min, int max, bool allowed)
    {
        void Create() => Dish([Single()], Group(min, max, "Cheese", "Butter"));
        if (allowed) Create();
        else Refused(MenuRules.InvalidAddOns, Create);
    }

    [Fact]
    public void Groups_AreLimitedAndHaveDifferentNames()
    {
        MenuAddOnGroup Named(string name, int addOns = 1) => Group(0, 1, [.. Enumerable.Range(1, addOns).Select(number => $"Add-on {number}")]) with { Name = name };
        Assert.Equal(10, Dish([Single()], [.. Enumerable.Range(1, 10).Select(number => Named($"Group {number}", 30))]).AddOnGroups.Count);
        Refused(MenuRules.InvalidAddOns, () => Dish([Single()], [.. Enumerable.Range(1, 11).Select(number => Named($"Group {number}"))]));
        Refused(MenuRules.InvalidAddOns, () => Dish([Single()], Named("Group", 31)));
        Refused(MenuRules.InvalidAddOns, () => Dish([Single()], Named("Group", 0)));
        Refused(MenuRules.InvalidAddOns, () => Dish([Single()], Named("Group"), Named("group")));
        Refused(MenuRules.InvalidAddOns, () => Dish([Single()], Named(" ")));
        Refused(MenuRules.InvalidAddOns, () => Dish([Single()], Group(0, 1, "Cheese", "cheese")));
    }

    [Fact]
    public void ADish_CanBeOrdered_WhileOneSizeAndEveryRequiredAddOnIsLeft()
    {
        var dish = Dish([Size("Half"), Size("Full")], Group(1, 2, "Roti", "Naan"), Group(0, 1, "Butter") with { Name = "Optional" });
        MenuItem Mark(MenuItem item, MenuPart part, Guid id, bool soldOut = true) => item.WithAvailability(part, id, soldOut, Food.Noon)!;
        Assert.True(dish.IsOrderable);
        Assert.False((dish with { IsActive = false }).IsOrderable);
        Assert.False(Mark(dish, MenuPart.Item, dish.Id).IsOrderable);

        var oneSize = Mark(dish, MenuPart.Variant, dish.Variants[0].Id);
        Assert.True(oneSize.IsOrderable);
        Assert.False(Mark(oneSize, MenuPart.Variant, dish.Variants[1].Id).IsOrderable);

        var noOptional = Mark(dish, MenuPart.AddOn, dish.AddOnGroups[1].AddOns[0].Id);
        Assert.True(noOptional.IsOrderable);
        var oneBread = Mark(dish, MenuPart.AddOn, dish.AddOnGroups[0].AddOns[0].Id);
        Assert.True(oneBread.IsOrderable);
        var noBread = Mark(oneBread, MenuPart.AddOn, dish.AddOnGroups[0].AddOns[1].Id);
        Assert.False(noBread.AddOnGroups[0].CanBeSatisfied);
        Assert.False(noBread.IsOrderable);
        Assert.True(Mark(noBread, MenuPart.AddOn, dish.AddOnGroups[0].AddOns[1].Id, soldOut: false).IsOrderable);
    }

    [Fact]
    public void SoldOut_KeepsTheFirstTime_AndKnowsOnlyItsOwnParts()
    {
        var dish = Dish([Size("Half")]);
        var first = dish.WithAvailability(MenuPart.Item, dish.Id, true, Food.Noon)!;
        Assert.Equal(Food.Noon, first.WithAvailability(MenuPart.Item, dish.Id, true, Food.Noon.AddHours(1))!.SoldOutAtUtc);
        Assert.Null(first.WithAvailability(MenuPart.Item, dish.Id, false, Food.Noon)!.SoldOutAtUtc);
        foreach (var part in Enum.GetValues<MenuPart>()) Assert.Null(dish.WithAvailability(part, Guid.NewGuid(), true, Food.Noon));
        Assert.Null(dish.WithAvailability(MenuPart.AddOn, dish.Variants[0].Id, true, Food.Noon));
    }

    [Fact]
    public void Vegetarian_NeedsSomebodysConfirmation()
    {
        Refused(MenuRules.ConfirmationRequired, () => VegetarianDeclaration.Confirm(false, Partner, Food.Noon));
        Assert.Throws<ArgumentException>(() => VegetarianDeclaration.Confirm(true, Guid.Empty, Food.Noon));
        Assert.Equal((DietaryMark.Vegetarian, Partner, Food.Noon), (Confirmed.Mark, Confirmed.ConfirmedByUserId, Confirmed.ConfirmedAtUtc));
        Assert.Equal([DietaryMark.Vegetarian], Enum.GetValues<DietaryMark>());
    }

    [Fact]
    public void Publishing_NeedsAnActiveDish_AndUnpublishingAPublishedMenu()
    {
        Assert.Equal(MenuStatus.Published, MenuRules.Publish(MenuStatus.Draft, true));
        Refused(MenuRules.NothingToPublish, () => MenuRules.Publish(MenuStatus.Draft, false));
        Refused(MenuRules.StatusConflict, () => MenuRules.Publish(MenuStatus.Published, true));
        Assert.Equal(MenuStatus.Draft, MenuRules.Unpublish(MenuStatus.Published));
        Refused(MenuRules.StatusConflict, () => MenuRules.Unpublish(MenuStatus.Draft));
    }

    [Theory]
    [InlineData("Thali", "THALI", true)]
    [InlineData("Café", "Cafe", true)]
    [InlineData("Thali", "Thali 2", false)]
    [InlineData("थाली", "थाल", false)]
    public void Names_AreComparedLikeInTheDatabase(string first, string second, bool same) => Assert.Equal(same, MenuRules.SameName(first, second));

    [Fact]
    public void ACopy_SharesNoIdentity_AndIsAvailable()
    {
        var dish = Dish([Size("Half", 100), Size("Full", 200)], Group(1, 1, "Roti", "Naan")) with { IsActive = false, ImageKey = "food-items/x", SoldOutAtUtc = Food.Noon };
        dish = dish.WithAvailability(MenuPart.Variant, dish.Variants[0].Id, true, Food.Noon)!.WithAvailability(MenuPart.AddOn, dish.AddOnGroups[0].AddOns[0].Id, true, Food.Noon)!;
        var (category, by) = (Guid.NewGuid(), Guid.NewGuid());
        var copy = dish.CopyTo(category, VegetarianDeclaration.Confirm(true, by, Food.Noon.AddDays(1)));

        static Guid[] Ids(MenuItem item) => [item.Id, .. item.Variants.Select(variant => variant.Id), .. item.AddOnGroups.SelectMany(group => group.AddOns.Select(addOn => addOn.Id).Append(group.Id))];
        Assert.Empty(Ids(dish).Intersect(Ids(copy)));
        Assert.Equal((category, dish.Name, dish.Description, false, by), (copy.CategoryId, copy.Name, copy.Description, copy.IsActive, copy.Declaration.ConfirmedByUserId));
        Assert.Equal(dish.Variants.Select(variant => (variant.Name, variant.Price)), copy.Variants.Select(variant => (variant.Name, variant.Price)));
        Assert.Equal(["Roti", "Naan"], copy.AddOnGroups[0].AddOns.Select(addOn => addOn.Name));
        Assert.Null(copy.ImageKey);
        Assert.Null(copy.SoldOutAtUtc);
        Assert.All(copy.Variants, variant => Assert.Null(variant.SoldOutAtUtc));
        Assert.All(copy.AddOnGroups[0].AddOns, addOn => Assert.Null(addOn.SoldOutAtUtc));
    }

    [Fact]
    public void TheLimits_AreTheApprovedOnes()
    {
        Assert.Equal((50, 500, 10, 10, 30, 10_000_000L),
            (MenuLimits.Categories, MenuLimits.Items, MenuLimits.VariantsPerItem, MenuLimits.GroupsPerItem, MenuLimits.AddOnsPerGroup, MenuLimits.MaxPriceMinorUnits));
        MenuRules.RequireRoom(49, MenuLimits.Categories, "categories");
        Refused(MenuRules.LimitReached, () => MenuRules.RequireRoom(50, MenuLimits.Categories, "categories"));
    }
}
