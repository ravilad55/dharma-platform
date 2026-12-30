namespace Dharma.Restaurant.Domain;

/// <summary>How much a food cart may hold, and for how long (doc 32 §2).</summary>
public static class FoodCartLimits
{
    public const int QuantityPerLine = 99;
    public const int Lines = 50;
    /// <summary>As many as a dish can have. A longer list is refused before anything is read.</summary>
    public const int AddOnsPerLine = MenuLimits.GroupsPerItem * MenuLimits.AddOnsPerGroup;
    /// <summary>After the last change by the customer. Looking at the cart does not count.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    /// <summary>The end itself is expired.</summary>
    public static bool IsExpired(DateTimeOffset lastActivity, DateTimeOffset now) => now >= lastActivity + Lifetime;
}

/// <summary>Why a dish with certain choices cannot be ordered. Spelled out, because clients receive these codes.</summary>
public static class FoodCartProblems
{
    /// <summary>Deleted, inactive, in an inactive category, or not on the menu of this outlet.</summary>
    public const string DishUnavailable = "dish_unavailable";
    public const string DishSoldOut = "dish_sold_out";
    public const string SizeRequired = "size_required";
    /// <summary>Not, or no longer, a size of this dish.</summary>
    public const string SizeUnavailable = "size_unavailable";
    public const string SizeSoldOut = "size_sold_out";
    /// <summary>Not, or no longer, an add-on of this dish.</summary>
    public const string AddOnUnavailable = "add_on_unavailable";
    public const string AddOnSoldOut = "add_on_sold_out";
    /// <summary>Fewer or more add-ons than a group allows, or one of them twice.</summary>
    public const string ChoicesInvalid = "choices_invalid";
}

/// <summary>A dish with the customer's choices, checked against the menu as it is now.</summary>
/// <param name="Problem">One of <see cref="FoodCartProblems"/>. Null if it can be ordered.</param>
/// <param name="Variant">What is bought: the size, or the single price. Null if there is none.</param>
/// <param name="UnitPrice">Of one unit with its add-ons. Zero if there is a problem.</param>
public readonly record struct DishSelection(string? Problem, MenuVariant? Variant, FoodMoney UnitPrice)
{
    /// <summary>For a request, which names a size only if the dish has sizes.</summary>
    /// <param name="item">Null if the public menu does not show it.</param>
    /// <param name="sizeId">Null for the single price.</param>
    /// <param name="addOnIds">In any order.</param>
    public static DishSelection OfRequest(MenuItem? item, Guid? sizeId, IReadOnlyCollection<Guid> addOnIds)
    {
        if (item is null) return Refuse(FoodCartProblems.DishUnavailable);
        if (item.HasSizes && sizeId is null) return Refuse(item.IsOrderable ? FoodCartProblems.SizeRequired : FoodCartProblems.DishSoldOut);
        // The id of a single price is not public, so nobody can have it from a menu.
        return !item.HasSizes && sizeId is not null ? Refuse(FoodCartProblems.SizeUnavailable) : OfVariant(item, sizeId ?? item.Variants[0].Id, addOnIds);
    }

    /// <summary>For a stored line, which always names what is bought.</summary>
    public static DishSelection OfVariant(MenuItem? item, Guid variantId, IReadOnlyCollection<Guid> addOnIds)
    {
        ArgumentNullException.ThrowIfNull(addOnIds);
        if (item is null || !item.IsActive) return Refuse(FoodCartProblems.DishUnavailable);
        if (!item.IsOrderable) return Refuse(FoodCartProblems.DishSoldOut);
        if (item.Variants.SingleOrDefault(variant => variant.Id == variantId) is not { } chosen) return Refuse(FoodCartProblems.SizeUnavailable);
        if (chosen.SoldOutAtUtc is not null) return Refuse(FoodCartProblems.SizeSoldOut);

        var wanted = addOnIds.ToHashSet();
        if (wanted.Count != addOnIds.Count) return Refuse(FoodCartProblems.ChoicesInvalid);
        var found = item.AddOnGroups.SelectMany(group => group.AddOns).Where(addOn => wanted.Contains(addOn.Id)).ToArray();
        if (found.Length != wanted.Count) return Refuse(FoodCartProblems.AddOnUnavailable);
        if (found.Any(addOn => addOn.SoldOutAtUtc is not null)) return Refuse(FoodCartProblems.AddOnSoldOut);
        foreach (var group in item.AddOnGroups)
        {
            var count = group.AddOns.Count(addOn => wanted.Contains(addOn.Id));
            if (count < group.MinChoices || count > group.MaxChoices) return Refuse(FoodCartProblems.ChoicesInvalid);
        }
        return new DishSelection(null, chosen, found.Aggregate(chosen.Price, (sum, addOn) => sum + addOn.Price));
    }

    private static DishSelection Refuse(string problem) => new(problem, null, FoodMoney.Zero);
}
