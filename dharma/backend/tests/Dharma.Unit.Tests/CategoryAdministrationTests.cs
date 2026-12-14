using Dharma.Identity.Infrastructure;
using Dharma.Infrastructure.Auditing;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Dharma.Tests.Catalog;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dharma.Unit.Tests;

public sealed class CategoryAdministrationTests
{
    private static readonly AuditActor Admin = new(Guid.NewGuid(), Guid.NewGuid(), "corr-category");
    private readonly InMemoryCatalogAdminStore store = new();
    private readonly InMemoryAdminAuditTrail audit = new();
    private readonly CategoryAdministrationService service;

    public CategoryAdministrationTests()
    {
        service = new CategoryAdministrationService(store, Operation(audit));
    }

    internal static AuditedCatalogOperation Operation(IAdminAuditTrail trail) =>
        new(trail, new NoOpTransactionBoundary(), TimeProvider.System, NullLogger<AuditedCatalogOperation>.Instance);

    [Fact]
    public async Task Create_TrimsInput_IsActiveByDefault_AndIsAudited()
    {
        var created = await service.CreateAsync(Admin, new CategoryInput("  Diyas ", "  Clay lamps ", 3));

        Assert.Equal(("Diyas", "Clay lamps", 3, true), (created.Name, created.Description, created.SortOrder, created.IsActive));
        Assert.Equal(EntityVersion.Of(created.UpdatedAtUtc), created.Version);
        var record = Assert.Single(audit.Entries);
        Assert.Equal((CategoryAdministrationService.CreateAction, "product_category", created.Id.ToString(), AdminAuditOutcome.Succeeded),
            (record.Action, record.TargetType, record.TargetId, record.Outcome));
        Assert.Null(record.Before);
        Assert.Equal("Diyas", record.After!["name"]);
    }

    [Theory]
    [InlineData(null, 0, "name")]
    [InlineData("   ", 0, "name")]
    [InlineData("x", -1, "sortOrder")]
    [InlineData("x", 10000, "sortOrder")]
    public async Task Create_RejectsInvalidFields_WithFieldErrors_AndNoAudit(string? name, int sortOrder, string field)
    {
        var exception = await Assert.ThrowsAsync<CatalogAdminException>(() => service.CreateAsync(Admin, new CategoryInput(name, null, sortOrder)));

        Assert.Equal(("category_invalid", 400), (exception.Code, exception.Status));
        Assert.Contains(field, exception.Errors!.Keys);
        Assert.Empty(audit.Entries);
    }

