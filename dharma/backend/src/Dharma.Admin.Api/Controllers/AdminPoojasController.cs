using Dharma.Admin.Api.Authorization;
using Dharma.Pandit.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// The catalogue of Poojas. Every administrator writes drafts and submits them; only a content approver (ADMIN and CONTENT_APPROVER) approves, rejects,
/// publishes, unpublishes and archives. Customers only ever see a released revision, which never changes: a change of a published Pooja is a new
/// revision with an approval of its own.
/// <para>
/// Every change except a new Pooja needs <c>If-Match</c>: missing 428 <c>precondition_required</c>, of another resource 400 <c>if_match_invalid</c>,
/// outdated 412 <c>version_mismatch</c>. A step that the state does not allow is 409 <c>pooja_step_not_possible</c>, of an archived Pooja 409
/// <c>pooja_archived</c>. Every change is audited in its own transaction.
/// </para>
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.AdminOnly)]
[Route("api/v1/admin/poojas")]
[PanditBindingErrors("pooja_request_invalid", PanditEndpoint.PoojaTitle)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
public sealed class AdminPoojasController(IPoojaAdministrationService poojas) : ControllerBase
{
    /// <summary>
    /// The latest change first. <c>search</c> looks in the name and the short description of the latest revision; <c>status</c>: <c>draft</c>, <c>pending_approval</c>, <c>rejected</c>
    /// or <c>approved</c> (its latest revision stands there), <c>published</c>, <c>unpublished</c> or <c>archived</c>; <c>page</c> and <c>pageSize</c> (1–100).
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(AdminPoojaPageDto), StatusCodes.Status200OK)]
    public Task<IActionResult> List([FromQuery] string? search, [FromQuery] Guid? categoryId, [FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int pageSize = PanditSearch.DefaultPageSize,
        CancellationToken cancellationToken = default) =>
        this.RunPanditAsync(async () => AdminPoojaPageDto.Of(await poojas.ListAsync(PoojaSearch.Create(search, categoryId, status, page, pageSize), cancellationToken)), title: PanditEndpoint.PoojaTitle);

    /// <summary>With the draft 1. Nothing of it is visible to customers.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(AdminPoojaDto), StatusCodes.Status201Created)]
    public Task<IActionResult> Create([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PoojaContentRequest? request, CancellationToken cancellationToken) =>
        AnswerAsync(() => poojas.CreateAsync(this.Actor(), Content(request), cancellationToken), cancellationToken, pooja => $"/api/v1/admin/poojas/{pooja.Id}");

    [HttpGet("{poojaId:guid}")]
    [ProducesResponseType(typeof(AdminPoojaDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Get(Guid poojaId, CancellationToken cancellationToken) => AnswerAsync(() => poojas.GetAsync(poojaId, cancellationToken), cancellationToken);

    /// <summary>Every revision with its content, the first one first.</summary>
    [HttpGet("{poojaId:guid}/revisions")]
    [ProducesResponseType(typeof(IReadOnlyList<AdminPoojaRevisionDto>), StatusCodes.Status200OK)]
    public Task<IActionResult> ListRevisions(Guid poojaId, CancellationToken cancellationToken) => this.RunPanditAsync<IReadOnlyList<AdminPoojaRevisionDto>>(async () =>
    {
        var revisions = await poojas.ListRevisionsAsync(poojaId, cancellationToken);
        var products = await poojas.FindProductsAsync(revisions, cancellationToken);
        return [.. revisions.Select(revision => AdminPoojaRevisionDto.Of(revision, products))];
    }, title: PanditEndpoint.PoojaTitle);

    /// <summary>Every step with its internal note, the first one first. Nothing in it can be changed or removed.</summary>
    [HttpGet("{poojaId:guid}/history")]
    [ProducesResponseType(typeof(IReadOnlyList<AdminPoojaEventDto>), StatusCodes.Status200OK)]
    public Task<IActionResult> ListHistory(Guid poojaId, CancellationToken cancellationToken) =>
        this.RunPanditAsync<IReadOnlyList<AdminPoojaEventDto>>(async () => [.. (await poojas.ListEventsAsync(poojaId, cancellationToken)).Select(AdminPoojaEventDto.Of)], title: PanditEndpoint.PoojaTitle);

    // ---- drafts: every administrator ----

    /// <summary>The next revision as a copy of the released one. 409 <c>pooja_draft_exists</c> while another one is being worked on.</summary>
    [HttpPost("{poojaId:guid}/revisions")]
    [ProducesResponseType(typeof(AdminPoojaDto), StatusCodes.Status200OK)]
    public Task<IActionResult> StartRevision(Guid poojaId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => poojas.StartRevisionAsync(this.Actor(), poojaId, ifMatch, cancellationToken), cancellationToken);

    /// <summary>Replaces the whole content of a draft or a rejected revision, which becomes a draft again. A submitted or approved one must be withdrawn first.</summary>
    [HttpPut("{poojaId:guid}/draft")]
    [ProducesResponseType(typeof(AdminPoojaDto), StatusCodes.Status200OK)]
    public Task<IActionResult> UpdateDraft(Guid poojaId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PoojaContentRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => poojas.UpdateDraftAsync(this.Actor(), poojaId, Content(request), ifMatch, cancellationToken), cancellationToken);

    /// <summary>From <c>draft</c> to <c>pending_approval</c>.</summary>
    [HttpPost("{poojaId:guid}/submit")]
    [ProducesResponseType(typeof(AdminPoojaDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Submit(Guid poojaId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => poojas.SubmitAsync(this.Actor(), poojaId, ifMatch, cancellationToken), cancellationToken);

    /// <summary>From <c>pending_approval</c> or <c>approved</c> back to <c>draft</c>. An approval is lost.</summary>
    [HttpPost("{poojaId:guid}/withdraw")]
    [ProducesResponseType(typeof(AdminPoojaDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Withdraw(Guid poojaId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => poojas.WithdrawAsync(this.Actor(), poojaId, ifMatch, cancellationToken), cancellationToken);

    // ---- decisions: only a content approver ----

    /// <summary>From <c>pending_approval</c>. Customers see nothing of it before it is published.</summary>
    [HttpPost("{poojaId:guid}/approve")]
    [Authorize(Policy = AdminAuthorization.ContentApprover)]
    [ProducesResponseType(typeof(AdminPoojaDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Approve(Guid poojaId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => poojas.ApproveAsync(this.Actor(), poojaId, ifMatch, cancellationToken), cancellationToken);

    /// <summary>From <c>pending_approval</c>. The internal note is required (400 <c>internal_note_required</c>).</summary>
    [HttpPost("{poojaId:guid}/reject")]
    [Authorize(Policy = AdminAuthorization.ContentApprover)]
    [ProducesResponseType(typeof(AdminPoojaDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Reject(Guid poojaId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PoojaNoteRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => poojas.RejectAsync(this.Actor(), poojaId, request?.Note, ifMatch, cancellationToken), cancellationToken);

    /// <summary>The approved revision, or the released one of an unpublished Pooja. An inactive category is 409 <c>pooja_category_inactive</c>.</summary>
    [HttpPost("{poojaId:guid}/publish")]
    [Authorize(Policy = AdminAuthorization.ContentApprover)]
    [ProducesResponseType(typeof(AdminPoojaDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Publish(Guid poojaId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PoojaPublishRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => poojas.PublishAsync(this.Actor(), poojaId, PoojaRequest.Need(request?.RevisionNumber, "revisionNumber"), ifMatch, cancellationToken), cancellationToken);

    /// <summary>Has effect with the next request of a customer. A revision that is being worked on stays as it is.</summary>
    [HttpPost("{poojaId:guid}/unpublish")]
    [Authorize(Policy = AdminAuthorization.ContentApprover)]
    [ProducesResponseType(typeof(AdminPoojaDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Unpublish(Guid poojaId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PoojaNoteRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => poojas.UnpublishAsync(this.Actor(), poojaId, request?.Note, ifMatch, cancellationToken), cancellationToken);

    /// <summary>Final. A published Pooja must be unpublished first. Nothing is deleted.</summary>
    [HttpPost("{poojaId:guid}/archive")]
    [Authorize(Policy = AdminAuthorization.ContentApprover)]
    [ProducesResponseType(typeof(AdminPoojaDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Archive(Guid poojaId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PoojaNoteRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => poojas.ArchiveAsync(this.Actor(), poojaId, request?.Note, ifMatch, cancellationToken), cancellationToken);

    private static PoojaContent Content(PoojaContentRequest? request) => (request ?? throw PoojaRequest.Missing("name")).ToInput();

    private Task<IActionResult> AnswerAsync(Func<Task<PoojaDetails>> action, CancellationToken cancellationToken, Func<AdminPoojaDto, string>? location = null) => this.RunPanditAsync(async () =>
    {
        var pooja = await action();
        return AdminPoojaDto.Of(pooja, await poojas.FindProductsAsync(new[] { pooja.Live, pooja.Working }.OfType<PoojaRevision>(), cancellationToken));
    }, pooja => pooja.Version, location, PanditEndpoint.PoojaTitle);
}
