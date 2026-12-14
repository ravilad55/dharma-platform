using Dharma.PoojaSamagri.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Dharma.Infrastructure.Media;

/// <summary>
/// The <c>ProductImageStorage</c> section. <c>Provider</c>: <c>None</c> (default: uploads answer 503,
/// stored images answer 404) or <c>Local</c> (files on this machine, Development and Test only).
/// <c>Local:RootPath</c> is absolute, or relative to the host's content root.
/// </summary>
public sealed record ProductImageStorageOptions(string Provider, string? LocalRootPath)
{
    public const string SectionName = "ProductImageStorage";
    public const string LocalProvider = "Local";
    public const string NoProvider = "None";

    public static ProductImageStorageOptions From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(SectionName);
        return new ProductImageStorageOptions(section["Provider"] ?? NoProvider, section["Local:RootPath"]);
    }

    public bool IsLocal => string.Equals(Provider, LocalProvider, StringComparison.OrdinalIgnoreCase);

    public bool IsNone => string.Equals(Provider, NoProvider, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Chooses the provider from configuration. Fails at startup on anything unsafe or unknown.</summary>
public static class ProductImageStorageFactory
{
    public static IProductImageStorage Create(IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var options = ProductImageStorageOptions.From(configuration);
        if (options.IsNone) return new UnavailableProductImageStorage();
        if (!options.IsLocal)
            throw new InvalidOperationException($"Unknown {ProductImageStorageOptions.SectionName}:Provider '{options.Provider}'. Use None or Local.");
        // Files on one machine are not shared between instances: never for a deployed environment.
        if (!environment.IsDevelopment() && !environment.IsEnvironment("Test"))
            throw new InvalidOperationException($"{ProductImageStorageOptions.SectionName}:Provider=Local is allowed only in Development and Test.");
        if (string.IsNullOrWhiteSpace(options.LocalRootPath))
            throw new InvalidOperationException($"{ProductImageStorageOptions.SectionName}:Local:RootPath is required for Provider=Local.");
        // Absolute paths are used as given; relative ones are resolved against the host's content root.
        return new LocalProductImageStorage(Path.GetFullPath(options.LocalRootPath, environment.ContentRootPath));
    }
}

/// <summary>No storage configured: every upload is refused (503) and no stored image can be read.</summary>
public sealed class UnavailableProductImageStorage : IProductImageStorage
{
    public bool IsAvailable => false;

    public Task SaveAsync(string key, byte[] content, string contentType, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("No product image storage is configured.");

    public Task<StoredProductImage?> OpenAsync(string key, CancellationToken cancellationToken = default) =>
        Task.FromResult<StoredProductImage?>(null);

    public Task DeleteAsync(string key, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>
/// Product images as files under one root directory on this machine, for development and tests.
/// Not shared between API instances or machines. Only server-generated storage keys
/// (<see cref="ProductImageKeys"/>) are accepted, and every resolved path must stay inside the root,
/// so neither client input nor a tampered database value can reach other files.
/// </summary>
public sealed class LocalProductImageStorage : IProductImageStorage
{
    private readonly string root;

    public LocalProductImageStorage(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        if (!Path.IsPathFullyQualified(rootPath))
            throw new ArgumentException("The storage root must be an absolute path.", nameof(rootPath));
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        Directory.CreateDirectory(root);
    }

    public string RootPath => root;

    public bool IsAvailable => true;

    public async Task SaveAsync(string key, byte[] content, string contentType, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var path = PathFor(key) ?? throw new ArgumentException("Invalid storage key.", nameof(key));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // Written beside the target, then moved into place without overwriting: readers never see a
        // partial file, and an existing object is never replaced.
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                await stream.WriteAsync(content, cancellationToken);
            File.Move(temporary, path, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public Task<StoredProductImage?> OpenAsync(string key, CancellationToken cancellationToken = default)
    {
        var path = PathFor(key);
        if (path is null) return Task.FromResult<StoredProductImage?>(null);
        try
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 81920, useAsync: true);
            return Task.FromResult<StoredProductImage?>(new StoredProductImage(stream, ProductImageKeys.ContentTypeOf(key), stream.Length));
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return Task.FromResult<StoredProductImage?>(null);
        }
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        var path = PathFor(key);
        if (path is not null && File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    /// <summary>The file of a valid storage key, or null for anything else (including traversal attempts).</summary>
    private string? PathFor(string? key)
    {
        if (!ProductImageKeys.IsStorageKey(key)) return null;
        var path = Path.GetFullPath(Path.Combine(root, key!.Replace('/', Path.DirectorySeparatorChar)));
        return path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? path : null;
    }
}
