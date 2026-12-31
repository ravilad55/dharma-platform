using Dharma.Admin.Api.Authorization;
using Dharma.Pandit.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// The working time of any Pandit, ADMIN only. Hours and exceptions are entered on behalf of the Pandit and recorded as such; time zone and travel
/// pause belong to administrators alone. Every change needs <c>If-Match</c> with the version of the schedule. A change after which a confirmed
/// ceremony would lie outside the working time is 409 <c>schedule_time_reserved</c> and changes nothing.
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.AdminOnly)]
[Route("api/v1/admin/pandits/{panditId:guid}/schedule")]
[PanditBindingErrors]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
public sealed class AdminPanditScheduleController(IPanditScheduleAdministration schedules) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(PanditScheduleDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Get(Guid panditId, CancellationToken cancellationToken) => AnswerAsync(() => schedules.GetAsync(panditId, cancellationToken));

    /// <summary>Replaces the whole week. Refusals: 400 <c>schedule_hours_invalid</c>, <c>schedule_hours_overlap</c>.</summary>
    [HttpPut("weekly-hours")]
    [ProducesResponseType(typeof(PanditScheduleDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SetHours(Guid panditId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] WeeklyHoursRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => schedules.SetHoursAsync(this.Actor(), panditId, (request ?? throw PanditException.InvalidField("periods")).ToInput(), ifMatch, cancellationToken));

    /// <summary>Adds an exception. Unavailable time always wins over working time. Refusal: 400 <c>schedule_entry_invalid</c>.</summary>
    [HttpPost("entries")]
    [ProducesResponseType(typeof(PanditScheduleDto), StatusCodes.Status200OK)]
    public Task<IActionResult> AddEntry(Guid panditId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] CalendarEntryRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => schedules.AddEntryAsync(this.Actor(), panditId, (request ?? throw PanditException.InvalidField("kind")).ToInput(), ifMatch, cancellationToken));

    /// <summary>The entry stays in the history. 404 <c>schedule_entry_not_found</c> if it is over or cancelled already.</summary>
    [HttpPost("entries/{entryId:guid}/cancel")]
    [ProducesResponseType(typeof(PanditScheduleDto), StatusCodes.Status200OK)]
    public Task<IActionResult> CancelEntry(Guid panditId, Guid entryId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => schedules.CancelEntryAsync(this.Actor(), panditId, entryId, ifMatch, cancellationToken));

    /// <summary>Both values. Refusal: 400 <c>time_zone_unknown</c>.</summary>
    [HttpPut("settings")]
    [ProducesResponseType(typeof(PanditScheduleDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SetSettings(Guid panditId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ScheduleSettingsRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => schedules.SetSettingsAsync(this.Actor(), panditId, request?.TimeZone ?? throw PanditException.InvalidField("timeZone"),
            request.TravelBufferMinutes ?? throw PanditException.InvalidField("travelBufferMinutes"), ifMatch, cancellationToken));

    /// <summary>Every change, the newest first.</summary>
    [HttpGet("history")]
    [ProducesResponseType(typeof(IReadOnlyList<ScheduleChangeDto>), StatusCodes.Status200OK)]
    public Task<IActionResult> History(Guid panditId, CancellationToken cancellationToken) =>
        this.RunPanditAsync<IReadOnlyList<ScheduleChangeDto>>(async () => [.. (await schedules.ListChangesAsync(panditId, cancellationToken)).Select(ScheduleChangeDto.Of)]);

    private Task<IActionResult> AnswerAsync(Func<Task<PanditScheduleDetails>> action) => this.RunPanditAsync(async () => PanditScheduleDto.Of(await action()), schedule => schedule.Version);
}
