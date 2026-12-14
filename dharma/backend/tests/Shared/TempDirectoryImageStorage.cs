using Dharma.Infrastructure.Media;
using Dharma.PoojaSamagri.Application;

namespace Dharma.Tests.Catalog;

/// <summary>
/// The real <see cref="LocalProductImageStorage"/> in a fresh directory under the system temp folder,
/// deleted on dispose. Switches simulate an unconfigured store and failing writes (disk full,
/// permissions).
/// </summary>
public sealed class TempDirectoryImageStorage : IProductImageStorage, IDisposable
{
    private readonly LocalProductImageStorage inner;

    public TempDirectoryImageStorage()
    {
        Root = Path.Combine(Path.GetTempPath(), $"dharma-product-images-{Guid.NewGuid():N}");
        inner = new LocalProductImageStorage(Root);
    }

    public string Root { get; }
    public bool IsAvailable { get; set; } = true;
    public bool FailWrites { get; set; }

    /// <summary>Storage keys of the files on disk (temporary files included, so leftovers show up).</summary>
    public IReadOnlyCollection<string> Keys => Directory.Exists(Root)
        ? Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(Root, path).Replace('\\', '/')).ToArray()
        : [];

    public Task SaveAsync(string key, byte[] content, string contentType, CancellationToken cancellationToken = default) =>
        FailWrites ? throw new IOException("There is not enough space on the disk (simulated).") : inner.SaveAsync(key, content, contentType, cancellationToken);

    public Task<StoredProductImage?> OpenAsync(string key, CancellationToken cancellationToken = default) => inner.OpenAsync(key, cancellationToken);

    public Task DeleteAsync(string key, CancellationToken cancellationToken = default) => inner.DeleteAsync(key, cancellationToken);

    public void Dispose()
    {
        if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
    }
}
