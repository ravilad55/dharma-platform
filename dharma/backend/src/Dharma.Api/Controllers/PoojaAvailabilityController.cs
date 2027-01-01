using System.Globalization;
using Dharma.Api.Hosting;
using Dharma.Api.Poojas;
using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Dharma.Api.Controllers;

/// <summary>
/// When a published Pooja can take place at a PIN code, for everybody and without a sign-in. Reading only. An answer is a statement about this moment:
/// it reserves nothing and promises nothing. It never says who is free, how many are, or why there is no time; an area that nobody serves answers like a
/// full calendar. Off unless <c>PanditAvailability:Enabled</c> is true.
/// </summary>
[ApiController]
[AllowAnonymous]
[EnableRateLimiting(PublicPoojaHttp.ConcurrencyPolicy)]
[Route("api/v1/poojas/{poojaId:guid}/availability")]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
[ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
public sealed class PoojaAvailabilityController(IPanditAvailability availability, PoojaCatalogueSwitch catalogueSwitch, PanditAvailabilitySwitch availabilitySwitch, PublicPoojaGuard guard) : ControllerBase
{
    private const string Title = "Pooja request could not be completed";

    /// <summary>The dates with at least one free time, in order.</summary>
    /// <param name="poojaId">A published Pooja.</param>
    /// <param name="postalCode">Six digits, where the ceremony takes place.</param>
    /// <param name="from">First date there, as <c>2027-03-01</c>.</param>
    /// <param name="to">Last date, included. At most 31 days.</param>
    /// <param name="cancellationToken">Of the request.</param>
    [HttpGet("dates")]
    [ProducesResponseType(typeof(AvailableDatesDto), StatusCodes.Status200OK)]
    public Task<IActionResult> GetDates(Guid poojaId, [FromQuery] string? postalCode, [FromQuery] string? from, [FromQuery] string? to, CancellationToken cancellationToken) =>
        AnswerAsync(poojaId, postalCode, (nameof(from), from), (nameof(to), to), found => new AvailableDatesDto(found.Terms.RevisionId, PanditAvailability.Place.Id,
            [.. found.Times.Select(time => DateOnly.FromDateTime(time.StartsAt.DateTime)).Distinct()]), cancellationToken);

    /// <summary>The free times of one date, in order.</summary>
    /// <param name="poojaId">A published Pooja.</param>
    /// <param name="postalCode">Six digits, where the ceremony takes place.</param>
    /// <param name="date">There, as <c>2027-03-01</c>.</param>
    /// <param name="cancellationToken">Of the request.</param>
    [HttpGet("times")]
    [ProducesResponseType(typeof(AvailableTimesDto), StatusCodes.Status200OK)]
    public Task<IActionResult> GetTimes(Guid poojaId, [FromQuery] string? postalCode, [FromQuery] string? date, CancellationToken cancellationToken) =>
        AnswerAsync(poojaId, postalCode, (nameof(date), date), (nameof(date), date), found => new AvailableTimesDto(found.Terms.RevisionId, PanditAvailability.Place.Id,
            [.. found.Times.Select(time => new AvailableTimeDto(time.StartsAt, time.EndsAt))]), cancellationToken);

    private async Task<IActionResult> AnswerAsync(Guid poojaId, string? postalCode, (string Name, string? Text) first, (string Name, string? Text) last, Func<PoojaAvailability, object> answer, CancellationToken cancellationToken)
    {
        // The address of a request names a PIN code, and a free time can be gone a moment later.
        Response.Headers.CacheControl = "no-store";
        if (!catalogueSwitch.IsOn || !availabilitySwitch.IsOn) return this.Problem("availability_not_offered", StatusCodes.Status404NotFound, Title, "Free times cannot be shown at the moment.");
        if (!ServiceArea.IsPostalCode(postalCode)) return this.Problem(ServiceArea.InvalidPostalCode, StatusCodes.Status400BadRequest, Title, "A PIN code has 6 digits and does not start with 0.");
        if (DateOf(first.Text) is not { } from) return InvalidDate(first.Name);
        if (DateOf(last.Text) is not { } to) return InvalidDate(last.Name);
        var days = to.DayNumber - from.DayNumber + 1;
        if (days is < 1 or > PanditAvailability.MaxDaysPerRequest) return this.Problem("date_range_invalid", StatusCodes.Status400BadRequest, Title, $"Ask for 1 to {PanditAvailability.MaxDaysPerRequest} days.");
        if (await guard.RefuseAvailabilityAsync(this, postalCode!, days) is { } refusal) return refusal;
        return await availability.FindAsync(new FreeTimesQuery(poojaId, postalCode, from, to), cancellationToken) is { } found ? Ok(answer(found))
            : this.Problem("pooja_not_found", StatusCodes.Status404NotFound, Title, "This Pooja is not available.");
    }

    private ObjectResult InvalidDate(string name) => this.Problem("date_invalid", StatusCodes.Status400BadRequest, Title, $"{name} must be a date such as 2027-03-01.");

    private static DateOnly? DateOf(string? text) => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
}

/// <param name="RevisionId">The content of the Pooja that the dates were worked out with, as in its details.</param>
/// <param name="TimeZone">Of the dates: <c>Asia/Kolkata</c>.</param>
/// <param name="Dates">In order. Empty if there is no time, whatever the reason.</param>
public sealed record AvailableDatesDto(Guid RevisionId, string TimeZone, IReadOnlyList<DateOnly> Dates);

/// <param name="RevisionId">The content of the Pooja that the times were worked out with, as in its details.</param>
/// <param name="TimeZone">Of the times: <c>Asia/Kolkata</c>.</param>
/// <param name="Times">In order. Empty if there is none, whatever the reason.</param>
public sealed record AvailableTimesDto(Guid RevisionId, string TimeZone, IReadOnlyList<AvailableTimeDto> Times);

/// <param name="StartsAt">With the offset of the place.</param>
/// <param name="EndsAt">Likewise. It can be on the next day.</param>
public sealed record AvailableTimeDto(DateTimeOffset StartsAt, DateTimeOffset EndsAt);
