namespace Dharma.Restaurant.Application;

/// <param name="Id">The dish.</param>
/// <param name="CategoryId">Its category.</param>
/// <param name="Name">For the comparison of names.</param>
/// <param name="IsActive">For the publication.</param>
/// <param name="SortOrder">Its place in the category.</param>
internal sealed record FoodMenuItemHead(Guid Id, Guid CategoryId, string Name, bool IsActive, int SortOrder);

/// <summary>
/// The menu tables, inside the transaction of <see cref="IFoodTransactions"/>. There is no lock of their own: every change of a menu holds the lock on its
/// outlet (<see cref="IFoodStore.LockOutletAsync"/>), so the changes of one menu run one after the other. Deleted records are never returned.
/// </summary>
internal interface IFoodMenuStore
{
    Task<FoodMenuHead?> FindMenuAsync(Guid outletId, CancellationToken cancellationToken);
    /// <summary>In their order.</summary>
    Task<IReadOnlyList<FoodMenuCategory>> GetCategoriesAsync(Guid outletId, CancellationToken cancellationToken);
    /// <summary>In their order.</summary>
    Task<IReadOnlyList<FoodMenuItemHead>> GetItemHeadsAsync(Guid outletId, CancellationToken cancellationToken);
    /// <summary>Null also for a dish of another outlet.</summary>
    Task<FoodMenuItem?> FindItemAsync(Guid outletId, Guid itemId, CancellationToken cancellationToken);
    /// <summary>Those of these dishes that this outlet has, in no order.</summary>
    Task<IReadOnlyList<FoodMenuItem>> FindItemsAsync(Guid outletId, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken);
    Task<FoodMenu?> GetMenuAsync(Guid outletId, CancellationToken cancellationToken);

    void StageNewMenu(Guid outletId, FoodMenuHead head, DateTimeOffset now);
    Task StageMenuAsync(Guid outletId, FoodMenuHead head, DateTimeOffset now, CancellationToken cancellationToken);
    void StageNewCategory(Guid outletId, FoodMenuCategory category, DateTimeOffset now);
    /// <summary>Everything except the place.</summary>
    Task StageCategoryAsync(FoodMenuCategory category, DateTimeOffset now, CancellationToken cancellationToken);
    Task StageCategoryDeletionAsync(Guid categoryId, DateTimeOffset now, CancellationToken cancellationToken);
    Task StageCategoryOrderAsync(IReadOnlyList<Guid> categoryIds, DateTimeOffset now, CancellationToken cancellationToken);
    void StageNewItem(Guid outletId, FoodMenuItem item, DateTimeOffset now);
    /// <summary>The dish with sizes and add-ons, but not what is sold out. Sizes, groups and add-ons that are missing in it are marked as deleted.</summary>
    Task StageItemAsync(FoodMenuItem item, DateTimeOffset now, CancellationToken cancellationToken);
    /// <summary>Only what is sold out, and its version.</summary>
    Task StageAvailabilityAsync(FoodMenuItem item, DateTimeOffset now, CancellationToken cancellationToken);
    Task StageItemDeletionAsync(Guid itemId, DateTimeOffset now, CancellationToken cancellationToken);
    Task StageItemOrderAsync(IReadOnlyList<Guid> itemIds, DateTimeOffset now, CancellationToken cancellationToken);
}

/// <summary>
/// Reads for display, without locks. A dish is spread over several tables, so all of it is read as of one moment: nobody sees a change half done.
/// </summary>
internal interface IFoodMenuReader
{
    Task<FoodMenu?> ReadMenuAsync(Guid outletId, CancellationToken cancellationToken);
    Task<FoodMenuItem?> ReadItemAsync(Guid outletId, Guid itemId, CancellationToken cancellationToken);
}
