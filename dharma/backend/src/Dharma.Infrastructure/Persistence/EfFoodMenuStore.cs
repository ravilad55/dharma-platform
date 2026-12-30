using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

/// <summary>The menu tables. No other class touches them, except <see cref="EfFoodMenuReader"/> through this one.</summary>
internal sealed class EfFoodMenuStore(DharmaDbContext dbContext) : IFoodMenuStore
{
    public async Task<FoodMenuHead?> FindMenuAsync(Guid outletId, CancellationToken cancellationToken) =>
        await dbContext.FoodMenus.AsNoTracking().SingleOrDefaultAsync(menu => menu.OutletId == outletId, cancellationToken) is { } row ? new FoodMenuHead(row.Status, row.Version) : null;

    public async Task<IReadOnlyList<FoodMenuCategory>> GetCategoriesAsync(Guid outletId, CancellationToken cancellationToken) =>
        await dbContext.FoodMenuCategories.AsNoTracking().Where(row => row.OutletId == outletId && row.DeletedAtUtc == null).OrderBy(row => row.SortOrder).ThenBy(row => row.Id)
            .Select(row => new FoodMenuCategory(row.Id, row.Name, row.Description, row.IsActive, row.SortOrder, row.Version)).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<FoodMenuItemHead>> GetItemHeadsAsync(Guid outletId, CancellationToken cancellationToken) =>
        await Items(outletId).OrderBy(row => row.SortOrder).ThenBy(row => row.Id)
            .Select(row => new FoodMenuItemHead(row.Id, row.CategoryId, row.Name, row.IsActive, row.SortOrder)).ToListAsync(cancellationToken);

    public async Task<FoodMenuItem?> FindItemAsync(Guid outletId, Guid itemId, CancellationToken cancellationToken) =>
        (await LoadAsync(Items(outletId).Where(row => row.Id == itemId), cancellationToken)).SingleOrDefault();

    public async Task<IReadOnlyList<FoodMenuItem>> FindItemsAsync(Guid outletId, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken) =>
        itemIds.Count == 0 ? [] : await LoadAsync(Items(outletId).Where(row => itemIds.Contains(row.Id)), cancellationToken);

    public async Task<FoodMenu?> GetMenuAsync(Guid outletId, CancellationToken cancellationToken)
    {
        if (await FindMenuAsync(outletId, cancellationToken) is not { } head) return null;
        var categories = await GetCategoriesAsync(outletId, cancellationToken);
        var place = categories.Select((category, index) => (category.Id, index)).ToDictionary(pair => pair.Id, pair => pair.index);
        var items = await LoadAsync(Items(outletId), cancellationToken);
        return new FoodMenu(outletId, head, categories, [.. items.OrderBy(item => place[item.Item.CategoryId]).ThenBy(item => item.SortOrder).ThenBy(item => item.Item.Id)]);
    }

    private IQueryable<FoodMenuItemRecord> Items(Guid outletId) => dbContext.FoodMenuItems.AsNoTracking().Where(row => row.OutletId == outletId && row.DeletedAtUtc == null);

    private async Task<List<FoodMenuItem>> LoadAsync(IQueryable<FoodMenuItemRecord> items, CancellationToken cancellationToken)
    {
        var rows = await items.ToListAsync(cancellationToken);
        if (rows.Count == 0) return [];
        var ids = items.Select(item => item.Id);
        var groupsOfItems = dbContext.FoodAddOnGroups.AsNoTracking().Where(row => ids.Contains(row.ItemId) && row.DeletedAtUtc == null);
        var groupIds = groupsOfItems.Select(group => group.Id);
        var variants = (await dbContext.FoodItemVariants.AsNoTracking().Where(row => ids.Contains(row.ItemId) && row.DeletedAtUtc == null)
            .OrderBy(row => row.SortOrder).ThenBy(row => row.Id).ToListAsync(cancellationToken)).ToLookup(row => row.ItemId);
        var groups = (await groupsOfItems.OrderBy(row => row.SortOrder).ThenBy(row => row.Id).ToListAsync(cancellationToken)).ToLookup(row => row.ItemId);
        var addOns = (await dbContext.FoodAddOns.AsNoTracking().Where(row => groupIds.Contains(row.GroupId) && row.DeletedAtUtc == null)
            .OrderBy(row => row.SortOrder).ThenBy(row => row.Id).ToListAsync(cancellationToken)).ToLookup(row => row.GroupId);
        return [.. rows.Select(row => new FoodMenuItem(MenuItem.Create(row.Id, row.CategoryId, row.Name, row.Description,
            VegetarianDeclaration.Restore(DietaryMark.Vegetarian, row.DietaryConfirmedByUserId, row.DietaryConfirmedAtUtc),
            [.. variants[row.Id].Select(variant => new MenuVariant(variant.Id, variant.Name, FoodMoney.FromMinorUnits(variant.PriceMinor), variant.SoldOutAtUtc))],
            [.. groups[row.Id].Select(group => new MenuAddOnGroup(group.Id, group.Name, group.MinChoices, group.MaxChoices,
                [.. addOns[group.Id].Select(addOn => new MenuAddOn(addOn.Id, addOn.Name, FoodMoney.FromMinorUnits(addOn.PriceMinor), addOn.SoldOutAtUtc))]))]) with
            {
                IsActive = row.IsActive, SoldOutAtUtc = row.SoldOutAtUtc, ImageKey = row.ImageKey
            }, row.SortOrder, row.Version, row.AvailabilityVersion))];
    }

