using Dharma.Infrastructure.Media;
using Dharma.Restaurant.Application;

namespace Dharma.Tests.Food;

/// <summary>The real <see cref="LocalFoodImageStorage"/> in a fresh temporary directory. Switches simulate a missing storage and failing writes.</summary>
public sealed class TempDirectoryFoodImageStorage : IFoodImageStorage, IDisposable
{
    private readonly LocalFoodImageStorage inner;

    public TempDirectoryFoodImageStorage()
    {
        Root = Path.Combine(Path.GetTempPath(), $"dharma-food-images-{Guid.NewGuid():N}");
        inner = new LocalFoodImageStorage(Root);
    }

    public string Root { get; }
    public bool IsAvailable { get; set; } = true;
    /// <summary>The number of writes that still succeed; null for all.</summary>
    public int? WritesLeft { get; set; }
    /// <summary>The disk is there but does not answer.</summary>
    public bool ReadsFail { get; set; }

    /// <summary>Also unfinished files, so leftovers show up.</summary>
    public IReadOnlyCollection<string> Keys => [.. Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(Root, path).Replace('\\', '/'))];

    public Task SaveAsync(string file, byte[] content, string contentType, CancellationToken cancellationToken = default) =>
        WritesLeft is { } left && (WritesLeft = left - 1) < 0 ? throw new IOException("There is not enough space on the disk (simulated).") : inner.SaveAsync(file, content, contentType, cancellationToken);

    public Task<StoredFoodImage?> OpenAsync(string file, CancellationToken cancellationToken = default) =>
        ReadsFail ? throw new IOException("The disk does not answer (simulated).") : inner.OpenAsync(file, cancellationToken);

    public Task DeleteAsync(string file, CancellationToken cancellationToken = default) => inner.DeleteAsync(file, cancellationToken);

    /// <summary>Puts a file there without any check, as somebody with access to the storage could.</summary>
    public void Plant(string file, byte[] content)
    {
        var path = Path.Combine(Root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
    }

    public void Dispose()
    {
        if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
    }
}
