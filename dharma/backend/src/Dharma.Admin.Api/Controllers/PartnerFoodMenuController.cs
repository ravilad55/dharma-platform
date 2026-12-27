using Dharma.Admin.Api.Authorization;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// The menu of one outlet for its owner and assigned staff (doc 30). Kitchen staff look and mark what is sold out; everything else needs an owner or
/// manager. Dharma does not approve menus, and changes of a published one are live at once. <c>If-Match</c> is the version of what is changed: of the
/// menu, the category, the dish, or what is sold out. An outlet the caller does not reach answers 404 <c>outlet_not_found</c>.
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.FoodPartner)]
[Route("api/v1/partner/food/outlets/{outletId:guid}/menu")]
[FoodBindingErrors]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
public sealed class PartnerFoodMenuController(IFoodMenuService menus, TimeProvider clock) : ControllerBase
{
    /// <summary>Always a member here, also if the account is an administrator.</summary>
    private FoodCaller Caller => new(this.Actor(), IsAdministrator: false);

    /// <summary>404 <c>menu_not_found</c> if the outlet has none yet.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(FoodMenuDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Get(Guid outletId, CancellationToken cancellationToken) =>
        this.RunAsync(clock, async () => FoodMenuDto.Of(await menus.GetAsync(Caller, outletId, cancellationToken), Base(outletId)), menu => menu.Version);

    /// <summary>An empty draft.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(FoodMenuHeadDto), StatusCodes.Status201Created)]
    public Task<IActionResult> Create(Guid outletId, CancellationToken cancellationToken) =>
        this.RunAsync(clock, async () => FoodMenuHeadDto.Of(await menus.CreateAsync(Caller, outletId, cancellationToken)), head => head.Version, _ => Base(outletId));

