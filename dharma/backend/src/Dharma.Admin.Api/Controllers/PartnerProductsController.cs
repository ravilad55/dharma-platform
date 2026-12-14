using Dharma.Admin.Api.Authorization;
using Dharma.Api.Hosting;
using Dharma.PoojaSamagri.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// A shop owner's products. The shop id in the route is checked against the signed-in owner on
/// every call (a shop of someone else answers 404, like a missing one), and every product is
/// looked up within that shop. Owners' new and edited products go through moderation; they cannot
/// approve or reject. Changes need <c>If-Match</c> and are audited.
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.PoojaShopOnly)]
[Route("api/v1/partner/shops/{shopId:guid}")]
public sealed class PartnerProductsController(
    IProductAdministrationService products,
    IShopAccessService shopAccess,
    ICatalogQueryService catalog) : ControllerBase
{
    private ProductAccess AccessTo(Guid shopId) => ProductAccess.ShopOwner(this.Actor(), shopId);

    /// <summary>Active categories to choose from, for a shop the caller owns.</summary>
    [HttpGet("product-categories")]
    [ProducesResponseType(typeof(IReadOnlyList<ProductCategoryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Categories(Guid shopId, CancellationToken cancellationToken)
    {
        if (await shopAccess.GetOwnedShopAsync(User.GetUserId(), shopId, cancellationToken) is null)
            return this.CatalogProblem(new CatalogAdminException("shop_not_found", 404, "The shop was not found."));
        return Ok(await catalog.GetCategoriesAsync(cancellationToken));
    }

    [HttpGet("products")]
    [ProducesResponseType(typeof(PagedResult<AdminProductDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> List(
        Guid shopId,
        [FromQuery] string? search,
        [FromQuery] Guid? categoryId,
        [FromQuery] string? status,
        [FromQuery] string? approval,
        [FromQuery] string? sort,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        try
        {
            // The shop filter is always the route's shop; the service enforces it again.
            var query = AdminProductQuery.Create(page, pageSize, search, shopId, categoryId, status, approval, sort);
            return Ok(await products.ListAsync(AccessTo(shopId), query, cancellationToken));
        }
        catch (CatalogAdminException exception) { return this.CatalogProblem(exception); }
    }

    [HttpGet("products/{productId:guid}")]
    [ProducesResponseType(typeof(AdminProductDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid shopId, Guid productId, CancellationToken cancellationToken)
    {
        try
        {
            var product = await products.GetAsync(AccessTo(shopId), productId, cancellationToken);
            return product is null
                ? this.CatalogProblem(new CatalogAdminException("product_not_found", 404, "The product was not found."))
                : this.OkWithVersion(product, product.Version);
        }
        catch (CatalogAdminException exception) { return this.CatalogProblem(exception); }
    }

    [HttpPost("products")]
    [ProducesResponseType(typeof(AdminProductDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(Guid shopId, [FromBody] ProductInput input, CancellationToken cancellationToken)
    {
        try
        {
            // Any shop id in the body is ignored: the product is created in the route's (owned) shop.
            var created = await products.CreateAsync(AccessTo(shopId), input with { ShopId = null }, cancellationToken);
            Response.Headers.ETag = $"\"{created.Version}\"";
            return CreatedAtAction(nameof(Get), new { shopId, productId = created.Id }, created);
        }
        catch (CatalogAdminException exception) { return this.CatalogProblem(exception); }
    }

    [HttpPut("products/{productId:guid}")]
    [ProducesResponseType(typeof(AdminProductDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    public Task<IActionResult> Update(Guid shopId, Guid productId, [FromBody] ProductInput input, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        RunAsync(() => products.UpdateAsync(AccessTo(shopId), productId, input, ifMatch, cancellationToken));

    [HttpPost("products/{productId:guid}/activate")]
    [ProducesResponseType(typeof(AdminProductDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> Activate(Guid shopId, Guid productId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        RunAsync(() => products.SetActiveAsync(AccessTo(shopId), productId, true, ifMatch, cancellationToken));

    [HttpPost("products/{productId:guid}/deactivate")]
    [ProducesResponseType(typeof(AdminProductDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> Deactivate(Guid shopId, Guid productId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        RunAsync(() => products.SetActiveAsync(AccessTo(shopId), productId, false, ifMatch, cancellationToken));

    /// <summary>The image of a product of the caller's shop, in any review state. Other shops answer 404.</summary>
    [HttpGet("products/{productId:guid}/image")]
    [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK, "image/jpeg", "image/png", "image/webp")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetImage(Guid shopId, Guid productId, CancellationToken cancellationToken)
    {
        try
        {
            var image = await products.OpenImageAsync(AccessTo(shopId), productId, cancellationToken);
            return image is null ? this.ImageNotFound() : this.ImageFile(image.Content, image.ContentType, "private, max-age=300");
        }
        catch (CatalogAdminException exception) { return this.CatalogProblem(exception); }
    }

    [HttpPut("products/{productId:guid}/image")]
    [RequestSizeLimit(ProductImageEndpoint.RequestLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = ProductImageEndpoint.RequestLimit)]
    [ProducesResponseType(typeof(AdminProductDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status415UnsupportedMediaType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> SetImage(Guid shopId, Guid productId, IFormFile? file, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            await using var content = file?.OpenReadStream() ?? Stream.Null;
            return await products.SetImageAsync(AccessTo(shopId), productId, new ProductImageUpload(content, file?.Length ?? 0, file?.ContentType), ifMatch, cancellationToken);
        });

    [HttpDelete("products/{productId:guid}/image")]
    [ProducesResponseType(typeof(AdminProductDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public Task<IActionResult> RemoveImage(Guid shopId, Guid productId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        RunAsync(() => products.RemoveImageAsync(AccessTo(shopId), productId, ifMatch, cancellationToken));

    private async Task<IActionResult> RunAsync(Func<Task<AdminProductDto>> change)
    {
        try
        {
            var product = await change();
            return this.OkWithVersion(product, product.Version);
        }
        catch (CatalogAdminException exception) { return this.CatalogProblem(exception); }
    }
}
