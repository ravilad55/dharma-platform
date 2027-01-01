using Dharma.Api.Authorization;
using Dharma.Api.Hosting;
using Dharma.Api.Poojas;
using Dharma.Booking.Application;
using Dharma.Booking.Domain;
using Dharma.Pandit.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Dharma.Api.Controllers;

/// <summary>
/// The Pooja bookings of the signed-in customer. Price, end and Pandits are decided by the server, and who the Pandits are is never said. A booking of
/// somebody else is as unknown as one that never existed. Nothing here starts a payment or sends a message.
/// <para>
/// New bookings and wishes for another time need <c>PoojaBooking:Enabled</c>; otherwise they answer 404 <c>booking_not_offered</c>. What exists already can
/// always be read and cancelled, so nobody is left alone with a booking when the switch is turned off.
/// </para>
/// </summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.CustomerOnly)]
[Route("api/v1/pooja-bookings")]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
public sealed class PoojaBookingsController(ICustomerBookings bookings, PoojaBookingSwitch bookingSwitch, PoojaCatalogueSwitch catalogueSwitch, PublicPoojaGuard guard) : ControllerBase
{
    private const string Title = "Pooja booking could not be completed";

    /// <summary>
    /// Asks for a ceremony. Needs <c>Idempotency-Key</c>; the same key with the same content finds the same booking again. The time is held for at most 12
    /// hours, until all Pandits have accepted. Refusals: 409 <c>time_not_available</c>, <c>pooja_changed</c>, <c>booking_limit</c>, <c>idempotency_key_reused</c>.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(CustomerBookingView), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> Create([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PoojaBookingRequest? request, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CancellationToken cancellationToken) =>
        AnswerNewAsync(user => bookings.RequestAsync(user, (request ?? throw BookingException.Invalid("poojaId")).ToInput(), idempotencyKey, cancellationToken), isCreated: true, cancellationToken);

    /// <summary>The latest start first, without contact data. 1 to 50 on a page.</summary>
    [HttpGet]
    [ProducesResponseType(typeof(BookingPage<CustomerBookingSummary>), StatusCodes.Status200OK)]
    public Task<IActionResult> List([FromQuery] int page = 1, [FromQuery] int pageSize = BookingPaging.DefaultSize, CancellationToken cancellationToken = default) =>
        RunAsync(async () => Ok(await bookings.ListAsync(User.GetUserId(), new BookingPaging(page, pageSize), cancellationToken)));

    [HttpGet("{bookingId:guid}")]
    [ProducesResponseType(typeof(CustomerBookingView), StatusCodes.Status200OK)]
    public Task<IActionResult> Get(Guid bookingId, CancellationToken cancellationToken) => RunAsync(async () => Answer(await bookings.GetAsync(User.GetUserId(), bookingId, cancellationToken), isCreated: false));

