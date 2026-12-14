using Dharma.Api.Hosting;
using Dharma.PoojaSamagri.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Api.Controllers;

[ApiController]
[Route("api/v1")]
public sealed class ProductsController(ICatalogQueryService catalogQueryService, ICustomerProductImageService productImages) : ControllerBase
{
    [AllowAnonymous]
    [HttpGet("product-categories")]
    [ProducesResponseType(typeof(IReadOnlyList<ProductCategoryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ProductCategoryDto>>> GetCategories(CancellationToken cancellationToken) =>
        Ok(await catalogQueryService.GetCategoriesAsync(cancellationToken));

    [AllowAnonymous]
    [HttpGet("products")]
    [ProducesResponseType(typeof(PagedResult<ProductSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<ProductSummaryDto>>> GetProducts(
        [FromQuery] Guid? categoryId,
        [FromQuery] string? search,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        if (ProductQuery.Validate(search, page, pageSize) is { } error)
            return BadRequest(new ValidationProblemDetails(new Dictionary<string, string[]> { ["query"] = [error] })
            {
                Instance = HttpContext.Request.Path
            });

        return Ok(await catalogQueryService.GetProductsAsync(new ProductQuery(categoryId, search, page, pageSize), cancellationToken));
    }

    [AllowAnonymous]
    [HttpGet("products/{id:guid}")]
    [ProducesResponseType(typeof(ProductDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ProductDetailsDto>> GetProduct(Guid id, CancellationToken cancellationToken)
    {
        var product = await catalogQueryService.GetProductAsync(id, cancellationToken);
        return product is null ? NotFound() : Ok(product);
    }

    /// <summary>
    /// A product's image, for products the customer catalog shows (active, available, approved,
    /// active category and shop). Hidden products answer 404 like missing ones.
    /// </summary>
    [AllowAnonymous]
    [HttpGet("products/{id:guid}/image")]
    [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK, "image/jpeg", "image/png", "image/webp")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetProductImage(Guid id, CancellationToken cancellationToken)
    {
        var image = await productImages.OpenAsync(id, cancellationToken);
        // Short public caching: the URL changes when the image does, and a hidden product stops
        // being served within minutes.
        return image is null ? this.ImageNotFound() : this.ImageFile(image.Content, image.ContentType, "public, max-age=300");
    }
}
