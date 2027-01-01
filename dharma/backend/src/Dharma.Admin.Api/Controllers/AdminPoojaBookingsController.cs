using Dharma.Admin.Api.Authorization;
using Dharma.Api.Hosting;
using Dharma.Booking.Application;
using Dharma.Booking.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Dharma.Admin.Api.Controllers;

/// <summary>
/// The Pooja bookings, ADMIN only. No answer holds name, phone number, address or instructions of a customer, except the one of <c>contact</c>, which needs
/// the permission BOOKING_CONTACT in addition; every call of it is audited, also a refused one (B12).
/// <para>
/// Every change needs <c>If-Match</c>: missing 428, outdated 412 <c>version_mismatch</c>. A step that has already happened returns the present state. Every
/// change and every refused one is audited, without the text that somebody typed.
/// </para>
/// </summary>
[ApiController]
[Authorize(Policy = AdminAuthorization.AdminOnly)]
[Route("api/v1/admin/pooja-bookings")]
[PanditBindingErrors(BookingEndpoint.InvalidCode, BookingEndpoint.ProblemTitle)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
public sealed class AdminPoojaBookingsController(IBookingAdministration bookings, IAuthorizationService authorization) : ControllerBase
{
    /// <summary>
    /// The latest start first; with <c>attention</c> the nearest. <c>status</c>: <c>requested</c>, <c>confirmed</c>, <c>declined</c>, <c>expired</c>, <c>cancelled</c>,
    /// <c>completed</c> or <c>not_held</c>. <c>attention</c>: <c>pandit_unavailable</c> (a Pandit reported not to be able to come), <c>pandit_no_longer_matches</c> (no longer
    /// performs the Pooja or comes to the PIN code; the booking stays valid) or <c>end_not_recorded</c>. <c>from</c> and <c>until</c> are moments with an offset.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(BookingPage<AdminBookingSummary>), StatusCodes.Status200OK)]
    public Task<IActionResult> Search([FromQuery] string? status = null, [FromQuery] string? attention = null, [FromQuery] string? from = null, [FromQuery] string? until = null, [FromQuery] Guid? panditId = null, [FromQuery] Guid? customerUserId = null,
        [FromQuery] Guid? poojaId = null, [FromQuery] string? postalCode = null, [FromQuery] int page = 1, [FromQuery] int pageSize = BookingPaging.DefaultSize, CancellationToken cancellationToken = default) =>
        this.RunBookingAsync(() => bookings.SearchAsync(new BookingSearch(
            status is null ? null : BookingCodes.Require<BookingState>(status, nameof(status)), attention is null ? null : BookingCodes.Require<BookingAttention>(attention, nameof(attention)),
            from is null ? null : BookingTimes.Require(from, nameof(from)), until is null ? null : BookingTimes.Require(until, nameof(until)), panditId, customerUserId, poojaId, postalCode), new BookingPaging(page, pageSize), cancellationToken));

    /// <summary>With all Pandits who were asked, whether they still match, and the history.</summary>
    [HttpGet("{bookingId:guid}")]
    [ProducesResponseType(typeof(AdminBookingView), StatusCodes.Status200OK)]
    public Task<IActionResult> Get(Guid bookingId, CancellationToken cancellationToken) => AnswerAsync(bookingId, null, cancellationToken);

    /// <summary>Name, phone number, address and instructions. Without the permission: 403 <c>booking_contact_forbidden</c>.</summary>
    [HttpGet("{bookingId:guid}/contact")]
    [ProducesResponseType(typeof(BookingContact), StatusCodes.Status200OK)]
    public Task<IActionResult> GetContact(Guid bookingId, CancellationToken cancellationToken) => this.RunBookingAsync(async () =>
        // Asked here and not as a policy of the endpoint, because a policy would refuse without an audit record.
        await bookings.ReadContactAsync(this.GetAuditActor(), (await authorization.AuthorizeAsync(User, null, AdminAuthorization.BookingContact)).Succeeded, bookingId, cancellationToken));

    /// <summary>Who could take over at this moment: ready, free, and for this Pooja and PIN code. Nothing is reserved.</summary>
    [HttpGet("{bookingId:guid}/replacements")]
    [ProducesResponseType(typeof(IReadOnlyList<BookingReplacementView>), StatusCodes.Status200OK)]
    public Task<IActionResult> ListReplacements(Guid bookingId, CancellationToken cancellationToken) => this.RunBookingAsync(() => bookings.ListReplacementsAsync(bookingId, cancellationToken));

    /// <summary>
    /// Another Pandit takes over a confirmed booking before its start; time, place and price stay (B3). The administrator confirms that the replacement agreed by
    /// phone. The customer is not asked. Refusal: 409 <c>replacement_not_available</c>.
    /// </summary>
    [HttpPost("{bookingId:guid}/exchange")]
    [ProducesResponseType(typeof(AdminBookingView), StatusCodes.Status200OK)]
    public Task<IActionResult> Exchange(Guid bookingId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ExchangePanditRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(bookingId, () => bookings.ExchangeAsync(this.GetAuditActor(), bookingId, (request ?? throw BookingException.Invalid("panditId")).ToInput(), ifMatch, cancellationToken), cancellationToken);

    /// <summary>Until the start, with a reason. The time of all Pandits is free again.</summary>
    [HttpPost("{bookingId:guid}/cancel")]
    [ProducesResponseType(typeof(AdminBookingView), StatusCodes.Status200OK)]
    public Task<IActionResult> Cancel(Guid bookingId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] BookingReasonRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(bookingId, () => bookings.CancelAsync(this.GetAuditActor(), bookingId, request?.Reason, ifMatch, cancellationToken), cancellationToken);

    /// <summary>How the ceremony ended, after its planned end (B8). Nothing is completed by itself.</summary>
    [HttpPost("{bookingId:guid}/outcome")]
    [ProducesResponseType(typeof(AdminBookingView), StatusCodes.Status200OK)]
    public Task<IActionResult> RecordOutcome(Guid bookingId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] BookingOutcomeRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerAsync(bookingId, () => bookings.FinishAsync(this.GetAuditActor(), bookingId, BookingCodes.RequireEnd(request?.Outcome, request?.Absent), ifMatch, cancellationToken), cancellationToken);

    private Task<IActionResult> AnswerAsync(Guid bookingId, Func<Task<PoojaBooking>>? step, CancellationToken cancellationToken) => this.RunBookingAsync(async () =>
    {
        if (step is not null) await step();
        return await bookings.GetAsync(bookingId, cancellationToken);
    }, booking => booking.Version);
}

/// <param name="PanditId">Who goes.</param>
/// <param name="ReplacementId">Who comes.</param>
/// <param name="Reason">At most 500 characters.</param>
/// <param name="AgreedByPhone">Must be true: without the agreement nobody is exchanged.</param>
/// <param name="AgreedAt">When the replacement agreed, with an offset. Not in the future.</param>
public sealed record ExchangePanditRequest(Guid? PanditId, Guid? ReplacementId, string? Reason, bool? AgreedByPhone, string? AgreedAt)
{
    internal PanditExchange ToInput() => new(PanditId ?? throw BookingException.Invalid("panditId"), ReplacementId ?? throw BookingException.Invalid("replacementId"), Reason,
        AgreedByPhone is true ? BookingTimes.Require(AgreedAt, "agreedAt") : throw BookingException.Invalid("agreedByPhone"));

    public override string ToString() => nameof(ExchangePanditRequest);
}
