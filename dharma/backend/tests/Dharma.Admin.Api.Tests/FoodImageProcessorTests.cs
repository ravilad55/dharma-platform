using System.Diagnostics;
using System.Text;
using Dharma.Infrastructure.Media;
using Dharma.Restaurant.Application;
using Dharma.Tests.Food;
using SkiaSharp;

namespace Dharma.Admin.Api.Tests;

/// <summary>What is made of an uploaded picture, and what counts as a processed file.</summary>
public sealed class FoodImageProcessorTests : IDisposable
{
    private readonly FoodImageProcessor processor = new();

    public void Dispose() => processor.Dispose();

    private Task<FoodImage> ProcessAsync(byte[] content, string type) => processor.ProcessAsync(new FoodImageUpload(new MemoryStream(content), content.Length, type), default);

    private async Task RefusedAsync(string code, int status, byte[] content, string type = "image/png", long? length = null)
    {
        var refusal = await Assert.ThrowsAsync<FoodException>(() => processor.ProcessAsync(new FoodImageUpload(new MemoryStream(content), length ?? content.Length, type), default));
        Assert.Equal((code, status), (refusal.Code, refusal.Status));
    }

    /// <summary>Read without the code under test: the names of the parts of a WebP file.</summary>
    private static string[] Parts(byte[] file)
    {
        var parts = new List<string>();
        for (var at = 12; at < file.Length;)
        {
            parts.Add(Encoding.ASCII.GetString(file, at, 4));
            var length = BitConverter.ToInt32(file, at + 4);
            at += 8 + length + (length & 1);
        }
        return [.. parts];
    }

    private static (int Width, int Height) SizeOf(byte[] file)
    {
        using var bitmap = SKBitmap.Decode(file);
        return (bitmap.Width, bitmap.Height);
    }

    /// <summary>The colours in the middle of the four quarters, as letters.</summary>
    private static string Quarters(byte[] file)
    {
        using var bitmap = SKBitmap.Decode(file);
        char At(int x, int y) => bitmap.GetPixel(bitmap.Width * x / 4, bitmap.Height * y / 4) switch
        {
            { Red: > 170, Green: < 90, Blue: < 90 } => 'R', { Red: < 90, Green: > 130, Blue: < 90 } => 'G', { Red: < 90, Green: < 90, Blue: > 170 } => 'B', { Red: > 180, Green: > 170, Blue: < 90 } => 'Y',
            { Red: > 245, Green: > 245, Blue: > 245 } => 'W', _ => '?'
        };
        return string.Concat(At(1, 1), At(3, 1), At(1, 3), At(3, 3));
    }

    [Theory]
    [InlineData("image/jpeg", 960, 1280, 320, 427)] // taken upright: stored lying, with a note to turn it
    [InlineData("image/png", 960, 720, 320, 240)]
    [InlineData("image/webp", 960, 720, 320, 240)]
    public async Task NothingHiddenIsCarriedOver(string type, int largeWidth, int largeHeight, int smallWidth, int smallHeight)
    {
        var upload = type switch { "image/jpeg" => FoodPhotos.JpegWithEverything(), "image/png" => FoodPhotos.PngWithEverything(), _ => FoodPhotos.WebPWithEverything() };
        Assert.True(FoodPhotos.Contains(upload, FoodPhotos.Hidden));

        var image = await ProcessAsync(upload, type);
        foreach (var (file, size, width, height) in new[] { (image.Large, FoodImageSize.Large, largeWidth, largeHeight), (image.Small, FoodImageSize.Small, smallWidth, smallHeight) })
        {
            Assert.Equal(["VP8 "], Parts(file));
            foreach (var hidden in new[] { FoodPhotos.Hidden, "Exif", "EXIF", "XMP", "ICCP", "GPS", "script", "Photoshop", "adobe" }) Assert.False(FoodPhotos.Contains(file, hidden), hidden);
            Assert.True(ProcessedWebP.Is(file, size));
            Assert.Equal((width, height), SizeOf(file));
            Assert.Equal("RGBY", Quarters(file));
        }
        Assert.True(image.Small.Length < image.Large.Length);
    }

