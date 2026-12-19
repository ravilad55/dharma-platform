using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Unit.Tests;

/// <summary>
/// The reads behind <c>GET {scope}/inventory/{productId}</c> and <c>…/movements</c> (doc 28 §19.9), without a database: who may read what,
/// the answer for configured and unconfigured products, stock status, actor names, and the validation of the history's filters. The
/// queries themselves run on MySQL in InventoryApiMySqlTests.
/// </summary>
public sealed class InventoryQueryTests
{
    private static readonly Guid OwnerA = Guid.NewGuid();
    private static readonly Guid OwnerB = Guid.NewGuid();
    private static readonly ShopSnapshot ShopA = Shop(OwnerA, ShopOperatedBy.Partner);
    private static readonly ShopSnapshot ShopB = Shop(OwnerB, ShopOperatedBy.Partner);
    private static readonly ShopSnapshot DharmaShop = Shop(null, ShopOperatedBy.Dharma);
    private static readonly DateTimeOffset Version = new(2026, 12, 16, 10, 15, 0, 123, TimeSpan.Zero);

    private readonly ReadStore store = new();
    private readonly InventoryQueryService service;

    public InventoryQueryTests() => service = new InventoryQueryService(store, new Shops(ShopA, ShopB, DharmaShop));

    private static ProductAccess Admin => ProductAccess.Administrator(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "corr-admin"));

    private static ProductAccess Owner(Guid user, ShopSnapshot shop) => ProductAccess.ShopOwner(new AuditActor(user, Guid.NewGuid(), "corr-owner"), shop.Id);

    [Fact]
    public async Task ConfiguredProduct_HasQuantitiesUnitStatusAndTheVersionOfItsRecord()
    {
        var product = store.Add(ShopA, new InventoryRecordView(62, 5, InventoryUnit.Pack, 10, Version));

        var item = await service.GetAsync(Owner(OwnerA, ShopA), product);

        Assert.Equal(new InventoryItemDto(product, "Brass Diya Set", "DIY-BR-001", ShopA.Id, "Shop", 62, 5, 57, 0, "pack", "in_stock", 10, "none", Version, EntityVersion.Of(Version)), item);
        Assert.Equal(item, await service.GetAsync(Admin, product));
    }

    [Fact]
    public async Task ProductWithoutOpeningStock_IsNotConfigured_WithNullsInsteadOfZeros()
    {
        var product = store.Add(DharmaShop, inventory: null);

        var item = await service.GetAsync(Admin, product);

        Assert.Equal(new InventoryItemDto(product, "Brass Diya Set", "DIY-BR-001", DharmaShop.Id, "Shop", null, null, null, null, null, "not_configured", null, "none", null, null), item);
    }

    [Theory]
    [InlineData(10, 0, null, "in_stock")]
    [InlineData(10, 0, 9, "in_stock")]
    [InlineData(10, 0, 10, "low_stock")]
    [InlineData(10, 4, 6, "low_stock")]
    [InlineData(0, 0, null, "out_of_stock")]
    [InlineData(5, 5, 0, "out_of_stock")]
    public async Task StockStatus_FollowsDoc28Section3_4(int onHand, int reserved, int? threshold, string expected)
    {
        var product = store.Add(ShopA, new InventoryRecordView(onHand, reserved, InventoryUnit.Piece, threshold, Version));
        Assert.Equal(expected, (await service.GetAsync(Admin, product)).StockStatus);
    }

    [Fact]
    public void StockStatus_ShortageComesFirst()
    {
        Assert.Equal("shortage", StockStatusCodes.Of(shortage: 1, available: 0, lowStockThreshold: 5));
        Assert.Equal("shortage", StockStatusCodes.Of(shortage: 1, available: 50, lowStockThreshold: null));
    }

    [Fact]
    public async Task AnotherOwnersShop_ADharmaShop_AndAnEmptyUser_AreShopNotFound_WithoutReadingTheProduct()
    {
        var product = store.Add(ShopA, inventory: null);

        foreach (var access in new[] { Owner(OwnerB, ShopA), Owner(OwnerA, DharmaShop), Owner(Guid.Empty, ShopA), Owner(OwnerA, Shop(OwnerA, ShopOperatedBy.Partner)) })
        {
            var refusal = await Assert.ThrowsAsync<CatalogAdminException>(() => service.GetAsync(access, product));
            Assert.Equal(("shop_not_found", 404, false), (refusal.Code, refusal.Status, refusal.Audited));
            var listRefusal = await Assert.ThrowsAsync<CatalogAdminException>(() => service.ListMovementsAsync(access, product, InventoryMovementQuery.Create()));
            Assert.Equal(("shop_not_found", 404, false), (listRefusal.Code, listRefusal.Status, listRefusal.Audited));
        }
        Assert.Equal(0, store.Reads);
    }

    [Fact]
    public async Task AProductOfAnotherShop_OrAnUnknownProduct_IsProductNotFound_ForOwnersAndAdministrators()
    {
        var productOfA = store.Add(ShopA, new InventoryRecordView(1, 0, InventoryUnit.Piece, null, Version));

        foreach (var (access, product) in new[] { (Owner(OwnerB, ShopB), productOfA), (Owner(OwnerA, ShopA), Guid.NewGuid()), (Admin, Guid.NewGuid()) })
        {
            var refusal = await Assert.ThrowsAsync<CatalogAdminException>(() => service.GetAsync(access, product));
            Assert.Equal(("product_not_found", 404, false), (refusal.Code, refusal.Status, refusal.Audited));
            await Assert.ThrowsAsync<CatalogAdminException>(() => service.ListMovementsAsync(access, product, InventoryMovementQuery.Create()));
        }
        Assert.False(store.MovementsListed);
    }

    [Fact]
    public async Task ActorNames_AreReadAndReturnedForAdministratorsOnly()
    {
        var product = store.Add(ShopA, new InventoryRecordView(4, 0, InventoryUnit.Piece, null, Version));
        store.Movements.Add(new InventoryMovementView(Guid.NewGuid(), 1, InventoryMovementType.OpeningStock, null, 0, 4, 4, 0, 0, null, "Set up", InventoryActorType.Admin, "Asha", Version));

        var asAdmin = Assert.Single((await service.ListMovementsAsync(Admin, product, InventoryMovementQuery.Create())).Items);
        Assert.Equal(("opening_stock", "admin", "Asha", "Set up"), (asAdmin.Type, asAdmin.Actor, asAdmin.ActorName, asAdmin.Note));
        Assert.True(store.LastIncludedActorNames);

        var asOwner = Assert.Single((await service.ListMovementsAsync(Owner(OwnerA, ShopA), product, InventoryMovementQuery.Create())).Items);
        Assert.Equal(("admin", (string?)null, "Set up"), (asOwner.Actor, asOwner.ActorName, asOwner.Note));
        Assert.False(store.LastIncludedActorNames);
    }

    [Fact]
    public void MovementQuery_ParsesTypesSeparatedOrRepeated_IgnoringCase_AndTimesWithAnOffset()
    {
        var query = InventoryMovementQuery.Create(2, 50, ["receipt, DAMAGE", "wastage", " "], "2026-12-16T00:00:00+05:30", "2026-12-17T00:00:00Z", includeReservations: true);

        Assert.Equal((2, 50, 50), (query.Page, query.PageSize, query.Skip));
        Assert.Equal(new HashSet<InventoryMovementType> { InventoryMovementType.Receipt, InventoryMovementType.Damage, InventoryMovementType.Wastage }, query.Types);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 18, 30, 0, TimeSpan.Zero), query.From);
        Assert.Equal(TimeSpan.Zero, query.From!.Value.Offset);
        Assert.Equal(new DateTimeOffset(2026, 12, 17, 0, 0, 0, TimeSpan.Zero), query.To);
        Assert.True(query.IncludeReservations);
        Assert.Empty(InventoryMovementQuery.Create().Types);
    }

    [Theory]
    [InlineData(0, 20, null, null, null, null)]
    [InlineData(1, 0, null, null, null, null)]
    [InlineData(1, 101, null, null, null, null)]
    [InlineData(1, 20, "reserved", null, null, "type")]
    [InlineData(1, 20, "released", null, null, "type")]
    [InlineData(1, 20, "receipt,Reserved", null, null, "type")]
    [InlineData(1, 20, "receipt,unknown", null, null, "type")]
    [InlineData(1, 20, null, "2026-12-16", null, "from")]
    [InlineData(1, 20, null, "2026-12-16T10:00:00", null, "from")]
    [InlineData(1, 20, null, null, "tomorrow", "to")]
    [InlineData(1, 20, null, "2026-12-16T10:00:00Z", "2026-12-16T15:30:00+05:30", "to")]
    [InlineData(1, 20, null, "2026-12-16T10:00:01Z", "2026-12-16T10:00:00Z", "to")]
    public void MovementQuery_RefusesInvalidFilters_With400InventoryQueryInvalid(int page, int pageSize, string? type, string? from, string? to, string? field)
    {
        var refusal = Assert.Throws<CatalogAdminException>(() => InventoryMovementQuery.Create(page, pageSize, type is null ? null : [type], from, to));

        Assert.Equal(("inventory_query_invalid", 400, false), (refusal.Code, refusal.Status, refusal.Audited));
        if (field is not null) Assert.Equal([field], refusal.Errors!.Keys);
    }

    [Fact]
    public void MovementQuery_LeavesReservationsOutByDefault_AndOffersEveryTypeWithThem()
    {
        Assert.False(InventoryMovementQuery.Create().IncludeReservations);
        Assert.Equal([InventoryMovementType.Dispatched], InventoryMovementQuery.Create(types: ["dispatched"]).Types);

        var all = Enum.GetValues<InventoryMovementType>();
        var query = InventoryMovementQuery.Create(types: all.Select(InventoryMovementTypeCodes.Of), includeReservations: true);
        Assert.Equal(all.ToHashSet(), query.Types);
    }

    /// <summary>28-stage-b-reservation-design.md F5. The message names the parameter; an unknown code keeps its own message.</summary>
    [Fact]
    public void MovementQuery_SaysThatReservedAndReleasedNeedTheParameter()
    {
        foreach (var type in new[] { "reserved", "released" })
        {
            var refusal = Assert.Throws<CatalogAdminException>(() => InventoryMovementQuery.Create(types: [type]));
            Assert.Equal(["The types reserved and released need includeReservations=true."], refusal.Errors!["type"]);
        }
        var unknown = Assert.Throws<CatalogAdminException>(() => InventoryMovementQuery.Create(types: ["unknown"], includeReservations: true));
        Assert.Equal("Unknown movement type. Choose from: opening_stock, receipt, adjustment, damage, wastage, reserved, released, dispatched.", Assert.Single(unknown.Errors!["type"]));
    }

    /// <summary>The store hands over a name for every actor here, which the real one does not: the service must not rely on it.</summary>
    [Theory]
    [InlineData(InventoryActorType.Admin, "admin", "Asha")]
    [InlineData(InventoryActorType.Partner, "partner", "Asha")]
    [InlineData(InventoryActorType.Customer, "customer", null)]
    [InlineData(InventoryActorType.System, "system", null)]
    [InlineData(null, "unknown", null)]
    public async Task OnlyStaffAreNamed_AndOnlyToAdministrators(InventoryActorType? actor, string code, string? nameForAdministrators)
    {
        var product = store.Add(ShopA, new InventoryRecordView(4, 0, InventoryUnit.Piece, null, Version));
        store.Movements.Add(new InventoryMovementView(Guid.NewGuid(), 1, InventoryMovementType.Released, "order_cancelled", 4, 0, 4, -1, 0, null, null, actor, "Asha", Version));
        store.HandsOutEveryName = true;
        var query = InventoryMovementQuery.Create(includeReservations: true);

        var asAdmin = Assert.Single((await service.ListMovementsAsync(Admin, product, query)).Items);
        Assert.Equal((code, nameForAdministrators), (asAdmin.Actor, asAdmin.ActorName));
        var asOwner = Assert.Single((await service.ListMovementsAsync(Owner(OwnerA, ShopA), product, query)).Items);
        Assert.Equal((code, (string?)null), (asOwner.Actor, asOwner.ActorName));
    }

    [Fact]
    public async Task AnUnknownStoredType_IsAnsweredAsUnknown_WithItsReason_AndTheOrderIsPassedOn()
    {
        var product = store.Add(ShopA, new InventoryRecordView(4, 0, InventoryUnit.Piece, null, Version));
        var order = Guid.NewGuid();
        store.Movements.Add(new InventoryMovementView(Guid.NewGuid(), 1, null, "future_reason", 4, 0, 4, 0, 0, null, null, InventoryActorType.System, null, Version, order, "DH-1"));

        var movement = Assert.Single((await service.ListMovementsAsync(Admin, product, InventoryMovementQuery.Create())).Items);
        Assert.Equal(("unknown", "future_reason", order, "DH-1"), (movement.Type, movement.Reason, movement.OrderId, movement.OrderNumber));
    }

    [Fact]
    public void StoredNames_AreReadBack_AndAnythingElseIsNull_NeverAnotherType()
    {
        Assert.All(Enum.GetValues<InventoryMovementType>(), type => Assert.Equal(type, InventoryMovementTypeCodes.FromStored(type.ToString())));
        Assert.All(Enum.GetValues<InventoryActorType>(), type => Assert.Equal(type, InventoryActorTypeCodes.FromStored(type.ToString())));
        foreach (var value in new[] { null, "", "CustomerReturn", "3", "Receipt, Damage", "opening_stock" })
        {
            Assert.Null(InventoryMovementTypeCodes.FromStored(value));
            Assert.Null(InventoryActorTypeCodes.FromStored(value));
        }
        Assert.DoesNotContain(InventoryMovementTypeCodes.Unknown, Enum.GetValues<InventoryMovementType>().Select(InventoryMovementTypeCodes.Of));
        Assert.Equal([InventoryMovementType.Reserved, InventoryMovementType.Released], Enum.GetValues<InventoryMovementType>().Where(InventoryMovementTypeCodes.IsReservationOnly));
    }

    [Fact]
    public void MovementQuery_RefusesAPageWhoseOffsetDoesNotFit()
    {
        var refusal = Assert.Throws<CatalogAdminException>(() => InventoryMovementQuery.Create(int.MaxValue, 100));
        Assert.Equal("inventory_query_invalid", refusal.Code);
    }

    private static ShopSnapshot Shop(Guid? owner, ShopOperatedBy operatedBy) =>
        new(Guid.NewGuid(), owner, "Shop", true, Version, Version, operatedBy);

    private sealed class ReadStore : IInventoryReadStore
    {
        private readonly Dictionary<Guid, InventoryItemView> items = [];

        public List<InventoryMovementView> Movements { get; } = [];
        public int Reads { get; private set; }
        public bool MovementsListed { get; private set; }
        public bool LastIncludedActorNames { get; private set; }
        public bool HandsOutEveryName { get; set; }

        public Guid Add(ShopSnapshot shop, InventoryRecordView? inventory)
        {
            var id = Guid.NewGuid();
            items[id] = new InventoryItemView(id, "Brass Diya Set", "DIY-BR-001", shop.Id, shop.Name, inventory);
            return id;
        }

        public Task<InventoryItemView?> GetItemAsync(Guid productId, CancellationToken cancellationToken = default)
        {
            Reads++;
            return Task.FromResult(items.GetValueOrDefault(productId));
        }

        public Task<PagedResult<InventoryMovementView>> ListMovementsAsync(Guid productId, InventoryMovementQuery query, bool includeActorNames, CancellationToken cancellationToken = default)
        {
            MovementsListed = true;
            LastIncludedActorNames = includeActorNames;
            // Like the real store: the name is only read when it was asked for.
            var page = Movements.Select(m => includeActorNames || HandsOutEveryName ? m : m with { ActorName = null }).ToArray();
            return Task.FromResult(new PagedResult<InventoryMovementView>(page, query.Page, query.PageSize, page.Length));
        }
    }

    private sealed class Shops(params ShopSnapshot[] shops) : IShopStore
    {
        public Task<ShopSnapshot?> GetShopAsync(Guid shopId, CancellationToken cancellationToken = default) => Task.FromResult(shops.FirstOrDefault(s => s.Id == shopId));
        public Task<PagedResult<ShopOverview>> ListShopsAsync(ShopListQuery query, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ShopOverview?> GetShopOverviewAsync(Guid shopId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ShopSnapshot>> ListShopsOwnedByAsync(Guid ownerUserId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task StageShopCreateAsync(ShopSnapshot shop, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task StageShopUpdateAsync(ShopSnapshot original, ShopSnapshot updated, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
