using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;

namespace Dharma.Admin.Api.Controllers;

// Bodies and answers of the menu endpoints (doc 30). All prices are whole paise in priceMinor, never a fraction.

public sealed record FoodMenuCopyRequest(Guid? SourceOutletId, bool? VegetarianConfirmed);

/// <param name="Ids">All of them, in the new order.</param>
public sealed record FoodMenuOrderRequest(IReadOnlyList<Guid>? Ids)
{
    internal IReadOnlyList<Guid> ToInput() => Ids ?? throw FoodException.InvalidField("ids");
}

/// <summary>A missing description is cleared.</summary>
public sealed record FoodMenuCategoryRequest(string? Name, string? Description, bool? IsActive)
{
    internal FoodMenuCategoryInput ToInput() => new(Name!, Description, IsActive ?? throw FoodException.InvalidField("isActive"));
}

/// <param name="Id">Missing for a new one.</param>
/// <param name="Name">Of the size.</param>
/// <param name="PriceMinor">The full price in paise.</param>
public sealed record FoodVariantRequest(Guid? Id, string? Name, long? PriceMinor);

public sealed record FoodAddOnRequest(Guid? Id, string? Name, long? PriceMinor);

/// <param name="Id">Missing for a new one.</param>
/// <param name="Name">For customers.</param>
/// <param name="MinChoices">0: optional.</param>
/// <param name="MaxChoices">At most the number of add-ons.</param>
/// <param name="AddOns">In their order.</param>
public sealed record FoodAddOnGroupRequest(Guid? Id, string? Name, int? MinChoices, int? MaxChoices, IReadOnlyList<FoodAddOnRequest?>? AddOns);

/// <summary>Always the whole dish. Sizes, groups and add-ons that are not listed any more are deleted.</summary>
/// <param name="CategoryId">Of the same menu.</param>
/// <param name="Name">For customers.</param>
/// <param name="Description">A missing one is cleared.</param>
/// <param name="IsActive">Whether it is offered.</param>
/// <param name="DietaryMark"><c>vegetarian</c>, the only one.</param>
/// <param name="VegetarianConfirmed">True: the partner confirms that the dish and its add-ons contain no meat, fish or egg.</param>
/// <param name="PriceMinor">The single price in paise. Either this or <paramref name="Variants"/>.</param>
/// <param name="Variants">Sizes with a full price each.</param>
/// <param name="AddOnGroups">May be missing.</param>
public sealed record FoodMenuItemRequest(
    Guid? CategoryId, string? Name, string? Description, bool? IsActive, string? DietaryMark, bool? VegetarianConfirmed, long? PriceMinor,
    IReadOnlyList<FoodVariantRequest?>? Variants, IReadOnlyList<FoodAddOnGroupRequest?>? AddOnGroups)
{
    internal FoodMenuItemInput ToInput()
    {
        FoodCodes.Require<DietaryMark>(DietaryMark, FoodCodes.Of, "dietaryMark");
        return new FoodMenuItemInput(FoodRequest.Id(CategoryId, "categoryId"), Name!, Description, IsActive ?? throw FoodException.InvalidField("isActive"), VegetarianConfirmed ?? false, PriceMinor,
            [.. (Variants ?? []).Select((variant, index) => new FoodVariantInput(variant?.Id, variant?.Name!, variant?.PriceMinor ?? throw FoodException.InvalidField($"variants[{index}].priceMinor")))],
            [.. (AddOnGroups ?? []).Select((group, index) => new FoodAddOnGroupInput(group?.Id, group?.Name!,
                group?.MinChoices ?? throw FoodException.InvalidField($"addOnGroups[{index}].minChoices"), group.MaxChoices ?? throw FoodException.InvalidField($"addOnGroups[{index}].maxChoices"),
                [.. (group.AddOns ?? []).Select((addOn, place) =>
                    new FoodAddOnInput(addOn?.Id, addOn?.Name!, addOn?.PriceMinor ?? throw FoodException.InvalidField($"addOnGroups[{index}].addOns[{place}].priceMinor")))]))]);
    }
}

/// <param name="Target"><c>item</c>, <c>variant</c> or <c>add_on</c>.</param>
/// <param name="Id">Of the target.</param>
/// <param name="SoldOut">False: available again. Nothing becomes available by itself.</param>
public sealed record FoodAvailabilityRequest(string? Target, Guid? Id, bool? SoldOut);

/// <param name="Status"><c>draft</c> or <c>published</c>.</param>
/// <param name="Version">For publishing and for the order. It also changes when a category or dish is added, moved or deleted.</param>
public sealed record FoodMenuHeadDto(string Status, string Version)
{
    internal static FoodMenuHeadDto Of(FoodMenuHead head) => new(FoodCodes.Of(head.Status), head.ETag);
}

