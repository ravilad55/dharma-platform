using Dharma.Api.Hosting;
using Dharma.Booking.Application;
using Microsoft.AspNetCore.Mvc;

namespace Dharma.Admin.Api.Controllers;

/// <summary>HTTP of the booking endpoints, in the same form as that of the Pandits. The controllers only translate; every rule is decided in the services.</summary>
internal static class BookingEndpoint
{
    public const string InvalidCode = "booking_request_invalid";
    public const string ProblemTitle = "Booking request could not be completed";

    /// <summary>No browser or proxy keeps a copy.</summary>
    public static async Task<IActionResult> RunBookingAsync<T>(this ControllerBase controller, Func<Task<T>> action, Func<T, string>? version = null) where T : notnull
    {
        controller.Response.Headers.CacheControl = "no-store";
        try
        {
            var answer = await action();
            if (version is not null) controller.Response.Headers.ETag = $"\"{version(answer)}\"";
            return controller.Ok(answer);
        }
        catch (BookingException refusal)
        {
            var result = controller.Problem(refusal.Code, refusal.Status, ProblemTitle, refusal.Message);
            if (refusal.Field is { } field) ((ProblemDetails)result.Value!).Extensions["errors"] = new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [refusal.Message] };
            return result;
        }
    }
}

// Every field is optional here, so that a missing one is answered with its name. What somebody typed is never printed.

/// <param name="Reason">At most 500 characters.</param>
public sealed record BookingReasonRequest(string? Reason)
{
    public override string ToString() => nameof(BookingReasonRequest);
}

/// <param name="Outcome"><c>completed</c> or <c>not_held</c>.</param>
/// <param name="Absent">Only with <c>not_held</c>: <c>customer</c>, <c>pandit</c>, <c>both</c> or <c>none</c> for another reason.</param>
public sealed record BookingOutcomeRequest(string? Outcome, string? Absent);
