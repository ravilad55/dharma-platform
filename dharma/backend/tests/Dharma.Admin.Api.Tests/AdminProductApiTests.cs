using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Auditing;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Admin.Api.Tests;

/// <summary>Product management API (admin and shop owner) on the database-free admin host.</summary>
public sealed class AdminProductApiTests(AdminApiFactory factory) : IClassFixture<AdminApiFactory>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 16, 0x4A, 0x46, 0x49, 0x46, 0];
    private readonly HttpClient client = factory.CreateClient();
    private InMemoryAdminAuditTrail Audit => factory.Services.GetRequiredService<InMemoryAdminAuditTrail>();

    [Fact]
    public async Task OwnerSubmits_AdminReviews_AndOnlyApprovedProductsBecomeCustomerVisible()
    {
        var (owner, shopId) = await OwnerWithShopAsync("+919440000001");
        var admin = await TokenAsync("+919440000002", RoleCodes.Admin);
        var category = factory.Catalog.AddCategory($"Lamps {Guid.NewGuid():N}");

        using var categories = await SendAsync(HttpMethod.Get, $"/api/v1/partner/shops/{shopId}/product-categories", owner);
        Assert.Equal(HttpStatusCode.OK, categories.StatusCode);

        using var created = await SendAsync(HttpMethod.Post, $"/api/v1/partner/shops/{shopId}/products", owner,
            new { categoryId = category.Id, name = "Brass diya", description = "Hand made", sku = "BD-1", price = 349.00m, isAvailable = true, shopId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var product = await ReadAsync(created);
        Assert.Equal((shopId, "pending_review", false), (product.ShopId, product.ApprovalStatus, product.IsCustomerVisible));
        Assert.Equal($"\"{product.Version}\"", created.Headers.ETag!.Tag);

        // Owners cannot review; there is no partner review route and the admin route refuses them.
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, $"/api/v1/admin/products/{product.Id}/approve", owner, ifMatch: product.Version)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, $"/api/v1/partner/shops/{shopId}/products/{product.Id}/approve", owner, ifMatch: product.Version)).StatusCode);

        var queue = await ListAsync(admin, "/api/v1/admin/products?approval=pending_review&pageSize=100");
        Assert.Contains(queue.Items, item => item.Id == product.Id);

        using var approved = await SendAsync(HttpMethod.Post, $"/api/v1/admin/products/{product.Id}/approve", admin, ifMatch: product.Version);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var live = await ReadAsync(approved);
        Assert.Equal(("approved", true), (live.ApprovalStatus, live.IsCustomerVisible));
        Assert.Contains(Audit.Entries, e => e.Action == ProductAdministrationService.ApproveAction && e.TargetId == product.Id.ToString() && e.Outcome == AdminAuditOutcome.Succeeded);

        // A price change by the owner keeps it live; a new name needs review again.
        var repriced = await ReadAsync(await SendAsync(HttpMethod.Put, $"/api/v1/partner/shops/{shopId}/products/{product.Id}", owner,
            new { categoryId = category.Id, name = "Brass diya", description = "Hand made", sku = "BD-1", price = 399.00m, isAvailable = true }, live.Version));
        Assert.Equal(("approved", 399.00m), (repriced.ApprovalStatus, repriced.Price));
        var renamed = await ReadAsync(await SendAsync(HttpMethod.Put, $"/api/v1/partner/shops/{shopId}/products/{product.Id}", owner,
            new { categoryId = category.Id, name = "Brass diya (large)", description = "Hand made", sku = "BD-1", price = 399.00m, isAvailable = true }, repriced.Version));
        Assert.Equal("pending_review", renamed.ApprovalStatus);

        using var rejected = await SendAsync(HttpMethod.Post, $"/api/v1/admin/products/{product.Id}/reject", admin, ifMatch: renamed.Version);
        Assert.Equal("rejected", (await ReadAsync(rejected)).ApprovalStatus);
    }

    [Fact]
    public async Task AdminCreatesForAShop_EditsDeactivates_AndSeesInactiveProducts()
    {
        var admin = await TokenAsync("+919440000011", RoleCodes.Admin);
        var (_, shopId) = await OwnerWithShopAsync("+919440000012");
        var category = factory.Catalog.AddCategory($"Kits {Guid.NewGuid():N}");

        using var missingShop = await SendAsync(HttpMethod.Post, "/api/v1/admin/products", admin, new { categoryId = category.Id, name = "Kit", sku = "K-1", price = 10m });
        Assert.Equal(HttpStatusCode.BadRequest, missingShop.StatusCode);
        Assert.Contains("shopId", await ErrorFieldsAsync(missingShop));

        using var invalid = await SendAsync(HttpMethod.Post, "/api/v1/admin/products", admin, new { shopId, categoryId = category.Id, name = "", sku = "bad sku", price = 0m });
        Assert.Equal(["name", "price", "sku"], (await ErrorFieldsAsync(invalid)).Order(StringComparer.Ordinal));

        var product = await ReadAsync(await SendAsync(HttpMethod.Post, "/api/v1/admin/products", admin,
            new { shopId, categoryId = category.Id, name = "Navratri kit", sku = "NK-1", price = 999.99m, isAvailable = true }));
        Assert.Equal(("approved", shopId), (product.ApprovalStatus, product.ShopId));

        using var duplicate = await SendAsync(HttpMethod.Post, "/api/v1/admin/products", admin, new { shopId, categoryId = category.Id, name = "Other", sku = "nk-1", price = 5m });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var inactive = await ReadAsync(await SendAsync(HttpMethod.Post, $"/api/v1/admin/products/{product.Id}/deactivate", admin, ifMatch: product.Version));
        Assert.Equal((false, false), (inactive.IsActive, inactive.IsCustomerVisible));
        Assert.Contains((await ListAsync(admin, $"/api/v1/admin/products?shopId={shopId}&status=inactive")).Items, item => item.Id == product.Id);
        Assert.DoesNotContain((await ListAsync(admin, $"/api/v1/admin/products?shopId={shopId}&status=active")).Items, item => item.Id == product.Id);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, $"/api/v1/admin/products/{product.Id}", admin)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Get, "/api/v1/admin/products?approval=live", admin)).StatusCode);
    }

    [Fact]
    public async Task ConcurrentEdits_ByAdminAndOwner_NeverOverwriteSilently()
    {
        var (owner, shopId) = await OwnerWithShopAsync("+919440000021");
        var admin = await TokenAsync("+919440000022", RoleCodes.Admin);
        var category = factory.Catalog.AddCategory($"Incense {Guid.NewGuid():N}");
        var product = factory.Catalog.AddProduct(shopId, "Owner shop", category, "Sandal agarbatti", "SA-1", price: 50m);
        var loaded = EntityVersion.Of(product.UpdatedAtUtc);

        var ownerEdit = await SendAsync(HttpMethod.Put, $"/api/v1/partner/shops/{shopId}/products/{product.Id}", owner,
            new { categoryId = category.Id, name = "Sandal agarbatti", sku = "SA-1", price = 55m, isAvailable = true }, loaded);
        Assert.Equal(HttpStatusCode.OK, ownerEdit.StatusCode);

        using var adminEdit = await SendAsync(HttpMethod.Put, $"/api/v1/admin/products/{product.Id}", admin,
            new { categoryId = category.Id, name = "Sandal agarbatti", sku = "SA-1", price = 45m, isAvailable = true }, loaded);
        Assert.Equal(HttpStatusCode.PreconditionFailed, adminEdit.StatusCode);
        Assert.Equal(55m, factory.Catalog.Product(product.Id)!.Price);

        using var noVersion = await SendAsync(HttpMethod.Post, $"/api/v1/admin/products/{product.Id}/deactivate", admin);
        Assert.Equal(HttpStatusCode.PreconditionRequired, noVersion.StatusCode);
        Assert.Contains(Audit.Entries, e => e.TargetId == product.Id.ToString() && e.Outcome == AdminAuditOutcome.Denied && e.Reason == "version_mismatch");
    }

    [Fact]
    public async Task ImageUpload_ValidatesTheFile_AndStoresItUnderARandomKey()
    {
        var (owner, shopId) = await OwnerWithShopAsync("+919440000031");
        var category = factory.Catalog.AddCategory($"Flowers {Guid.NewGuid():N}");
        var product = factory.Catalog.AddProduct(shopId, "Owner shop", category, "Marigold garland", "MG-1");
        var url = $"/api/v1/partner/shops/{shopId}/products/{product.Id}/image";
        var version = EntityVersion.Of(product.UpdatedAtUtc);

        using var script = await UploadAsync(url, owner, "<svg onload=alert(1)>"u8.ToArray(), "image/svg+xml", "x.svg", version);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, script.StatusCode);
        using var htmlAsJpeg = await UploadAsync(url, owner, "<html><script>alert(1)</script></html>"u8.ToArray(), "image/jpeg", "photo.jpg", version);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, htmlAsJpeg.StatusCode);
        using var pngAsJpeg = await UploadAsync(url, owner, Png, "image/jpeg", "photo.jpg", version);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, pngAsJpeg.StatusCode);
        var oversized = new byte[ProductImageRules.MaxBytes + 1];
        Png.CopyTo(oversized, 0);
        using var tooLarge = await UploadAsync(url, owner, oversized, "image/png", "big.png", version);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        using var none = await UploadAsync(url, owner, null, null, null, version);
        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        Assert.Empty(factory.Images.Keys);

        using var uploaded = await UploadAsync(url, owner, Png, "image/png", "../../etc/passwd.png", version);
        Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        var withImage = await ReadAsync(uploaded);
        var key = factory.Catalog.Product(product.Id)!.ImageUrl!;
        Assert.True(ProductImageKeys.IsStorageKey(key)); // a relative key in the database, never a path
        Assert.Equal([key], factory.Images.Keys);
        Assert.Equal(ProductImageKeys.PartnerUrl(shopId, product.Id, key), withImage.ImageUrl);
        Assert.DoesNotContain("passwd", withImage.ImageUrl, StringComparison.Ordinal); // the client's file name is never used
        Assert.DoesNotContain(Path.GetFileName(factory.Images.Root), withImage.ImageUrl, StringComparison.OrdinalIgnoreCase); // no physical path
        Assert.Equal("pending_review", withImage.ApprovalStatus);

        // The owner reads it back through the URL they were given.
        using (var read = await SendAsync(HttpMethod.Get, withImage.ImageUrl!, owner))
        {
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            Assert.Equal("image/png", read.Content.Headers.ContentType?.MediaType);
            Assert.Equal("nosniff", read.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal(Png, await read.Content.ReadAsByteArrayAsync());
        }

        // Administrators read it through their own endpoint.
        var admin = await TokenAsync("+919440000032", RoleCodes.Admin);
        using var adminView = await SendAsync(HttpMethod.Get, $"/api/v1/admin/products/{product.Id}", admin);
        var adminUrl = (await ReadAsync(adminView)).ImageUrl!;
        Assert.Equal(ProductImageKeys.AdminUrl(product.Id, key), adminUrl);
        using (var adminRead = await SendAsync(HttpMethod.Get, adminUrl, admin))
            Assert.Equal(HttpStatusCode.OK, adminRead.StatusCode);

        // Replacing keeps exactly one file: the new one.
        using var replaced = await UploadAsync(url, owner, Jpeg, "image/jpeg", "same-name.png", withImage.Version);
        var afterReplace = await ReadAsync(replaced);
        var newKey = factory.Catalog.Product(product.Id)!.ImageUrl!;
        Assert.NotEqual(key, newKey);
        Assert.Equal([newKey], factory.Images.Keys);

        // A file that went missing on disk answers a controlled 404.
        File.Delete(Path.Combine(factory.Images.Root, newKey));
        using (var missing = await SendAsync(HttpMethod.Get, afterReplace.ImageUrl!, owner))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            Assert.Equal("image_not_found", await CodeAsync(missing));
        }

        using var removed = await SendAsync(HttpMethod.Delete, url, owner, ifMatch: afterReplace.Version);
        Assert.Null((await ReadAsync(removed)).ImageUrl);
        Assert.Null(factory.Catalog.Product(product.Id)!.ImageUrl);
        Assert.Empty(factory.Images.Keys);
    }

    [Fact]
    public async Task ProductImages_AreNeverServedToAnotherShopOwner()
    {
        var (owner, shopId) = await OwnerWithShopAsync("+919440000041");
        var (otherOwner, otherShopId) = await OwnerWithShopAsync("+919440000042");
        var category = factory.Catalog.AddCategory($"Kits {Guid.NewGuid():N}");
        var product = factory.Catalog.AddProduct(shopId, "Owner shop", category, "Unreviewed kit", "UK-1", approval: ProductApprovalStatus.PendingReview);
        using var uploaded = await UploadAsync($"/api/v1/partner/shops/{shopId}/products/{product.Id}/image", owner, Png, "image/png", "kit.png", EntityVersion.Of(product.UpdatedAtUtc));
        Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);

        // Through the product's own shop route (not theirs) and through their own shop route.
        using var viaForeignShop = await SendAsync(HttpMethod.Get, $"/api/v1/partner/shops/{shopId}/products/{product.Id}/image", otherOwner);
        Assert.Equal(HttpStatusCode.NotFound, viaForeignShop.StatusCode);
        using var viaOwnShop = await SendAsync(HttpMethod.Get, $"/api/v1/partner/shops/{otherShopId}/products/{product.Id}/image", otherOwner);
        Assert.Equal(HttpStatusCode.NotFound, viaOwnShop.StatusCode);
        Assert.Equal("image_not_found", await CodeAsync(viaOwnShop));
        // The admin route is closed to shop owners.
        using var viaAdmin = await SendAsync(HttpMethod.Get, $"/api/v1/admin/products/{product.Id}/image", otherOwner);
        Assert.Equal(HttpStatusCode.Forbidden, viaAdmin.StatusCode);
        // And there is no static file route to the storage directory, even for a signed-in user.
        using var direct = await SendAsync(HttpMethod.Get, $"/media/{factory.Catalog.Product(product.Id)!.ImageUrl}", owner);
        Assert.Equal(HttpStatusCode.NotFound, direct.StatusCode);
    }

    [Fact]
    public async Task StorageFailure_Answers503_WithNothingSaved()
    {
        var (owner, shopId) = await OwnerWithShopAsync("+919440000051");
        var category = factory.Catalog.AddCategory($"Lamps {Guid.NewGuid():N}");
        var product = factory.Catalog.AddProduct(shopId, "Owner shop", category, "Lamp", "LP-1");
        factory.Images.FailWrites = true;
        try
        {
            using var response = await UploadAsync($"/api/v1/partner/shops/{shopId}/products/{product.Id}/image", owner, Png, "image/png", "lamp.png", EntityVersion.Of(product.UpdatedAtUtc));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("image_storage_unavailable", await CodeAsync(response));
            Assert.DoesNotContain("disk", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
            Assert.Null(factory.Catalog.Product(product.Id)!.ImageUrl);
        }
        finally
        {
            factory.Images.FailWrites = false;
        }
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private sealed record ProductPage(AdminProductDto[] Items, int TotalCount);

    private async Task<(string Token, Guid ShopId)> OwnerWithShopAsync(string phone)
    {
        var owner = await factory.SeedUserAsync(phone, RoleCodes.PoojaShop);
        var shopId = Guid.NewGuid();
        factory.Shops.Add(shopId, owner.Id, "Owner shop");
        return (AdminApiFactory.MintAccessToken(owner, await factory.SeedSessionAsync(owner), AuthPolicyOptions.AdminAudience, RoleCodes.PoojaShop), shopId);
    }

    private async Task<string> TokenAsync(string phone, string role)
    {
        var user = await factory.SeedUserAsync(phone, role);
        return AdminApiFactory.MintAccessToken(user, await factory.SeedSessionAsync(user), AuthPolicyOptions.AdminAudience, role);
    }

    private async Task<ProductPage> ListAsync(string token, string url)
    {
        using var response = await SendAsync(HttpMethod.Get, url, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ProductPage>(JsonOptions))!;
    }

    private static async Task<AdminProductDto> ReadAsync(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<AdminProductDto>(JsonOptions))!;
    }

    private static async Task<string[]> ErrorFieldsAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("errors").EnumerateObject().Select(property => property.Name).ToArray();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string token, object? body = null, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", $"\"{ifMatch}\"");
        if (body is not null) request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> UploadAsync(string url, string token, byte[]? bytes, string? contentType, string? fileName, string ifMatch)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{ifMatch}\"");
        var form = new MultipartFormDataContent();
        if (bytes is not null)
        {
            var file = new ByteArrayContent(bytes);
            file.Headers.ContentType = new MediaTypeHeaderValue(contentType!);
            form.Add(file, "file", fileName!);
        }
        else form.Add(new StringContent("nothing"), "note");
        request.Content = form;
        return await client.SendAsync(request);
    }
}
