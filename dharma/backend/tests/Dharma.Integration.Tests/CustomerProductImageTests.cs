using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Integration.Tests;

/// <summary>
/// The customer API with local image storage configured the way developers run it
/// (<c>ProductImageStorage:Provider=Local</c>), pointed at a temporary directory, against its own
/// database on the isolated MySQL server. Both are removed afterwards.
/// </summary>
public sealed class CustomerImageApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string databaseName = $"dharma_it_images_{Guid.NewGuid():N}";

    public string ImageRoot { get; } = Path.Combine(Path.GetTempPath(), $"dharma-customer-images-{Guid.NewGuid():N}");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var (mySql, redis) = Dharma.Tests.Isolation.IsolatedTestInfrastructure.Resolve(databaseName);
        builder.UseEnvironment("Test");
        builder.UseSetting("ConnectionStrings:Default", mySql);
        builder.UseSetting("Redis:ConnectionString", redis);
        builder.UseSetting("ProductImageStorage:Provider", "Local");
        builder.UseSetting("ProductImageStorage:Local:RootPath", ImageRoot);
    }

    public async Task InitializeAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        if (dbContext.Database.GetDbConnection().Database != databaseName)
            throw new InvalidOperationException("Refusing to delete a database that this test run did not name.");
        await dbContext.Database.EnsureDeletedAsync();
        await dbContext.Database.MigrateAsync();
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await using (var scope = Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
            if (dbContext.Database.GetDbConnection().Database == databaseName)
                await dbContext.Database.EnsureDeletedAsync();
        }
        if (Directory.Exists(ImageRoot)) Directory.Delete(ImageRoot, recursive: true);
    }
}

public sealed class CustomerProductImageTests(CustomerImageApiFactory factory) : IClassFixture<CustomerImageApiFactory>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52];
    private readonly HttpClient client = factory.CreateClient();

    [Fact]
    public async Task VisibleProducts_ServeTheirImage_FromTheConfiguredDirectory()
    {
        var (shopId, categoryId) = await SeedShopAsync(shopActive: true, categoryActive: true);
        var (productId, key) = await SeedProductAsync(shopId, categoryId, ProductApprovalStatus.Approved);

        var details = await client.GetFromJsonAsync<JsonElement>($"/api/v1/products/{productId}", JsonOptions);
        var imageUrl = details.GetProperty("imageUrl").GetString()!;
        Assert.Equal(ProductImageKeys.CustomerUrl(productId, key), imageUrl);
        Assert.DoesNotContain(factory.ImageRoot, details.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(factory.ImageRoot, key))); // stored under the configured root

        using var image = await client.GetAsync(imageUrl);
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal("image/png", image.Content.Headers.ContentType?.MediaType);
        Assert.Equal("nosniff", image.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(Png, await image.Content.ReadAsByteArrayAsync());

        var list = await client.GetFromJsonAsync<JsonElement>("/api/v1/products?pageSize=100", JsonOptions);
        Assert.Contains(list.GetProperty("items").EnumerateArray(), item => item.GetProperty("imageUrl").GetString() == imageUrl);
    }

    [Theory]
    [InlineData(ProductApprovalStatus.PendingReview, true, true, true)]
    [InlineData(ProductApprovalStatus.Rejected, true, true, true)]
    [InlineData(ProductApprovalStatus.Approved, false, true, true)]
    [InlineData(ProductApprovalStatus.Approved, true, false, true)]
    [InlineData(ProductApprovalStatus.Approved, true, true, false)]
    public async Task HiddenProducts_DoNotServeTheirImage(ProductApprovalStatus approval, bool productActive, bool categoryActive, bool shopActive)
    {
        var (shopId, categoryId) = await SeedShopAsync(shopActive, categoryActive);
        var (productId, key) = await SeedProductAsync(shopId, categoryId, approval, productActive);

        using var image = await client.GetAsync(ProductImageKeys.CustomerUrl(productId, key));

        Assert.Equal(HttpStatusCode.NotFound, image.StatusCode);
        Assert.Equal("image_not_found", (await image.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task MissingFiles_AndBundledReferences_AnswerAControlled404()
    {
        var (shopId, categoryId) = await SeedShopAsync(shopActive: true, categoryActive: true);
        var (productId, key) = await SeedProductAsync(shopId, categoryId, ProductApprovalStatus.Approved);
        File.Delete(Path.Combine(factory.ImageRoot, key));

        using var missing = await client.GetAsync(ProductImageKeys.CustomerUrl(productId, key));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("application/problem+json", missing.Content.Headers.ContentType?.MediaType);

        // Seed products keep their bundled reference, which the app resolves itself.
        var (seededId, _) = await SeedProductAsync(shopId, categoryId, ProductApprovalStatus.Approved, imageValue: "catalog/marigold-flowers.png");
        var details = await client.GetFromJsonAsync<JsonElement>($"/api/v1/products/{seededId}", JsonOptions);
        Assert.Equal("catalog/marigold-flowers.png", details.GetProperty("imageUrl").GetString());
        using var bundled = await client.GetAsync($"/api/v1/products/{seededId}/image");
        Assert.Equal(HttpStatusCode.NotFound, bundled.StatusCode);
    }

    private async Task<(Guid ShopId, Guid CategoryId)> SeedShopAsync(bool shopActive, bool categoryActive)
    {
        var ownerId = Guid.NewGuid();
        var shopId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        var now = DateTimeOffset.UtcNow;
        var phone = $"+9197{Random.Shared.NextInt64(10_000_000, 99_999_999)}";
        db.IdentityUsers.Add(new IdentityUserRecord { Id = ownerId, PhoneNormalized = phone, PhoneLookupHash = phone, DisplayName = "Owner", IsActive = true, CreatedAt = now, UpdatedAt = now });
        db.PoojaShops.Add(new PoojaShopRecord { Id = shopId, OwnerUserId = ownerId, Name = $"Shop {shopId:N}", IsActive = shopActive, CreatedAtUtc = now, UpdatedAtUtc = now });
        db.ProductCategories.Add(new ProductCategoryRecord { Id = categoryId, Name = $"Category {categoryId:N}", IsActive = categoryActive, CreatedAtUtc = now, UpdatedAtUtc = now });
        await db.SaveChangesAsync();
        return (shopId, categoryId);
    }

    /// <summary>A product whose image is stored through the configured storage (unless a value is given).</summary>
    private async Task<(Guid ProductId, string Key)> SeedProductAsync(Guid shopId, Guid categoryId, ProductApprovalStatus approval, bool active = true, string? imageValue = null)
    {
        var productId = Guid.NewGuid();
        var key = imageValue ?? ProductImageKeys.New(productId, ".png");
        await using var scope = factory.Services.CreateAsyncScope();
        if (imageValue is null)
            await scope.ServiceProvider.GetRequiredService<IProductImageStorage>().SaveAsync(key, Png, "image/png");
        var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        var now = DateTimeOffset.UtcNow;
        db.Products.Add(new ProductRecord
        {
            Id = productId, PoojaShopId = shopId, CategoryId = categoryId, Name = $"Product {productId:N}", Sku = $"SKU-{productId:N}"[..20],
            Price = 10m, Currency = "INR", ImageUrl = key, IsActive = active, IsAvailable = true, ApprovalStatus = approval, CreatedAtUtc = now, UpdatedAtUtc = now
        });
        await db.SaveChangesAsync();
        return (productId, key);
    }
}