    /// <summary>
    /// From another outlet of the same business, into an outlet without a menu or with an empty one. The caller must be allowed to manage both. The copy is
    /// a draft of its own, with its own pictures. Either all of it is copied or nothing.
    /// </summary>
    [HttpPost("copy")]
    [ProducesResponseType(typeof(FoodMenuHeadDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> Copy(Guid outletId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodMenuCopyRequest? request, CancellationToken cancellationToken) =>
        HeadAsync(() => menus.CopyAsync(Caller, outletId, FoodRequest.Id(request?.SourceOutletId, "sourceOutletId"), request?.VegetarianConfirmed ?? false, cancellationToken));

    /// <summary>Needs an active dish in an active category (409 <c>menu_nothing_to_publish</c>).</summary>
    [HttpPost("publish")]
    [ProducesResponseType(typeof(FoodMenuHeadDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Publish(Guid outletId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        HeadAsync(() => menus.PublishAsync(Caller, outletId, ifMatch, cancellationToken));

    [HttpPost("unpublish")]
    [ProducesResponseType(typeof(FoodMenuHeadDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Unpublish(Guid outletId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        HeadAsync(() => menus.UnpublishAsync(Caller, outletId, ifMatch, cancellationToken));

    [HttpPut("category-order")]
    [ProducesResponseType(typeof(FoodMenuHeadDto), StatusCodes.Status200OK)]
    public Task<IActionResult> OrderCategories(Guid outletId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodMenuOrderRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        HeadAsync(() => menus.OrderCategoriesAsync(Caller, outletId, (request ?? new(Ids: null)).ToInput(), ifMatch, cancellationToken));

    // ---- categories ----

    [HttpPost("categories")]
    [ProducesResponseType(typeof(FoodMenuCategoryDto), StatusCodes.Status201Created)]
    public Task<IActionResult> AddCategory(Guid outletId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodMenuCategoryRequest? request, CancellationToken cancellationToken) =>
        CategoryAsync(() => menus.AddCategoryAsync(Caller, outletId, (request ?? new(null, null, null)).ToInput(), cancellationToken), _ => Base(outletId));

    [HttpPut("categories/{categoryId:guid}")]
    [ProducesResponseType(typeof(FoodMenuCategoryDto), StatusCodes.Status200OK)]
    public Task<IActionResult> UpdateCategory(Guid outletId, Guid categoryId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodMenuCategoryRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        CategoryAsync(() => menus.UpdateCategoryAsync(Caller, outletId, categoryId, (request ?? new(null, null, null)).ToInput(), ifMatch, cancellationToken));

    /// <summary>Only without dishes (409 <c>menu_category_not_empty</c>). The answer is the menu's new version.</summary>
    [HttpDelete("categories/{categoryId:guid}")]
    [ProducesResponseType(typeof(FoodMenuHeadDto), StatusCodes.Status200OK)]
    public Task<IActionResult> DeleteCategory(Guid outletId, Guid categoryId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        HeadAsync(() => menus.DeleteCategoryAsync(Caller, outletId, categoryId, ifMatch, cancellationToken));

    /// <summary><c>If-Match</c> is the version of the menu.</summary>
    [HttpPut("categories/{categoryId:guid}/item-order")]
    [ProducesResponseType(typeof(FoodMenuHeadDto), StatusCodes.Status200OK)]
    public Task<IActionResult> OrderItems(Guid outletId, Guid categoryId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodMenuOrderRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        HeadAsync(() => menus.OrderItemsAsync(Caller, outletId, categoryId, (request ?? new(Ids: null)).ToInput(), ifMatch, cancellationToken));

    // ---- dishes ----

    [HttpPost("items")]
    [ProducesResponseType(typeof(FoodMenuItemDto), StatusCodes.Status201Created)]
    public Task<IActionResult> AddItem(Guid outletId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodMenuItemRequest? request, CancellationToken cancellationToken) =>
        ItemAsync(outletId, () => menus.AddItemAsync(Caller, outletId, Input(request), cancellationToken), location: item => $"{Base(outletId)}/items/{item.Id:D}");

    [HttpGet("items/{itemId:guid}")]
    [ProducesResponseType(typeof(FoodMenuItemDto), StatusCodes.Status200OK)]
    public Task<IActionResult> GetItem(Guid outletId, Guid itemId, CancellationToken cancellationToken) =>
        ItemAsync(outletId, () => menus.GetItemAsync(Caller, outletId, itemId, cancellationToken));

    /// <summary>The whole dish at once, with sizes and add-ons. The picture and what is sold out stay as they are.</summary>
    [HttpPut("items/{itemId:guid}")]
    [ProducesResponseType(typeof(FoodMenuItemDto), StatusCodes.Status200OK)]
    public Task<IActionResult> UpdateItem(Guid outletId, Guid itemId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodMenuItemRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ItemAsync(outletId, () => menus.UpdateItemAsync(Caller, outletId, itemId, Input(request), ifMatch, cancellationToken));

    /// <summary>The answer is the menu's new version.</summary>
    [HttpDelete("items/{itemId:guid}")]
    [ProducesResponseType(typeof(FoodMenuHeadDto), StatusCodes.Status200OK)]
    public Task<IActionResult> DeleteItem(Guid outletId, Guid itemId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        HeadAsync(() => menus.DeleteItemAsync(Caller, outletId, itemId, ifMatch, cancellationToken));

    /// <summary>Also for kitchen staff. <c>If-Match</c> is <c>availabilityVersion</c> of the dish, and so is the <c>ETag</c> of the answer.</summary>
    [HttpPut("items/{itemId:guid}/availability")]
    [ProducesResponseType(typeof(FoodMenuItemDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SetAvailability(Guid outletId, Guid itemId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] FoodAvailabilityRequest? request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ItemAsync(outletId, () => menus.SetAvailabilityAsync(Caller, outletId, itemId, FoodCodes.Require<MenuPart>(request?.Target, FoodCodes.Of, "target"), FoodRequest.Id(request?.Id, "id"),
            request?.SoldOut ?? throw FoodException.InvalidField("soldOut"), ifMatch, cancellationToken), item => item.AvailabilityVersion);

    // ---- pictures ----

    [HttpGet("items/{itemId:guid}/image")]
    [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK, FoodImageKeys.ContentType)]
    public Task<IActionResult> GetImage(Guid outletId, Guid itemId, CancellationToken cancellationToken) =>
        this.FoodImageAsync(clock, () => menus.ReadImageAsync(Caller, outletId, itemId, FoodImageSize.Large, cancellationToken));

    /// <summary>JPEG, PNG or WebP, at most 5 MB; two new WebP files are made of it and the upload is not kept, not even in a temporary file. 503 <c>image_storage_unavailable</c> where no storage is configured; dishes work without a picture.</summary>
    [HttpPut("items/{itemId:guid}/image")]
    [RequestSizeLimit(ProductImageEndpoint.RequestLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = ProductImageEndpoint.RequestLimit, MemoryBufferThreshold = (int)ProductImageEndpoint.RequestLimit)]
    [ProducesResponseType(typeof(FoodMenuItemDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status415UnsupportedMediaType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> SetImage(Guid outletId, Guid itemId, IFormFile? file, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ItemAsync(outletId, async () =>
        {
            await using var content = file?.OpenReadStream() ?? Stream.Null;
            return await menus.SetImageAsync(Caller, outletId, itemId, new FoodImageUpload(content, file?.Length ?? 0, file?.ContentType), ifMatch, cancellationToken);
        });

    [HttpDelete("items/{itemId:guid}/image")]
    [ProducesResponseType(typeof(FoodMenuItemDto), StatusCodes.Status200OK)]
    public Task<IActionResult> RemoveImage(Guid outletId, Guid itemId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        ItemAsync(outletId, () => menus.RemoveImageAsync(Caller, outletId, itemId, ifMatch, cancellationToken));

    private static string Base(Guid outletId) => $"/api/v1/partner/food/outlets/{outletId:D}/menu";

    private static FoodMenuItemInput Input(FoodMenuItemRequest? request) => (request ?? throw FoodException.InvalidField("name")).ToInput();

    private Task<IActionResult> HeadAsync(Func<Task<FoodMenuHead>> change) => this.RunAsync(clock, async () => FoodMenuHeadDto.Of(await change()), head => head.Version);

    private Task<IActionResult> CategoryAsync(Func<Task<FoodMenuCategory>> change, Func<FoodMenuCategoryDto, string>? location = null) =>
        this.RunAsync(clock, async () => FoodMenuCategoryDto.Of(await change()), category => category.Version, location);

    private Task<IActionResult> ItemAsync(Guid outletId, Func<Task<FoodMenuItem>> action, Func<FoodMenuItemDto, string>? version = null, Func<FoodMenuItemDto, string>? location = null) =>
        this.RunAsync(clock, async () => FoodMenuItemDto.Of(await action(), Base(outletId)), version ?? (item => item.Version), location);
}
