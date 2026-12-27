using System.Globalization;

namespace Dharma.Restaurant.Domain;

/// <summary>Whether customers may see the menu. Changes of a published menu are live at once; Dharma does not approve them.</summary>
public enum MenuStatus
{
    Draft = 1,
    Published = 2
}

/// <summary>
/// The dietary mark of a dish or an add-on. There is one on purpose (doc 29 §1): Dharma admits no meat, fish or egg. A later decision can add
/// marks that say more, for example without onion and garlic.
/// </summary>
public enum DietaryMark
{
    Vegetarian = 1
}

/// <summary>How much a menu may hold. Deleted records do not count; inactive and sold-out ones do.</summary>
public static class MenuLimits
{
    public const int Categories = 50;
    public const int Items = 500;
    public const int VariantsPerItem = 10;
    public const int GroupsPerItem = 10;
    public const int AddOnsPerGroup = 30;
    /// <summary>₹1,00,000 in paise.</summary>
    public const long MaxPriceMinorUnits = 100_000L * FoodMoney.MinorUnitsPerRupee;
}

public static class MenuRules
{
    public const string InvalidPrice = "menu_price_invalid";
    public const string InvalidVariants = "menu_variants_invalid";
    public const string InvalidAddOns = "menu_add_ons_invalid";
    public const string ConfirmationRequired = "vegetarian_confirmation_required";
    public const string LimitReached = "menu_limit_reached";
    public const string NameTaken = "menu_name_taken";
    public const string StatusConflict = "menu_status_conflict";
    public const string NothingToPublish = "menu_nothing_to_publish";
    public const string CategoryNotEmpty = "menu_category_not_empty";
    public const string NotEmpty = "menu_not_empty";

    /// <summary>The full price of a dish or of one of its sizes: more than zero.</summary>
    public static FoodMoney DishPrice(long minorUnits) => minorUnits > 0 ? Price(minorUnits) : throw new FoodRuleException(InvalidPrice, "A price must be more than zero.");

    /// <summary>The price of an add-on. It may be free.</summary>
    public static FoodMoney AddOnPrice(long minorUnits) => Price(minorUnits);

    /// <summary>Names that people read as the same are the same: case, accents and width do not count, as in the unique indexes of the database.</summary>
    public static bool SameName(string first, string second) => CultureInfo.InvariantCulture.CompareInfo.Compare(first, second,
        CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType) == 0;

    /// <param name="present">How many there are before one is added.</param>
    /// <param name="limit">From <see cref="MenuLimits"/>.</param>
    /// <param name="what">In the plural, for the message.</param>
    public static void RequireRoom(int present, int limit, string what)
    {
        if (present >= limit) throw new FoodRuleException(LimitReached, $"A menu can have at most {limit} {what}.");
    }

    public static MenuStatus Publish(MenuStatus status, bool hasActiveDish)
    {
        if (status != MenuStatus.Draft) throw new FoodRuleException(StatusConflict, "The menu is published already.");
        return hasActiveDish ? MenuStatus.Published : throw new FoodRuleException(NothingToPublish, "A menu needs at least one active dish in an active category.");
    }

    public static MenuStatus Unpublish(MenuStatus status) =>
        status == MenuStatus.Published ? MenuStatus.Draft : throw new FoodRuleException(StatusConflict, "The menu is a draft already.");

    internal static bool HasRepeatedName(IReadOnlyList<string> names)
    {
        for (var index = 1; index < names.Count; index++)
            for (var before = 0; before < index; before++)
                if (SameName(names[before], names[index])) return true;
        return false;
    }

    private static FoodMoney Price(long minorUnits) => minorUnits is >= 0 and <= MenuLimits.MaxPriceMinorUnits
        ? FoodMoney.FromMinorUnits(minorUnits)
        : throw new FoodRuleException(InvalidPrice, "A price is between ₹0 and ₹1,00,000.");
}

/// <summary>
/// The partner's own statement that a dish and its options contain no meat, fish or egg, with the person and the time. Dharma does not certify it.
/// </summary>
public sealed record VegetarianDeclaration
{
    private VegetarianDeclaration(DietaryMark mark, Guid by, DateTimeOffset at) => (Mark, ConfirmedByUserId, ConfirmedAtUtc) = (mark, by, at);

    public DietaryMark Mark { get; }
    public Guid ConfirmedByUserId { get; }
    public DateTimeOffset ConfirmedAtUtc { get; }

