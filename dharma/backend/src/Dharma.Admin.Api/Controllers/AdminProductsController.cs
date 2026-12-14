using Dharma.Admin.Api.Authorization;
using Dharma.Api.Hosting;
using Dharma.PoojaSamagri.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// Products of every shop, in every state. ADMIN only. Administrators choose the shop when
/// creating a product and are the only ones who approve or reject. Changes need <c>If-Match</c>
/// and are audited.
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.AdminOnly)]
[Route("api/v1/admin/products")]
public sealed class AdminProductsController(IProductAdministrationService products) : ControllerBase
{
    private ProductAccess Access => ProductAccess.Administrator(this.Actor());

    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<AdminProductDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List(
        [FromQuery] string? search,
        [FromQuery] Guid? shopId,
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
            var query = AdminProductQuery.Create(page, pageSize, search, shopId, categoryId, status, approval, sort);
            return Ok(await products.ListAsync(Access, query, cancellationToken));
        }
        catch (CatalogAdminException exception) { return this.CatalogProblem(exception); }
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(AdminProductDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var product = await products.GetAsync(Access, id, cancellationToken);
        return product is null
            ? this.CatalogProblem(new CatalogAdminException("product_not_found", 404, "The product was not found."))
            : this.OkWithVersion(product, product.Version);
    }

    [HttpPost]
    [ProducesResponseType(typeof(AdminProductDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create([FromBody] ProductInput input, CancellationToken cancellationToken)
    {
        try
        {
            var created = await products.CreateAsync(Access, input, cancellationToken);
            Response.Headers.ETag = $"\"{created.Version}\"";
            return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
        }
        catch (CatalogAdminException exception) { return this.CatalogProblem(exception); }
    }

    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(AdminProductDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    public Task<IActionResult> Update(Guid id, [FromBody] ProductInput input, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        RunAsync(() => products.UpdateAsync(Access, id, input, ifMatch, cancellationToken));

    [HttpPost("{id:guid}/activate")]
    [ProducesResponseType(typeof(AdminProductDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    public Task<IActionResult> Activate(Guid id, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        RunAsync(() => products.SetActiveAsync(Access, id, true, ifMatch, cancellationToken));

    [HttpPost("{id:guid}/deactivate")]
    [ProducesResponseType(typeof(AdminProductDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    public Task<IActionResult> Deactivate(Guid id, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        RunAsync(() => products.SetActiveAsync(Access, id, false, ifMatch, cancellationToken));

    [HttpPost("{id:guid}/approve")]
    [ProducesResponseType(typeof(AdminProductDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    public Task<IActionResult> Approve(Guid id, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        RunAsync(() => products.ReviewAsync(Access, id, true, ifMatch, cancellationToken));

    [HttpPost("{id:guid}/reject")]
    [ProducesResponseType(typeof(AdminProductDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    public Task<IActionResult> Reject(Guid id, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        RunAsync(() => products.ReviewAsync(Access, id, false, ifMatch, cancellationToken));

    /// <summary>The product's image, in any state (administrators see every shop).</summary>
    [HttpGet("{id:guid}/image")]
    [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK, "image/jpeg", "image/png", "image/webp")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetImage(Guid id, CancellationToken cancellationToken)
    {
        var image = await products.OpenImageAsync(Access, id, cancellationToken);
        return image is null ? this.ImageNotFound() : this.ImageFile(image.Content, image.ContentType, "private, max-age=300");
    }

    [HttpPut("{id:guid}/image")]
    [RequestSizeLimit(ProductImageEndpoint.RequestLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = ProductImageEndpoint.RequestLimit)]
    [ProducesResponseType(typeof(AdminProductDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status415UnsupportedMediaType)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> SetImage(Guid id, IFormFile? file, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            await using var content = file?.OpenReadStream() ?? Stream.Null;
            return await products.SetImageAsync(Access, id, new ProductImageUpload(content, file?.Length ?? 0, file?.ContentType), ifMatch, cancellationToken);
        });

    [HttpDelete("{id:guid}/image")]
    [ProducesResponseType(typeof(AdminProductDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    public Task<IActionResult> RemoveImage(Guid id, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        RunAsync(() => products.RemoveImageAsync(Access, id, ifMatch, cancellationToken));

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

internal static class ProductImageEndpoint
{
    /// <summary>The 5 MB image plus room for the multipart envelope; larger requests get 413 from the server.</summary>
    public const long RequestLimit = ProductImageRules.MaxBytes + 64 * 1024;
}
