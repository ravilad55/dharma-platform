using System.Globalization;
using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Restaurant.Application;

/// <summary>
/// The menu of an outlet (doc 30). What a member reaches and may do is decided here, with the memberships as they are at that moment. Administrators may
/// only look. Every refusal is a <see cref="FoodException"/>; an outlet that the caller does not reach is <c>404 outlet_not_found</c>, and a category or dish
/// of another outlet does not exist for this one.
/// </summary>
public interface IFoodMenuService
{
    /// <exception cref="FoodException"><c>outlet_not_found</c>, or <c>menu_not_found</c> if the outlet has none yet.</exception>
    Task<FoodMenu> GetAsync(FoodCaller caller, Guid outletId, CancellationToken cancellationToken = default);
    Task<FoodMenuItem> GetItemAsync(FoodCaller caller, Guid outletId, Guid itemId, CancellationToken cancellationToken = default);
    /// <summary>A WebP file. Null if the dish has no processed picture or its file is missing.</summary>
    /// <exception cref="FoodImageUnavailableException">There should be one, but it cannot be shown.</exception>
    Task<byte[]?> ReadImageAsync(FoodCaller caller, Guid outletId, Guid itemId, FoodImageSize size, CancellationToken cancellationToken = default);

    /// <summary>An empty draft.</summary>
    Task<FoodMenuHead> CreateAsync(FoodCaller caller, Guid outletId, CancellationToken cancellationToken = default);
    /// <summary>Into an outlet without a menu or with an empty one. The result is an independent draft in which everything is available.</summary>
    /// <param name="caller">Must be allowed to manage both menus.</param>
    /// <param name="outletId">Gets the copy.</param>
    /// <param name="sourceOutletId">Of the same business.</param>
    /// <param name="vegetarianConfirmed">The caller confirms the dishes for the new menu.</param>
    /// <param name="cancellationToken">Cancels until the commit starts.</param>
    Task<FoodMenuHead> CopyAsync(FoodCaller caller, Guid outletId, Guid sourceOutletId, bool vegetarianConfirmed, CancellationToken cancellationToken = default);
    Task<FoodMenuHead> PublishAsync(FoodCaller caller, Guid outletId, string? ifMatch, CancellationToken cancellationToken = default);
    Task<FoodMenuHead> UnpublishAsync(FoodCaller caller, Guid outletId, string? ifMatch, CancellationToken cancellationToken = default);
    /// <param name="caller">Owner or manager.</param>
    /// <param name="outletId">The outlet.</param>
    /// <param name="categoryIds">All categories in the new order.</param>
    /// <param name="ifMatch">Of the menu.</param>
    /// <param name="cancellationToken">Cancels until the commit starts.</param>
    Task<FoodMenuHead> OrderCategoriesAsync(FoodCaller caller, Guid outletId, IReadOnlyList<Guid> categoryIds, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>All dishes of the category in the new order.</summary>
    Task<FoodMenuHead> OrderItemsAsync(FoodCaller caller, Guid outletId, Guid categoryId, IReadOnlyList<Guid> itemIds, string? ifMatch, CancellationToken cancellationToken = default);

    /// <summary>At the end of the menu.</summary>
    Task<FoodMenuCategory> AddCategoryAsync(FoodCaller caller, Guid outletId, FoodMenuCategoryInput input, CancellationToken cancellationToken = default);
    Task<FoodMenuCategory> UpdateCategoryAsync(FoodCaller caller, Guid outletId, Guid categoryId, FoodMenuCategoryInput input, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>Only an empty one. The record is kept.</summary>
    Task<FoodMenuHead> DeleteCategoryAsync(FoodCaller caller, Guid outletId, Guid categoryId, string? ifMatch, CancellationToken cancellationToken = default);

    /// <summary>At the end of its category.</summary>
    Task<FoodMenuItem> AddItemAsync(FoodCaller caller, Guid outletId, FoodMenuItemInput input, CancellationToken cancellationToken = default);
    /// <summary>The whole dish except picture and what is sold out.</summary>
    Task<FoodMenuItem> UpdateItemAsync(FoodCaller caller, Guid outletId, Guid itemId, FoodMenuItemInput input, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>For good. The record is kept.</summary>
    Task<FoodMenuHead> DeleteItemAsync(FoodCaller caller, Guid outletId, Guid itemId, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>Also for kitchen staff.</summary>
    /// <param name="caller">Any member who reaches the outlet.</param>
    /// <param name="outletId">The outlet.</param>
    /// <param name="itemId">The dish.</param>
    /// <param name="part">The dish itself, a size or an add-on.</param>
    /// <param name="partId">Its id.</param>
    /// <param name="soldOut">False: available again.</param>
    /// <param name="ifMatch">Of the availability, not of the dish.</param>
    /// <param name="cancellationToken">Cancels until the commit starts.</param>
    Task<FoodMenuItem> SetAvailabilityAsync(FoodCaller caller, Guid outletId, Guid itemId, MenuPart part, Guid partId, bool soldOut, string? ifMatch, CancellationToken cancellationToken = default);

    Task<FoodMenuItem> SetImageAsync(FoodCaller caller, Guid outletId, Guid itemId, FoodImageUpload upload, string? ifMatch, CancellationToken cancellationToken = default);
    Task<FoodMenuItem> RemoveImageAsync(FoodCaller caller, Guid outletId, Guid itemId, string? ifMatch, CancellationToken cancellationToken = default);
}

internal sealed class FoodMenuService(
    IFoodTransactions transactions, IFoodStore outlets, IPartnerMembers members, IFoodMenuReader menus, IFoodImageProcessor processor, IFoodImageStorage images, TimeProvider clock) : IFoodMenuService
{
    private const int CategoryNameLength = 100;
    private const int ItemNameLength = 150;
    private const int CategoryDescriptionLength = 300;
    private const int DescriptionLength = 500;
    private const int VariantNameLength = 50;
    private const int PartNameLength = 100;

    // ---- reads ----

    public async Task<FoodMenu> GetAsync(FoodCaller caller, Guid outletId, CancellationToken cancellationToken = default)
    {
        await RequireViewAsync(caller, outletId, cancellationToken);
        return await menus.ReadMenuAsync(outletId, cancellationToken) ?? throw MenuNotFound();
    }

    public async Task<FoodMenuItem> GetItemAsync(FoodCaller caller, Guid outletId, Guid itemId, CancellationToken cancellationToken = default)
    {
        await RequireViewAsync(caller, outletId, cancellationToken);
        return await menus.ReadItemAsync(outletId, itemId, cancellationToken) ?? throw ItemNotFound();
    }

    public async Task<byte[]?> ReadImageAsync(FoodCaller caller, Guid outletId, Guid itemId, FoodImageSize size, CancellationToken cancellationToken = default) =>
        await images.ReadPictureAsync((await GetItemAsync(caller, outletId, itemId, cancellationToken)).Item.ImageKey, size, cancellationToken);

    private async Task RequireViewAsync(FoodCaller caller, Guid outletId, CancellationToken cancellationToken)
    {
        if (await FoodOutletService.FindAsync(outlets, members, clock, caller, outletId, FoodCapability.ViewMenu, cancellationToken) is null)
            throw new FoodException("outlet_not_found", 404, "The outlet was not found.", audited: false);
    }

    // ---- the menu ----

    public Task<FoodMenuHead> CreateAsync(FoodCaller caller, Guid outletId, CancellationToken cancellationToken = default) =>
        RunAsync(caller, outletId, "food.menu.create", FoodCommand.Menu, outletId, FoodCapability.ManageMenu, async (unit, outlet, now, ct) =>
        {
            if (await unit.Menus.FindMenuAsync(outletId, ct) is not null) throw new FoodException("menu_exists", 409, "The outlet has a menu already.");
            var head = new FoodMenuHead(MenuStatus.Draft, 1);
            unit.Menus.StageNewMenu(outletId, head, now);
            Record(unit, outlet, now, null, Values(head));
            return head;
        }, cancellationToken);

    public Task<FoodMenuHead> PublishAsync(FoodCaller caller, Guid outletId, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangeMenuAsync(caller, outletId, "food.menu.publish", ifMatch, async (unit, head, _, ct) =>
        {
            var active = (await unit.Menus.GetCategoriesAsync(outletId, ct)).Where(category => category.IsActive).Select(category => category.Id).ToHashSet();
            var hasDish = (await unit.Menus.GetItemHeadsAsync(outletId, ct)).Any(item => item.IsActive && active.Contains(item.CategoryId));
            return head with { Status = MenuRules.Publish(head.Status, hasDish) };
        }, cancellationToken);

    public Task<FoodMenuHead> UnpublishAsync(FoodCaller caller, Guid outletId, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangeMenuAsync(caller, outletId, "food.menu.unpublish", ifMatch, (_, head, _, _) => Task.FromResult(head with { Status = MenuRules.Unpublish(head.Status) }), cancellationToken);

    public Task<FoodMenuHead> OrderCategoriesAsync(FoodCaller caller, Guid outletId, IReadOnlyList<Guid> categoryIds, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangeMenuAsync(caller, outletId, "food.menu.order", ifMatch, async (unit, head, now, ct) =>
        {
            RequireSame(categoryIds, (await unit.Menus.GetCategoriesAsync(outletId, ct)).Select(category => category.Id));
            await unit.Menus.StageCategoryOrderAsync(categoryIds, now, ct);
            return head;
        }, cancellationToken);

    public Task<FoodMenuHead> OrderItemsAsync(FoodCaller caller, Guid outletId, Guid categoryId, IReadOnlyList<Guid> itemIds, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangeMenuAsync(caller, outletId, "food.menu.order", ifMatch, async (unit, head, now, ct) =>
        {
            Category(await unit.Menus.GetCategoriesAsync(outletId, ct), categoryId);
            RequireSame(itemIds, (await unit.Menus.GetItemHeadsAsync(outletId, ct)).Where(item => item.CategoryId == categoryId).Select(item => item.Id));
            await unit.Menus.StageItemOrderAsync(itemIds, now, ct);
            return head;
        }, cancellationToken);

    /// <summary>
    /// The pictures are copied before the transaction, which would otherwise hold its locks for as long as that takes. Inside it everything is read and
    /// checked again. Whatever goes wrong, the copied pictures are deleted.
    /// </summary>
    public async Task<FoodMenuHead> CopyAsync(FoodCaller caller, Guid outletId, Guid sourceOutletId, bool vegetarianConfirmed, CancellationToken cancellationToken = default)
    {
        if (sourceOutletId == Guid.Empty || sourceOutletId == outletId) throw FoodException.InvalidField("sourceOutletId");
        _ = VegetarianDeclaration.Confirm(vegetarianConfirmed, caller.Actor.UserId, clock.GetUtcNow());
        // Who may not copy is refused before any file is touched.
        await RunAsync(caller, [outletId, sourceOutletId], "food.menu.copy", FoodCommand.Menu, outletId, FoodCapability.ManageMenu, async (unit, _, _, ct) =>
        {
            await RequireCopyAsync(unit, outletId, sourceOutletId, ct);
            return true;
        }, cancellationToken);

        var copies = new Dictionary<string, string?>(StringComparer.Ordinal);
        try
        {
            foreach (var key in (await menus.ReadMenuAsync(sourceOutletId, cancellationToken))?.Items.Select(item => item.Item.ImageKey).OfType<string>() ?? [])
                copies[key] = await CopyImageAsync(key, cancellationToken);

            return await RunAsync(caller, [outletId, sourceOutletId], "food.menu.copy", FoodCommand.Menu, outletId, FoodCapability.ManageMenu, async (unit, locked, now, ct) =>
            {
                var (existing, source) = await RequireCopyAsync(unit, outletId, sourceOutletId, ct);
                var head = new FoodMenuHead(MenuStatus.Draft, (existing?.Version ?? 0) + 1);
                if (existing is null) unit.Menus.StageNewMenu(outletId, head, now);
                else await unit.Menus.StageMenuAsync(outletId, head, now, ct);
                var declaration = VegetarianDeclaration.Confirm(vegetarianConfirmed, caller.Actor.UserId, now);
                foreach (var (category, place) in source.Categories.Select((category, place) => (category, place)))
                {
                    var copy = category with { Id = Guid.NewGuid(), SortOrder = place, Version = 1 };
                    unit.Menus.StageNewCategory(outletId, copy, now);
                    foreach (var (item, itemPlace) in source.Items.Where(item => item.Item.CategoryId == category.Id).Select((item, itemPlace) => (item, itemPlace)))
                    {
                        // A picture that was added or replaced after the files were copied.
                        var image = item.Item.ImageKey is not { } key ? null
                            : copies.TryGetValue(key, out var file) ? file : throw new FoodException("menu_changed", 409, "The menu was changed while it was being copied. Nothing was copied. Try again.");
                        unit.Menus.StageNewItem(outletId, new FoodMenuItem(item.Item.CopyTo(copy.Id, declaration) with { ImageKey = image }, itemPlace, 1, 1), now);
                    }
                }
                Record(unit, locked[0], now, existing is null ? null : Values(existing), new Dictionary<string, string?>(Values(head))
                {
                    ["copiedFromOutletId"] = sourceOutletId.ToString(), ["categories"] = Text(source.Categories.Count), ["items"] = Text(source.Items.Count)
                });
                return head;
            }, cancellationToken);
        }
        catch (Exception exception) when (!IsUnknown(exception))
        {
            foreach (var copy in copies.Values.OfType<string>()) await images.DeletePictureAsync(copy);
            throw;
        }
    }

    private static async Task<(FoodMenuHead? Existing, FoodMenu Source)> RequireCopyAsync(FoodUnit unit, Guid outletId, Guid sourceOutletId, CancellationToken cancellationToken)
    {
        var existing = await unit.Menus.FindMenuAsync(outletId, cancellationToken);
        // Dishes always have a category, so no category means no dish.
        if (existing is not null && (await unit.Menus.GetCategoriesAsync(outletId, cancellationToken)).Count > 0)
            throw new FoodRuleException(MenuRules.NotEmpty, "This outlet has a menu with content. It is never overwritten.");
        var source = await unit.Menus.GetMenuAsync(sourceOutletId, cancellationToken);
        return source is { Categories.Count: > 0 } ? (existing, source) : throw new FoodException("menu_source_empty", 409, "The chosen outlet has no menu to copy.");
    }

    /// <summary>Null if a file is missing or was never processed: then the dish is copied without a picture, as it is shown in the source.</summary>
    private async Task<string?> CopyImageAsync(string key, CancellationToken cancellationToken)
    {
        RequireStorage();
        try { return await images.CopyPictureAsync(key, cancellationToken); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FoodImageUnavailableException) { throw StorageUnavailable(); }
    }

    // ---- categories ----

    public Task<FoodMenuCategory> AddCategoryAsync(FoodCaller caller, Guid outletId, FoodMenuCategoryInput input, CancellationToken cancellationToken = default)
    {
        var clean = Clean(input);
        var id = Guid.NewGuid();
        return RunAsync(caller, outletId, "food.menu.category_create", FoodCommand.MenuCategory, id, FoodCapability.ManageMenu, async (unit, outlet, now, ct) =>
        {
            var head = await MenuAsync(unit, outletId, ct);
            var present = await unit.Menus.GetCategoriesAsync(outletId, ct);
            MenuRules.RequireRoom(present.Count, MenuLimits.Categories, "categories");
            RequireFreeName(present.Select(category => category.Name), clean.Name, "category");
            var category = new FoodMenuCategory(id, clean.Name, clean.Description, clean.IsActive, present.Count == 0 ? 0 : present[^1].SortOrder + 1, 1);
            unit.Menus.StageNewCategory(outletId, category, now);
            await unit.Menus.StageMenuAsync(outletId, head with { Version = head.Version + 1 }, now, ct);
            Record(unit, outlet, now, null, Values(category));
            return category;
        }, cancellationToken);
    }

    public Task<FoodMenuCategory> UpdateCategoryAsync(FoodCaller caller, Guid outletId, Guid categoryId, FoodMenuCategoryInput input, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var expected = FoodETag.Require(ifMatch, 'c');
        var clean = Clean(input);
        return RunAsync(caller, outletId, "food.menu.category_update", FoodCommand.MenuCategory, categoryId, FoodCapability.ManageMenu, async (unit, outlet, now, ct) =>
        {
            var present = await unit.Menus.GetCategoriesAsync(outletId, ct);
            var current = Category(present, categoryId);
            FoodETag.RequireCurrent(expected, current.Version);
            RequireFreeName(present.Where(category => category.Id != categoryId).Select(category => category.Name), clean.Name, "category");
            var changed = current with { Name = clean.Name, Description = clean.Description, IsActive = clean.IsActive, Version = current.Version + 1 };
            await unit.Menus.StageCategoryAsync(changed, now, ct);
            Record(unit, outlet, now, Values(current), Values(changed));
            return changed;
        }, cancellationToken);
    }

    public Task<FoodMenuHead> DeleteCategoryAsync(FoodCaller caller, Guid outletId, Guid categoryId, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var expected = FoodETag.Require(ifMatch, 'c');
        return RunAsync(caller, outletId, "food.menu.category_delete", FoodCommand.MenuCategory, categoryId, FoodCapability.ManageMenu, async (unit, outlet, now, ct) =>
        {
            var current = Category(await unit.Menus.GetCategoriesAsync(outletId, ct), categoryId);
            FoodETag.RequireCurrent(expected, current.Version);
            if ((await unit.Menus.GetItemHeadsAsync(outletId, ct)).Any(item => item.CategoryId == categoryId))
                throw new FoodRuleException(MenuRules.CategoryNotEmpty, "The category still has dishes. Move or delete them first.");
            await unit.Menus.StageCategoryDeletionAsync(categoryId, now, ct);
            Record(unit, outlet, now, Values(current), Deleted);
            return await NextAsync(unit, outletId, now, ct);
        }, cancellationToken);
    }

    // ---- dishes ----

    public Task<FoodMenuItem> AddItemAsync(FoodCaller caller, Guid outletId, FoodMenuItemInput input, CancellationToken cancellationToken = default)
    {
        var clean = Clean(input);
        // Before any lock; the time that is stored is taken after it.
        _ = Build(Guid.NewGuid(), clean, null, caller, clock.GetUtcNow());
        var id = Guid.NewGuid();
        return RunAsync(caller, outletId, "food.menu.item_create", FoodCommand.MenuItem, id, FoodCapability.ManageMenu, async (unit, outlet, now, ct) =>
        {
            RequireCategory(await unit.Menus.GetCategoriesAsync(outletId, ct), clean.CategoryId);
            var present = await unit.Menus.GetItemHeadsAsync(outletId, ct);
            MenuRules.RequireRoom(present.Count, MenuLimits.Items, "dishes");
            RequireFreeName(NamesIn(present, clean.CategoryId, except: null), clean.Name, "dish");
            var item = new FoodMenuItem(Build(id, clean, null, caller, now), LastPlace(present, clean.CategoryId), 1, 1);
            unit.Menus.StageNewItem(outletId, item, now);
            Record(unit, outlet, now, null, Values(item));
            await NextAsync(unit, outletId, now, ct);
            return item;
        }, cancellationToken);
    }

    public Task<FoodMenuItem> UpdateItemAsync(FoodCaller caller, Guid outletId, Guid itemId, FoodMenuItemInput input, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var clean = Clean(input);
        _ = Build(itemId, clean, null, caller, clock.GetUtcNow(), checkIds: false);
        return ChangeItemAsync(caller, outletId, itemId, "food.menu.item_update", ifMatch, async (unit, current, now, ct) =>
        {
            RequireCategory(await unit.Menus.GetCategoriesAsync(outletId, ct), clean.CategoryId);
            var present = await unit.Menus.GetItemHeadsAsync(outletId, ct);
            RequireFreeName(NamesIn(present, clean.CategoryId, except: itemId), clean.Name, "dish");
            var changed = current with { Item = Build(itemId, clean, current.Item, caller, now) };
            if (clean.CategoryId == current.Item.CategoryId) return changed;
            await NextAsync(unit, outletId, now, ct);
            return changed with { SortOrder = LastPlace(present, clean.CategoryId) };
        }, cancellationToken);
    }

    public Task<FoodMenuHead> DeleteItemAsync(FoodCaller caller, Guid outletId, Guid itemId, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var expected = FoodETag.Require(ifMatch, 'i');
        return RunAsync(caller, outletId, "food.menu.item_delete", FoodCommand.MenuItem, itemId, FoodCapability.ManageMenu, async (unit, outlet, now, ct) =>
        {
            var current = await unit.Menus.FindItemAsync(outletId, itemId, ct) ?? throw ItemNotFound();
            FoodETag.RequireCurrent(expected, current.Version);
            await unit.Menus.StageItemDeletionAsync(itemId, now, ct);
            Record(unit, outlet, now, Values(current), Deleted);
            return await NextAsync(unit, outletId, now, ct);
        }, cancellationToken);
    }

    public Task<FoodMenuItem> SetAvailabilityAsync(FoodCaller caller, Guid outletId, Guid itemId, MenuPart part, Guid partId, bool soldOut, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var expected = FoodETag.Require(ifMatch, 's');
        return RunAsync(caller, outletId, soldOut ? "food.menu.sold_out" : "food.menu.available", FoodCommand.MenuItem, itemId, FoodCapability.ManageAvailability, async (unit, outlet, now, ct) =>
        {
            var current = await unit.Menus.FindItemAsync(outletId, itemId, ct) ?? throw ItemNotFound();
            FoodETag.RequireCurrent(expected, current.AvailabilityVersion);
            var changed = current with
            {
                Item = current.Item.WithAvailability(part, partId, soldOut, now) ?? throw new FoodException("menu_part_not_found", 404, "The dish has no such size or add-on.", audited: false),
                AvailabilityVersion = current.AvailabilityVersion + 1
            };
            await unit.Menus.StageAvailabilityAsync(changed, now, ct);
            var what = new Dictionary<string, string?> { ["dish"] = current.Item.Name, ["part"] = FoodCodes.Of(part), ["partId"] = partId.ToString(), ["partName"] = NameOf(current.Item, part, partId) };
            Record(unit, outlet, now, null, new Dictionary<string, string?>(what) { ["soldOut"] = soldOut ? "true" : "false" });
            return changed;
        }, cancellationToken);
    }

    // ---- pictures ----

    /// <summary>
    /// The upload is processed in memory; then come the new files, then the change, then the old files are deleted. A dish therefore never points to anything
    /// that was not processed. A crash in between can leave files that no dish uses, but never a dish whose picture was deleted.
    /// </summary>
    public async Task<FoodMenuItem> SetImageAsync(FoodCaller caller, Guid outletId, Guid itemId, FoodImageUpload upload, string? ifMatch, CancellationToken cancellationToken = default)
    {
        const string action = "food.menu.image_set";
        var expected = FoodETag.Require(ifMatch, 'i');
        // Who may not, or not any more, is refused before a file is read or stored.
        await RunAsync(caller, outletId, action, FoodCommand.MenuItem, itemId, FoodCapability.ManageMenu, async (unit, _, _, ct) =>
        {
            FoodETag.RequireCurrent(expected, (await unit.Menus.FindItemAsync(outletId, itemId, ct) ?? throw ItemNotFound()).Version);
            return true;
        }, cancellationToken);
        // Without a storage nothing from outside is decoded at all.
        RequireStorage();
        var image = await processor.ProcessAsync(upload, cancellationToken);
        var key = FoodImageKeys.New(itemId);
        string? replaced = null;
        FoodMenuItem result;
        try
        {
            try { await images.SaveAsync(key, image, cancellationToken); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { throw StorageUnavailable(); }
            result = await ChangeItemAsync(caller, outletId, itemId, action, ifMatch, (_, current, _, _) =>
            {
                replaced = current.Item.ImageKey;
                return Task.FromResult(current with { Item = current.Item with { ImageKey = key } });
            }, cancellationToken);
        }
        catch (Exception exception) when (!IsUnknown(exception))
        {
            await images.DeletePictureAsync(key);
            throw;
        }
        await images.DeletePictureAsync(replaced);
        return result;
    }

    public async Task<FoodMenuItem> RemoveImageAsync(FoodCaller caller, Guid outletId, Guid itemId, string? ifMatch, CancellationToken cancellationToken = default)
    {
        string? removed = null;
        var result = await ChangeItemAsync(caller, outletId, itemId, "food.menu.image_remove", ifMatch, (_, current, _, _) =>
        {
            removed = current.Item.ImageKey ?? throw new FoodException("image_not_found", 404, "The dish has no picture.", audited: false);
            return Task.FromResult(current with { Item = current.Item with { ImageKey = null } });
        }, cancellationToken);
        await images.DeletePictureAsync(removed);
        return result;
    }

    private void RequireStorage()
    {
        if (!images.IsAvailable) throw StorageUnavailable();
    }

    private static FoodException StorageUnavailable() => new("image_storage_unavailable", 503, "Pictures cannot be stored right now. Everything else about the menu can be changed.", audited: false);

    /// <summary>Whether the change may have been saved although it failed. Then no file may be deleted, because a dish may use it.</summary>
    private static bool IsUnknown(Exception exception) => exception is FoodException { Code: "food_outcome_unknown" };

    // ---- commands ----

    private Task<T> RunAsync<T>(FoodCaller caller, Guid outletId, string action, string targetType, Guid targetId, FoodCapability capability,
        Func<FoodUnit, FoodOutletDetails, DateTimeOffset, CancellationToken, Task<T>> work, CancellationToken cancellationToken) =>
        RunAsync(caller, [outletId], action, targetType, targetId, capability, (unit, locked, now, ct) => work(unit, locked[0], now, ct), cancellationToken);

    /// <summary>Rights and outlets are checked and locked before anything about the menu is said.</summary>
    private async Task<T> RunAsync<T>(FoodCaller caller, Guid[] outletIds, string action, string targetType, Guid targetId, FoodCapability capability,
        Func<FoodUnit, IReadOnlyList<FoodOutletDetails>, DateTimeOffset, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        try
        {
            return await transactions.RunAsync(new FoodCommand(caller.Actor, action, targetType, targetId), async (unit, ct) =>
            {
                if (caller.IsAdministrator) throw new FoodException("permission_denied", 403, "Administrators can only look at a menu.");
                var (locked, now) = await FoodOutletService.LockAsync(unit, caller, outletIds, capability, ct);
                return await work(unit, locked, now, ct);
            }, cancellationToken);
        }
        // The names are compared before; this is for spellings that only the database takes for the same.
        catch (DuplicateKeyException) { throw NameTaken("entry"); }
    }

    private Task<FoodMenuHead> ChangeMenuAsync(FoodCaller caller, Guid outletId, string action, string? ifMatch,
        Func<FoodUnit, FoodMenuHead, DateTimeOffset, CancellationToken, Task<FoodMenuHead>> change, CancellationToken cancellationToken)
    {
        var expected = FoodETag.Require(ifMatch, 'n');
        return RunAsync(caller, outletId, action, FoodCommand.Menu, outletId, FoodCapability.ManageMenu, async (unit, outlet, now, ct) =>
        {
            var current = await MenuAsync(unit, outletId, ct);
            FoodETag.RequireCurrent(expected, current.Version);
            var changed = await change(unit, current, now, ct) with { Version = current.Version + 1 };
            await unit.Menus.StageMenuAsync(outletId, changed, now, ct);
            Record(unit, outlet, now, Values(current), Values(changed));
            return changed;
        }, cancellationToken);
    }

    private Task<FoodMenuItem> ChangeItemAsync(FoodCaller caller, Guid outletId, Guid itemId, string action, string? ifMatch,
        Func<FoodUnit, FoodMenuItem, DateTimeOffset, CancellationToken, Task<FoodMenuItem>> change, CancellationToken cancellationToken)
    {
        var expected = FoodETag.Require(ifMatch, 'i');
        return RunAsync(caller, outletId, action, FoodCommand.MenuItem, itemId, FoodCapability.ManageMenu, async (unit, outlet, now, ct) =>
        {
            var current = await unit.Menus.FindItemAsync(outletId, itemId, ct) ?? throw ItemNotFound();
            FoodETag.RequireCurrent(expected, current.Version);
            var changed = await change(unit, current, now, ct) with { Version = current.Version + 1 };
            await unit.Menus.StageItemAsync(changed, now, ct);
            Record(unit, outlet, now, Values(current), Values(changed));
            return changed;
        }, cancellationToken);
    }

    private static async Task<FoodMenuHead> MenuAsync(FoodUnit unit, Guid outletId, CancellationToken cancellationToken) =>
        await unit.Menus.FindMenuAsync(outletId, cancellationToken) ?? throw MenuNotFound();

    /// <summary>The set of categories or dishes, or where one belongs, has changed.</summary>
    private static async Task<FoodMenuHead> NextAsync(FoodUnit unit, Guid outletId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var current = await MenuAsync(unit, outletId, cancellationToken);
        var next = current with { Version = current.Version + 1 };
        await unit.Menus.StageMenuAsync(outletId, next, now, cancellationToken);
        return next;
    }

    // ---- input ----

    private static FoodMenuCategoryInput Clean(FoodMenuCategoryInput input) => input with
    {
        Name = FoodInput.Text(input.Name, "name", CategoryNameLength), Description = FoodInput.OptionalText(input.Description, "description", CategoryDescriptionLength)
    };

    private static FoodMenuItemInput Clean(FoodMenuItemInput input) => input with
    {
        CategoryId = input.CategoryId != Guid.Empty ? input.CategoryId : throw FoodException.InvalidField("categoryId"),
        Name = FoodInput.Text(input.Name, "name", ItemNameLength),
        Description = FoodInput.OptionalText(input.Description, "description", DescriptionLength),
        Variants = [.. input.Variants.Select((variant, index) => variant with { Name = FoodInput.Text(variant.Name, $"variants[{index}].name", VariantNameLength) })],
        AddOnGroups = [.. input.AddOnGroups.Select((group, index) => group with
        {
            Name = FoodInput.Text(group.Name, $"addOnGroups[{index}].name", PartNameLength),
            AddOns = [.. group.AddOns.Select((addOn, place) => addOn with { Name = FoodInput.Text(addOn.Name, $"addOnGroups[{index}].addOns[{place}].name", PartNameLength) })]
        })]
    };

    /// <summary>
    /// The dish as it will be stored. Sizes and add-ons that existed before keep their identity and whether they are sold out. An id that the stored dish does
    /// not have is refused, so nothing of another dish can be taken over.
    /// </summary>
    private static MenuItem Build(Guid id, FoodMenuItemInput input, MenuItem? stored, FoodCaller caller, DateTimeOffset now, bool checkIds = true)
    {
        var declaration = VegetarianDeclaration.Confirm(input.VegetarianConfirmed, caller.Actor.UserId, now);
        if (input.PriceMinor is null == (input.Variants.Count == 0))
            throw new FoodRuleException(MenuRules.InvalidVariants, "A dish has either one price or sizes with a price each.");
        var used = new HashSet<Guid>();
        Guid Identity(Guid? wanted, IEnumerable<Guid> known, string field)
        {
            if (wanted is not { } value) return Guid.NewGuid();
            return used.Add(value) && (!checkIds || known.Contains(value)) ? value : throw FoodException.InvalidField(field);
        }
        MenuVariant[] variants;
        if (input.PriceMinor is { } price)
        {
            var single = stored is { HasSizes: false } ? stored.Variants[0] : null;
            variants = [new MenuVariant(single?.Id ?? Guid.NewGuid(), null, MenuRules.DishPrice(price), single?.SoldOutAtUtc)];
        }
        else
        {
            var known = stored is { HasSizes: true } ? stored.Variants.ToDictionary(variant => variant.Id) : [];
            variants = [.. input.Variants.Select((variant, index) =>
            {
                var identity = Identity(variant.Id, known.Keys, $"variants[{index}].id");
                return new MenuVariant(identity, variant.Name, MenuRules.DishPrice(variant.PriceMinor), known.GetValueOrDefault(identity)?.SoldOutAtUtc);
            })];
        }
        var knownGroups = stored?.AddOnGroups.ToDictionary(group => group.Id) ?? [];
        MenuAddOnGroup[] groups = [.. input.AddOnGroups.Select((group, index) =>
        {
            var identity = Identity(group.Id, knownGroups.Keys, $"addOnGroups[{index}].id");
            // Of this group only: an add-on does not move between groups.
            var known = knownGroups.GetValueOrDefault(identity)?.AddOns.ToDictionary(addOn => addOn.Id) ?? [];
            return new MenuAddOnGroup(identity, group.Name, group.MinChoices, group.MaxChoices, [.. group.AddOns.Select((addOn, place) =>
            {
                var addOnId = Identity(addOn.Id, known.Keys, $"addOnGroups[{index}].addOns[{place}].id");
                return new MenuAddOn(addOnId, addOn.Name, MenuRules.AddOnPrice(addOn.PriceMinor), known.GetValueOrDefault(addOnId)?.SoldOutAtUtc);
            })]);
        })];
        return MenuItem.Create(id, input.CategoryId, input.Name, input.Description, declaration, variants, groups) with
        {
            IsActive = input.IsActive, SoldOutAtUtc = stored?.SoldOutAtUtc, ImageKey = stored?.ImageKey
        };
    }

    private static FoodMenuCategory Category(IReadOnlyList<FoodMenuCategory> categories, Guid id) =>
        categories.SingleOrDefault(category => category.Id == id) ?? throw new FoodException("menu_category_not_found", 404, "The category was not found.", audited: false);

    /// <summary>The category that a body names, as opposed to one in the address. That of another outlet is as unknown as one that never existed.</summary>
    private static void RequireCategory(IReadOnlyList<FoodMenuCategory> categories, Guid id)
    {
        if (categories.All(category => category.Id != id)) throw FoodException.InvalidField("categoryId");
    }

    private static void RequireSame(IReadOnlyList<Guid> wanted, IEnumerable<Guid> present)
    {
        var all = present.ToHashSet();
        if (wanted.Count != all.Count || !all.SetEquals(wanted)) throw FoodException.InvalidField("ids");
    }

    private static void RequireFreeName(IEnumerable<string> present, string name, string what)
    {
        if (present.Any(other => MenuRules.SameName(other, name))) throw NameTaken(what);
    }

    private static IEnumerable<string> NamesIn(IReadOnlyList<FoodMenuItemHead> items, Guid categoryId, Guid? except) =>
        items.Where(item => item.CategoryId == categoryId && item.Id != except).Select(item => item.Name);

    private static int LastPlace(IReadOnlyList<FoodMenuItemHead> items, Guid categoryId) =>
        items.Where(item => item.CategoryId == categoryId).Select(item => item.SortOrder + 1).DefaultIfEmpty(0).Max();

    private static FoodException NameTaken(string what) => new(MenuRules.NameTaken, 409, $"There is another {what} with this name.", field: "name");
    private static FoodException MenuNotFound() => new("menu_not_found", 404, "The outlet has no menu yet.", audited: false);
    private static FoodException ItemNotFound() => new("menu_item_not_found", 404, "The dish was not found.", audited: false);

    // ---- audit ----

    private static readonly Dictionary<string, string?> Deleted = new() { ["deleted"] = "true" };

    private static void Record(FoodUnit unit, FoodOutletDetails outlet, DateTimeOffset now, IReadOnlyDictionary<string, string?>? before, IReadOnlyDictionary<string, string?> after) =>
        unit.Record(outlet.BusinessId, now, before, new Dictionary<string, string?>(after) { ["outletId"] = outlet.Id.ToString() });

    private static Dictionary<string, string?> Values(FoodMenuHead head) => new() { ["status"] = FoodCodes.Of(head.Status) };

    private static Dictionary<string, string?> Values(FoodMenuCategory category) => new()
    {
        ["name"] = category.Name, ["description"] = category.Description, ["active"] = category.IsActive ? "true" : "false"
    };

    /// <summary>With every price. The declaration is part of it: who saved the dish is the actor of the record.</summary>
    private static Dictionary<string, string?> Values(FoodMenuItem details)
    {
        var item = details.Item;
        return new Dictionary<string, string?>
        {
            ["categoryId"] = item.CategoryId.ToString(), ["name"] = item.Name, ["description"] = item.Description, ["active"] = item.IsActive ? "true" : "false",
            ["prices"] = string.Join("; ", item.Variants.Select(variant => variant.Name is null ? Text(variant.Price.MinorUnits) : $"{variant.Name}: {Text(variant.Price.MinorUnits)}")),
            ["addOns"] = item.AddOnGroups.Count == 0 ? null : string.Join("; ", item.AddOnGroups.Select(group =>
                $"{group.Name} ({Text(group.MinChoices)}-{Text(group.MaxChoices)}): {string.Join(", ", group.AddOns.Select(addOn => $"{addOn.Name} {Text(addOn.Price.MinorUnits)}"))}")),
            ["dietaryMark"] = FoodCodes.Of(item.Declaration.Mark), ["vegetarianConfirmedAt"] = item.Declaration.ConfirmedAtUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            ["image"] = item.ImageKey is null ? "none" : "set"
        };
    }

    private static string? NameOf(MenuItem item, MenuPart part, Guid id) => part switch
    {
        MenuPart.Variant => item.Variants.Single(variant => variant.Id == id).Name,
        MenuPart.AddOn => item.AddOnGroups.SelectMany(group => group.AddOns).Single(addOn => addOn.Id == id).Name,
        _ => item.Name
    };

    private static string Text(long number) => number.ToString(CultureInfo.InvariantCulture);
}
