using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Dharma.Restaurant.Domain;

namespace Dharma.Restaurant.Application;

// A menu for administrators and for members who reach the outlet. Customers must never receive these types.

/// <param name="Id">The category.</param>
/// <param name="Name">For customers.</param>
/// <param name="Description">Optional.</param>
/// <param name="IsActive">Whether customers see it.</param>
/// <param name="SortOrder">Its place. Equal ones are sorted by id.</param>
/// <param name="Version">Name, description and activity. The order belongs to the menu.</param>
public sealed record FoodMenuCategory(Guid Id, string Name, string? Description, bool IsActive, int SortOrder, long Version)
{
    public string ETag => FoodETag.MenuCategory(Version);
}

/// <param name="Item">The dish.</param>
/// <param name="SortOrder">Its place in the category.</param>
/// <param name="Version">Everything but what is sold out.</param>
/// <param name="AvailabilityVersion">Only what is sold out, so that the kitchen and a manager do not get in each other's way.</param>
public sealed record FoodMenuItem(MenuItem Item, int SortOrder, long Version, long AvailabilityVersion)
{
    public string ETag => FoodETag.MenuItem(Version);
    public string AvailabilityETag => FoodETag.Availability(AvailabilityVersion);
}

/// <param name="Status">Draft or published.</param>
/// <param name="Version">Status, the order, and which categories and dishes there are.</param>
public sealed record FoodMenuHead(MenuStatus Status, long Version)
{
    public string ETag => FoodETag.Menu(Version);
}

/// <summary>The whole menu of an outlet, without deleted records.</summary>
/// <param name="OutletId">A menu belongs to exactly one outlet and has no other identity.</param>
/// <param name="Head">Status and version.</param>
/// <param name="Categories">In their order.</param>
/// <param name="Items">By category, then in their order.</param>
public sealed record FoodMenu(Guid OutletId, FoodMenuHead Head, IReadOnlyList<FoodMenuCategory> Categories, IReadOnlyList<FoodMenuItem> Items);

public sealed record FoodMenuCategoryInput(string Name, string? Description, bool IsActive);

/// <param name="Id">Null for a new one.</param>
/// <param name="Name">Of the size.</param>
/// <param name="PriceMinor">Paise.</param>
public sealed record FoodVariantInput(Guid? Id, string Name, long PriceMinor);

public sealed record FoodAddOnInput(Guid? Id, string Name, long PriceMinor);

public sealed record FoodAddOnGroupInput(Guid? Id, string Name, int MinChoices, int MaxChoices, IReadOnlyList<FoodAddOnInput> AddOns);

/// <summary>A dish as it is saved: completely, with its sizes and add-ons in their order. What is not listed any more is deleted.</summary>
/// <param name="CategoryId">Of the same menu.</param>
/// <param name="Name">For customers.</param>
/// <param name="Description">Optional.</param>
/// <param name="IsActive">Whether it is offered.</param>
/// <param name="VegetarianConfirmed">The partner confirms this version of the dish and its options.</param>
/// <param name="PriceMinor">The single price in paise. Either this or sizes.</param>
/// <param name="Variants">The sizes.</param>
/// <param name="AddOnGroups">May be empty.</param>
public sealed record FoodMenuItemInput(
    Guid CategoryId, string Name, string? Description, bool IsActive, bool VegetarianConfirmed, long? PriceMinor, IReadOnlyList<FoodVariantInput> Variants,
    IReadOnlyList<FoodAddOnGroupInput> AddOnGroups);

/// <summary>An uploaded file as received. Its declared type is not trusted.</summary>
public sealed record FoodImageUpload(Stream Content, long Length, string? DeclaredContentType);

/// <summary>The two files made from an upload. Nothing of the upload itself is in them except what can be seen.</summary>
public sealed record FoodImage(byte[] Small, byte[] Large);

