using Dharma.Admin.Api.Authorization;
using Dharma.Pandit.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// Categories of the Pooja catalogue. Every administrator reads them. Because customers see a change of an active category at once, only a content
/// approver changes them. A category is never deleted, only deactivated. Changes need <c>If-Match</c> as in <see cref="AdminPoojasController"/>.
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.AdminOnly)]
[Route("api/v1/admin/pooja-categories")]
[PanditBindingErrors("pooja_request_invalid", PanditEndpoint.PoojaTitle)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
public sealed class AdminPoojaCategoriesController(IPoojaAdministrationService poojas) : ControllerBase
{
    /// <summary>All of them, by display order and name.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<AdminPoojaCategoryDto>), StatusCodes.Status200OK)]
    public Task<IActionResult> List(CancellationToken cancellationToken) =>
        this.RunPanditAsync<IReadOnlyList<AdminPoojaCategoryDto>>(async () => [.. (await poojas.ListCategoriesAsync(cancellationToken)).Select(AdminPoojaCategoryDto.Of)], title: PanditEndpoint.PoojaTitle);

    /// <summary>Starts inactive. A name that is in use is 409 <c>pooja_category_name_taken</c>.</summary>
    [HttpPost]
    [Authorize(Policy = AdminAuthorization.ContentApprover)]
    [ProducesResponseType(typeof(AdminPoojaCategoryDto), StatusCodes.Status201Created)]
    public Task<IActionResult> Create([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PoojaCategoryRequest? request, CancellationToken cancellationToken) =>
        this.RunPanditAsync(async () => AdminPoojaCategoryDto.Of(await poojas.CreateCategoryAsync(this.Actor(), (request ?? throw PoojaRequest.Missing("name")).ToInput(), cancellationToken)),
            category => category.Version, _ => "/api/v1/admin/pooja-categories", PanditEndpoint.PoojaTitle);

    /// <summary>Replaces name, description and display order.</summary>
    [HttpPut("{categoryId:guid}")]
    [Authorize(Policy = AdminAuthorization.ContentApprover)]
    [ProducesResponseType(typeof(AdminPoojaCategoryDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Update(Guid categoryId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PoojaCategoryRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => poojas.UpdateCategoryAsync(this.Actor(), categoryId, (request ?? throw PoojaRequest.Missing("name")).ToInput(), ifMatch, cancellationToken));

    [HttpPost("{categoryId:guid}/activate")]
    [Authorize(Policy = AdminAuthorization.ContentApprover)]
    [ProducesResponseType(typeof(AdminPoojaCategoryDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Activate(Guid categoryId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => poojas.SetCategoryActiveAsync(this.Actor(), categoryId, active: true, ifMatch, cancellationToken));

    /// <summary>Its Poojas disappear for customers with it, but stay published: they are back as soon as the category is active again.</summary>
    [HttpPost("{categoryId:guid}/deactivate")]
    [Authorize(Policy = AdminAuthorization.ContentApprover)]
    [ProducesResponseType(typeof(AdminPoojaCategoryDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Deactivate(Guid categoryId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => poojas.SetCategoryActiveAsync(this.Actor(), categoryId, active: false, ifMatch, cancellationToken));

    private Task<IActionResult> AnswerAsync(Func<Task<PoojaCategory>> action) => this.RunPanditAsync(async () => AdminPoojaCategoryDto.Of(await action()), category => category.Version, title: PanditEndpoint.PoojaTitle);
}
