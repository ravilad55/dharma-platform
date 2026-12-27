using Dharma.PoojaSamagri.Application;
using Dharma.Restaurant.Application;
using SkiaSharp;

namespace Dharma.Infrastructure.Media;

/// <summary>
/// Processes uploads with SkiaSharp (doc 30 §6). Only pixels pass from the upload to the result. The checks of type and size are those of product images, so
/// there is one place that decides which files are pictures; only here do the two modules meet.
/// </summary>
public sealed class FoodImageProcessor : IFoodImageProcessor, IDisposable
{
    private const int Quality = 80;

    /// <summary>A picture of the largest allowed size takes about 160 MB while it is decoded. Further uploads wait.</summary>
    private readonly SemaphoreSlim slots = new(2);

    public void Dispose() => slots.Dispose();

    public async Task<FoodImage> ProcessAsync(FoodImageUpload upload, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(upload);
        ValidatedProductImage file;
        try
        {
            file = await ProductImageRules.ReadAndValidateAsync(new ProductImageUpload(upload.Content, upload.Length, upload.DeclaredContentType), cancellationToken);
        }
        catch (CatalogAdminException refusal)
        {
            throw Refused(refusal.Code, refusal.Status, refusal.Message);
        }
        await slots.WaitAsync(cancellationToken);
        try { return await Task.Run(() => Process(file), cancellationToken); }
        finally { slots.Release(); }
    }

    private static FoodImage Process(ValidatedProductImage file)
    {
        using var data = SKData.CreateCopy(file.Content);
        using var codec = SKCodec.Create(data) ?? throw Unreadable();
        var expected = file.ContentType switch { "image/jpeg" => SKEncodedImageFormat.Jpeg, "image/png" => SKEncodedImageFormat.Png, _ => SKEncodedImageFormat.Webp };
        if (codec.EncodedFormat != expected || expected == SKEncodedImageFormat.Jpeg && !HasEnd(file.Content)) throw Unreadable();
        var (width, height) = (codec.Info.Width, codec.Info.Height);
        // Before anything is decoded.
        if (Math.Min(width, height) < IFoodImageProcessor.MinSide || (long)width * height > IFoodImageProcessor.MaxPixels)
            throw Refused("image_dimensions", 400, $"Use a picture of at least {IFoodImageProcessor.MinSide} x {IFoodImageProcessor.MinSide} and at most {IFoodImageProcessor.MaxPixels / 1_000_000} million pixels.");
        if (codec.FrameCount > 1) throw Refused("image_animated", 400, "Use a picture that does not move.");

        using var decoded = Decode(codec);
        using var picture = SKImage.FromBitmap(decoded) ?? throw Unreadable();
        return new FoodImage(Render(picture, codec.EncodedOrigin, FoodImageSize.Small), Render(picture, codec.EncodedOrigin, FoodImageSize.Large));
    }

    /// <summary>
    /// The decoder accepts a progressive JPEG that was cut off after its first pass and gives a blurred picture. Within the data of a picture the end mark
    /// cannot occur; before it there may be a small preview with an end mark of its own.
    /// </summary>
    private static bool HasEnd(ReadOnlySpan<byte> jpeg)
    {
        var at = 2;
        // Every part has a length, up to the first one with the data of the picture.
        while (at + 4 <= jpeg.Length && jpeg[at] == 0xFF && jpeg[at + 1] != 0xDA)
            at += jpeg[at + 1] == 0xFF ? 1 : 2 + (jpeg[at + 2] << 8 | jpeg[at + 3]);
        return at < jpeg.Length && jpeg[at..].IndexOf((ReadOnlySpan<byte>)[0xFF, 0xD9]) >= 0;
    }

    /// <summary>As sRGB, so that the result looks right without a colour profile. A file that ends too early or has errors is refused.</summary>
    private static SKBitmap Decode(SKCodec codec)
    {
        var bitmap = new SKBitmap();
        try
        {
            if (!bitmap.TryAllocPixels(new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb()))) throw Unreadable();
            if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success) throw Unreadable();
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Upright, within the limits of the size, never larger than the upload, on white. White also covers what a transparent pixel may still hold.
    /// </summary>
    private static byte[] Render(SKImage picture, SKEncodedOrigin origin, FoodImageSize size)
    {
        var upright = Upright(origin, picture.Width, picture.Height);
        // From LeftTop on, the sides are exchanged.
        var (width, height) = origin >= SKEncodedOrigin.LeftTop ? (picture.Height, picture.Width) : (picture.Width, picture.Height);
        var limits = ProcessedWebP.LimitsOf(size);
        var scale = Math.Min(1d, Math.Min((double)limits.Width / width, (double)limits.Height / height));
        var (targetWidth, targetHeight) = (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));

        // Without a colour space, so that the encoder writes no profile.
        using var target = new SKBitmap(new SKImageInfo(targetWidth, targetHeight, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(target))
        {
            canvas.Clear(SKColors.White);
            canvas.SetMatrix(SKMatrix.CreateScale((float)targetWidth / width, (float)targetHeight / height).PreConcat(upright));
            canvas.DrawImage(picture, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        using var pixels = target.PeekPixels();
        using var encoded = pixels.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, Quality)) ?? throw new InvalidOperationException("The picture could not be encoded.");
        return encoded.ToArray();
    }

    /// <summary>Cameras store a picture as the sensor saw it and note how it must be turned.</summary>
    private static SKMatrix Upright(SKEncodedOrigin origin, float width, float height) => origin switch
    {
        SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, width, 0, 1, 0, 0, 0, 1),
        SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, width, 0, -1, height, 0, 0, 1),
        SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, height, 0, 0, 1),
        SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightTop => new SKMatrix(0, -1, height, 1, 0, 0, 0, 0, 1),
        SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, height, -1, 0, width, 0, 0, 1),
        SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, width, 0, 0, 1),
        _ => SKMatrix.Identity
    };

    private static FoodException Unreadable() => Refused("image_unreadable", 400, "The picture is damaged or cannot be read.");

    private static FoodException Refused(string code, int status, string message) => new(code, status, message, audited: false);
}