    /// <summary>Free of charge until the start, with a reason (B5). Needs <c>If-Match</c>. Cancelling again returns the cancelled booking.</summary>
    [HttpPost("{bookingId:guid}/cancel")]
    [ProducesResponseType(typeof(CustomerBookingView), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    public Task<IActionResult> Cancel(Guid bookingId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] CancelBookingRequest? request, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        RunAsync(() => AnswerStepAsync(user => bookings.CancelAsync(user, bookingId, request?.Reason, ifMatch, cancellationToken), isCreated: false, cancellationToken));

    /// <summary>
    /// Asks for another time with the same Pandits, at most twice (B6). The old time stays valid until all have accepted. Needs <c>If-Match</c> and
    /// <c>Idempotency-Key</c>. Refusals: 409 <c>time_not_available</c>, <c>booking_move_limit</c>, <c>booking_move_open</c>, <c>booking_step_not_possible</c>.
    /// </summary>
    [HttpPost("{bookingId:guid}/moves")]
    [ProducesResponseType(typeof(CustomerBookingView), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status428PreconditionRequired)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public Task<IActionResult> RequestMove(Guid bookingId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] MoveBookingRequest? request, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken) =>
        AnswerNewAsync(user => bookings.RequestMoveAsync(user, bookingId, BookingTimes.Require(request?.StartsAt, "startsAt"), idempotencyKey, ifMatch, cancellationToken), isCreated: false, cancellationToken);

    /// <summary>For everything that holds the time of Pandits: switched, and counted for each account.</summary>
    private Task<IActionResult> AnswerNewAsync(Func<Guid, Task<PoojaBooking>> step, bool isCreated, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        if (!catalogueSwitch.IsOn || !bookingSwitch.IsOn) return this.Problem("booking_not_offered", StatusCodes.Status404NotFound, Title, "Poojas cannot be booked at the moment.");
        return await guard.RefuseBookingAsync(this) ?? await AnswerStepAsync(step, isCreated, cancellationToken);
    });

    private async Task<IActionResult> AnswerStepAsync(Func<Guid, Task<PoojaBooking>> step, bool isCreated, CancellationToken cancellationToken)
    {
        var user = User.GetUserId();
        var booking = await step(user);
        return Answer(await bookings.GetAsync(user, booking.Id, cancellationToken), isCreated);
    }

    private ObjectResult Answer(CustomerBookingView booking, bool isCreated)
    {
        Response.Headers.ETag = $"\"{booking.Version}\"";
        return isCreated ? Created($"/api/v1/pooja-bookings/{booking.Id}", booking) : Ok(booking);
    }

    private async Task<IActionResult> RunAsync(Func<Task<IActionResult>> action)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            return await action();
        }
        catch (BookingException refusal)
        {
            var result = this.Problem(refusal.Code, refusal.Status, Title, refusal.Message);
            if (refusal.Field is { } field) ((ProblemDetails)result.Value!).Extensions["errors"] = new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [refusal.Message] };
            return result;
        }
    }
}

// Every field is optional here, so that a missing one is answered with its name. Records would print their content, and these hold personal data.

/// <param name="PoojaId">A published Pooja.</param>
/// <param name="RevisionId">What the customer has seen, as in the details and the free times.</param>
/// <param name="ChargeIds">The chosen additional charges. None if missing.</param>
/// <param name="StartsAt">One of the free times, with its offset: <c>2027-03-01T09:00:00+05:30</c>.</param>
/// <param name="PostalCode">Six digits.</param>
/// <param name="City">At most 100 characters.</param>
/// <param name="Contact">Only for the Pandits, and only after the confirmation.</param>
public sealed record PoojaBookingRequest(Guid? PoojaId, Guid? RevisionId, IReadOnlyList<Guid>? ChargeIds, string? StartsAt, string? PostalCode, string? City, PoojaBookingContactRequest? Contact)
{
    internal BookingRequest ToInput() => new(PoojaId ?? throw BookingException.Invalid("poojaId"), RevisionId ?? throw BookingException.Invalid("revisionId"), ChargeIds ?? [], BookingTimes.Require(StartsAt, "startsAt"), PostalCode!, City!,
        Contact is null ? throw BookingException.Invalid("contact") : new BookingContact(Contact.Name!, Contact.Phone!, Contact.AddressLine1!, Contact.AddressLine2, Contact.State!, Contact.Instructions));

    public override string ToString() => nameof(PoojaBookingRequest);
}

/// <param name="Name">Who receives the Pandits.</param>
/// <param name="Phone">With the country: <c>+91…</c>.</param>
/// <param name="AddressLine1">House and street.</param>
/// <param name="AddressLine2">Optional.</param>
/// <param name="State">The state.</param>
/// <param name="Instructions">Optional, at most 1000 characters.</param>
public sealed record PoojaBookingContactRequest(string? Name, string? Phone, string? AddressLine1, string? AddressLine2, string? State, string? Instructions)
{
    public override string ToString() => nameof(PoojaBookingContactRequest);
}

/// <param name="Reason">At most 500 characters.</param>
public sealed record CancelBookingRequest(string? Reason)
{
    public override string ToString() => nameof(CancelBookingRequest);
}

/// <param name="StartsAt">With an offset: <c>2027-03-01T09:00:00+05:30</c>.</param>
public sealed record MoveBookingRequest(string? StartsAt);
