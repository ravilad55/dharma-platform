using Dharma.Admin.Api.Authorization;
using Dharma.Api.Hosting;
using Dharma.PoojaSamagri.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// Read-only catalog for the admin portal, ADMIN only in this phase. Uses the same catalog query
/// service as the customer API, so it shows customer-visible items only. Shop-owner product access
/// will need its own ownership-checked endpoints.
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.AdminOnly)]
[Route("api/v1")]
public sealed class CatalogController(ICatalogQueryService catalogQueryService) : ControllerBase
{
    [HttpGet("product-categories")]
    [ProducesResponseType(typeof(IReadOnlyList<ProductCategoryDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetCategories(CancellationToken cancellationToken) =>
        Ok(await catalogQueryService.GetCategoriesAsync(cancellationToken));

    [HttpGet("products")]
    [ProducesResponseType(typeof(PagedResult<ProductSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> GetProducts(
        [FromQuery] Guid? categoryId,
        [FromQuery] string? search,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        var error = ProductQuery.Validate(search, page, pageSize);
        if (error is not null) return this.Problem("products_query_invalid", StatusCodes.Status400BadRequest, "Product request is invalid", error);
        return Ok(await catalogQueryService.GetProductsAsync(new ProductQuery(categoryId, search, page, pageSize), cancellationToken));
    }

    [HttpGet("products/{id:guid}")]
    [ProducesResponseType(typeof(ProductDetailsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetProduct(Guid id, CancellationToken cancellationToken)
    {
        var product = await catalogQueryService.GetProductAsync(id, cancellationToken);
        return product is null ? NotFound() : Ok(product);
    }
}
