using System.Buffers.Binary;

namespace Dharma.Restaurant.Application;

/// <summary>A picture that exists for the menu but cannot be shown: its storage does not answer, or the file is not one that this server made.</summary>
public sealed class FoodImageUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The two files of a picture as one thing. The only way to them for menus and for the public catalogue.</summary>
internal static class FoodPictures
{
    private static readonly FoodImageSize[] Sizes = [FoodImageSize.Small, FoodImageSize.Large];

    /// <summary>Both files or none.</summary>
    public static async Task SaveAsync(this IFoodImageStorage storage, string key, FoodImage image, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var size in Sizes)
            {
                var content = size == FoodImageSize.Small ? image.Small : image.Large;
                if (!ProcessedWebP.Is(content, size)) throw new InvalidOperationException("Only processed pictures are stored.");
                await storage.SaveAsync(FoodImageKeys.FileOf(key, size), content, FoodImageKeys.ContentType, cancellationToken);
            }
        }
        catch
        {
            await storage.DeletePictureAsync(key);
            throw;
        }
    }

    /// <summary>Null if there is none: no key, an upload that was never processed, or a missing file.</summary>
    /// <exception cref="FoodImageUnavailableException">The storage fails, or the file is not a processed picture.</exception>
    public static async Task<byte[]?> ReadPictureAsync(this IFoodImageStorage storage, string? key, FoodImageSize size, CancellationToken cancellationToken)
    {
        if (!FoodImageKeys.IsKey(key)) return null;
        try
        {
            await using var stored = await storage.OpenAsync(FoodImageKeys.FileOf(key!, size), cancellationToken);
            if (stored is null) return null;
            if (stored.Length > ProcessedWebP.MaxBytes) throw new FoodImageUnavailableException("The stored file is too large for a processed picture.");
            var content = new byte[stored.Length];
            await stored.Content.ReadExactlyAsync(content, cancellationToken);
            return ProcessedWebP.Is(content, size) ? content : throw new FoodImageUnavailableException("The stored file is not a processed picture.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new FoodImageUnavailableException("The storage of pictures does not answer.", exception);
        }
    }

    /// <summary>Under a key of its own, so that neither dish depends on the other. Null if there is no picture to copy.</summary>
    public static async Task<string?> CopyPictureAsync(this IFoodImageStorage storage, string key, CancellationToken cancellationToken)
    {
        if (await storage.ReadPictureAsync(key, FoodImageSize.Small, cancellationToken) is not { } small
            || await storage.ReadPictureAsync(key, FoodImageSize.Large, cancellationToken) is not { } large) return null;
        // A dish gets its identity only later, so the folder is a new one.
        var copy = FoodImageKeys.New(Guid.NewGuid());
        await storage.SaveAsync(copy, new FoodImage(small, large), cancellationToken);
        return copy;
    }

    /// <summary>For a picture that nobody uses. A file that cannot be deleted harms nobody.</summary>
    public static async Task DeletePictureAsync(this IFoodImageStorage storage, string? key)
    {
        string[] files = FoodImageKeys.IsKey(key) ? [.. Sizes.Select(size => FoodImageKeys.FileOf(key!, size))] : FoodImageKeys.IsUnprocessed(key) ? [key!] : [];
        foreach (var file in files)
        {
            try { await storage.DeleteAsync(file, CancellationToken.None); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    }
}

/// <summary>
/// The exact form in which processed pictures are written: a WebP file with one lossy picture and nothing else. Metadata, colour profiles, moving pictures and
/// attached data each need a further part, so a file in this form has none of them. Checked before a file is stored and again before it is sent.
/// </summary>
internal static class ProcessedWebP
{
    public const int MaxBytes = 3 * 1024 * 1024;

    public static (int Width, int Height) LimitsOf(FoodImageSize size) => size == FoodImageSize.Small ? (320, 480) : (960, 1440);

    public static bool Is(ReadOnlySpan<byte> file, FoodImageSize size)
    {
        // RIFF, length, WEBP, "VP8 ", length, then the picture: three bytes of frame data, the start code, width and height.
        if (file.Length is < 30 or > MaxBytes || !file[..4].SequenceEqual("RIFF"u8) || !file[8..16].SequenceEqual("WEBPVP8 "u8)) return false;
        var picture = BinaryPrimitives.ReadUInt32LittleEndian(file[16..]);
        if (BinaryPrimitives.ReadUInt32LittleEndian(file[4..]) != file.Length - 8 || picture + (picture & 1) != file.Length - 20) return false;
        // An odd length is filled up with one zero.
        if ((picture & 1) == 1 && file[^1] != 0) return false;
        if ((file[20] & 1) != 0 || !file[23..26].SequenceEqual((ReadOnlySpan<byte>)[0x9D, 0x01, 0x2A])) return false;
        var (width, height) = (BinaryPrimitives.ReadUInt16LittleEndian(file[26..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(file[28..]) & 0x3FFF);
        var limits = LimitsOf(size);
        return width > 0 && height > 0 && width <= limits.Width && height <= limits.Height;
    }
}
