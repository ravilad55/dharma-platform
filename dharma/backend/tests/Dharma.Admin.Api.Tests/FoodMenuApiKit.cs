using System.Net.Http.Headers;
using System.Text.Json;
using Dharma.Tests.Food;
using static Dharma.Admin.Api.Tests.FoodApiKit;

namespace Dharma.Admin.Api.Tests;

/// <summary>Menus over HTTP, for <see cref="FoodApiKit"/>.</summary>
internal static class FoodMenuApiKit
{
    public static readonly byte[] Png = FoodPhotos.Png;
    public static readonly byte[] Jpeg = FoodPhotos.Jpeg;

    public static string MenuUrl(string outlet, string rest = "") => $"{PartnerRoot}/outlets/{outlet}/menu{rest}";

    public static object Category(string name = "Starters", bool isActive = true, string? description = null) => new { name, description, isActive };

    /// <summary>A dish with one price.</summary>
    public static object Dish(string category, string name = "Paneer Tikka", long priceMinor = 24050, bool isActive = true, object[]? addOnGroups = null) => new
    {
        categoryId = category, name, description = "Smoky", isActive, dietaryMark = "vegetarian", vegetarianConfirmed = true, priceMinor, addOnGroups
    };

    public static object SizedDish(string category, string name = "Dal Makhani", object[]? variants = null, object[]? addOnGroups = null) => new
    {
        categoryId = category, name, isActive = true, dietaryMark = "vegetarian", vegetarianConfirmed = true, addOnGroups,
        variants = variants ?? [new { name = "Half", priceMinor = 15000 }, new { name = "Full", priceMinor = 26000 }]
    };

    public static object Group(string name = "Bread", int minChoices = 1, int maxChoices = 1, params object[] addOns) => new
    {
        name, minChoices, maxChoices, addOns = addOns.Length > 0 ? addOns : [new { name = "Roti", priceMinor = 0 }, new { name = "Naan", priceMinor = 4000 }]
    };

    public static HttpContent Upload(byte[]? content = null, string type = "image/png")
    {
        var file = new ByteArrayContent(content ?? Png);
        file.Headers.ContentType = MediaTypeHeaderValue.Parse(type);
        return new MultipartFormDataContent { { file, "file", "../../dish.png" } };
    }

    public static Task<JsonElement> MenuAsync(this FoodApiKit kit, string outlet) => kit.GetAsync($"{AdminRoot}/outlets/{outlet}/menu", kit.Admin);

    public static async Task<string> MenuVersionAsync(this FoodApiKit kit, string outlet) => Version(await kit.MenuAsync(outlet));

    public static async Task<JsonElement> ItemAsync(this FoodApiKit kit, string outlet, string item) => (await kit.MenuAsync(outlet)).GetProperty("items").EnumerateArray().Single(found => Id(found) == item);

    public static string Availability(JsonElement item) => $"\"{item.GetProperty("availabilityVersion").GetString()}\"";

    public static Task<JsonElement> CreateMenuAsync(this FoodApiKit kit, string outlet, FoodUser user) => kit.OkAsync(HttpMethod.Post, MenuUrl(outlet), user);

    public static async Task<string> AddCategoryAsync(this FoodApiKit kit, string outlet, FoodUser user, string name = "Starters", bool isActive = true) =>
        Id(await kit.OkAsync(HttpMethod.Post, MenuUrl(outlet, "/categories"), user, Category(name, isActive)));

    public static Task<JsonElement> AddItemAsync(this FoodApiKit kit, string outlet, FoodUser user, object dish) => kit.OkAsync(HttpMethod.Post, MenuUrl(outlet, "/items"), user, dish);

    public static async Task<JsonElement> PublishAsync(this FoodApiKit kit, string outlet, FoodUser user) =>
        await kit.OkAsync(HttpMethod.Post, MenuUrl(outlet, "/publish"), user, ifMatch: await kit.MenuVersionAsync(outlet));

    public static async Task<JsonElement> SetImageAsync(this FoodApiKit kit, string outlet, FoodUser user, string item, byte[]? content = null, string type = "image/png") =>
        await kit.OkAsync(HttpMethod.Put, MenuUrl(outlet, $"/items/{item}/image"), user, Upload(content, type), Version(await kit.ItemAsync(outlet, item)));

    public static async Task<JsonElement> SoldOutAsync(this FoodApiKit kit, string outlet, FoodUser user, string item, string target, string id, bool soldOut = true) =>
        await kit.OkAsync(HttpMethod.Put, MenuUrl(outlet, $"/items/{item}/availability"), user, new { target, id, soldOut }, Availability(await kit.ItemAsync(outlet, item)));
}