    [Theory]
    [InlineData(1), InlineData(2), InlineData(3), InlineData(4), InlineData(5), InlineData(6), InlineData(7), InlineData(8)]
    public async Task APicture_IsTurnedAsTheCameraNoted(int orientation)
    {
        var image = await ProcessAsync(FoodPhotos.JpegWithEverything(600, 400, orientation), "image/jpeg");
        Assert.Equal(orientation >= 5 ? (400, 600) : (600, 400), SizeOf(image.Large));
        Assert.Equal(("RGBY", "RGBY"), (Quarters(image.Large), Quarters(image.Small)));
    }

    [Theory]
    [InlineData(200, 200, 200, 200, 200, 200)] // never made larger
    [InlineData(640, 480, 640, 480, 320, 240)]
    [InlineData(400, 4000, 144, 1440, 48, 480)]
    [InlineData(4000, 200, 960, 48, 320, 16)]
    [InlineData(5000, 8000, 900, 1440, 300, 480)] // exactly the largest allowed number of pixels
    public async Task TheSizes_StayWithinTheirLimits(int width, int height, int largeWidth, int largeHeight, int smallWidth, int smallHeight)
    {
        var image = await ProcessAsync(FoodPhotos.Encode(width, height, SKEncodedImageFormat.Jpeg), "image/jpeg");
        Assert.Equal((largeWidth, largeHeight, smallWidth, smallHeight), (SizeOf(image.Large).Width, SizeOf(image.Large).Height, SizeOf(image.Small).Width, SizeOf(image.Small).Height));
    }

    [Fact]
    public async Task WhatATransparentPixelHolds_IsNotPassedOn()
    {
        var image = await ProcessAsync(FoodPhotos.Encode(400, 400, SKEncodedImageFormat.Png, alpha: 0), "image/png");
        Assert.Equal("WWWW", Quarters(image.Large));
        Assert.Equal(["VP8 "], Parts(image.Large));
    }

    [Fact]
    public async Task WhatIsNoPictureOrDamaged_IsRefused()
    {
        var png = FoodPhotos.Png;
        await RefusedAsync("image_required", 400, []);
        await RefusedAsync("image_type_unsupported", 415, png, "image/jpeg");
        await RefusedAsync("image_type_unsupported", 415, "<svg/>"u8.ToArray(), "image/svg+xml");
        await RefusedAsync("image_type_unsupported", 415, "GIF89a"u8.ToArray(), "image/gif");
        await RefusedAsync("image_type_unsupported", 415, "<html>"u8.ToArray(), "image/jpeg");
        await RefusedAsync("image_too_large", 413, png, length: IFoodImageProcessor.MaxBytes + 1L);
        await RefusedAsync("image_too_large", 413, [.. png, .. new byte[IFoodImageProcessor.MaxBytes]], length: 10);

        // The first bytes are right, the rest is not.
        await RefusedAsync("image_unreadable", 400, [.. png[..8], .. "<script>alert(1)</script>"u8]);
        await RefusedAsync("image_unreadable", 400, [0xFF, 0xD8, 0xFF, 0xE0, 4, 5, 6], "image/jpeg");
        await RefusedAsync("image_unreadable", 400, [.. "RIFF"u8, 20, 0, 0, 0, .. "WEBPVP8 "u8, 9, 9, 9, 9], "image/webp");
        foreach (var (file, type) in new[] { (FoodPhotos.Png, "image/png"), (FoodPhotos.Jpeg, "image/jpeg"), (FoodPhotos.Encode(400, 300, SKEncodedImageFormat.Webp), "image/webp") })
            await RefusedAsync("image_unreadable", 400, file[..(file.Length / 2)], type);
        // Each cut leaves a picture that could be shown, only blurred. The preview in the EXIF data of a phone has an end mark too.
        var passes = FoodPhotos.ProgressiveJpeg;
        Assert.Equal((200, 200), SizeOf((await ProcessAsync(passes, "image/jpeg")).Large));
        byte[] preview = [0xFF, 0xE1, 0x00, 0x06, 0xFF, 0xD8, 0xFF, 0xD9];
        Assert.Equal((200, 200), SizeOf((await ProcessAsync([.. passes[..2], .. preview, .. passes[2..]], "image/jpeg")).Large));
        foreach (var length in new[] { passes.Length * 6 / 10, passes.Length * 9 / 10, passes.Length - 2 })
        {
            await RefusedAsync("image_unreadable", 400, passes[..length], "image/jpeg");
            await RefusedAsync("image_unreadable", 400, [.. passes[..2], .. preview, .. passes[2..length]], "image/jpeg");
        }
        var broken = (byte[])png.Clone();
        for (var at = png.Length / 2; at < png.Length / 2 + 20; at++) broken[at] ^= 0xFF;
        await RefusedAsync("image_unreadable", 400, broken);
        await RefusedAsync("image_animated", 400, FoodPhotos.MovingWebP(), "image/webp");
    }

