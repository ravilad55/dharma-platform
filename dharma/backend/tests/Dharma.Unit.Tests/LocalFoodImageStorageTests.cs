using Dharma.Infrastructure.Media;
using Dharma.Restaurant.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Dharma.Unit.Tests;

/// <summary>Pictures of dishes: the local storage, its names, and the choice of the provider.</summary>
public sealed class LocalFoodImageStorageTests : IDisposable
{
    private static readonly byte[] Content = [1, 2, 3];
    private const string Original = "food-items/11111111-1111-1111-1111-111111111111/11111111-1111-1111-1111-111111111111.jpg";
    private readonly string sandbox = Path.Combine(Path.GetTempPath(), $"dharma-food-storage-tests-{Guid.NewGuid():N}");
    private readonly string root;
    private readonly LocalFoodImageStorage storage;

    public LocalFoodImageStorageTests()
    {
        root = Path.Combine(sandbox, "food-images");
        storage = new LocalFoodImageStorage(root);
    }

    public void Dispose()
    {
        if (Directory.Exists(sandbox)) Directory.Delete(sandbox, recursive: true);
    }

    [Fact]
    public async Task SavesOpensAndDeletes_WithoutOverwritingOrLeavingTemporaryFiles()
    {
        var key = FoodImageKeys.FileOf(FoodImageKeys.New(Guid.NewGuid()), FoodImageSize.Small);
        await storage.SaveAsync(key, Content, "image/webp");
        await Assert.ThrowsAsync<IOException>(() => storage.SaveAsync(key, [1], "image/webp"));
        await using (var image = await storage.OpenAsync(key))
        {
            using var copy = new MemoryStream();
            await image!.Content.CopyToAsync(copy);
            Assert.Equal(("image/webp", (long)Content.Length), (image.ContentType, image.Length));
            Assert.Equal(Content, copy.ToArray());
        }
        Assert.Single(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories));
        await storage.DeleteAsync(key);
        await storage.DeleteAsync(key);
        Assert.Null(await storage.OpenAsync(key));
    }

    [Theory]
    [InlineData("../secret.png")]
    [InlineData("food-items/../../secret.png")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("products/11111111-1111-1111-1111-111111111111/11111111-1111-1111-1111-111111111111.png")]
    [InlineData("food-pictures/../../secret.png")]
    [InlineData("food-pictures/11111111-1111-1111-1111-111111111111/11111111-1111-1111-1111-111111111111")]
    [InlineData("food-pictures/11111111-1111-1111-1111-111111111111/11111111-1111-1111-1111-111111111111-huge.webp")]
    [InlineData("food-pictures/11111111-1111-1111-1111-111111111111/11111111-1111-1111-1111-111111111111-small.png")]
    [InlineData("food-pictures/11111111-1111-1111-1111-111111111111/11111111-1111-1111-1111-111111111111-small.webp\n")]
    [InlineData("")]
    public async Task OnlyKeysOfTheServer_ReachAFile(string key)
    {
        await File.WriteAllBytesAsync(Path.Combine(sandbox, "secret.png"), Content);
        Assert.False(FoodImageKeys.IsFile(key));
        Assert.Null(await storage.OpenAsync(key));
        await storage.DeleteAsync(key);
        await Assert.ThrowsAsync<ArgumentException>(() => storage.SaveAsync(key, Content, "image/webp"));
        Assert.True(File.Exists(Path.Combine(sandbox, "secret.png")));
    }

    [Fact]
    public async Task AnOriginalFromBeforeStep3C_CanOnlyBeDeleted()
    {
        var path = Path.Combine(root, Original);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, Content);
        Assert.False(FoodImageKeys.IsKey(Original));
        Assert.Throws<ArgumentException>(() => FoodImageKeys.FileOf(Original, FoodImageSize.Small));
        Assert.Null(await storage.OpenAsync(Original));
        await Assert.ThrowsAsync<ArgumentException>(() => storage.SaveAsync(Original, Content, "image/jpeg"));
        await storage.DeleteAsync(Original);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task WithoutConfiguration_NothingCanBeStored_InEveryEnvironment()
    {
        foreach (var environment in new[] { "Development", "Test", "Staging", "Production" })
        {
            var none = Create(environment);
            Assert.False(none.IsAvailable);
            Assert.Null(await none.OpenAsync(FoodImageKeys.FileOf(FoodImageKeys.New(Guid.NewGuid()), FoodImageSize.Small)));
            await Assert.ThrowsAsync<InvalidOperationException>(() => none.SaveAsync(FoodImageKeys.FileOf(FoodImageKeys.New(Guid.NewGuid()), FoodImageSize.Small), Content, "image/webp"));
        }
    }

    [Theory]
    [InlineData("Development", true)]
    [InlineData("Test", true)]
    [InlineData("Staging", false)]
    [InlineData("Production", false)]
    public void LocalFiles_AreRefusedAtStartup_OutsideDevelopmentAndTest(string environment, bool allowed)
    {
        IFoodImageStorage Local() => Create(environment, ("FoodImageStorage:Provider", "Local"), ("FoodImageStorage:Local:RootPath", root));
        if (allowed) Assert.True(Local().IsAvailable);
        else Assert.Throws<InvalidOperationException>(Local);
    }

    [Fact]
    public void AWrongConfiguration_StopsTheStart()
    {
        Assert.Throws<InvalidOperationException>(() => Create("Test", ("FoodImageStorage:Provider", "Cloud")));
        Assert.Throws<InvalidOperationException>(() => Create("Test", ("FoodImageStorage:Provider", "Local")));
        // The setting of the products has no effect here.
        Assert.False(Create("Test", ("ProductImageStorage:Provider", "Local"), ("ProductImageStorage:Local:RootPath", root)).IsAvailable);
    }

    private static IFoodImageStorage Create(string environment, params (string Key, string Value)[] settings) => FoodImageStorageFactory.Create(
        new ConfigurationBuilder().AddInMemoryCollection(settings.ToDictionary(setting => setting.Key, setting => (string?)setting.Value)).Build(),
        new Host(environment));

    private sealed class Host(string environment) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environment;
        public string ApplicationName { get; set; } = "test";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