    // ---- changes ----

    public void StageNewMenu(Guid outletId, FoodMenuHead head, DateTimeOffset now) =>
        dbContext.FoodMenus.Add(new FoodMenuRecord { OutletId = outletId, Status = head.Status, Version = head.Version, CreatedAtUtc = now, UpdatedAtUtc = now });

    public async Task StageMenuAsync(Guid outletId, FoodMenuHead head, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var record = await dbContext.FoodMenus.SingleAsync(row => row.OutletId == outletId, cancellationToken);
        (record.Status, record.Version, record.UpdatedAtUtc) = (head.Status, head.Version, now);
    }

    public void StageNewCategory(Guid outletId, FoodMenuCategory category, DateTimeOffset now) => dbContext.FoodMenuCategories.Add(new FoodMenuCategoryRecord
    {
        Id = category.Id, OutletId = outletId, Name = category.Name, Description = category.Description, IsActive = category.IsActive, SortOrder = category.SortOrder, Version = category.Version,
        CreatedAtUtc = now, UpdatedAtUtc = now
    });

    public async Task StageCategoryAsync(FoodMenuCategory category, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var record = await dbContext.FoodMenuCategories.SingleAsync(row => row.Id == category.Id, cancellationToken);
        (record.Name, record.Description, record.IsActive, record.Version, record.UpdatedAtUtc) = (category.Name, category.Description, category.IsActive, category.Version, now);
    }

    public async Task StageCategoryDeletionAsync(Guid categoryId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var record = await dbContext.FoodMenuCategories.SingleAsync(row => row.Id == categoryId, cancellationToken);
        (record.DeletedAtUtc, record.UpdatedAtUtc, record.Version) = (now, now, record.Version + 1);
    }

    public async Task StageCategoryOrderAsync(IReadOnlyList<Guid> categoryIds, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var records = await dbContext.FoodMenuCategories.Where(row => categoryIds.Contains(row.Id)).ToDictionaryAsync(row => row.Id, cancellationToken);
        for (var place = 0; place < categoryIds.Count; place++) records[categoryIds[place]].SortOrder = place;
    }

    public void StageNewItem(Guid outletId, FoodMenuItem item, DateTimeOffset now)
    {
        var record = new FoodMenuItemRecord
        {
            Id = item.Item.Id, OutletId = outletId, SoldOutAtUtc = item.Item.SoldOutAtUtc, AvailabilityVersion = item.AvailabilityVersion, CreatedAtUtc = now
        };
        Write(record, item, now);
        dbContext.FoodMenuItems.Add(record);
        WriteParts(item.Item, [], [], [], now);
    }

    public async Task StageItemAsync(FoodMenuItem item, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var (record, variants, groups, addOns) = await TrackAsync(item.Item.Id, cancellationToken);
        Write(record, item, now);
        WriteParts(item.Item, variants, groups, addOns, now);
    }

    public async Task StageAvailabilityAsync(FoodMenuItem item, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var (record, variants, groups, addOns) = await TrackAsync(item.Item.Id, cancellationToken);
        (record.SoldOutAtUtc, record.AvailabilityVersion, record.UpdatedAtUtc) = (item.Item.SoldOutAtUtc, item.AvailabilityVersion, now);
        foreach (var variant in item.Item.Variants)
        {
            var row = variants.Single(row => row.Id == variant.Id);
            if (row.SoldOutAtUtc is null != variant.SoldOutAtUtc is null) (row.SoldOutAtUtc, row.UpdatedAtUtc) = (variant.SoldOutAtUtc, now);
        }
        foreach (var addOn in item.Item.AddOnGroups.SelectMany(group => group.AddOns))
        {
            var row = addOns.Single(row => row.Id == addOn.Id);
            if (row.SoldOutAtUtc is null != addOn.SoldOutAtUtc is null) (row.SoldOutAtUtc, row.UpdatedAtUtc) = (addOn.SoldOutAtUtc, now);
        }
    }

    /// <summary>The mark on the dish is enough: its sizes and add-ons are reached only through it.</summary>
    public async Task StageItemDeletionAsync(Guid itemId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var record = await dbContext.FoodMenuItems.SingleAsync(row => row.Id == itemId, cancellationToken);
        (record.DeletedAtUtc, record.UpdatedAtUtc, record.Version) = (now, now, record.Version + 1);
    }