/// <param name="OutletId">The outlet.</param>
/// <param name="Status"><c>draft</c> or <c>published</c>.</param>
/// <param name="Categories">In their order.</param>
/// <param name="Items">By category, then in their order.</param>
/// <param name="Version">For publishing and for the order.</param>
public sealed record FoodMenuDto(Guid OutletId, string Status, IReadOnlyList<FoodMenuCategoryDto> Categories, IReadOnlyList<FoodMenuItemDto> Items, string Version)
{
    internal static FoodMenuDto Of(FoodMenu menu, string imageBase) =>
        new(menu.OutletId, FoodCodes.Of(menu.Head.Status), [.. menu.Categories.Select(FoodMenuCategoryDto.Of)], [.. menu.Items.Select(item => FoodMenuItemDto.Of(item, imageBase))], menu.Head.ETag);
}

public sealed record FoodMenuCategoryDto(Guid Id, string Name, string? Description, bool IsActive, string Version)
{
    internal static FoodMenuCategoryDto Of(FoodMenuCategory category) => new(category.Id, category.Name, category.Description, category.IsActive, category.ETag);
}

public sealed record FoodVariantDto(Guid Id, string Name, long PriceMinor, bool IsSoldOut);

public sealed record FoodAddOnDto(Guid Id, string Name, string DietaryMark, long PriceMinor, bool IsSoldOut);

/// <param name="Id">The group.</param>
/// <param name="Name">For customers.</param>
/// <param name="MinChoices">0: optional.</param>
/// <param name="MaxChoices">Each add-on can be chosen once.</param>
/// <param name="CanBeSatisfied">False if too many add-ons are sold out. Then the dish cannot be ordered.</param>
/// <param name="AddOns">In their order.</param>
public sealed record FoodAddOnGroupDto(Guid Id, string Name, int MinChoices, int MaxChoices, bool CanBeSatisfied, IReadOnlyList<FoodAddOnDto> AddOns);

/// <param name="Id">The dish.</param>
/// <param name="CategoryId">Its category.</param>
/// <param name="Name">For customers.</param>
/// <param name="Description">Optional.</param>
/// <param name="DietaryMark">Stated by the partner, not certified by Dharma.</param>
/// <param name="VegetarianConfirmedAt">When the partner last confirmed it.</param>
/// <param name="IsActive">Whether it is offered.</param>
/// <param name="IsSoldOut">The dish as a whole.</param>
/// <param name="IsOrderable">As far as the dish itself is concerned: active, not sold out, and enough sizes and add-ons left.</param>
/// <param name="PriceMinor">The single price in paise; null for a dish with sizes.</param>
/// <param name="Variants">The sizes; empty for a dish with a single price.</param>
/// <param name="AddOnGroups">In their order.</param>
/// <param name="ImageUrl">Null without a picture. A new picture has a new address.</param>
/// <param name="Version">For every change of the dish except what is sold out.</param>
/// <param name="AvailabilityVersion">Only for what is sold out.</param>
public sealed record FoodMenuItemDto(
    Guid Id, Guid CategoryId, string Name, string? Description, string DietaryMark, DateTimeOffset VegetarianConfirmedAt, bool IsActive, bool IsSoldOut, bool IsOrderable, long? PriceMinor,
    IReadOnlyList<FoodVariantDto> Variants, IReadOnlyList<FoodAddOnGroupDto> AddOnGroups, string? ImageUrl, string Version, string AvailabilityVersion)
{
    /// <param name="details">The dish.</param>
    /// <param name="imageBase">The address of the menu for the caller, partner or administrator.</param>
    internal static FoodMenuItemDto Of(FoodMenuItem details, string imageBase)
    {
        var item = details.Item;
        var mark = FoodCodes.Of(item.Declaration.Mark);
        return new FoodMenuItemDto(item.Id, item.CategoryId, item.Name, item.Description, mark, item.Declaration.ConfirmedAtUtc, item.IsActive, item.SoldOutAtUtc is not null, item.IsOrderable,
            item.HasSizes ? null : item.Variants[0].Price.MinorUnits,
            item.HasSizes ? [.. item.Variants.Select(variant => new FoodVariantDto(variant.Id, variant.Name!, variant.Price.MinorUnits, variant.SoldOutAtUtc is not null))] : [],
            [.. item.AddOnGroups.Select(group => new FoodAddOnGroupDto(group.Id, group.Name, group.MinChoices, group.MaxChoices, group.CanBeSatisfied,
                [.. group.AddOns.Select(addOn => new FoodAddOnDto(addOn.Id, addOn.Name, mark, addOn.Price.MinorUnits, addOn.SoldOutAtUtc is not null))]))],
            FoodImageKeys.IsKey(item.ImageKey) ? $"{imageBase}/items/{item.Id:D}/image?v={FoodImageKeys.VersionOf(item.ImageKey!)}" : null, details.ETag, details.AvailabilityETag);
    }
}