    [Theory]
    [InlineData(199, 400), InlineData(400, 199), InlineData(5001, 8000), InlineData(60000, 60000), InlineData(int.MaxValue, 200)]
    public async Task WrongDimensions_AreRefusedBeforeAnythingIsDecoded(int width, int height)
    {
        var upload = FoodPhotos.PngClaiming(width, height);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var time = Stopwatch.StartNew();
        var refusal = await Assert.ThrowsAsync<FoodException>(() => ProcessAsync(upload, "image/png"));
        // More than the decoder itself takes is unreadable for it.
        Assert.True(refusal.Code == "image_dimensions" || width == int.MaxValue && refusal.Code == "image_unreadable", refusal.Code);
        Assert.True(time.Elapsed < TimeSpan.FromSeconds(5) && GC.GetAllocatedBytesForCurrentThread() - before < 10_000_000);
    }

    /// <summary>Whatever a file contains, it is refused or gives two processed files. Nothing else may happen.</summary>
    [Fact]
    public async Task RandomDamage_NeverGivesAnythingElse()
    {
        var random = new Random(20261227);
        var (accepted, refused) = (0, 0);
        foreach (var (file, type) in new[] { (FoodPhotos.JpegWithEverything(400, 300), "image/jpeg"), (FoodPhotos.PngWithEverything(400, 300), "image/png"), (FoodPhotos.WebPWithEverything(400, 300), "image/webp") })
            for (var round = 0; round < 150; round++)
            {
                var damaged = (byte[])file.Clone();
                for (var change = random.Next(1, 12); change > 0; change--) damaged[random.Next(12, damaged.Length)] = (byte)random.Next(256);
                if (round % 3 == 0) damaged = damaged[..random.Next(12, damaged.Length)];
                try
                {
                    var image = await ProcessAsync(damaged, type);
                    Assert.True(ProcessedWebP.Is(image.Small, FoodImageSize.Small) && ProcessedWebP.Is(image.Large, FoodImageSize.Large));
                    accepted++;
                }
                catch (FoodException refusal)
                {
                    Assert.StartsWith("image_", refusal.Code, StringComparison.Ordinal);
                    refused++;
                }
            }
        Assert.True(accepted > 0 && refused > 0, $"{accepted} {refused}");
    }

    [Fact]
    public async Task OnlyTheExactForm_CountsAsProcessed()
    {
        var image = await ProcessAsync(FoodPhotos.JpegWithEverything(), "image/jpeg");
        var good = image.Large;
        Assert.True(ProcessedWebP.Is(good, FoodImageSize.Large));
        Assert.False(ProcessedWebP.Is(good, FoodImageSize.Small)); // too large for that
        static byte[] With(byte[] file, int at, byte value) { var copy = (byte[])file.Clone(); copy[at] = value; return copy; }
        byte[] attached = [.. good, .. "EXIF"u8, 4, 0, 0, 0, 1, 2, 3, 4];
        BitConverter.TryWriteBytes(attached.AsSpan(4), attached.Length - 8);
        foreach (var bad in new[]
        {
            [], good[..20], good[..^2], [.. good, 0, 0], attached, With(good, 0, 0), With(good, 15, (byte)'L'), With(good, 15, (byte)'X'), With(good, 23, 0), With(good, 20, (byte)(good[20] | 1)),
            With(good, 26, 0xFF), FoodPhotos.WebPWithEverything(400, 300), FoodPhotos.MovingWebP(), FoodPhotos.Jpeg, FoodPhotos.Png, "<html>"u8.ToArray()
        })
            Assert.False(ProcessedWebP.Is(bad, FoodImageSize.Large));
    }
}
