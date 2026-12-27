using System.Buffers.Binary;
using System.Text;
using SkiaSharp;

namespace Dharma.Tests.Food;

/// <summary>
/// Invented photos as a phone would make them: with a place, a camera, a comment and an attachment. Every hidden part contains <see cref="Hidden"/>, so a
/// search of the bytes finds whatever was carried over. Upright, the quarters are red, green, blue and yellow (from the top left, line by line).
/// </summary>
public static class FoodPhotos
{
    public const string Hidden = "HIDDEN-PLACE";
    /// <summary>18.5204 N, 73.8567 E as EXIF stores them, in hundredths of a second.</summary>
    private static readonly uint[] Latitude = [18, 1, 31, 1, 1344, 100], Longitude = [73, 1, 51, 1, 2412, 100];

    /// <summary>Small and plain, for tests that are not about the content of a picture.</summary>
    public static byte[] Png { get; } = Encode(400, 300, SKEncodedImageFormat.Png);
    public static byte[] Jpeg { get; } = Encode(400, 300, SKEncodedImageFormat.Jpeg);

    public static byte[] Encode(int width, int height, SKEncodedImageFormat format, int orientation = 1, byte alpha = 255)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        var turned = orientation >= 5;
        var (uprightWidth, uprightHeight) = turned ? (height, width) : (width, height);
        var pixels = new byte[width * height * 4];
        for (var row = 0; row < height; row++)
            for (var column = 0; column < width; column++)
            {
                // The EXIF standard says at which visible edge the first row and the first column are.
                var (fromTop, fromLeft) = orientation switch
                {
                    1 => (row, column),
                    2 => (row, uprightWidth - 1 - column),
                    3 => (uprightHeight - 1 - row, uprightWidth - 1 - column),
                    4 => (uprightHeight - 1 - row, column),
                    5 => (column, row),
                    6 => (column, uprightWidth - 1 - row),
                    7 => (uprightHeight - 1 - column, uprightWidth - 1 - row),
                    _ => (uprightHeight - 1 - column, row)
                };
                var (red, green, blue) = (fromTop * 2 < uprightHeight, fromLeft * 2 < uprightWidth) switch
                {
                    (true, true) => (220, 20, 20), (true, false) => (20, 180, 20), (false, true) => (20, 20, 220), _ => (230, 220, 20)
                };
                var at = (row * width + column) * 4;
                (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = ((byte)red, (byte)green, (byte)blue, alpha);
            }
        System.Runtime.InteropServices.Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
        using var data = bitmap.Encode(format, 90);
        return data.ToArray();
    }

    /// <summary>EXIF with GPS, XMP, IPTC, a comment, and data behind the end of the picture.</summary>
    public static byte[] JpegWithEverything(int width = 1600, int height = 1200, int orientation = 6)
    {
        var plain = Encode(width, height, SKEncodedImageFormat.Jpeg, orientation);
        return
        [
            .. plain[..2],
            .. Segment(0xE1, [.. "Exif\0\0"u8, .. Exif(orientation)]),
            .. Segment(0xE1, [.. "http://ns.adobe.com/xap/1.0/\0"u8, .. Xmp]),
            .. Segment(0xED, [.. "Photoshop 3.0\08BIM"u8, 0x04, 0x04, 0, 0, .. Big32(5 + Hidden.Length), 0x1C, 0x02, 0x5A, .. Big16(Hidden.Length), .. Ascii(Hidden), .. new byte[(5 + Hidden.Length) & 1]]),
            .. Segment(0xFE, Ascii(Hidden)),
            .. plain[2..], .. Ascii($"<script>{Hidden}</script>")
        ];
    }

    public static byte[] PngWithEverything(int width = 1200, int height = 900)
    {
        var plain = Encode(width, height, SKEncodedImageFormat.Png);
        return
        [
            .. plain[..33], // the signature and IHDR
            .. PngChunk("tEXt", [.. "Comment\0"u8, .. Ascii(Hidden)]), .. PngChunk("iTXt", [.. "XML:com.adobe.xmp\0\0\0\0\0"u8, .. Xmp]), .. PngChunk("eXIf", Exif(1)),
            .. plain[33..], .. Ascii(Hidden)
        ];
    }

    public static byte[] WebPWithEverything(int width = 1200, int height = 900)
    {
        var plain = Encode(width, height, SKEncodedImageFormat.Webp);
        byte[] body =
        [
            .. "WEBP"u8, .. WebPChunk("VP8X", [0x0C, 0, 0, 0, .. Little24(width - 1), .. Little24(height - 1)]), .. PictureOf(plain),
            .. WebPChunk("EXIF", Exif(1)), .. WebPChunk("XMP ", Xmp)
        ];
        return [.. "RIFF"u8, .. Little32(body.Length), .. body];
    }

