using System.Security.Cryptography;
using System.Text.Json;
using Dharma.Api.Food;
using Dharma.Api.Hosting;
using Dharma.Restaurant.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Dharma.Api.Controllers;

/// <summary>
/// Restaurants, cloud kitchens and their published menus for everybody (doc 31). Reading only. Whatever the public may not see answers like something that
/// never existed. It takes no orders. Pictures come only through here, never from the storage. For one PIN code it says whether an outlet delivers there; it never lists the PIN codes of an outlet.
/// </summary>
[ApiController]
[AllowAnonymous]
[EnableRateLimiting(FoodCatalogueHttp.LimitPolicy)]
[Route("api/v1/food/outlets")]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
public sealed class FoodOutletsController(IFoodCatalogue catalogue, IOptions<JsonOptions> json, ILogger<FoodOutletsController> logger) : ControllerBase
{
    private static readonly Action<ILogger, Guid, Guid, string, Exception?> LogImageUnavailable = LoggerMessage.Define<Guid, Guid, string>(
        LogLevel.Error, new EventId(3102, "FoodImageUnavailable"), "The picture of dish {ItemId} of outlet {OutletId} cannot be shown: {Reason}");

    /// <summary>Those that can take an order now, for the PIN code if there is one, come first, then open ones, then the others, each by name.</summary>
    /// <param name="search">Part of the name, 2 to 100 characters.</param>
    /// <param name="kind"><c>restaurant</c> or <c>cloud_kitchen</c>.</param>
    /// <param name="service"><c>dine_in</c>, <c>takeaway</c> or <c>delivery</c>. May be repeated: one of them is enough.</param>
    /// <param name="openNow">Only those that are open by their hours and closures.</param>
    /// <param name="pin">Six digits. Without it, delivery is at best <c>pin_required</c>.</param>
    /// <param name="deliversToPin">Only outlets that deliver to <paramref name="pin"/>, open or not. 400 without a PIN code.</param>
    /// <param name="page">From 1 on.</param>
    /// <param name="pageSize">1 to 50.</param>
    /// <param name="cancellationToken">Of the request.</param>
    [HttpGet]
    [ProducesResponseType(typeof(CatalogueOutletPage), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<CatalogueOutletPage>> GetOutlets(
        [FromQuery] string? search, [FromQuery] string? kind, [FromQuery] string[]? service, [FromQuery] bool openNow = false, [FromQuery] string? pin = null,
        [FromQuery] bool deliversToPin = false, [FromQuery] int page = 1, [FromQuery] int pageSize = CatalogueQuery.DefaultPageSize, CancellationToken cancellationToken = default)
    {
        if (CatalogueQuery.Create(search, kind, service, openNow, pin, deliversToPin, page, pageSize, out var errors) is not { } query)
            return Invalid(errors);
        var found = await catalogue.ListAsync(query, cancellationToken);
        BrieflyReusable();
        return Ok(found);
    }

    /// <summary>With <c>pin</c>, delivery is told for that PIN code.</summary>
    [HttpGet("{outletId:guid}")]
    [ProducesResponseType(typeof(CatalogueOutletDetails), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CatalogueOutletDetails>> GetOutlet(Guid outletId, [FromQuery] string? pin, CancellationToken cancellationToken)
    {
        if (CatalogueQuery.CheckPin(pin) is { } wrong) return InvalidPin(wrong);
        if (await catalogue.FindOutletAsync(outletId, string.IsNullOrEmpty(pin) ? null : pin, cancellationToken) is not { } outlet) return OutletNotFound();
        BrieflyReusable();
        return Ok(outlet);
    }

    /// <summary>Takeaway and delivery for another PIN code, without loading the outlet again.</summary>
    [HttpGet("{outletId:guid}/serviceability")]
    [ProducesResponseType(typeof(CatalogueServiceability), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CatalogueServiceability>> GetServiceability(Guid outletId, [FromQuery] string? pin, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(pin)) return InvalidPin("A PIN code is required.");
        if (CatalogueQuery.CheckPin(pin) is { } wrong) return InvalidPin(wrong);
        if (await catalogue.FindServiceabilityAsync(outletId, pin, cancellationToken) is not { } answer) return OutletNotFound();
        BrieflyReusable();
        return Ok(answer);
    }

    /// <summary>The published menu without add-ons. <c>If-None-Match</c> with the last <c>ETag</c> answers 304 if nothing has changed.</summary>
    [HttpGet("{outletId:guid}/menu")]
    [ProducesResponseType(typeof(CatalogueMenu), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status304NotModified)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetMenu(Guid outletId, CancellationToken cancellationToken) =>
        await catalogue.FindMenuAsync(outletId, cancellationToken) is { } menu ? WithEntityTag(menu) : OutletNotFound();

    /// <summary>One dish with sizes and add-ons. Conditional requests as for the menu.</summary>
    [HttpGet("{outletId:guid}/menu/items/{itemId:guid}")]
    [ProducesResponseType(typeof(CatalogueDishDetails), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status304NotModified)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetDish(Guid outletId, Guid itemId, CancellationToken cancellationToken) =>
        await catalogue.FindDishAsync(outletId, itemId, cancellationToken) is { } dish
            ? WithEntityTag(dish)
            : NotFoundProblem("menu_item_not_found", "Dish not found", "This dish is not available.");

    /// <summary>
    /// The picture of a dish on the public menu, as WebP. 404 <c>image_not_found</c> is the same for an unknown or hidden dish, a dish without a picture and
    /// a file that cannot be shown.
    /// </summary>
    /// <param name="outletId">The outlet.</param>
    /// <param name="itemId">Of its menu.</param>
    /// <param name="size"><c>small</c>, at most 320 pixels wide, or <c>large</c>, at most 960 (default).</param>
    /// <param name="cancellationToken">Of the request.</param>
    [HttpGet("{outletId:guid}/menu/items/{itemId:guid}/image")]
    [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK, FoodImageKeys.ContentType)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetImage(Guid outletId, Guid itemId, [FromQuery] string? size, CancellationToken cancellationToken)
    {
        if (size is not (null or "" or "small" or "large")) return Invalid(new Dictionary<string, string[]> { ["size"] = ["Use small or large."] });
        byte[]? image;
        try { image = await catalogue.ReadImageAsync(outletId, itemId, size == "small" ? FoodImageSize.Small : FoodImageSize.Large, cancellationToken); }
        catch (FoodImageUnavailableException broken)
        {
            LogImageUnavailable(logger, itemId, outletId, broken.Message, broken);
            image = null;
        }
        return image is null
            ? NotFoundProblem("image_not_found", "Picture not found", "There is no picture of this dish.")
            : this.ImageFile(new MemoryStream(image), FoodImageKeys.ContentType, "public, max-age=300");
    }

    /// <summary>The state of an outlet depends on the time, so it is not worth asking whether it changed.</summary>
    private void BrieflyReusable() => Response.Headers.CacheControl = "private, max-age=30";

    /// <summary>
    /// The tag comes from the whole answer: the stored version of a menu does not change with a price or a sold-out mark. It is weak, because the
    /// same answer may be sent with or without compression.
    /// </summary>
    private FileContentResult WithEntityTag<T>(T value)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(value, json.Value.JsonSerializerOptions);
        Response.Headers.CacheControl = "public, no-cache";
        return File(body, "application/json; charset=utf-8", lastModified: null, new EntityTagHeaderValue($"\"{Convert.ToHexString(SHA256.HashData(body), 0, 16)}\"", isWeak: true));
    }

    private BadRequestObjectResult InvalidPin(string message) => Invalid(new Dictionary<string, string[]> { ["pin"] = [message] });

    private BadRequestObjectResult Invalid(IReadOnlyDictionary<string, string[]> errors) =>
        BadRequest(new ValidationProblemDetails(errors.ToDictionary(error => error.Key, error => error.Value)) { Instance = HttpContext.Request.Path });

    private ObjectResult OutletNotFound() => NotFoundProblem("outlet_not_found", "Outlet not found", "This restaurant or kitchen is not available.");

    private ObjectResult NotFoundProblem(string code, string title, string detail)
    {
        Response.Headers.CacheControl = "no-store";
        return this.Problem(code, StatusCodes.Status404NotFound, title, detail);
    }
}
