using System.Collections.Immutable;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;

namespace Dharma.Admin.Api.Tests;

/// <summary>The menu tables. Like MySQL they refuse a category or dish of another outlet and a second record with the same name.</summary>
public sealed partial class InMemoryFood
{
    internal sealed record MenuTables
    {
        public ImmutableDictionary<Guid, FoodMenuHead> Heads { get; init; } = ImmutableDictionary<Guid, FoodMenuHead>.Empty;
        public ImmutableDictionary<Guid, (Guid Outlet, FoodMenuCategory Category, bool Deleted)> Categories { get; init; } = ImmutableDictionary<Guid, (Guid, FoodMenuCategory, bool)>.Empty;
        public ImmutableDictionary<Guid, (Guid Outlet, FoodMenuItem Item, bool Deleted)> Items { get; init; } = ImmutableDictionary<Guid, (Guid, FoodMenuItem, bool)>.Empty;
    }

    internal sealed partial class Session : IFoodMenuStore, IFoodMenuReader
    {
        private MenuTables ChangeMenus
        {
            get => Now.Menus;
            set
            {
                foreach (var outlet in value.Categories.Values.Where(row => !row.Deleted).GroupBy(row => row.Outlet))
                    Assert.Distinct(outlet.Select(row => row.Category.Name), StringComparer.OrdinalIgnoreCase); // the unique indexes
                foreach (var category in value.Items.Values.Where(row => !row.Deleted).GroupBy(row => row.Item.Item.CategoryId))
                    Assert.Distinct(category.Select(row => row.Item.Item.Name), StringComparer.OrdinalIgnoreCase);
                Assert.All(value.Categories.Values, row => Assert.Contains(row.Outlet, value.Heads)); // the foreign keys
                Assert.All(value.Items.Values, row => Assert.Equal(row.Outlet, value.Categories[row.Item.Item.CategoryId].Outlet));
                Change = Now with { Menus = value };
            }
        }

        public Task<FoodMenuHead?> FindMenuAsync(Guid outletId, CancellationToken cancellationToken) => Task.FromResult(Now.Menus.Heads.GetValueOrDefault(outletId));