    /// <exception cref="FoodRuleException">Nobody confirmed it.</exception>
    public static VegetarianDeclaration Confirm(bool confirmed, Guid by, DateTimeOffset at) =>
        confirmed ? Restore(DietaryMark.Vegetarian, by, at) : throw new FoodRuleException(MenuRules.ConfirmationRequired, "Confirm that there is no meat, fish or egg in it.");

    public static VegetarianDeclaration Restore(DietaryMark mark, Guid by, DateTimeOffset at)
    {
        if (!Enum.IsDefined(mark)) throw new ArgumentOutOfRangeException(nameof(mark), mark, "Unknown dietary mark.");
        return by != Guid.Empty ? new VegetarianDeclaration(mark, by, at) : throw new ArgumentException("Somebody must confirm it.", nameof(by));
    }
}

/// <summary>What a customer buys of a dish. A dish with a single price has exactly one, without a name; otherwise each is a size with a full price.</summary>
/// <param name="Id">Never changes, also when name or price do.</param>
/// <param name="Name">Null only for the single price.</param>
/// <param name="Price">The whole price, never an extra charge.</param>
/// <param name="SoldOutAtUtc">Null if available. It ends only when somebody says so.</param>
public sealed record MenuVariant(Guid Id, string? Name, FoodMoney Price, DateTimeOffset? SoldOutAtUtc = null);

/// <param name="Id">Never changes.</param>
/// <param name="Name">For customers.</param>
/// <param name="Price">For one selection, the same for every size. May be zero.</param>
/// <param name="SoldOutAtUtc">Null if available.</param>
public sealed record MenuAddOn(Guid Id, string Name, FoodMoney Price, DateTimeOffset? SoldOutAtUtc = null);

/// <summary>Add-ons of one dish. Each can be chosen at most once.</summary>
/// <param name="Id">Never changes.</param>
/// <param name="Name">For customers.</param>
/// <param name="MinChoices">Zero: optional.</param>
/// <param name="MaxChoices">At most the number of add-ons.</param>
/// <param name="AddOns">In their order.</param>
public sealed record MenuAddOnGroup(Guid Id, string Name, int MinChoices, int MaxChoices, IReadOnlyList<MenuAddOn> AddOns)
{
    /// <summary>Whether enough add-ons are left for what the group demands.</summary>
    public bool CanBeSatisfied => AddOns.Count(addOn => addOn.SoldOutAtUtc is null) >= MinChoices;
}

/// <summary>A part of a dish that can be sold out by itself.</summary>
public enum MenuPart
{
    Item = 1,
    Variant = 2,
    AddOn = 3
}

/// <summary>A dish with everything that is saved together with it. One that breaks a rule cannot be created.</summary>
public sealed record MenuItem
{
    private MenuItem(Guid id, Guid categoryId, string name, string? description, VegetarianDeclaration declaration, IReadOnlyList<MenuVariant> variants, IReadOnlyList<MenuAddOnGroup> groups) =>
        (Id, CategoryId, Name, Description, Declaration, Variants, AddOnGroups) = (id, categoryId, name, description, declaration, variants, groups);

    public Guid Id { get; }
    public Guid CategoryId { get; }
    public string Name { get; }
    public string? Description { get; }
    public VegetarianDeclaration Declaration { get; }
    /// <summary>At least one, in their order.</summary>
    public IReadOnlyList<MenuVariant> Variants { get; private init; }
    public IReadOnlyList<MenuAddOnGroup> AddOnGroups { get; private init; }
    /// <summary>Whether the partner offers it at all. Not the same as sold out.</summary>
    public bool IsActive { get; init; } = true;
    public DateTimeOffset? SoldOutAtUtc { get; init; }
    /// <summary>The key of its picture in the storage, made by the server.</summary>
    public string? ImageKey { get; init; }

    public bool HasSizes => Variants[0].Name is not null;

    /// <summary>Whether a customer could order it, as far as the dish itself is concerned: category, menu and outlet have their own say.</summary>
    public bool IsOrderable => IsActive && SoldOutAtUtc is null && Variants.Any(variant => variant.SoldOutAtUtc is null) && AddOnGroups.All(group => group.CanBeSatisfied);