    public async Task StageItemOrderAsync(IReadOnlyList<Guid> itemIds, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var records = await dbContext.FoodMenuItems.Where(row => itemIds.Contains(row.Id)).ToDictionaryAsync(row => row.Id, cancellationToken);
        for (var place = 0; place < itemIds.Count; place++) records[itemIds[place]].SortOrder = place;
    }

    private async Task<(FoodMenuItemRecord Item, List<FoodItemVariantRecord> Variants, List<FoodAddOnGroupRecord> Groups, List<FoodAddOnRecord> AddOns)> TrackAsync(Guid itemId, CancellationToken cancellationToken)
    {
        var item = await dbContext.FoodMenuItems.SingleAsync(row => row.Id == itemId, cancellationToken);
        var variants = await dbContext.FoodItemVariants.Where(row => row.ItemId == itemId && row.DeletedAtUtc == null).ToListAsync(cancellationToken);
        var groups = await dbContext.FoodAddOnGroups.Where(row => row.ItemId == itemId && row.DeletedAtUtc == null).ToListAsync(cancellationToken);
        var groupIds = groups.Select(group => group.Id).ToList();
        var addOns = await dbContext.FoodAddOns.Where(row => groupIds.Contains(row.GroupId) && row.DeletedAtUtc == null).ToListAsync(cancellationToken);
        return (item, variants, groups, addOns);
    }

    /// <summary>Everything except what is sold out and the version of that.</summary>
    private static void Write(FoodMenuItemRecord record, FoodMenuItem details, DateTimeOffset now)
    {
        var item = details.Item;
        (record.CategoryId, record.Name, record.Description, record.IsActive, record.ImageKey) = (item.CategoryId, item.Name, item.Description, item.IsActive, item.ImageKey);
        (record.DietaryMark, record.DietaryConfirmedAtUtc, record.DietaryConfirmedByUserId) = (FoodCodes.Of(item.Declaration.Mark), item.Declaration.ConfirmedAtUtc, item.Declaration.ConfirmedByUserId);
        (record.SortOrder, record.Version, record.UpdatedAtUtc) = (details.SortOrder, details.Version, now);
    }

    private void WriteParts(MenuItem item, List<FoodItemVariantRecord> variants, List<FoodAddOnGroupRecord> groups, List<FoodAddOnRecord> addOns, DateTimeOffset now)
    {
        foreach (var row in variants.Where(row => item.Variants.All(variant => variant.Id != row.Id))) (row.DeletedAtUtc, row.UpdatedAtUtc) = (now, now);
        for (var place = 0; place < item.Variants.Count; place++)
        {
            var variant = item.Variants[place];
            var row = variants.SingleOrDefault(row => row.Id == variant.Id);
            if (row is null) dbContext.FoodItemVariants.Add(row = new FoodItemVariantRecord { Id = variant.Id, ItemId = item.Id, SoldOutAtUtc = variant.SoldOutAtUtc, CreatedAtUtc = now });
            (row.Name, row.PriceMinor, row.SortOrder, row.UpdatedAtUtc) = (variant.Name, variant.Price.MinorUnits, place, now);
        }

        foreach (var row in groups.Where(row => item.AddOnGroups.All(group => group.Id != row.Id))) (row.DeletedAtUtc, row.UpdatedAtUtc) = (now, now);
        var kept = item.AddOnGroups.SelectMany(group => group.AddOns).Select(addOn => addOn.Id).ToHashSet();
        foreach (var row in addOns.Where(row => !kept.Contains(row.Id))) (row.DeletedAtUtc, row.UpdatedAtUtc) = (now, now);
        for (var place = 0; place < item.AddOnGroups.Count; place++)
        {
            var group = item.AddOnGroups[place];
            var row = groups.SingleOrDefault(row => row.Id == group.Id);
            if (row is null) dbContext.FoodAddOnGroups.Add(row = new FoodAddOnGroupRecord { Id = group.Id, ItemId = item.Id, CreatedAtUtc = now });
            (row.Name, row.MinChoices, row.MaxChoices, row.SortOrder, row.UpdatedAtUtc) = (group.Name, group.MinChoices, group.MaxChoices, place, now);
            for (var addOnPlace = 0; addOnPlace < group.AddOns.Count; addOnPlace++)
            {
                var addOn = group.AddOns[addOnPlace];
                var addOnRow = addOns.SingleOrDefault(other => other.Id == addOn.Id);
                if (addOnRow is null)
                    dbContext.FoodAddOns.Add(addOnRow = new FoodAddOnRecord
                    {
                        Id = addOn.Id, GroupId = group.Id, DietaryMark = FoodCodes.Of(item.Declaration.Mark), SoldOutAtUtc = addOn.SoldOutAtUtc, CreatedAtUtc = now
                    });
                (addOnRow.Name, addOnRow.PriceMinor, addOnRow.SortOrder, addOnRow.UpdatedAtUtc) = (addOn.Name, addOn.Price.MinorUnits, addOnPlace, now);
            }
        }
    }
}