    /// <summary>Two frames.</summary>
    public static byte[] MovingWebP()
    {
        const int side = 300;
        var frame = PictureOf(Encode(side, side, SKEncodedImageFormat.Webp));
        byte[] shown = [.. new byte[6], .. Little24(side - 1), .. Little24(side - 1), .. Little24(100), 0, .. frame];
        byte[] body = [.. "WEBP"u8, .. WebPChunk("VP8X", [0x02, 0, 0, 0, .. Little24(side - 1), .. Little24(side - 1)]), .. WebPChunk("ANIM", new byte[6]), .. WebPChunk("ANMF", shown), .. WebPChunk("ANMF", shown)];
        return [.. "RIFF"u8, .. Little32(body.Length), .. body];
    }

    /// <summary>A small file that says it has this many pixels.</summary>
    public static byte[] PngClaiming(int width, int height)
    {
        var plain = Encode(200, 200, SKEncodedImageFormat.Png);
        return [.. plain[..8], .. PngChunk("IHDR", [.. Big32(width), .. Big32(height), .. plain[24..29]]), .. plain[33..]];
    }

    /// <summary>A JPEG in ten passes, each sharper than the one before. SkiaSharp cannot write one, so it is given here.</summary>
    public static byte[] ProgressiveJpeg { get; } = Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDABQODxIPDRQSEBIXFRQYHjIhHhwcHj0sLiQySUBMS0dARkVQWnNiUFVtVkVGZIhlbXd7gYKBTmCNl4x9lnN+gXz/2wBDARUXFx4aHjshITt8U0ZTfHx8fHx8fHx8fHx8" +
        "fHx8fHx8fHx8fHx8fHx8fHx8fHx8fHx8fHx8fHx8fHx8fHx8fHz/wgARCADIAMgDASIAAhEBAxEB/8QAGAABAQEBAQAAAAAAAAAAAAAAAAMBAgT/xAAZAQEAAwEBAAAAAAAAAAAAAAAAAQIEAwX/2gAMAwEAAhAD" +
        "EAAAAdGXSAAAAAAAAAAAAAAAAAAAAAAAAAAAAAOFe0uZ43efZi6PcdOxHUAAAAAABiM8t5L4wQAB1WGx0uzabQSAAAAOFeOTpgBAAAAG389K96CusAAABKsJz4L5QAAAAHXI9A5+iCQAAHn9ELZsFswAAAAAF9Of" +
        "ogkAABG3E8pC+IAAAABuUi1BT0AAAAAI83jfDgnmAAABt+eqbAjsAAAAAzSIZ6J2yzdc24AG9xbivSuoI7AAAAAAAAAjNAEgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAf/xAAfEAABAwQDAQAAAAAAAAAAAAABETBA" +
        "AAISMSBQYHD/2gAIAQEAAQUC+DZUvBayhEqwtArKBV0lZFz1rd23Rvshrojt0N3PWuGSQrgDxCtAQcaTjjGT2P8A/8QAIxEAAQQCAQMFAAAAAAAAAAAAAQIDESAAMSEQEjATQEFQYf/aAAgBAwEBPwH3xUBvC+M9" +
        "f8wOpPhcc7cJndEOFOAzzZRgThM82ZVBiz54uOLP/HgGquiU3QJVF3Edps0jtE3IneKZI1kR0CFHWIaCd+OB9D//xAAaEQEAAwEBAQAAAAAAAAAAAAABESAwAEBQ/9oACAECAQE/AffHR0YhVNmxqamw2XCaL8z/" +
        "xAAUEAEAAAAAAAAAAAAAAAAAAACQ/9oACAEBAAY/Ahx//8QAIhABAAICAgIBBQAAAAAAAAAAAREwADEhQUBRYRAgYHBx/9oACAEBAAE/If0Mg+cXkr39JjBmA78FQ3iUBGBcWCcWXmrWQLZFgwzm61Bcuq1cUCt5" +
        "b9+ToqeG84KjFwSlY4m4d2CGwJYwIIsgZquI+bgwiboCdZD/AHwN4+mKOvsBesPbAjXibyHoyI/MP//aAAwDAQACAAMAAAAQ888888888888888888888888888888/z540888888888888J088888/888888v8A" +
        "PPPPK/PPPPPLdfPPPOfPPPPPPNPPPPOPPPPPPP8AzzzzyxHzzzzwTzzzzzyzfXz8Tzzzzzzzzy2zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz/8QAIREBAAEEAQQDAAAAAAAAAAAAAREAICExMBBAQVFQcaH/2gAI" +
        "AQMBAT8Q74mVQdE0Hz+q3mOEDBukcqxGNlAIXCypGq7KdN0BPd6kJQzacL74BALc56vhryYtN2UbbwEUzGZSsE6alWYyeJJoDR8D/8QAHxEBAAIBAwUAAAAAAAAAAAAAAREgABAwQCExQVBR/9oACAECAQE/EOcC" +
        "5PSs2ZMCKSY9LBLgRY+bd/FtXDdYLyWkvMYfeqhkm3Pof//EACYQAQABBAEEAAcBAAAAAAAAAAERACEwMUFAUWFxECBgcIGRofH/2gAIAQEAAT8Q+wut1aC6l8x6p2E+34C0U9NclPumaQ0IkjJ0BsqtpY7GBmz+" +
        "KAtvkzGyppsQVCMJV40m8mt16k1kchQgEZHHYTbmtK4uY5H4tmmHnGpE5c4wE56n+AxCQ7MZxAdiMUz5vmgW745hyM15XFjGgiOmlc/WRAG2gAaMhQc8NIpEhMW9VcnbNtLPenYGBFAlor2/QEAiSNHtx4a2S+TS" +
        "Jp9uPBQCBB0iGwPuv8agaAej6w//2Q==");

    public static bool Contains(byte[] file, string text) => file.AsSpan().IndexOf(Ascii(text)) >= 0;

    private static byte[] Xmp => Ascii($"<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'><rdf:Description xmlns:dc='http://purl.org/dc/elements/1.1/' dc:source='{Hidden}'/></rdf:RDF></x:xmpmeta>");

    /// <summary>TIFF, big-endian: camera, orientation and a GPS directory.</summary>
    private static byte[] Exif(int orientation)
    {
        var make = Ascii(Hidden + "\0");
        const int directory = 8, entries = 3, makeAt = directory + 2 + entries * 12 + 4;
        var gps = makeAt + make.Length + (make.Length & 1);
        const int gpsEntries = 4;
        var values = gps + 2 + gpsEntries * 12 + 4;
        return
        [
            .. "MM"u8, 0, 42, .. Big32(directory),
            .. Big16(entries), .. Entry(0x010F, 2, make.Length, Big32(makeAt)), .. Entry(0x0112, 3, 1, [.. Big16(orientation), 0, 0]), .. Entry(0x8825, 4, 1, Big32(gps)), .. Big32(0),
            .. make, .. new byte[make.Length & 1],
            .. Big16(gpsEntries), .. Entry(1, 2, 2, "N\0\0\0"u8.ToArray()), .. Entry(2, 5, 3, Big32(values)), .. Entry(3, 2, 2, "E\0\0\0"u8.ToArray()), .. Entry(4, 5, 3, Big32(values + 24)), .. Big32(0),
            .. Latitude.Concat(Longitude).SelectMany(part => Big32((int)part))
        ];
    }

    private static byte[] Entry(int tag, int type, int count, byte[] value) => [.. Big16(tag), .. Big16(type), .. Big32(count), .. value];

    private static byte[] Segment(byte marker, byte[] content) => [0xFF, marker, .. Big16(content.Length + 2), .. content];

    private static byte[] PngChunk(string type, byte[] content)
    {
        byte[] named = [.. Ascii(type), .. content];
        return [.. Big32(content.Length), .. named, .. Big32(Crc(named))];
    }

    private static int Crc(byte[] content)
    {
        var crc = uint.MaxValue;
        foreach (var value in content)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++) crc = (crc & 1) == 1 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        }
        return (int)~crc;
    }

    private static byte[] WebPChunk(string type, byte[] content) => [.. Ascii(type), .. Little32(content.Length), .. content, .. new byte[content.Length & 1]];

    /// <summary>The first part with a picture, whatever else the encoder wrote.</summary>
    private static byte[] PictureOf(byte[] webP)
    {
        for (var at = 12; ;)
        {
            var length = 8 + BinaryPrimitives.ReadInt32LittleEndian(webP.AsSpan(at + 4));
            length += length & 1;
            if (Encoding.ASCII.GetString(webP, at, 4) is "VP8 " or "VP8L") return webP[at..(at + length)];
            at += length;
        }
    }

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);
    private static byte[] Big16(int value) => [(byte)(value >> 8), (byte)value];
    private static byte[] Big32(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
    private static byte[] Little24(int value) => [(byte)value, (byte)(value >> 8), (byte)(value >> 16)];
    private static byte[] Little32(int value) => [(byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)];
}