    [Fact]
    public async Task Create_RejectsTooLongNameAndDescription()
    {
        var exception = await Assert.ThrowsAsync<CatalogAdminException>(() =>
            service.CreateAsync(Admin, new CategoryInput(new string('n', 101), new string('d', 501), 0)));
        Assert.Equal(["description", "name"], exception.Errors!.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task DuplicateName_IgnoringCase_IsAConflict_AndADeniedRecord()
    {
        store.AddCategory("Incense");

        var exception = await Assert.ThrowsAsync<CatalogAdminException>(() => service.CreateAsync(Admin, new CategoryInput("INCENSE", null, 0)));

        Assert.Equal(("category_name_taken", 409), (exception.Code, exception.Status));
        Assert.Contains("name", exception.Errors!.Keys);
        var record = Assert.Single(audit.Entries);
        Assert.Equal((AdminAuditOutcome.Denied, "category_name_taken"), (record.Outcome, record.Reason));
    }

    [Fact]
    public async Task Update_NeedsTheCurrentVersion_AndMovesItForward()
    {
        var category = CategoryAdministrationService.ToDto(store.AddCategory("Flowers"));

        var missing = await Assert.ThrowsAsync<CatalogAdminException>(() => service.UpdateAsync(Admin, category.Id, new CategoryInput("Fresh flowers", null, 1), null));
        Assert.Equal(428, missing.Status);

        var updated = await service.UpdateAsync(Admin, category.Id, new CategoryInput("Fresh flowers", null, 1), $"\"{category.Version}\"");
        Assert.Equal("Fresh flowers", updated.Name);
        Assert.True(updated.UpdatedAtUtc > category.UpdatedAtUtc);
        Assert.NotEqual(category.Version, updated.Version);

        // The earlier version is now stale: refused, audited, nothing changed.
        var stale = await Assert.ThrowsAsync<CatalogAdminException>(() => service.UpdateAsync(Admin, category.Id, new CategoryInput("Garlands", null, 1), category.Version));
        Assert.Equal(("version_mismatch", 412), (stale.Code, stale.Status));
        Assert.Equal("Fresh flowers", store.Category(category.Id)!.Name);
        Assert.Contains(audit.Entries, e => e.Outcome == AdminAuditOutcome.Denied && e.Reason == "version_mismatch");
        var success = Assert.Single(audit.Entries, e => e.Outcome == AdminAuditOutcome.Succeeded);
        Assert.Equal(("Flowers", "Fresh flowers"), (success.Before!["name"], success.After!["name"]));
    }

    [Fact]
    public async Task ConcurrentEdit_BetweenReadAndSave_IsRefusedByTheConcurrencyToken()
    {
        var category = CategoryAdministrationService.ToDto(store.AddCategory("Kits"));
        var racing = new CategoryAdministrationService(new RacingStore(store), Operation(audit));

        var exception = await Assert.ThrowsAsync<CatalogAdminException>(() =>
            racing.UpdateAsync(Admin, category.Id, new CategoryInput("Pooja kits", null, 0), category.Version));

        Assert.Equal(("version_mismatch", 412), (exception.Code, exception.Status));
        Assert.Equal("Kits (edited elsewhere)", store.Category(category.Id)!.Name);
        Assert.Single(audit.Entries, e => e.Outcome == AdminAuditOutcome.Denied && e.Reason == "version_mismatch");
        Assert.DoesNotContain(audit.Entries, e => e.Outcome == AdminAuditOutcome.Succeeded);
    }

    [Fact]
    public async Task UnchangedUpdate_AndRepeatedDeactivation_WriteNothing()
    {
        var category = CategoryAdministrationService.ToDto(store.AddCategory("More", sortOrder: 5));

        var same = await service.UpdateAsync(Admin, category.Id, new CategoryInput("More", null, 5), category.Version);
        Assert.Equal(category.Version, same.Version);

        var inactive = await service.SetActiveAsync(Admin, category.Id, false, category.Version);
        var again = await service.SetActiveAsync(Admin, category.Id, false, inactive.Version);
        Assert.Equal(inactive.Version, again.Version);
        Assert.Single(audit.Entries);
        Assert.Equal(CategoryAdministrationService.DeactivateAction, audit.Entries[0].Action);
    }

    [Fact]
    public async Task InactiveCategories_AreListedForAdministrators_AndFilterable()
    {
        var active = store.AddCategory("Active one");
        var inactive = store.AddCategory("Inactive one", active: false);

        var all = await service.ListAsync(AdminCategoryQuery.Create());
        Assert.Contains(all.Items, c => c.Id == inactive.Id && !c.IsActive);
        Assert.Equal([inactive.Id], (await service.ListAsync(AdminCategoryQuery.Create(status: "inactive"))).Items.Select(c => c.Id));
        Assert.Equal([active.Id], (await service.ListAsync(AdminCategoryQuery.Create(status: "active"))).Items.Select(c => c.Id));
        Assert.Equal([inactive.Id], (await service.ListAsync(AdminCategoryQuery.Create(search: "inact"))).Items.Select(c => c.Id));
        Assert.NotNull(await service.GetAsync(inactive.Id));
    }

    [Theory]
    [InlineData(0, 20, null, null)]
    [InlineData(1, 101, null, null)]
    [InlineData(1, 20, "archived", null)]
    [InlineData(1, 20, null, "price")]
    public void Query_RejectsInvalidValues(int page, int pageSize, string? status, string? sort)
    {
        var exception = Assert.Throws<CatalogAdminException>(() => AdminCategoryQuery.Create(page, pageSize, null, status, sort));
        Assert.Equal(("categories_query_invalid", 400), (exception.Code, exception.Status));
    }

    [Fact]
    public void Versions_AreMicrosecondTimestamps_ThatAlwaysMoveForward()
    {
        var current = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero).AddTicks(12_345_678);
        var truncated = EntityVersion.Truncate(current);
        Assert.Equal(0, truncated.UtcTicks % 10);

        // A clock behind the stored value (skew) still produces a later version.
        var next = EntityVersion.Next(truncated, truncated.AddSeconds(-5));
        Assert.Equal(truncated.AddTicks(10), next);
        Assert.Equal(EntityVersion.Of(next), EntityVersion.FromIfMatch($"W/\"{EntityVersion.Of(next)}\""));
        Assert.True(EntityVersion.Matches($"\"{EntityVersion.Of(next)}\"", next));
        Assert.False(EntityVersion.Matches(EntityVersion.Of(truncated), next));
    }

    /// <summary>Another request changes the category after it was read and before the change is saved.</summary>
    private sealed class RacingStore(InMemoryCatalogAdminStore inner) : ICategoryAdminStore
    {
        public Task<PagedResult<CategorySnapshot>> ListCategoriesAsync(AdminCategoryQuery query, CancellationToken cancellationToken = default) => inner.ListCategoriesAsync(query, cancellationToken);
        public Task<CategorySnapshot?> GetCategoryAsync(Guid id, CancellationToken cancellationToken = default) => inner.GetCategoryAsync(id, cancellationToken);
        public Task<bool> CategoryNameExistsAsync(string name, Guid? excludingId, CancellationToken cancellationToken = default) => inner.CategoryNameExistsAsync(name, excludingId, cancellationToken);
        public Task StageCategoryCreateAsync(CategorySnapshot category, CancellationToken cancellationToken = default) => inner.StageCategoryCreateAsync(category, cancellationToken);

        public async Task StageCategoryUpdateAsync(CategorySnapshot original, CategorySnapshot updated, CancellationToken cancellationToken = default)
        {
            var current = inner.Category(original.Id)!;
            await inner.StageCategoryUpdateAsync(current, current with { Name = current.Name + " (edited elsewhere)", UpdatedAtUtc = EntityVersion.Next(current.UpdatedAtUtc, DateTimeOffset.UtcNow) }, cancellationToken);
            await inner.StageCategoryUpdateAsync(original, updated, cancellationToken);
        }
    }
}
