using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Persistence;
using Dharma.Order.Application;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Catalog administration against the isolated MySQL test server: the UpdatedAtUtc concurrency
/// token, the unique indexes, the ApprovalStatus migration default, customer visibility and the
/// audit records, end to end through the API and the real EF Core stores.
/// </summary>
public sealed class CatalogAdminMySqlTests(AdminMySqlFactory factory) : IClassFixture<AdminMySqlFactory>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task OwnerAndAdmin_ThroughTheApi_ModerationDecidesCustomerVisibility()
    {
        const string adminPhone = "+919710000001";
        const string ownerPhone = "+919710000002";
        const string otherOwnerPhone = "+919710000003";
        await SeedUserAsync(adminPhone, RoleCodes.Admin);
        var ownerId = await SeedUserAsync(ownerPhone, RoleCodes.PoojaShop);
        var otherOwnerId = await SeedUserAsync(otherOwnerPhone, RoleCodes.PoojaShop);
        var shopId = await SeedShopAsync(ownerId, "Owner shop");
        await SeedShopAsync(otherOwnerId, "Other shop");
        var client = factory.CreateClient();
        var admin = await LoginAsync(client, adminPhone);
        var owner = await LoginAsync(client, ownerPhone);
        var otherOwner = await LoginAsync(client, otherOwnerPhone);

        var category = await ReadAsync<AdminCategoryDto>(await SendAsync(client, HttpMethod.Post, "/api/v1/admin/product-categories", admin, new { name = "Puja thali", sortOrder = 1 }));
        var product = await ReadAsync<AdminProductDto>(await SendAsync(client, HttpMethod.Post, $"/api/v1/partner/shops/{shopId}/products", owner,
            new { categoryId = category.Id, name = "Silver thali", sku = "TH-1", price = 1499.00m, isAvailable = true }));
        Assert.Equal("pending_review", product.ApprovalStatus);
        Assert.Null(await CustomerProductAsync(product.Id));
        Assert.False(await AddableToCartAsync(product.Id));

        // Another owner: answered as missing, nothing changes, the attempt is recorded.
        using var intrusion = await SendAsync(client, HttpMethod.Put, $"/api/v1/partner/shops/{shopId}/products/{product.Id}", otherOwner,
            new { categoryId = category.Id, name = "Hijacked", sku = "TH-1", price = 1m, isAvailable = true }, product.Version);
        Assert.Equal(HttpStatusCode.NotFound, intrusion.StatusCode);

        var approved = await ReadAsync<AdminProductDto>(await SendAsync(client, HttpMethod.Post, $"/api/v1/admin/products/{product.Id}/approve", admin, ifMatch: product.Version));
        Assert.Equal("Silver thali", (await CustomerProductAsync(product.Id))?.Name);
        Assert.True(await AddableToCartAsync(product.Id));

        // Deactivating the category hides its products from customers, not from administrators.
        var categoryNow = await ReadAsync<AdminCategoryDto>(await SendAsync(client, HttpMethod.Get, $"/api/v1/admin/product-categories/{category.Id}", admin));
        Assert.Equal((1, 1), (categoryNow.ProductCount, categoryNow.ActiveProductCount));
        var inactiveCategory = await ReadAsync<AdminCategoryDto>(await SendAsync(client, HttpMethod.Post, $"/api/v1/admin/product-categories/{category.Id}/deactivate", admin, ifMatch: categoryNow.Version));
        Assert.Null(await CustomerProductAsync(product.Id));
        await ExecuteAsync(async db => Assert.DoesNotContain(await new PoojaSamagriCatalogQueryService(db).GetCategoriesAsync(), c => c.Id == category.Id));
        var adminView = await ReadAsync<AdminProductDto>(await SendAsync(client, HttpMethod.Get, $"/api/v1/admin/products/{product.Id}", admin));
        Assert.Equal((false, false), (adminView.CategoryIsActive, adminView.IsCustomerVisible));
        await ReadAsync<AdminCategoryDto>(await SendAsync(client, HttpMethod.Post, $"/api/v1/admin/product-categories/{category.Id}/activate", admin, ifMatch: inactiveCategory.Version));

        await ExecuteAsync(async db =>
        {
            var record = await db.Products.AsNoTracking().SingleAsync(p => p.Id == product.Id);
            Assert.Equal(("Silver thali", shopId, ProductApprovalStatus.Approved), (record.Name, record.PoojaShopId, record.ApprovalStatus));
            Assert.Equal(approved.UpdatedAtUtc, record.UpdatedAtUtc); // the version round-trips through datetime(6)
            var audit = await db.AdminAuditEvents.AsNoTracking().Where(e => e.TargetId == product.Id.ToString()).ToListAsync();
            Assert.Contains(audit, e => e.Action == ProductAdministrationService.CreateAction && e.Outcome == AdminAuditOutcome.Succeeded && e.ActorUserId == ownerId);
            Assert.Contains(audit, e => e.Action == ProductAdministrationService.UpdateAction && e.Outcome == AdminAuditOutcome.Denied && e.Reason == "shop_not_owned" && e.ActorUserId == otherOwnerId);
            Assert.Contains(audit, e => e.Action == ProductAdministrationService.ApproveAction && e.Outcome == AdminAuditOutcome.Succeeded);
        });
    }

    [Fact]
    public async Task ConcurrencyToken_RefusesAnEditThatRacedAnotherWrite_OnMySql()
    {
        var ownerId = await SeedUserAsync("+919710000011", RoleCodes.PoojaShop);
        var shopId = await SeedShopAsync(ownerId, "Race shop");
        var (categoryId, productId) = await SeedCatalogAsync(shopId, "Race category", "RACE-1");
        var admin = ProductAccess.Administrator(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "mysql-race-1"));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        var before = await new EfProductAdminStore(db).GetProductAsync(productId);
        var service = ProductService(scope, new ConcurrentWriterStore(new EfProductAdminStore(db), factory));

        var exception = await Assert.ThrowsAsync<CatalogAdminException>(() => service.UpdateAsync(admin, productId,
            new ProductInput(categoryId, "Race product", null, "RACE-1", 99m, true), EntityVersion.Of(before!.UpdatedAtUtc)));

        Assert.Equal(("version_mismatch", 412), (exception.Code, exception.Status));
        await ExecuteAsync(async check =>
        {
            Assert.Equal(11m, (await check.Products.AsNoTracking().SingleAsync(p => p.Id == productId)).Price); // the other writer's change survived
            var records = await check.AdminAuditEvents.AsNoTracking().Where(e => e.CorrelationId == "mysql-race-1").ToListAsync();
            var record = Assert.Single(records);
            Assert.Equal((AdminAuditOutcome.Denied, "version_mismatch"), (record.Outcome, record.Reason));
        });
    }

    [Fact]
    public async Task UniqueIndexes_TurnRacingDuplicatesIntoConflicts()
    {
        var ownerId = await SeedUserAsync("+919710000021", RoleCodes.PoojaShop);
        var shopId = await SeedShopAsync(ownerId, "Duplicate shop");
        var (categoryId, _) = await SeedCatalogAsync(shopId, "Duplicate category", "DUP-1");
        var admin = ProductAccess.Administrator(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "mysql-dup-1"));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        // The pre-check misses the other row (as in a race); the (PoojaShopId, Sku) index still refuses it.
        var service = ProductService(scope, new BlindSkuStore(new EfProductAdminStore(db)));
        var exception = await Assert.ThrowsAsync<CatalogAdminException>(() =>
            service.CreateAsync(admin, new ProductInput(categoryId, "Second", null, "DUP-1", 5m, true, shopId)));
        Assert.Equal(("sku_taken", 409), (exception.Code, exception.Status));
        await ExecuteAsync(async check => Assert.Equal(1, await check.Products.CountAsync(p => p.PoojaShopId == shopId)));
    }

    [Fact]
    public async Task MigrationDefault_KeepsExistingProductsLive_AndCategoryVersionsRoundTrip()
    {
        var ownerId = await SeedUserAsync("+919710000031", RoleCodes.PoojaShop);
        var shopId = await SeedShopAsync(ownerId, "Legacy shop");
        var categoryId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        await ExecuteAsync(async db =>
        {
            await db.Database.ExecuteSqlAsync($"INSERT INTO product_categories (Id, Name, SortOrder, IsActive, CreatedAtUtc, UpdatedAtUtc) VALUES ({categoryId}, 'Legacy category', 0, 1, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6))");
            // Written without ApprovalStatus, like rows that existed before the migration.
            await db.Database.ExecuteSqlAsync($"INSERT INTO products (Id, PoojaShopId, CategoryId, Name, Price, Currency, Sku, IsActive, IsAvailable, CreatedAtUtc, UpdatedAtUtc) VALUES ({productId}, {shopId}, {categoryId}, 'Legacy diya', 20, 'INR', 'LEG-1', 1, 1, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6))");
        });
        await ExecuteAsync(async db => Assert.Equal(ProductApprovalStatus.Approved, (await db.Products.AsNoTracking().SingleAsync(p => p.Id == productId)).ApprovalStatus));
        Assert.Equal("Legacy diya", (await CustomerProductAsync(productId))?.Name);

        await using var scope = factory.Services.CreateAsyncScope();
        var categories = scope.ServiceProvider.GetRequiredService<ICategoryAdministrationService>();
        var actor = new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "mysql-category-1");
        var loaded = (await categories.GetAsync(categoryId))!;
        var renamed = await categories.UpdateAsync(actor, categoryId, new CategoryInput("Legacy lamps", null, 2), loaded.Version);
        await using var second = factory.Services.CreateAsyncScope();
        var stale = await Assert.ThrowsAsync<CatalogAdminException>(() =>
            second.ServiceProvider.GetRequiredService<ICategoryAdministrationService>().UpdateAsync(actor, categoryId, new CategoryInput("Other", null, 2), loaded.Version));
        Assert.Equal(412, stale.Status);
        Assert.Equal(renamed.Version, (await second.ServiceProvider.GetRequiredService<ICategoryAdministrationService>().GetAsync(categoryId))!.Version);
    }

    private static ProductAdministrationService ProductService(AsyncServiceScope scope, IProductAdminStore store) => new(
        store,
        scope.ServiceProvider.GetRequiredService<IShopStore>(),
        scope.ServiceProvider.GetRequiredService<ICategoryAdminStore>(),
        scope.ServiceProvider.GetRequiredService<IProductImageStorage>(),
        scope.ServiceProvider.GetRequiredService<AuditedCatalogOperation>(),
        NullLogger<ProductAdministrationService>.Instance);

    /// <summary>Another request reprices the product (in its own connection) after the read and before the save.</summary>
    private sealed class ConcurrentWriterStore(IProductAdminStore inner, AdminMySqlFactory host) : IProductAdminStore
    {
        public Task<PagedResult<ProductSnapshot>> ListProductsAsync(AdminProductQuery query, CancellationToken cancellationToken = default) => inner.ListProductsAsync(query, cancellationToken);
        public Task<ProductSnapshot?> GetProductAsync(Guid id, CancellationToken cancellationToken = default) => inner.GetProductAsync(id, cancellationToken);
        public Task<bool> SkuExistsAsync(Guid shopId, string sku, Guid? excludingId, CancellationToken cancellationToken = default) => inner.SkuExistsAsync(shopId, sku, excludingId, cancellationToken);
        public Task StageProductCreateAsync(ProductSnapshot product, CancellationToken cancellationToken = default) => inner.StageProductCreateAsync(product, cancellationToken);

        public async Task StageProductUpdateAsync(ProductSnapshot original, ProductSnapshot updated, CancellationToken cancellationToken = default)
        {
            await using (var other = host.Services.CreateAsyncScope())
            {
                var db = other.ServiceProvider.GetRequiredService<DharmaDbContext>();
                var next = EntityVersion.Next(original.UpdatedAtUtc, DateTimeOffset.UtcNow);
                await db.Products.Where(p => p.Id == original.Id)
                    .ExecuteUpdateAsync(p => p.SetProperty(x => x.Price, 11m).SetProperty(x => x.UpdatedAtUtc, next), cancellationToken);
            }
            await inner.StageProductUpdateAsync(original, updated, cancellationToken);
        }
    }

    private sealed class BlindSkuStore(IProductAdminStore inner) : IProductAdminStore
    {
        public Task<PagedResult<ProductSnapshot>> ListProductsAsync(AdminProductQuery query, CancellationToken cancellationToken = default) => inner.ListProductsAsync(query, cancellationToken);
        public Task<ProductSnapshot?> GetProductAsync(Guid id, CancellationToken cancellationToken = default) => inner.GetProductAsync(id, cancellationToken);
        public Task<bool> SkuExistsAsync(Guid shopId, string sku, Guid? excludingId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task StageProductCreateAsync(ProductSnapshot product, CancellationToken cancellationToken = default) => inner.StageProductCreateAsync(product, cancellationToken);
        public Task StageProductUpdateAsync(ProductSnapshot original, ProductSnapshot updated, CancellationToken cancellationToken = default) => inner.StageProductUpdateAsync(original, updated, cancellationToken);
    }

    private async Task<ProductDetailsDto?> CustomerProductAsync(Guid productId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await new PoojaSamagriCatalogQueryService(scope.ServiceProvider.GetRequiredService<DharmaDbContext>()).GetProductAsync(productId);
    }

    private async Task<bool> AddableToCartAsync(Guid productId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var data = await scope.ServiceProvider.GetRequiredService<ICartStore>().GetProductAsync(productId, CancellationToken.None);
        return data?.IsAvailable == true;
    }

    private async Task<Guid> SeedShopAsync(Guid ownerId, string name)
    {
        var id = Guid.NewGuid();
        await ExecuteAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            db.PoojaShops.Add(new PoojaShopRecord { Id = id, OwnerUserId = ownerId, Name = name, IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now });
            await db.SaveChangesAsync();
        });
        return id;
    }

    private async Task<(Guid CategoryId, Guid ProductId)> SeedCatalogAsync(Guid shopId, string categoryName, string sku)
    {
        var categoryId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        await ExecuteAsync(async db =>
        {
            var now = EntityVersion.Truncate(DateTimeOffset.UtcNow);
            db.ProductCategories.Add(new ProductCategoryRecord { Id = categoryId, Name = categoryName, IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now });
            db.Products.Add(new ProductRecord { Id = productId, PoojaShopId = shopId, CategoryId = categoryId, Name = "Seeded", Sku = sku, Price = 10m, IsActive = true, IsAvailable = true, CreatedAtUtc = now, UpdatedAtUtc = now });
            await db.SaveChangesAsync();
        });
        return (categoryId, productId);
    }

    private async Task<Guid> SeedUserAsync(string phone, string roleCode)
    {
        var id = Guid.NewGuid();
        await ExecuteAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            db.IdentityUsers.Add(new IdentityUserRecord { Id = id, PhoneNormalized = phone, PhoneLookupHash = phone, DisplayName = "Seeded", IsActive = true, CreatedAt = now, UpdatedAt = now });
            var role = roleCode == RoleCodes.Admin ? Role.Admin : roleCode == RoleCodes.PoojaShop ? Role.PoojaShop : Role.Customer;
            if (!await db.IdentityRoles.AnyAsync(r => r.Code == roleCode))
                db.IdentityRoles.Add(new IdentityRoleRecord { Id = role.Id, Code = role.Code, Description = role.Description });
            await db.SaveChangesAsync();
            db.IdentityUserRoles.Add(new IdentityUserRoleRecord { UserId = id, RoleId = role.Id, AssignedAt = now });
            await db.SaveChangesAsync();
        });
        return id;
    }

    private async Task ExecuteAsync(Func<DharmaDbContext, Task> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<DharmaDbContext>());
    }

    private async Task<string> LoginAsync(HttpClient client, string phone)
    {
        var request = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = phone, deviceId = "catalog-mysql" });
        var challenge = await request.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.True(factory.Otp.TryGetOtp(phone, out var otp));
        var verify = await client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { challengeId = challenge.GetProperty("challengeId").GetGuid(), phoneNumber = phone, otp, deviceId = "catalog-mysql" });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        return (await verify.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("accessToken").GetString()!;
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        using (response)
        {
            Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            return (await response.Content.ReadFromJsonAsync<T>(JsonOptions))!;
        }
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, string token, object? body = null, string? ifMatch = null)
    {
        var message = new HttpRequestMessage(method, url);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (ifMatch is not null) message.Headers.TryAddWithoutValidation("If-Match", $"\"{ifMatch}\"");
        if (body is not null) message.Content = JsonContent.Create(body);
        return client.SendAsync(message);
    }
}