/// <summary>A picture from the storage. Whoever gets it disposes it.</summary>
public sealed record StoredFoodImage(Stream Content, string ContentType, long Length) : IDisposable, IAsyncDisposable
{
    public void Dispose() => Content.Dispose();

    public ValueTask DisposeAsync() => Content.DisposeAsync();
}

/// <summary>
/// Makes two new WebP files from an upload: decoded, turned upright, made smaller and encoded again. Location, camera data, comments, profiles and anything
/// attached to the upload are not carried over, and the upload is not kept.
/// </summary>
public interface IFoodImageProcessor
{
    public const int MaxBytes = 5 * 1024 * 1024;
    /// <summary>Checked before decoding, against small files that become huge.</summary>
    public const long MaxPixels = 40_000_000;
    public const int MinSide = 200;

    /// <exception cref="FoodException">
    /// <c>image_required</c>, <c>image_too_large</c>, <c>image_type_unsupported</c>, <c>image_unreadable</c>, <c>image_dimensions</c> or <c>image_animated</c>.
    /// </exception>
    Task<FoodImage> ProcessAsync(FoodImageUpload upload, CancellationToken cancellationToken);
}

/// <summary>
/// Where the files of pictures are. It knows only names made by <see cref="FoodImageKeys"/> and decides nothing about who may see them. A cloud
/// storage can take its place later without a change to menus. Whatever goes wrong with it is an <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/>.
/// </summary>
public interface IFoodImageStorage
{
    /// <summary>False without a configured storage. Everything about a menu except pictures works then.</summary>
    bool IsAvailable { get; }

    /// <summary>Never overwrites.</summary>
    Task SaveAsync(string file, byte[] content, string contentType, CancellationToken cancellationToken = default);

    /// <summary>Null if there is no such picture.</summary>
    Task<StoredFoodImage?> OpenAsync(string file, CancellationToken cancellationToken = default);

    /// <summary>A missing picture is ignored. This also takes away an original from before step 3C, which can no longer be read.</summary>
    Task DeleteAsync(string file, CancellationToken cancellationToken = default);
}

public enum FoodImageSize { Small, Large }

/// <summary>
/// A dish holds <c>food-pictures/{dish}/{random}</c>, which stands for two processed files. The random part is new with each upload, so nobody is shown an
/// old picture. Until step 3C a dish held <c>food-items/…</c>, the upload as it came. Those are never read again, only deleted.
/// </summary>
public static partial class FoodImageKeys
{
    public const string ContentType = "image/webp";

    public static string New(Guid itemId) => $"food-pictures/{itemId:D}/{Guid.NewGuid():D}";

    /// <summary>Whether it stands for a processed picture.</summary>
    public static bool IsKey(string? value) => value is not null && KeyForm().IsMatch(value);

    public static string FileOf(string key, FoodImageSize size) =>
        IsKey(key) ? $"{key}-{(size == FoodImageSize.Small ? "small" : "large")}.webp" : throw new ArgumentException("Not a processed picture.", nameof(key));

    public static bool IsFile(string? value) => value is not null && FileForm().IsMatch(value);

    /// <summary>An upload from before step 3C, with whatever the camera wrote into it.</summary>
    public static bool IsUnprocessed(string? value) => value is not null && UnprocessedForm().IsMatch(value);

    /// <summary>For addresses: different for each picture, and says nothing about the key.</summary>
    public static string VersionOf(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)), 0, 8).ToLowerInvariant();

    private const string Id = "[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}";

    [GeneratedRegex($@"^food-pictures/{Id}/{Id}\z", RegexOptions.CultureInvariant)]
    private static partial Regex KeyForm();

    [GeneratedRegex($@"^food-pictures/{Id}/{Id}-(small|large)\.webp\z", RegexOptions.CultureInvariant)]
    private static partial Regex FileForm();

    [GeneratedRegex($@"^food-items/{Id}/{Id}\.(jpg|png|webp)\z", RegexOptions.CultureInvariant)]
    private static partial Regex UnprocessedForm();
}
