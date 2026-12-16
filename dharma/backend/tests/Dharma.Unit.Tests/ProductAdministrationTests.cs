using Dharma.Infrastructure.Auditing;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Dharma.Tests.Catalog;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dharma.Unit.Tests;

public sealed class ProductAdministrationTests : IDisposable
{
    private static readonly Guid OwnerA = Guid.NewGuid();
    private static readonly Guid OwnerB = Guid.NewGuid();
    private static readonly ShopSnapshot ShopA = new(Guid.NewGuid(), OwnerA, "Shop A", true, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
    private static readonly ShopSnapshot ShopB = new(Guid.NewGuid(), OwnerB, "Shop B", true, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
    private static readonly ShopSnapshot DharmaShop = new(Guid.NewGuid(), Guid.NewGuid(), "Dharma Store", true, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

    private readonly InMemoryCatalogAdminStore store = new();
    private readonly InMemoryAdminAuditTrail audit = new();
    private readonly TempDirectoryImageStorage images = new();
    private readonly ProductAdministrationService service;
    private readonly CategorySnapshot kits;

    private static ProductAccess Admin => ProductAccess.Administrator(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "corr-admin"));
    private static ProductAccess OwnerOf(ShopSnapshot shop, Guid? actingUser = null) =>
        ProductAccess.ShopOwner(new AuditActor(actingUser ?? shop.OwnerUserId!.Value, Guid.NewGuid(), "corr-owner"), shop.Id);

    public ProductAdministrationTests()
    {
        kits = store.AddCategory("Kits");
        service = CreateService(store);
    }

    public void Dispose() => images.Dispose();

    private ProductAdministrationService CreateService(IProductAdminStore productStore) => new(
        productStore, new Shops(ShopA, ShopB, DharmaShop), store, images,
        CategoryAdministrationTests.Operation(audit), NullLogger<ProductAdministrationService>.Instance);

    private ProductInput Input(string name = "Diya set", string sku = "DIYA-1", decimal price = 199.5m, Guid? shop = null, Guid? category = null) =>
        new(category ?? kits.Id, name, "Clay diyas", sku, price, true, shop);

    [Fact]
    public async Task AdminCreatesForAnyShop_IncludingTheDharmaOperatedShop_Approved()
    {
        var product = await service.CreateAsync(Admin, Input(shop: DharmaShop.Id));

        Assert.Equal((DharmaShop.Id, "approved", true, true), (product.ShopId, product.ApprovalStatus, product.IsActive, product.IsCustomerVisible));
        Assert.Equal("INR", product.Currency);
        var record = Assert.Single(audit.Entries);
        Assert.Equal((ProductAdministrationService.CreateAction, AdminAuditOutcome.Succeeded), (record.Action, record.Outcome));
        Assert.Equal(DharmaShop.Id.ToString(), record.After!["shopId"]);
        Assert.Equal("199.50", record.After["price"]);
    }

    [Fact]
    public async Task AdminCreate_NeedsAnExistingShop()
    {
        var noShop = await Assert.ThrowsAsync<CatalogAdminException>(() => service.CreateAsync(Admin, Input()));
        Assert.Contains("shopId", noShop.Errors!.Keys);
        var unknown = await Assert.ThrowsAsync<CatalogAdminException>(() => service.CreateAsync(Admin, Input(shop: Guid.NewGuid())));
        Assert.Equal(("product_invalid", 400), (unknown.Code, unknown.Status));
        Assert.Empty((await store.ListProductsAsync(AdminProductQuery.Create())).Items);
    }

    [Fact]
    public async Task OwnerCreates_InTheRouteShopOnly_PendingReview_IgnoringAnyShopInTheBody()
    {
        var product = await service.CreateAsync(OwnerOf(ShopA), Input(shop: ShopB.Id));

        Assert.Equal((ShopA.Id, "pending_review", false), (product.ShopId, product.ApprovalStatus, product.IsCustomerVisible));
    }

    [Fact]
    public async Task OwnerCannotUseAnotherOwnersShop_AnsweredAsMissing_AndRecorded()
    {
        var intruder = OwnerOf(ShopB, actingUser: OwnerA);

        var exception = await Assert.ThrowsAsync<CatalogAdminException>(() => service.CreateAsync(intruder, Input()));

        Assert.Equal(("shop_not_found", 404), (exception.Code, exception.Status));
        Assert.Empty((await store.ListProductsAsync(AdminProductQuery.Create())).Items);
        var record = Assert.Single(audit.Entries);
        Assert.Equal((AdminAuditOutcome.Denied, "shop_not_owned"), (record.Outcome, record.Reason));
        await Assert.ThrowsAsync<CatalogAdminException>(() => service.ListAsync(intruder, AdminProductQuery.Create()));
    }

    [Fact]
    public async Task OwnerCannotSeeOrChangeAnotherShopsProduct_ThroughTheirOwnShop()
    {
        var foreign = store.AddProduct(ShopB.Id, ShopB.Name, kits, "Shop B incense", "INC-B");
        var ownerA = OwnerOf(ShopA);

        Assert.Null(await service.GetAsync(ownerA, foreign.Id));
        var update = await Assert.ThrowsAsync<CatalogAdminException>(() =>
            service.UpdateAsync(ownerA, foreign.Id, Input(name: "Hijacked", sku: "INC-B"), EntityVersion.Of(foreign.UpdatedAtUtc)));
        Assert.Equal(("product_not_found", 404), (update.Code, update.Status));
        var deactivate = await Assert.ThrowsAsync<CatalogAdminException>(() =>
            service.SetActiveAsync(ownerA, foreign.Id, false, EntityVersion.Of(foreign.UpdatedAtUtc)));
        Assert.Equal(404, deactivate.Status);

        Assert.Equal(("Shop B incense", true), (store.Product(foreign.Id)!.Name, store.Product(foreign.Id)!.IsActive));
        Assert.All(audit.Entries, e => Assert.Equal((AdminAuditOutcome.Denied, "shop_not_owned"), (e.Outcome, e.Reason)));
        Assert.Equal(2, audit.Entries.Count);
    }

    [Fact]
    public async Task OwnerList_IsAlwaysLimitedToTheirShop_EvenWhenAskingForAnother()
    {
        store.AddProduct(ShopA.Id, ShopA.Name, kits, "A product", "A-1");
        store.AddProduct(ShopB.Id, ShopB.Name, kits, "B product", "B-1");

        var page = await service.ListAsync(OwnerOf(ShopA), AdminProductQuery.Create(shopId: ShopB.Id));

        Assert.Equal(["A product"], page.Items.Select(p => p.Name));
        Assert.Equal(2, (await service.ListAsync(Admin, AdminProductQuery.Create())).TotalCount);
    }

    [Theory]
    [InlineData(null, "name")]
    [InlineData("bad sku!", "sku")]
    [InlineData("-leading", "sku")]
    public async Task InvalidFields_AreReportedPerField(string? sku, string field)
    {
        var input = new ProductInput(kits.Id, sku is null ? " " : "Name", null, sku ?? "OK-1", 10m, true, ShopA.Id);
        var exception = await Assert.ThrowsAsync<CatalogAdminException>(() => service.CreateAsync(Admin, input));
        Assert.Equal(("product_invalid", 400), (exception.Code, exception.Status));
        Assert.Contains(field, exception.Errors!.Keys);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("10.555")]
    [InlineData("1000000.01")]
    public async Task InvalidPrices_AreRejected(string price)
    {
        var input = Input(price: decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture), shop: ShopA.Id);
        var exception = await Assert.ThrowsAsync<CatalogAdminException>(() => service.CreateAsync(Admin, input));
        Assert.Contains("price", exception.Errors!.Keys);
    }

    [Fact]
    public async Task InactiveOrUnknownCategories_CannotBeAssigned_ButAnExistingOneIsKept()
    {
        var archived = store.AddCategory("Archived", active: false);
        var unknown = await Assert.ThrowsAsync<CatalogAdminException>(() => service.CreateAsync(Admin, Input(shop: ShopA.Id, category: Guid.NewGuid())));
        Assert.Contains("categoryId", unknown.Errors!.Keys);
        var inactive = await Assert.ThrowsAsync<CatalogAdminException>(() => service.CreateAsync(Admin, Input(shop: ShopA.Id, category: archived.Id)));
        Assert.Contains("categoryId", inactive.Errors!.Keys);

        // A product already in a category that was deactivated later can still be edited.
        var existing = store.AddProduct(ShopA.Id, ShopA.Name, archived, "Old kit", "OLD-1");
        var updated = await service.UpdateAsync(Admin, existing.Id, Input(name: "Old kit", sku: "OLD-1", price: 15m, category: archived.Id), EntityVersion.Of(existing.UpdatedAtUtc));
        Assert.Equal((15m, false, false), (updated.Price, updated.CategoryIsActive, updated.IsCustomerVisible));
    }

    [Fact]
    public async Task Sku_IsUniquePerShop_NotAcrossShops()
    {
        await service.CreateAsync(Admin, Input(sku: "SAME-1", shop: ShopA.Id));

        var duplicate = await Assert.ThrowsAsync<CatalogAdminException>(() => service.CreateAsync(OwnerOf(ShopA), Input(sku: "same-1")));
        Assert.Equal(("sku_taken", 409), (duplicate.Code, duplicate.Status));
        Assert.Contains("sku", duplicate.Errors!.Keys);
        Assert.Equal(ShopB.Id, (await service.CreateAsync(OwnerOf(ShopB), Input(sku: "SAME-1"))).ShopId);
    }

    [Theory]
    [InlineData(ProductApprovalStatus.Approved, false, ProductApprovalStatus.Approved)]
    [InlineData(ProductApprovalStatus.Approved, true, ProductApprovalStatus.PendingReview)]
    [InlineData(ProductApprovalStatus.PendingReview, true, ProductApprovalStatus.PendingReview)]
    [InlineData(ProductApprovalStatus.Rejected, false, ProductApprovalStatus.PendingReview)]
    [InlineData(ProductApprovalStatus.Rejected, true, ProductApprovalStatus.PendingReview)]
    public void OwnerChanges_FollowTheModerationRules(ProductApprovalStatus current, bool contentChanged, ProductApprovalStatus expected)
    {
        Assert.Equal(expected, ProductAdministrationService.ApprovalAfterChange(OwnerOf(ShopA), current, contentChanged));
        Assert.Equal(current, ProductAdministrationService.ApprovalAfterChange(Admin, current, contentChanged));
    }

    [Fact]
    public async Task OwnerPriceChange_KeepsAnApprovedProductLive_ButARenameNeedsReview()
    {
        var product = store.AddProduct(ShopA.Id, ShopA.Name, kits, "Diya set", "DIYA-1", price: 100m);

        var repriced = await service.UpdateAsync(OwnerOf(ShopA), product.Id, Input(price: 120m) with { Description = null }, EntityVersion.Of(product.UpdatedAtUtc));
        Assert.Equal(("approved", 120m), (repriced.ApprovalStatus, repriced.Price));

        var renamed = await service.UpdateAsync(OwnerOf(ShopA), product.Id, Input(name: "Brass diya set", price: 120m) with { Description = null }, repriced.Version);
        Assert.Equal(("pending_review", false), (renamed.ApprovalStatus, renamed.IsCustomerVisible));
    }

    [Fact]
    public async Task OnlyAdministratorsReview_AndRepeatedDecisionsWriteNothing()
    {
        var product = store.AddProduct(ShopA.Id, ShopA.Name, kits, "New kit", "NEW-1", approval: ProductApprovalStatus.PendingReview);
        var version = EntityVersion.Of(product.UpdatedAtUtc);

        var forbidden = await Assert.ThrowsAsync<CatalogAdminException>(() => service.ReviewAsync(OwnerOf(ShopA), product.Id, true, version));
        Assert.Equal(("review_forbidden", 403), (forbidden.Code, forbidden.Status));
        Assert.Equal(ProductApprovalStatus.PendingReview, store.Product(product.Id)!.ApprovalStatus);

        var approved = await service.ReviewAsync(Admin, product.Id, true, version);
        Assert.Equal(("approved", true), (approved.ApprovalStatus, approved.IsCustomerVisible));
        var again = await service.ReviewAsync(Admin, product.Id, true, approved.Version);
        Assert.Equal(approved.Version, again.Version);
        var rejected = await service.ReviewAsync(Admin, product.Id, false, approved.Version);
        Assert.Equal("rejected", rejected.ApprovalStatus);

        // The owner's edit of a rejected product resubmits it.
        var resubmitted = await service.UpdateAsync(OwnerOf(ShopA), product.Id, Input(name: "New kit", sku: "NEW-1", price: 11m), rejected.Version);
        Assert.Equal("pending_review", resubmitted.ApprovalStatus);

        Assert.Equal([ProductAdministrationService.ApproveAction, ProductAdministrationService.RejectAction, ProductAdministrationService.UpdateAction],
            audit.Entries.Where(e => e.Outcome == AdminAuditOutcome.Succeeded).Select(e => e.Action));
    }

    [Fact]
    public async Task StaleAndMissingVersions_AreRefused_AndAConcurrentEditLosesNothing()
    {
        var product = store.AddProduct(ShopA.Id, ShopA.Name, kits, "Kit", "KIT-1");
        var original = EntityVersion.Of(product.UpdatedAtUtc);

        Assert.Equal(428, (await Assert.ThrowsAsync<CatalogAdminException>(() => service.UpdateAsync(Admin, product.Id, Input(sku: "KIT-1"), null))).Status);
        var first = await service.UpdateAsync(OwnerOf(ShopA), product.Id, Input(name: "Kit", sku: "KIT-1", price: 50m), original);
        var second = await Assert.ThrowsAsync<CatalogAdminException>(() => service.UpdateAsync(Admin, product.Id, Input(name: "Kit", sku: "KIT-1", price: 70m), original));
        Assert.Equal(("version_mismatch", 412), (second.Code, second.Status));
        Assert.Equal(50m, store.Product(product.Id)!.Price);
        Assert.NotEqual(original, first.Version);

        // Changed by someone else between the read and the save: the concurrency token refuses it.
        var racing = CreateService(new RacingProductStore(store));
        var raced = await Assert.ThrowsAsync<CatalogAdminException>(() => racing.UpdateAsync(Admin, product.Id, Input(name: "Kit", sku: "KIT-1", price: 90m), first.Version));
        Assert.Equal(412, raced.Status);
        Assert.Equal(51m, store.Product(product.Id)!.Price);
    }

    [Fact]
    public async Task InactiveProductsAndCategories_RemainVisibleToAdministrators()
    {
        var archived = store.AddCategory("Seasonal", active: false);
        var hidden = store.AddProduct(ShopA.Id, ShopA.Name, archived, "Holi colours", "HOLI-1", active: false);

        var inactive = await service.ListAsync(Admin, AdminProductQuery.Create(status: "inactive"));
        var dto = Assert.Single(inactive.Items);
        Assert.Equal((hidden.Id, false, false, false), (dto.Id, dto.IsActive, dto.CategoryIsActive, dto.IsCustomerVisible));
        Assert.NotNull(await service.GetAsync(OwnerOf(ShopA), hidden.Id));
        Assert.Empty((await service.ListAsync(Admin, AdminProductQuery.Create(status: "active"))).Items);
    }

    [Fact]
    public async Task Image_IsValidatedFromItsBytes_Stored_AndReplacesTheOldOne()
    {
        var product = store.AddProduct(ShopA.Id, ShopA.Name, kits, "Lamp", "LAMP-1");

        var first = await service.SetImageAsync(OwnerOf(ShopA), product.Id, Upload(PngBytes, "image/png"), EntityVersion.Of(product.UpdatedAtUtc));
        var firstKey = store.Product(product.Id)!.ImageUrl!;
        // The database keeps a relative storage key; the owner gets the URL of their own image endpoint.
        Assert.Matches($"^products/{product.Id:D}/[0-9a-f-]{{36}}\\.png$", firstKey);
        Assert.Equal($"/api/v1/partner/shops/{ShopA.Id:D}/products/{product.Id:D}/image?v={Path.GetFileNameWithoutExtension(firstKey)}", first.ImageUrl);
        Assert.DoesNotContain(images.Root, first.ImageUrl, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([firstKey], images.Keys);
        Assert.Equal("pending_review", first.ApprovalStatus); // a new picture is content: reviewed again

        var second = await service.SetImageAsync(Admin, product.Id, Upload(JpegBytes, "image/jpeg"), first.Version);
        var secondKey = store.Product(product.Id)!.ImageUrl!;
        Assert.EndsWith(".jpg", secondKey, StringComparison.Ordinal);
        Assert.StartsWith($"/api/v1/admin/products/{product.Id:D}/image?v=", second.ImageUrl, StringComparison.Ordinal);
        Assert.Equal([secondKey], images.Keys); // the replaced file was deleted
        Assert.Equal("pending_review", second.ApprovalStatus);

        await using (var stored = await service.OpenImageAsync(Admin, product.Id))
        {
            Assert.NotNull(stored);
            Assert.Equal(("image/jpeg", (long)JpegBytes.Length), (stored.ContentType, stored.Length));
        }

        var removed = await service.RemoveImageAsync(Admin, product.Id, second.Version);
        Assert.Null(removed.ImageUrl);
        Assert.Null(store.Product(product.Id)!.ImageUrl);
        Assert.Empty(images.Keys);
        Assert.Null(await service.OpenImageAsync(Admin, product.Id));
        Assert.Equal(["set", "set", "none"], audit.Entries.Where(e => e.Action.StartsWith("catalog.product.image", StringComparison.Ordinal)).Select(e => e.After!["image"]));
    }

    [Fact]
    public async Task SameUploadTwice_GetsDistinctKeys_AndNeverOverwrites()
    {
        var one = store.AddProduct(ShopA.Id, ShopA.Name, kits, "Lamp", "LAMP-D1");
        var two = store.AddProduct(ShopA.Id, ShopA.Name, kits, "Lamp", "LAMP-D2");

        await service.SetImageAsync(Admin, one.Id, Upload(PngBytes, "image/png"), EntityVersion.Of(one.UpdatedAtUtc));
        await service.SetImageAsync(Admin, two.Id, Upload(PngBytes, "image/png"), EntityVersion.Of(two.UpdatedAtUtc));

        Assert.Equal(2, images.Keys.Distinct().Count());
        Assert.NotEqual(store.Product(one.Id)!.ImageUrl, store.Product(two.Id)!.ImageUrl);
    }

    [Fact]
    public async Task ImageReads_FollowOwnership_AndInAnyReviewState()
    {
        var pending = store.AddProduct(ShopA.Id, ShopA.Name, kits, "Lamp", "LAMP-R1", approval: ProductApprovalStatus.PendingReview);
        await service.SetImageAsync(Admin, pending.Id, Upload(PngBytes, "image/png"), EntityVersion.Of(pending.UpdatedAtUtc));

        await using (var own = await service.OpenImageAsync(OwnerOf(ShopA), pending.Id)) Assert.NotNull(own);
        // Another owner, through their own shop: answered like a missing image.
        Assert.Null(await service.OpenImageAsync(OwnerOf(ShopB), pending.Id));
        // Another owner, naming the product's shop in the route: the shop is not theirs.
        var foreign = ProductAccess.ShopOwner(new AuditActor(OwnerB, Guid.NewGuid(), "corr"), ShopA.Id);
        Assert.Equal(404, (await Assert.ThrowsAsync<CatalogAdminException>(() => service.OpenImageAsync(foreign, pending.Id))).Status);
    }

    [Fact]
    public async Task MissingFile_And_NonStoredValues_ReadAsNoImage()
    {
        var product = store.AddProduct(ShopA.Id, ShopA.Name, kits, "Lamp", "LAMP-M1");
        await service.SetImageAsync(Admin, product.Id, Upload(PngBytes, "image/png"), EntityVersion.Of(product.UpdatedAtUtc));
        File.Delete(Path.Combine(images.Root, store.Product(product.Id)!.ImageUrl!));
        Assert.Null(await service.OpenImageAsync(Admin, product.Id));

        // Seed data keeps bundled references; they are returned as they are and never read from disk.
        var seeded = store.AddProduct(ShopA.Id, ShopA.Name, kits, "Incense", "INC-1", imageUrl: "catalog/sandalwood-incense.png");
        Assert.Equal("catalog/sandalwood-incense.png", (await service.GetAsync(Admin, seeded.Id))!.ImageUrl);
        Assert.Null(await service.OpenImageAsync(Admin, seeded.Id));
    }

    [Fact]
    public async Task StorageWriteFailure_Answers503_AndChangesNothing()
    {
        var product = store.AddProduct(ShopA.Id, ShopA.Name, kits, "Lamp", "LAMP-F1");
        images.FailWrites = true;

        var exception = await Assert.ThrowsAsync<CatalogAdminException>(() =>
            service.SetImageAsync(Admin, product.Id, Upload(PngBytes, "image/png"), EntityVersion.Of(product.UpdatedAtUtc)));

        Assert.Equal(("image_storage_unavailable", 503), (exception.Code, exception.Status));
        Assert.Null(store.Product(product.Id)!.ImageUrl);
        Assert.Equal(product.UpdatedAtUtc, store.Product(product.Id)!.UpdatedAtUtc);
        Assert.Empty(images.Keys);
        Assert.DoesNotContain(audit.Entries, e => e.Action == ProductAdministrationService.ImageSetAction);
    }

    [Theory]
    [InlineData("empty", 400, "image_required")]
    [InlineData("svg", 415, "image_type_unsupported")]
    [InlineData("html-as-jpeg", 415, "image_type_unsupported")]
    [InlineData("png-labelled-jpeg", 415, "image_type_unsupported")]
    [InlineData("gif", 415, "image_type_unsupported")]
    [InlineData("too-large", 413, "image_too_large")]
    public async Task InvalidImages_AreRefused_WithNothingStored(string kind, int status, string code)
    {
        var product = store.AddProduct(ShopA.Id, ShopA.Name, kits, "Lamp", "LAMP-2");
        var upload = kind switch
        {
            "empty" => Upload([], "image/png"),
            "svg" => Upload("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"u8.ToArray(), "image/svg+xml"),
            "html-as-jpeg" => Upload("<html><script>alert(1)</script></html>"u8.ToArray(), "image/jpeg"),
            "png-labelled-jpeg" => Upload(PngBytes, "image/jpeg"),
            "gif" => Upload("GIF89a\u0001\u0000\u0001\u0000"u8.ToArray(), "image/gif"),
            _ => new ProductImageUpload(new MemoryStream(new byte[ProductImageRules.MaxBytes + 1]), ProductImageRules.MaxBytes + 1, "image/png")
        };

        var exception = await Assert.ThrowsAsync<CatalogAdminException>(() => service.SetImageAsync(Admin, product.Id, upload, EntityVersion.Of(product.UpdatedAtUtc)));

        Assert.Equal((code, status), (exception.Code, exception.Status));
        Assert.Empty(images.Keys);
        Assert.Null(store.Product(product.Id)!.ImageUrl);
    }

    [Fact]
    public async Task OversizedStream_WithAnUnderstatedLength_IsStillRefused()
    {
        var product = store.AddProduct(ShopA.Id, ShopA.Name, kits, "Lamp", "LAMP-3");
        var bytes = new byte[ProductImageRules.MaxBytes + 10];
        PngBytes.CopyTo(bytes, 0);

        var exception = await Assert.ThrowsAsync<CatalogAdminException>(() =>
            service.SetImageAsync(Admin, product.Id, new ProductImageUpload(new MemoryStream(bytes), 100, "image/png"), EntityVersion.Of(product.UpdatedAtUtc)));
        Assert.Equal(413, exception.Status);
    }

    [Fact]
    public async Task ImageUpload_WithoutStorage_IsUnavailable_AndAStaleVersionLeavesNoObject()
    {
        var product = store.AddProduct(ShopA.Id, ShopA.Name, kits, "Lamp", "LAMP-4");
        images.IsAvailable = false;
        Assert.Equal(503, (await Assert.ThrowsAsync<CatalogAdminException>(() =>
            service.SetImageAsync(Admin, product.Id, Upload(PngBytes, "image/png"), EntityVersion.Of(product.UpdatedAtUtc)))).Status);

        images.IsAvailable = true;
        var racing = CreateService(new RacingProductStore(store));
        Assert.Equal(412, (await Assert.ThrowsAsync<CatalogAdminException>(() =>
            racing.SetImageAsync(Admin, product.Id, Upload(PngBytes, "image/png"), EntityVersion.Of(product.UpdatedAtUtc)))).Status);
        Assert.Empty(images.Keys); // uploaded, then removed because the change was not saved
    }

    [Fact]
    public void Query_RejectsUnknownFilters()
    {
        Assert.Equal(400, Assert.Throws<CatalogAdminException>(() => AdminProductQuery.Create(approval: "live")).Status);
        Assert.Equal(400, Assert.Throws<CatalogAdminException>(() => AdminProductQuery.Create(status: "deleted")).Status);
        Assert.Equal(400, Assert.Throws<CatalogAdminException>(() => AdminProductQuery.Create(sort: "stock")).Status);
        Assert.Equal(ProductApprovalStatus.PendingReview, AdminProductQuery.Create(approval: "pending_review").Approval);
    }

    private static readonly byte[] PngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52];
    private static readonly byte[] JpegBytes = [0xFF, 0xD8, 0xFF, 0xE0, 0, 16, 0x4A, 0x46, 0x49, 0x46, 0];

    private static ProductImageUpload Upload(byte[] bytes, string contentType) => new(new MemoryStream(bytes), bytes.Length, contentType);

    private sealed class Shops(params ShopSnapshot[] shops) : IShopStore
    {
        public Task<ShopSnapshot?> GetShopAsync(Guid shopId, CancellationToken cancellationToken = default) => Task.FromResult(shops.FirstOrDefault(s => s.Id == shopId));
        public Task<PagedResult<ShopOverview>> ListShopsAsync(ShopListQuery query, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ShopOverview?> GetShopOverviewAsync(Guid shopId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ShopSnapshot>> ListShopsOwnedByAsync(Guid ownerUserId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ShopSnapshot>>(shops.Where(s => s.OwnerUserId == ownerUserId).ToArray());

        public Task StageShopCreateAsync(ShopSnapshot shop, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task StageShopUpdateAsync(ShopSnapshot original, ShopSnapshot updated, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>Another request reprices the product after it was read and before the change is saved.</summary>
    private sealed class RacingProductStore(InMemoryCatalogAdminStore inner) : IProductAdminStore
    {
        public Task<PagedResult<ProductSnapshot>> ListProductsAsync(AdminProductQuery query, CancellationToken cancellationToken = default) => inner.ListProductsAsync(query, cancellationToken);
        public Task<ProductSnapshot?> GetProductAsync(Guid id, CancellationToken cancellationToken = default) => inner.GetProductAsync(id, cancellationToken);
        public Task<bool> SkuExistsAsync(Guid shopId, string sku, Guid? excludingId, CancellationToken cancellationToken = default) => inner.SkuExistsAsync(shopId, sku, excludingId, cancellationToken);
        public Task StageProductCreateAsync(ProductSnapshot product, CancellationToken cancellationToken = default) => inner.StageProductCreateAsync(product, cancellationToken);

        public async Task StageProductUpdateAsync(ProductSnapshot original, ProductSnapshot updated, CancellationToken cancellationToken = default)
        {
            var current = inner.Product(original.Id)!;
            await inner.StageProductUpdateAsync(current, current with { Price = current.Price + 1m, UpdatedAtUtc = EntityVersion.Next(current.UpdatedAtUtc, DateTimeOffset.UtcNow) }, cancellationToken);
            await inner.StageProductUpdateAsync(original, updated, cancellationToken);
        }
    }
}
