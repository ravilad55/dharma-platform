using Dharma.Admin.Api.Authorization;
using Dharma.Pandit.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// The working time of any Pandit, ADMIN only. Hours and exceptions are entered on behalf of the Pandit and recorded as such; time zone, travel
/// pause, area and Poojas belong to administrators alone, and can be entered before the verification. Every change needs <c>If-Match</c> with the version of the schedule. A change after which a confirmed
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
public sealed class AdminPanditScheduleController(IPanditScheduleAdministration schedules, IPanditScheduleCheck check) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(PanditScheduleDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Get(Guid panditId, CancellationToken cancellationToken) => AnswerAsync(() => schedules.GetAsync(panditId, cancellationToken));

    /// <summary>Replaces the whole week. Refusals: 400 <c>schedule_hours_invalid</c>, <c>schedule_hours_overlap</c>.</summary>
    [HttpPut("weekly-hours")]
    [ProducesResponseType(typeof(PanditScheduleDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SetHours(Guid panditId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] WeeklyHoursRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => schedules.SetHoursAsync(this.Actor(), panditId, (request ?? throw PanditException.InvalidField("periods")).ToInput(), ifMatch, cancellationToken));

    /// <summary>Adds an exception. Unavailable time always wins over working time. Refusals: 400 <c>schedule_entry_invalid</c>, 409 <c>schedule_entry_limit</c>.</summary>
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

    /// <summary>
    /// Replaces all PIN codes. Confirmed ceremonies stay. Refusals: 400 <c>pin_code_invalid</c>, <c>pin_code_repeated</c>, <c>service_area_too_large</c>.
    /// </summary>
    [HttpPut("service-area")]
    [ProducesResponseType(typeof(PanditScheduleDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SetServiceArea(Guid panditId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ServiceAreaRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => schedules.SetServiceAreaAsync(this.Actor(), panditId, request?.PostalCodes ?? throw PanditException.InvalidField("postalCodes"), ifMatch, cancellationToken));

    /// <summary>
    /// Replaces the list of Poojas that this Pandit performs. Confirmed ceremonies stay. Refusals: 400 <c>schedule_poojas_invalid</c>,
    /// 404 <c>pooja_not_found</c>, 409 <c>pooja_archived</c>.
    /// </summary>
    [HttpPut("poojas")]
    [ProducesResponseType(typeof(PanditScheduleDto), StatusCodes.Status200OK)]
    public Task<IActionResult> SetPoojas(Guid panditId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PerformedPoojasRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(() => schedules.SetPoojasAsync(this.Actor(), panditId, request?.PoojaIds ?? throw PanditException.InvalidField("poojaIds"), ifMatch, cancellationToken));

    /// <summary>The times of this Pandit on one day (<c>yyyy-MM-dd</c>, at the place of the ceremony), or why there are none. It reserves nothing.</summary>
    [HttpGet("check")]
    [ProducesResponseType(typeof(ScheduleCheckDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Check(Guid panditId, [FromQuery] Guid? poojaId, [FromQuery] string? postalCode, [FromQuery] string? date, CancellationToken cancellationToken) =>
        this.RunPanditAsync(async () => ScheduleCheckDto.Of(await check.CheckAsync(panditId, poojaId ?? throw PanditException.InvalidField("poojaId"), postalCode, ScheduleRequest.Date(date, "date"), cancellationToken)));

    /// <summary>Every change, the newest first.</summary>
    [HttpGet("history")]
    [ProducesResponseType(typeof(IReadOnlyList<ScheduleChangeDto>), StatusCodes.Status200OK)]
    public Task<IActionResult> History(Guid panditId, CancellationToken cancellationToken) =>
        this.RunPanditAsync<IReadOnlyList<ScheduleChangeDto>>(async () => [.. (await schedules.ListChangesAsync(panditId, cancellationToken)).Select(ScheduleChangeDto.Of)]);

    /// <summary>One change with the whole lists of PIN codes or Poojas before and after it. 404 <c>schedule_change_not_found</c>.</summary>
    [HttpGet("history/{scheduleVersion:long}")]
    [ProducesResponseType(typeof(ScheduleChangeDetailsDto), StatusCodes.Status200OK)]
    public Task<IActionResult> Change(Guid panditId, long scheduleVersion, CancellationToken cancellationToken) =>
        this.RunPanditAsync(async () => ScheduleChangeDetailsDto.Of(await schedules.GetChangeAsync(panditId, scheduleVersion, cancellationToken)));

    private Task<IActionResult> AnswerAsync(Func<Task<PanditScheduleDetails>> action) => this.RunPanditAsync(async () => PanditScheduleDto.Of(await action()), schedule => schedule.Version);
}
