using System.Reflection;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Unit.Tests;

public sealed class ShopAccessServiceTests
{
    private static readonly Guid OwnerA = Guid.NewGuid();
    private static readonly Guid OwnerB = Guid.NewGuid();
    private static readonly ShopSnapshot ShopA = new(Guid.NewGuid(), OwnerA, "Shop A", true, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
    private static readonly ShopSnapshot ShopB = new(Guid.NewGuid(), OwnerB, "Shop B", false, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

    private readonly ShopAccessService service = new(new FakeShopStore(ShopA, ShopB), new FakeUsers());

    [Fact]
    public async Task Owner_GetsTheirOwnShop()
    {
        var shop = await service.GetOwnedShopAsync(OwnerA, ShopA.Id);

        Assert.NotNull(shop);
        Assert.Equal(("Shop A", true), (shop.Name, shop.IsActive));
    }

    [Fact]
    public async Task Owner_CannotGetAnotherOwnersShop()
    {
        Assert.Null(await service.GetOwnedShopAsync(OwnerA, ShopB.Id));
        Assert.Null(await service.GetOwnedShopAsync(OwnerB, ShopA.Id));
    }

    [Fact]
    public async Task MissingShop_AndEmptyUser_ReturnNothing()
    {
        Assert.Null(await service.GetOwnedShopAsync(OwnerA, Guid.NewGuid()));
        Assert.Null(await service.GetOwnedShopAsync(Guid.Empty, ShopA.Id));
    }

    [Fact]
    public async Task AdminList_IncludesInactiveShopsAndOwners()
    {
        var page = await service.ListShopsAsync(ShopListQuery.Create(1, 10));

        Assert.Equal(2, page.TotalCount);
        Assert.Contains(page.Items, s => s.Id == ShopB.Id && !s.IsActive && s.OwnerUserId == OwnerB);
    }

    [Fact]
    public async Task OwnedShops_AndOwnershipCount_CoverOnlyTheOwnersShops()
    {
        var owned = await service.ListOwnedShopsAsync(OwnerA);

        Assert.Equal([ShopA.Id], owned.Select(s => s.Id));
        Assert.Equal(1, await service.CountShopsOwnedByAsync(OwnerA));
        Assert.Equal(0, await service.CountShopsOwnedByAsync(Guid.NewGuid()));
        Assert.Empty(await service.ListOwnedShopsAsync(Guid.Empty));
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    public void ListQuery_RejectsInvalidPaging(int page, int pageSize)
    {
        var exception = Assert.Throws<ShopQueryException>(() => ShopListQuery.Create(page, pageSize));
        Assert.Equal(400, exception.Status);
    }

    [Fact]
    public async Task AdminList_MapsEveryField_WithTheMaskedOwnerPhone_ProductCountAndVersion()
    {
        var updated = new DateTimeOffset(2026, 12, 1, 10, 30, 0, TimeSpan.Zero);
        var shop = Partner(OwnerA, "Ganesh Mart", updated) with { City = "Thane", ContactPhone = "+91 98111 22233", ContactEmail = "shop@example.com" };
        var users = new FakeUsers(new UserSummary(OwnerA, "Asha", "+91******3210", IsActive: true));
        var list = new ShopAccessService(new FakeShopStore([new ShopOverview(shop, 7)]), users);

        var item = Assert.Single((await list.ListShopsAsync(ShopListQuery.Create())).Items);

        Assert.Equal(
            new AdminShopDto(shop.Id, "Ganesh Mart", "partner", false, "Thane", OwnerA, "Asha", "+91******3210", true, 7,
                shop.CreatedAtUtc, updated, EntityVersion.Of(updated)),
            item);
    }

    [Fact]
    public async Task AdminList_DharmaShop_HasNoOwner_AndAnInactiveOwnerIsShownInactive()
    {
        var dharma = new ShopSnapshot(Guid.NewGuid(), null, "Dharma Central", true, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, ShopOperatedBy.Dharma);
        var partner = Partner(OwnerB, "Lakshmi Stores");
        var users = new FakeUsers(new UserSummary(OwnerB, null, "+91******0001", IsActive: false));
        var list = new ShopAccessService(new FakeShopStore([new ShopOverview(dharma, 0), new ShopOverview(partner, 2)]), users);

        var items = (await list.ListShopsAsync(ShopListQuery.Create())).Items;

        var d = items.Single(i => i.Id == dharma.Id);
        Assert.Equal(("dharma", (Guid?)null, (string?)null, (string?)null, (bool?)null), (d.OperatedBy, d.OwnerUserId, d.OwnerDisplayName, d.OwnerMaskedPhone, d.OwnerIsActive));
        var p = items.Single(i => i.Id == partner.Id);
        Assert.Equal(((Guid?)OwnerB, (string?)null, "+91******0001", (bool?)false), (p.OwnerUserId, p.OwnerDisplayName, p.OwnerMaskedPhone, p.OwnerIsActive));
    }

    [Fact]
    public async Task AdminList_ReadsTheOwnersOfAPage_InOneBatch_AndNotAtAllForDharmaShops()
    {
        var shops = new[]
        {
            new ShopOverview(Partner(OwnerA, "a1"), 0), new ShopOverview(Partner(OwnerA, "a2"), 0), new ShopOverview(Partner(OwnerB, "b1"), 0),
            new ShopOverview(new ShopSnapshot(Guid.NewGuid(), null, "d1", true, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, ShopOperatedBy.Dharma), 0)
        };
        var users = new FakeUsers(new UserSummary(OwnerA, "A", "+91******0001", true), new UserSummary(OwnerB, "B", "+91******0002", true));

        await new ShopAccessService(new FakeShopStore(shops), users).ListShopsAsync(ShopListQuery.Create());

        var batch = Assert.Single(users.Requests);
        Assert.Equal(new[] { OwnerA, OwnerB }.Order(), batch.Order());

        var dharmaOnly = new FakeUsers();
        await new ShopAccessService(new FakeShopStore([shops[3]]), dharmaOnly).ListShopsAsync(ShopListQuery.Create());
        Assert.Empty(dharmaOnly.Requests);
    }

    [Fact]
    public async Task AdminList_OwnerMissingFromIdentity_KeepsTheOwnerIdWithoutDetails()
    {
        var shop = Partner(OwnerA, "Orphan");
        var item = Assert.Single((await new ShopAccessService(new FakeShopStore([new ShopOverview(shop, 0)]), new FakeUsers())
            .ListShopsAsync(ShopListQuery.Create())).Items);

        Assert.Equal(((Guid?)OwnerA, (string?)null, (string?)null, (bool?)null), (item.OwnerUserId, item.OwnerDisplayName, item.OwnerMaskedPhone, item.OwnerIsActive));
    }

    [Fact]
    public async Task GetShop_ReturnsTheCommandFields_PlusOwnerSummaryAndProductCount()
    {
        var shop = Partner(OwnerA, "Ganesh Mart", new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero)) with
        {
            Description = "Since 1990", ContactPhone = "+91 98111 22233", ContactEmail = "shop@example.com", City = "Thane"
        };
        var detail = new ShopAccessService(new FakeShopStore([new ShopOverview(shop, 4)]), new FakeUsers(new UserSummary(OwnerA, "Asha", "+91******3210", true)));

        var view = await detail.GetShopAsync(shop.Id);

        Assert.NotNull(view);
        var command = ShopAdministrationService.ToDto(shop);
        foreach (var property in typeof(AdminShopDetailDto).GetProperties())
            Assert.Equal(property.GetValue(command), typeof(AdminShopViewDto).GetProperty(property.Name)!.GetValue(view));
        Assert.Equal(("Asha", "+91******3210", (bool?)true, 4), (view.OwnerDisplayName, view.OwnerMaskedPhone, view.OwnerIsActive, view.ProductCount));
    }

    [Fact]
    public async Task GetShop_UnknownOrEmptyId_ReturnsNull_WithoutReadingOwners()
    {
        var users = new FakeUsers();
        var detail = new ShopAccessService(new FakeShopStore(ShopA), users);

        Assert.Null(await detail.GetShopAsync(Guid.NewGuid()));
        Assert.Null(await detail.GetShopAsync(Guid.Empty));
        Assert.Empty(users.Requests);
    }

    /// <summary>The portal treats the detail as a superset of what the shop commands return.</summary>
    [Fact]
    public void ShopView_HasEveryCommandResultField_WithTheSameNameAndType()
    {
        var view = typeof(AdminShopViewDto).GetProperties().ToDictionary(p => p.Name, p => p.PropertyType);
        foreach (var property in typeof(AdminShopDetailDto).GetProperties())
            Assert.Equal(property.PropertyType, view.GetValueOrDefault(property.Name));
    }

    /// <summary>Lists never carry an unmasked phone: no contact phone, and nothing but the masked owner phone.</summary>
    [Fact]
    public void ShopListRow_CarriesNoContactDetails_AndOnlyTheMaskedOwnerPhone()
    {
        var names = typeof(AdminShopDto).GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name).ToArray();
        Assert.Equal(["OwnerMaskedPhone"], names.Where(n => n.Contains("Phone", StringComparison.OrdinalIgnoreCase)));
        Assert.DoesNotContain("ContactEmail", names);
        Assert.DoesNotContain("Description", names);
        Assert.DoesNotContain(typeof(AdminShopViewDto).GetProperties(), p => p.Name.Contains("Normalized", StringComparison.Ordinal));
    }

    private static ShopSnapshot Partner(Guid owner, string name, DateTimeOffset? updated = null) =>
        new(Guid.NewGuid(), owner, name, false, DateTimeOffset.UnixEpoch, updated ?? DateTimeOffset.UnixEpoch, ShopOperatedBy.Partner);

    private sealed class FakeUsers(params UserSummary[] users) : IUserSummaryQuery
    {
        public List<Guid[]> Requests { get; } = [];

        public Task<IReadOnlyDictionary<Guid, UserSummary>> GetUserSummariesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
        {
            Requests.Add(userIds.ToArray());
            return Task.FromResult<IReadOnlyDictionary<Guid, UserSummary>>(
                users.Where(user => userIds.Contains(user.UserId)).ToDictionary(user => user.UserId));
        }
    }

    private sealed class FakeShopStore : IShopStore
    {
        private readonly ShopOverview[] shops;

        public FakeShopStore(params ShopSnapshot[] shops) : this(shops.Select(shop => new ShopOverview(shop, 0)).ToArray()) { }

        public FakeShopStore(ShopOverview[] shops) => this.shops = shops;

        public Task<ShopSnapshot?> GetShopAsync(Guid shopId, CancellationToken cancellationToken = default) =>
            Task.FromResult(shops.Select(s => s.Shop).FirstOrDefault(s => s.Id == shopId));

        public Task<PagedResult<ShopOverview>> ListShopsAsync(ShopListQuery query, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PagedResult<ShopOverview>(shops.Skip(query.Skip).Take(query.PageSize).ToArray(), query.Page, query.PageSize, shops.Length));

        public Task<ShopOverview?> GetShopOverviewAsync(Guid shopId, CancellationToken cancellationToken = default) =>
            Task.FromResult(shops.FirstOrDefault(s => s.Shop.Id == shopId));

        public Task<IReadOnlyList<ShopSnapshot>> ListShopsOwnedByAsync(Guid ownerUserId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ShopSnapshot>>(shops.Select(s => s.Shop).Where(s => s.OwnerUserId == ownerUserId).ToArray());

        public Task StageShopCreateAsync(ShopSnapshot shop, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task StageShopUpdateAsync(ShopSnapshot original, ShopSnapshot updated, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
