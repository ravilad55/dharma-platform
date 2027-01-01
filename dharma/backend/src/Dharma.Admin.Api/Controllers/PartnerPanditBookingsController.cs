using Dharma.Admin.Api.Authorization;
using Dharma.Api.Hosting;
using Dharma.Booking.Application;
using Dharma.Booking.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// The bookings of the signed-in Pandit. The policy only checks account and session; the service reads the membership on every request, and a Pandit or a
/// booking that is not the caller's answers 404 <c>booking_not_found</c>, also to an administrator.
/// <para>
/// Before the confirmation only PIN code and city are shown; name, phone number, address and instructions follow from then until 24 hours after the planned
/// end (B7). Price, reasons of the customer and the other Pandits are never shown.
/// </para>
/// <para>Every step needs <c>If-Match</c>: missing 428, outdated 412 <c>version_mismatch</c>. A step that has already happened returns the present state.</para>
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.PanditPartner)]
[Route("api/v1/partner/pandits/{panditId:guid}/bookings")]
[PanditBindingErrors(BookingEndpoint.InvalidCode, BookingEndpoint.ProblemTitle)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
public sealed class PartnerPanditBookingsController(IPanditBookings bookings) : ControllerBase
{
    /// <summary><c>filter</c>: <c>open</c> (the nearest first), <c>waiting</c> for an answer of this Pandit, or <c>past</c> (the latest first).</summary>
    [HttpGet]
    [ProducesResponseType(typeof(BookingPage<PanditBookingSummary>), StatusCodes.Status200OK)]
    public Task<IActionResult> List(Guid panditId, [FromQuery] string filter = "open", [FromQuery] int page = 1, [FromQuery] int pageSize = BookingPaging.DefaultSize, CancellationToken cancellationToken = default) =>
        this.RunBookingAsync(() => bookings.ListAsync(User.GetUserId(), panditId, BookingCodes.Require<PanditBookingFilter>(filter, "filter"), new BookingPaging(page, pageSize), cancellationToken));

    [HttpGet("{bookingId:guid}")]
    [ProducesResponseType(typeof(PanditBookingView), StatusCodes.Status200OK)]
    public Task<IActionResult> Get(Guid panditId, Guid bookingId, CancellationToken cancellationToken) => AnswerAsync(panditId, bookingId, null, cancellationToken);

    /// <summary>The last acceptance confirms the booking. Refusals: 409 <c>booking_deadline_passed</c>, <c>booking_step_not_possible</c>.</summary>
    [HttpPost("{bookingId:guid}/accept")]
    [ProducesResponseType(typeof(PanditBookingView), StatusCodes.Status200OK)]
    public Task<IActionResult> Accept(Guid panditId, Guid bookingId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(panditId, bookingId, () => bookings.AcceptAsync(User.GetUserId(), panditId, bookingId, ifMatch, cancellationToken), cancellationToken);

    /// <summary>Another Pandit is asked, or the request ends (B2). The reason is optional and only for administrators.</summary>
    [HttpPost("{bookingId:guid}/decline")]
    [ProducesResponseType(typeof(PanditBookingView), StatusCodes.Status200OK)]
    public Task<IActionResult> Decline(Guid panditId, Guid bookingId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] BookingReasonRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(panditId, bookingId, () => bookings.DeclineAsync(User.GetUserId(), panditId, bookingId, request?.Reason, ifMatch, cancellationToken), cancellationToken);

    /// <summary>Says that the Pandit cannot come to a confirmed ceremony, with a reason. It stays confirmed until an administrator has acted (B4).</summary>
    [HttpPost("{bookingId:guid}/report-unavailable")]
    [ProducesResponseType(typeof(PanditBookingView), StatusCodes.Status200OK)]
    public Task<IActionResult> ReportUnavailable(Guid panditId, Guid bookingId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] BookingReasonRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(panditId, bookingId, () => bookings.ReportUnavailableAsync(User.GetUserId(), panditId, bookingId, request?.Reason, ifMatch, cancellationToken), cancellationToken);

    /// <summary>Agrees to the new time. When all have agreed, the booking moves.</summary>
    [HttpPost("{bookingId:guid}/move/accept")]
    [ProducesResponseType(typeof(PanditBookingView), StatusCodes.Status200OK)]
    public Task<IActionResult> AcceptMove(Guid panditId, Guid bookingId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(panditId, bookingId, () => bookings.AnswerMoveAsync(User.GetUserId(), panditId, bookingId, accept: true, ifMatch, cancellationToken), cancellationToken);

    /// <summary>The old time stays valid.</summary>
    [HttpPost("{bookingId:guid}/move/decline")]
    [ProducesResponseType(typeof(PanditBookingView), StatusCodes.Status200OK)]
    public Task<IActionResult> DeclineMove(Guid panditId, Guid bookingId, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(panditId, bookingId, () => bookings.AnswerMoveAsync(User.GetUserId(), panditId, bookingId, accept: false, ifMatch, cancellationToken), cancellationToken);

    /// <summary>How the ceremony ended, after its planned end and only by the Pandit who leads (B8). Refusals: 409 <c>booking_not_over</c>, <c>booking_only_lead</c>.</summary>
    [HttpPost("{bookingId:guid}/outcome")]
    [ProducesResponseType(typeof(PanditBookingView), StatusCodes.Status200OK)]
    public Task<IActionResult> RecordOutcome(Guid panditId, Guid bookingId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] BookingOutcomeRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(panditId, bookingId, () => bookings.FinishAsync(User.GetUserId(), panditId, bookingId, BookingCodes.RequireEnd(request?.Outcome, request?.Absent), ifMatch, cancellationToken), cancellationToken);

    private Task<IActionResult> AnswerAsync(Guid panditId, Guid bookingId, Func<Task<PoojaBooking>>? step, CancellationToken cancellationToken) => this.RunBookingAsync(async () =>
    {
        if (step is not null) await step();
        return await bookings.GetAsync(User.GetUserId(), panditId, bookingId, cancellationToken);
    }, booking => booking.Version);
}
