using Dharma.Restaurant.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Dharma.Infrastructure.Media;

/// <summary>
/// Chooses the storage for pictures of dishes from the <c>FoodImageStorage</c> section, separately from that of products. <c>Provider</c>: <c>None</c>
/// (default: uploads answer 503) or <c>Local</c> (files on this machine, Development and Test only). Fails at startup on anything unsafe or unknown.
/// </summary>
public static class FoodImageStorageFactory
{
    public const string SectionName = "FoodImageStorage";

    public static IFoodImageStorage Create(IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        var section = configuration.GetSection(SectionName);
        var provider = section["Provider"] ?? "None";
        if (string.Equals(provider, "None", StringComparison.OrdinalIgnoreCase)) return new UnavailableFoodImageStorage();
        if (!string.Equals(provider, "Local", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Unknown {SectionName}:Provider '{provider}'. Use None or Local.");
        if (!environment.IsDevelopment() && !environment.IsEnvironment("Test"))
            throw new InvalidOperationException($"{SectionName}:Provider=Local is allowed only in Development and Test.");
        var root = section["Local:RootPath"];
        if (string.IsNullOrWhiteSpace(root)) throw new InvalidOperationException($"{SectionName}:Local:RootPath is required for Provider=Local.");
        return new LocalFoodImageStorage(Path.GetFullPath(root, environment.ContentRootPath));
    }
}

/// <summary>No storage configured: every upload is refused (503) and no picture can be read.</summary>
public sealed class UnavailableFoodImageStorage : IFoodImageStorage
{
    public bool IsAvailable => false;

    public Task SaveAsync(string file, byte[] content, string contentType, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("No storage for pictures of dishes is configured.");

    public Task<StoredFoodImage?> OpenAsync(string file, CancellationToken cancellationToken = default) => Task.FromResult<StoredFoodImage?>(null);

    public Task DeleteAsync(string file, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>
/// Files under one directory of this machine, for development and tests. Only names made by <see cref="FoodImageKeys"/> are accepted, and every path must
/// stay inside the directory, so neither a client nor a tampered database value can reach other files. An original from before step 3C can only be deleted.
/// </summary>
public sealed class LocalFoodImageStorage : IFoodImageStorage
{
    private readonly string root;

    public LocalFoodImageStorage(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        if (!Path.IsPathFullyQualified(rootPath)) throw new ArgumentException("The storage root must be an absolute path.", nameof(rootPath));
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        Directory.CreateDirectory(root);
    }

    public bool IsAvailable => true;

    public async Task SaveAsync(string file, byte[] content, string contentType, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var path = PathFor(file) ?? throw new ArgumentException("Invalid file name.", nameof(file));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Moved into place when complete, so nobody reads half a file.
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, content, cancellationToken);
            File.Move(temporary, path, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public Task<StoredFoodImage?> OpenAsync(string file, CancellationToken cancellationToken = default)
    {
        if (PathFor(file) is not { } path) return Task.FromResult<StoredFoodImage?>(null);
        try
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 81920, useAsync: true);
            return Task.FromResult<StoredFoodImage?>(new StoredFoodImage(stream, FoodImageKeys.ContentType, stream.Length));
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return Task.FromResult<StoredFoodImage?>(null);
        }
    }

    public Task DeleteAsync(string file, CancellationToken cancellationToken = default)
    {
        if (PathFor(file, alsoUnprocessed: true) is { } path && File.Exists(path)) File.Delete(path);
        return Task.CompletedTask;
    }

    private string? PathFor(string? file, bool alsoUnprocessed = false)
    {
        if (!FoodImageKeys.IsFile(file) && !(alsoUnprocessed && FoodImageKeys.IsUnprocessed(file))) return null;
        var path = Path.GetFullPath(Path.Combine(root, file!.Replace('/', Path.DirectorySeparatorChar)));
        return path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? path : null;
    }
}
