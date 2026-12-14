using Dharma.Admin.Api.Authorization;
using Dharma.PoojaSamagri.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// Product category management. ADMIN only. Inactive categories are listed and editable here.
/// Changes need <c>If-Match</c> with the version from the <c>ETag</c> header (or the
/// <c>version</c> field) and are audited. Categories are deactivated, never deleted.
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.AdminOnly)]
[Route("api/v1/admin/product-categories")]
public sealed class AdminProductCategoriesController(ICategoryAdministrationService categories) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<AdminCategoryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List(
        [FromQuery] string? search,
        [FromQuery] string? status,
        [FromQuery] string? sort,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        try { return Ok(await categories.ListAsync(AdminCategoryQuery.Create(page, pageSize, search, status, sort), cancellationToken)); }
        catch (CatalogAdminException exception) { return this.CatalogProblem(exception); }
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(AdminCategoryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        var category = await categories.GetAsync(id, cancellationToken);
        return category is null
            ? this.CatalogProblem(new CatalogAdminException("category_not_found", 404, "The category was not found."))
            : this.OkWithVersion(category, category.Version);
    }

    [HttpPost]
    [ProducesResponseType(typeof(AdminCategoryDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create([FromBody] CategoryInput input, CancellationToken cancellationToken)
    {
        try
        {
            var created = await categories.CreateAsync(this.Actor(), input, cancellationToken);
            Response.Headers.ETag = $"\"{created.Version}\"";
            return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
        }
        catch (CatalogAdminException exception) { return this.CatalogProblem(exception); }
    }

    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(AdminCategoryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    public async Task<IActionResult> Update(Guid id, [FromBody] CategoryInput input, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken)
    {
        try
        {
            var updated = await categories.UpdateAsync(this.Actor(), id, input, ifMatch, cancellationToken);
            return this.OkWithVersion(updated, updated.Version);
        }
        catch (CatalogAdminException exception) { return this.CatalogProblem(exception); }
    }

    [HttpPost("{id:guid}/activate")]
    [ProducesResponseType(typeof(AdminCategoryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    public Task<IActionResult> Activate(Guid id, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        SetActiveAsync(id, true, ifMatch, cancellationToken);

    [HttpPost("{id:guid}/deactivate")]
    [ProducesResponseType(typeof(AdminCategoryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    public Task<IActionResult> Deactivate(Guid id, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        SetActiveAsync(id, false, ifMatch, cancellationToken);

    private async Task<IActionResult> SetActiveAsync(Guid id, bool active, string? ifMatch, CancellationToken cancellationToken)
    {
        try
        {
            var category = await categories.SetActiveAsync(this.Actor(), id, active, ifMatch, cancellationToken);
            return this.OkWithVersion(category, category.Version);
        }
        catch (CatalogAdminException exception) { return this.CatalogProblem(exception); }
    }
}
