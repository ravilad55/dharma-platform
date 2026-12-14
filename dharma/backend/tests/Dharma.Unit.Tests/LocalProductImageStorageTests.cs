using Dharma.Infrastructure.Media;
using Dharma.PoojaSamagri.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Dharma.Unit.Tests;

/// <summary>The local file-system provider, each test in its own temporary directory.</summary>
public sealed class LocalProductImageStorageTests : IDisposable
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    private readonly string sandbox = Path.Combine(Path.GetTempPath(), $"dharma-storage-tests-{Guid.NewGuid():N}");
    private readonly string root;
    private readonly LocalProductImageStorage storage;

    public LocalProductImageStorageTests()
    {
        root = Path.Combine(sandbox, "nested", "product-images"); // does not exist yet
        storage = new LocalProductImageStorage(root);
    }

    public void Dispose()
    {
        if (Directory.Exists(sandbox)) Directory.Delete(sandbox, recursive: true);
    }

    private static string NewKey(string extension = ".png") => ProductImageKeys.New(Guid.NewGuid(), extension);

    [Fact]
    public void CreatesTheRootDirectory()
    {
        Assert.True(Directory.Exists(root));
        Assert.True(storage.IsAvailable);
    }

    [Fact]
    public async Task SavesOpensAndDeletes()
    {
        var key = NewKey();
        await storage.SaveAsync(key, Png, "image/png");

        await using (var image = await storage.OpenAsync(key))
        {
            Assert.NotNull(image);
            Assert.Equal(("image/png", (long)Png.Length), (image.ContentType, image.Length));
            using var copy = new MemoryStream();
            await image.Content.CopyToAsync(copy);
            Assert.Equal(Png, copy.ToArray());
        }
        Assert.True(File.Exists(Path.Combine(root, key)));
        Assert.Single(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)); // no temporary files left

        await storage.DeleteAsync(key);
        Assert.Null(await storage.OpenAsync(key));
    }

    [Fact]
    public async Task MissingFiles_AreAbsent_NotErrors()
    {
        var key = NewKey(".webp");
        Assert.Null(await storage.OpenAsync(key));
        await storage.DeleteAsync(key); // nothing to delete: no exception
    }

    [Fact]
    public async Task NeverOverwritesAnExistingObject()
    {
        var key = NewKey();
        await storage.SaveAsync(key, Png, "image/png");

        await Assert.ThrowsAnyAsync<IOException>(() => storage.SaveAsync(key, [0xFF, 0xD8, 0xFF], "image/jpeg"));

        Assert.Equal(Png, await File.ReadAllBytesAsync(Path.Combine(root, key)));
        Assert.Single(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("../outside.png")]
    [InlineData("products/../../outside.png")]
    [InlineData("products/00000000-0000-0000-0000-000000000000/../../../outside.png")]
    [InlineData("products\\00000000-0000-0000-0000-000000000000\\00000000-0000-0000-0000-000000000001.png")]
    [InlineData("/etc/passwd")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("products/00000000-0000-0000-0000-000000000000/00000000-0000-0000-0000-000000000001.svg")]
    [InlineData("products/00000000-0000-0000-0000-000000000000/00000000-0000-0000-0000-000000000001.PNG")]
    [InlineData("products/00000000-0000-0000-0000-000000000000/passwd.png")]
    [InlineData("catalog/sandalwood-incense.png")]
    [InlineData("")]
    public async Task RefusesAnythingButServerGeneratedKeys(string key)
    {
        var outside = Path.Combine(sandbox, "outside.png");
        await File.WriteAllBytesAsync(outside, Png);

        await Assert.ThrowsAsync<ArgumentException>(() => storage.SaveAsync(key, Png, "image/png"));
        Assert.Null(await storage.OpenAsync(key));
        await storage.DeleteAsync(key);

        Assert.True(File.Exists(outside)); // nothing outside the root was touched
        Assert.Empty(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void RequiresAnAbsoluteRoot() =>
        Assert.Throws<ArgumentException>(() => new LocalProductImageStorage("relative/images"));

    [Fact]
    public void Keys_AreRandom_AndUrlsNeverRevealTheKeyOrPath()
    {
        var productId = Guid.NewGuid();
        var shopId = Guid.NewGuid();
        var key = ProductImageKeys.New(productId, ".png");
        Assert.NotEqual(key, ProductImageKeys.New(productId, ".png"));
        Assert.True(ProductImageKeys.IsStorageKey(key));

        var version = Path.GetFileNameWithoutExtension(key);
        Assert.Equal($"/api/v1/products/{productId:D}/image?v={version}", ProductImageKeys.CustomerUrl(productId, key));
        Assert.Equal($"/api/v1/admin/products/{productId:D}/image?v={version}", ProductImageKeys.AdminUrl(productId, key));
        Assert.Equal($"/api/v1/partner/shops/{shopId:D}/products/{productId:D}/image?v={version}", ProductImageKeys.PartnerUrl(shopId, productId, key));

        // Values that are not storage keys (bundled seed references, external URLs, none) pass through.
        Assert.Equal("catalog/marigold-flowers.png", ProductImageKeys.CustomerUrl(productId, "catalog/marigold-flowers.png"));
        Assert.Equal("https://cdn.example/x.png", ProductImageKeys.AdminUrl(productId, "https://cdn.example/x.png"));
        Assert.Null(ProductImageKeys.CustomerUrl(productId, null));
    }

    [Fact]
    public void Factory_ResolvesRelativeRootsAgainstTheContentRoot_AndAcceptsAbsoluteOnes()
    {
        var relative = Assert.IsType<LocalProductImageStorage>(ProductImageStorageFactory.Create(
            Config("Local", "storage/images"), new Environment("Development", sandbox)));
        Assert.Equal(Path.Combine(sandbox, "storage", "images"), relative.RootPath);
        Assert.True(Directory.Exists(relative.RootPath));

        var absoluteRoot = Path.Combine(sandbox, "absolute");
        var absolute = Assert.IsType<LocalProductImageStorage>(ProductImageStorageFactory.Create(
            Config("Local", absoluteRoot), new Environment("Test", Path.Combine(sandbox, "elsewhere"))));
        Assert.Equal(absoluteRoot, absolute.RootPath);
    }

    [Fact]
    public void Factory_RefusesUnsafeOrIncompleteConfiguration()
    {
        Assert.IsType<UnavailableProductImageStorage>(ProductImageStorageFactory.Create(Config(null, null), new Environment("Production", sandbox)));
        Assert.Throws<InvalidOperationException>(() => ProductImageStorageFactory.Create(Config("Local", "x"), new Environment("Production", sandbox)));
        Assert.Throws<InvalidOperationException>(() => ProductImageStorageFactory.Create(Config("Local", null), new Environment("Development", sandbox)));
        Assert.Throws<InvalidOperationException>(() => ProductImageStorageFactory.Create(Config("S3", null), new Environment("Development", sandbox)));
    }

    [Fact]
    public async Task UnconfiguredStorage_StoresAndServesNothing()
    {
        var none = new UnavailableProductImageStorage();
        Assert.False(none.IsAvailable);
        Assert.Null(await none.OpenAsync(NewKey()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => none.SaveAsync(NewKey(), Png, "image/png"));
    }

    private static IConfiguration Config(string? provider, string? rootPath) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ProductImageStorage:Provider"] = provider,
            ["ProductImageStorage:Local:RootPath"] = rootPath
        })
        .Build();

    private sealed class Environment(string name, string contentRoot) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "tests";
        public string ContentRootPath { get; set; } = contentRoot;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