    /// <exception cref="FoodRuleException">Sizes, prices or add-ons break a rule.</exception>
    public static MenuItem Create(Guid id, Guid categoryId, string name, string? description, VegetarianDeclaration declaration, IReadOnlyList<MenuVariant> variants, IReadOnlyList<MenuAddOnGroup> groups)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(declaration);
        ArgumentNullException.ThrowIfNull(variants);
        ArgumentNullException.ThrowIfNull(groups);
        CheckVariants(variants);
        CheckGroups(groups);
        return new MenuItem(id, categoryId, name, description, declaration, variants, groups);
    }

    /// <summary>
    /// Marks one part as sold out or as available again. Repeating it changes nothing, and the time of the first mark stays. Null if this dish has no such part.
    /// </summary>
    public MenuItem? WithAvailability(MenuPart part, Guid id, bool soldOut, DateTimeOffset at)
    {
        DateTimeOffset? Mark(DateTimeOffset? before) => soldOut ? before ?? at : null;
        switch (part)
        {
            case MenuPart.Item:
                return id == Id ? this with { SoldOutAtUtc = Mark(SoldOutAtUtc) } : null;
            case MenuPart.Variant:
                return Variants.Any(variant => variant.Id == id)
                    ? this with { Variants = [.. Variants.Select(variant => variant.Id == id ? variant with { SoldOutAtUtc = Mark(variant.SoldOutAtUtc) } : variant)] }
                    : null;
            case MenuPart.AddOn:
                return AddOnGroups.Any(group => group.AddOns.Any(addOn => addOn.Id == id))
                    ? this with
                    {
                        AddOnGroups = [.. AddOnGroups.Select(group => group with
                        {
                            AddOns = [.. group.AddOns.Select(addOn => addOn.Id == id ? addOn with { SoldOutAtUtc = Mark(addOn.SoldOutAtUtc) } : addOn)]
                        })]
                    }
                    : null;
            default:
                throw new ArgumentOutOfRangeException(nameof(part), part, "Unknown part of a dish.");
        }
    }

    /// <summary>An independent dish with the same content: new identities, available, and without the picture, which gets a file of its own.</summary>
    public MenuItem CopyTo(Guid categoryId, VegetarianDeclaration declaration) => Create(Guid.NewGuid(), categoryId, Name, Description, declaration,
        [.. Variants.Select(variant => variant with { Id = Guid.NewGuid(), SoldOutAtUtc = null })],
        [.. AddOnGroups.Select(group => group with
        {
            Id = Guid.NewGuid(), AddOns = [.. group.AddOns.Select(addOn => addOn with { Id = Guid.NewGuid(), SoldOutAtUtc = null })]
        })]) with { IsActive = IsActive };

    private static void CheckVariants(IReadOnlyList<MenuVariant> variants)
    {
        if (variants.Count is < 1 or > MenuLimits.VariantsPerItem)
            throw new FoodRuleException(MenuRules.InvalidVariants, $"A dish has one price or up to {MenuLimits.VariantsPerItem} sizes.");
        foreach (var variant in variants) MenuRules.DishPrice(variant.Price.MinorUnits);
        string[] names = [.. variants.Select(variant => variant.Name).OfType<string>()];
        if (names.Length != 0 && names.Length != variants.Count || names.Length == 0 && variants.Count > 1 || names.Any(string.IsNullOrWhiteSpace))
            throw new FoodRuleException(MenuRules.InvalidVariants, "Every size needs a name. A single price cannot be mixed with sizes.");
        if (MenuRules.HasRepeatedName(names)) throw new FoodRuleException(MenuRules.InvalidVariants, "Two sizes have the same name.");
    }

    private static void CheckGroups(IReadOnlyList<MenuAddOnGroup> groups)
    {
        if (groups.Count > MenuLimits.GroupsPerItem) throw Invalid($"A dish has at most {MenuLimits.GroupsPerItem} groups of add-ons.");
        if (MenuRules.HasRepeatedName([.. groups.Select(group => group.Name)])) throw Invalid("Two groups of add-ons have the same name.");
        foreach (var group in groups)
        {
            if (string.IsNullOrWhiteSpace(group.Name) || group.AddOns.Any(addOn => string.IsNullOrWhiteSpace(addOn.Name))) throw Invalid("Groups and add-ons need a name.");
            if (group.AddOns.Count is < 1 or > MenuLimits.AddOnsPerGroup) throw Invalid($"A group has between 1 and {MenuLimits.AddOnsPerGroup} add-ons.");
            if (group.MinChoices < 0 || group.MaxChoices < 1 || group.MinChoices > group.MaxChoices || group.MaxChoices > group.AddOns.Count)
                throw Invalid("The most choices of a group are at least 1, not fewer than its least choices, and not more than its add-ons.");
            if (MenuRules.HasRepeatedName([.. group.AddOns.Select(addOn => addOn.Name)])) throw Invalid("Two add-ons of a group have the same name.");
            foreach (var addOn in group.AddOns) MenuRules.AddOnPrice(addOn.Price.MinorUnits);
        }
    }

    private static FoodRuleException Invalid(string message) => new(MenuRules.InvalidAddOns, message);
}