        public Task<IReadOnlyList<FoodMenuCategory>> GetCategoriesAsync(Guid outletId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<FoodMenuCategory>>(
            [.. Now.Menus.Categories.Values.Where(row => row.Outlet == outletId && !row.Deleted).Select(row => row.Category).OrderBy(category => category.SortOrder).ThenBy(category => category.Id)]);

        private IEnumerable<FoodMenuItem> ItemsOf(Guid outletId) => Now.Menus.Items.Values.Where(row => row.Outlet == outletId && !row.Deleted).Select(row => row.Item).OrderBy(item => item.SortOrder).ThenBy(item => item.Item.Id);

        public Task<IReadOnlyList<FoodMenuItemHead>> GetItemHeadsAsync(Guid outletId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<FoodMenuItemHead>>(
            [.. ItemsOf(outletId).Select(item => new FoodMenuItemHead(item.Item.Id, item.Item.CategoryId, item.Item.Name, item.Item.IsActive, item.SortOrder))]);

        public Task<FoodMenuItem?> FindItemAsync(Guid outletId, Guid itemId, CancellationToken cancellationToken) => Task.FromResult(ItemsOf(outletId).SingleOrDefault(item => item.Item.Id == itemId));

        public Task<IReadOnlyList<FoodMenuItem>> FindItemsAsync(Guid outletId, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<FoodMenuItem>>([.. ItemsOf(outletId).Where(item => itemIds.Contains(item.Item.Id))]);

        public async Task<FoodMenu?> GetMenuAsync(Guid outletId, CancellationToken cancellationToken)
        {
            if (Now.Menus.Heads.GetValueOrDefault(outletId) is not { } head) return null;
            var categories = await GetCategoriesAsync(outletId, cancellationToken);
            return new FoodMenu(outletId, head, categories, [.. categories.SelectMany(category => ItemsOf(outletId).Where(item => item.Item.CategoryId == category.Id))]);
        }

        public Task<FoodMenu?> ReadMenuAsync(Guid outletId, CancellationToken cancellationToken) => GetMenuAsync(outletId, cancellationToken);
        public Task<FoodMenuItem?> ReadItemAsync(Guid outletId, Guid itemId, CancellationToken cancellationToken) => FindItemAsync(outletId, itemId, cancellationToken);

        public void StageNewMenu(Guid outletId, FoodMenuHead head, DateTimeOffset now) => ChangeMenus = ChangeMenus with { Heads = ChangeMenus.Heads.Add(outletId, head) };

        public Task StageMenuAsync(Guid outletId, FoodMenuHead head, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Assert.Equal(ChangeMenus.Heads[outletId].Version + 1, head.Version);
            ChangeMenus = ChangeMenus with { Heads = ChangeMenus.Heads.SetItem(outletId, head) };
            return Task.CompletedTask;
        }

        private void Set(Guid id, Func<FoodMenuCategory, FoodMenuCategory> change, bool deleted = false) =>
            ChangeMenus = ChangeMenus with { Categories = ChangeMenus.Categories.SetItem(id, (ChangeMenus.Categories[id].Outlet, change(ChangeMenus.Categories[id].Category), deleted)) };

        private void Set(Guid id, Func<FoodMenuItem, FoodMenuItem> change, bool deleted = false) =>
            ChangeMenus = ChangeMenus with { Items = ChangeMenus.Items.SetItem(id, (ChangeMenus.Items[id].Outlet, change(ChangeMenus.Items[id].Item), deleted)) };

        public void StageNewCategory(Guid outletId, FoodMenuCategory category, DateTimeOffset now) =>
            ChangeMenus = ChangeMenus with { Categories = ChangeMenus.Categories.Add(category.Id, (outletId, category, false)) };

        public Task StageCategoryAsync(FoodMenuCategory category, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Set(category.Id, stored => category with { SortOrder = stored.SortOrder });
            return Task.CompletedTask;
        }

        public Task StageCategoryDeletionAsync(Guid categoryId, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Set(categoryId, (FoodMenuCategory stored) => stored, deleted: true);
            return Task.CompletedTask;
        }

        public Task StageCategoryOrderAsync(IReadOnlyList<Guid> categoryIds, DateTimeOffset now, CancellationToken cancellationToken)
        {
            for (var place = 0; place < categoryIds.Count; place++) Set(categoryIds[place], (FoodMenuCategory stored) => stored with { SortOrder = place });
            return Task.CompletedTask;
        }

        public void StageNewItem(Guid outletId, FoodMenuItem item, DateTimeOffset now) => ChangeMenus = ChangeMenus with { Items = ChangeMenus.Items.Add(item.Item.Id, (outletId, item, false)) };

        public Task StageItemAsync(FoodMenuItem item, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Set(item.Item.Id, stored => item with { AvailabilityVersion = stored.AvailabilityVersion });
            return Task.CompletedTask;
        }

        public Task StageAvailabilityAsync(FoodMenuItem item, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Set(item.Item.Id, stored => item with { Version = stored.Version, SortOrder = stored.SortOrder });
            return Task.CompletedTask;
        }

        public Task StageItemDeletionAsync(Guid itemId, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Set(itemId, (FoodMenuItem stored) => stored, deleted: true);
            return Task.CompletedTask;
        }

        public Task StageItemOrderAsync(IReadOnlyList<Guid> itemIds, DateTimeOffset now, CancellationToken cancellationToken)
        {
            for (var place = 0; place < itemIds.Count; place++) Set(itemIds[place], (FoodMenuItem stored) => stored with { SortOrder = place });
            return Task.CompletedTask;
        }
    }
}
