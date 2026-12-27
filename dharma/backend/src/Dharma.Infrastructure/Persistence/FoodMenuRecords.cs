using Dharma.Restaurant.Domain;

namespace Dharma.Infrastructure.Persistence;

// The menus of doc 30. Nothing here is ever removed: a deleted record has its time in DeletedAtUtc.

/// <summary>One per outlet, whose id it has.</summary>
internal sealed class FoodMenuRecord
{
    public Guid OutletId { get; set; }
    public MenuStatus Status { get; set; }
    public long Version { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

internal sealed class FoodMenuCategoryRecord
{
    public Guid Id { get; set; }
    public Guid OutletId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsActive { get; set; }
    public int SortOrder { get; set; }
    public DateTimeOffset? DeletedAtUtc { get; set; }
    /// <summary>Computed by the database: the name unless deleted, so that the name of a deleted category can be used again.</summary>
    public string? NameKey { get; private set; }
    public long Version { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary><see cref="OutletId"/> is part of the foreign key to the category: a dish cannot be in a category of another outlet.</summary>
internal sealed class FoodMenuItemRecord
{
    public Guid Id { get; set; }
    public Guid OutletId { get; set; }
    public Guid CategoryId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string DietaryMark { get; set; } = string.Empty;
    /// <summary>The partner's own statement for this version of the dish and its options.</summary>
    public DateTimeOffset DietaryConfirmedAtUtc { get; set; }
    public Guid DietaryConfirmedByUserId { get; set; }
    public string? ImageKey { get; set; }
    public int SortOrder { get; set; }
    public bool IsActive { get; set; }
    public DateTimeOffset? SoldOutAtUtc { get; set; }
    public DateTimeOffset? DeletedAtUtc { get; set; }
    /// <summary>Computed by the database, like that of a category.</summary>
    public string? NameKey { get; private set; }
    public long Version { get; set; }
    /// <summary>What is sold out, also of sizes and add-ons.</summary>
    public long AvailabilityVersion { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>A size, or without a name the single price of the dish.</summary>
internal sealed class FoodItemVariantRecord
{
    public Guid Id { get; set; }
    public Guid ItemId { get; set; }
    public string? Name { get; set; }
    /// <summary>Paise.</summary>
    public long PriceMinor { get; set; }
    public int SortOrder { get; set; }
    public DateTimeOffset? SoldOutAtUtc { get; set; }
    public DateTimeOffset? DeletedAtUtc { get; set; }
    /// <summary>Computed by the database: the dish, but only for its single price, of which there can be one.</summary>
    public Guid? SinglePriceKey { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

internal sealed class FoodAddOnGroupRecord
{
    public Guid Id { get; set; }
    public Guid ItemId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int MinChoices { get; set; }
    public int MaxChoices { get; set; }
    public int SortOrder { get; set; }
    public DateTimeOffset? DeletedAtUtc { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

internal sealed class FoodAddOnRecord
{
    public Guid Id { get; set; }
    public Guid GroupId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string DietaryMark { get; set; } = string.Empty;
    /// <summary>Paise.</summary>
    public long PriceMinor { get; set; }
    public int SortOrder { get; set; }
    public DateTimeOffset? SoldOutAtUtc { get; set; }
    public DateTimeOffset? DeletedAtUtc { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}
