using Dharma.Booking.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Booking.Application;

/// <summary>A refusal. <paramref name="code"/> is what clients decide by.</summary>
public sealed class BookingException(string code, int status, string message, string? field = null) : Exception(message)
{
    public const string TimeNotAvailable = "time_not_available";
    public const string NotFoundCode = "booking_not_found";

    public string Code { get; } = code;
    public int Status { get; } = status;
    public string? Field { get; } = field;

    /// <summary>The same for an unknown booking and for somebody else's.</summary>
    public static BookingException NotFound() => new(NotFoundCode, 404, "The booking was not found.");
    public static BookingException Invalid(string field) => new("booking_request_invalid", 400, $"The field {field} is missing or invalid.", field);
    public static BookingException NotAvailable() => new(TimeNotAvailable, 409, "This time is no longer available. Choose another one.");
    public static BookingException From(BookingRuleException refusal) => new(refusal.Code, refusal.Code == PoojaBooking.ReasonInvalid ? 400 : 409, refusal.Message);
}

/// <summary>Switch <c>PoojaBooking:Enabled</c>.</summary>
/// <param name="IsOn">Only if the setting is exactly true. In Production it needs the approval of the product owner.</param>
public sealed record PoojaBookingSwitch(bool IsOn)
{
    public const string Setting = "PoojaBooking:Enabled";

    /// <summary>Only the word true turns it on, in every environment. Missing, empty or mistyped means off.</summary>
    public static PoojaBookingSwitch From(string? setting) => new(bool.TryParse(setting, out var isOn) && isOn);
}

/// <summary>Kept in a table of its own, so that it can be deleted without the booking. Never in logs, audit, history or events.</summary>
public sealed record BookingContact(string Name, string Phone, string AddressLine1, string? AddressLine2, string State, string? Instructions)
{
    /// <summary>Records would print their content.</summary>
    public override string ToString() => nameof(BookingContact);
}

/// <param name="PoojaId">The Pooja.</param>
/// <param name="RevisionId">What the customer has seen. If another revision is published meanwhile, the request is refused, because the price could differ.</param>
/// <param name="ChargeIds">The additional charges that the customer chose.</param>
/// <param name="StartsAt">One of the free times.</param>
/// <param name="PostalCode">Of the place.</param>
/// <param name="City">Of the place.</param>
/// <param name="Contact">Everything else about customer and place.</param>
public sealed record BookingRequest(Guid PoojaId, Guid RevisionId, IReadOnlyCollection<Guid> ChargeIds, DateTimeOffset StartsAt, string PostalCode, string City, BookingContact Contact);

public sealed record BookingEnd(BookingAbsence? Absence);

/// <summary>ETags of bookings, for example <c>b1-3</c>.</summary>
public static class BookingETag
{
    private const string Prefix = "b1-";

    public static string Of(PoojaBooking booking) => $"\"{Prefix}{booking?.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)}\"";

    internal static long Require(string? ifMatch)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) throw new BookingException("if_match_required", 428, "The If-Match header with the version of the booking is required.");
        var tag = EntityVersion.FromIfMatch(ifMatch)!;
        return tag.StartsWith(Prefix, StringComparison.Ordinal) && long.TryParse(tag[Prefix.Length..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var version) ? version : 0;
    }
}

/// <summary>
/// The bookings of one customer. Price, end and Pandits are decided here, never by the client. All steps except the two with a key need the version
/// that the customer saw; a step that has already happened returns the present state.
/// </summary>
public interface ICustomerBookings
{
    /// <summary>The same key and content return the first booking again. Refusals: 409 <c>time_not_available</c>, <c>pooja_changed</c>, <c>booking_limit</c>, <c>idempotency_key_reused</c>.</summary>
    Task<PoojaBooking> RequestAsync(Guid customerUserId, BookingRequest request, string? key, CancellationToken cancellationToken = default);
    /// <summary>The latest start first.</summary>
    Task<BookingPage<CustomerBookingSummary>> ListAsync(Guid customerUserId, BookingPaging paging, CancellationToken cancellationToken = default);
    Task<CustomerBookingView> GetAsync(Guid customerUserId, Guid bookingId, CancellationToken cancellationToken = default);
    Task<PoojaBooking> CancelAsync(Guid customerUserId, Guid bookingId, string? reason, string? ifMatch, CancellationToken cancellationToken = default);
    Task<PoojaBooking> RequestMoveAsync(Guid customerUserId, Guid bookingId, DateTimeOffset startsAt, string? key, string? ifMatch, CancellationToken cancellationToken = default);
}

/// <summary>The bookings of one Pandit, for the account that is linked with the profile. Everything else does not exist for the caller.</summary>
public interface IPanditBookings
{
    Task<BookingPage<PanditBookingSummary>> ListAsync(Guid userId, Guid panditId, PanditBookingFilter filter, BookingPaging paging, CancellationToken cancellationToken = default);
    /// <summary>Also for a Pandit who no longer takes part, then as <c>closed</c>.</summary>
    Task<PanditBookingView> GetAsync(Guid userId, Guid panditId, Guid bookingId, CancellationToken cancellationToken = default);
    Task<PoojaBooking> AcceptAsync(Guid userId, Guid panditId, Guid bookingId, string? ifMatch, CancellationToken cancellationToken = default);
    Task<PoojaBooking> DeclineAsync(Guid userId, Guid panditId, Guid bookingId, string? reason, string? ifMatch, CancellationToken cancellationToken = default);
    Task<PoojaBooking> ReportUnavailableAsync(Guid userId, Guid panditId, Guid bookingId, string? reason, string? ifMatch, CancellationToken cancellationToken = default);
    Task<PoojaBooking> AnswerMoveAsync(Guid userId, Guid panditId, Guid bookingId, bool accept, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>Only for the Pandit who leads.</summary>
    Task<PoojaBooking> FinishAsync(Guid userId, Guid panditId, Guid bookingId, BookingEnd outcome, string? ifMatch, CancellationToken cancellationToken = default);
}

/// <param name="PanditId">Who goes.</param>
/// <param name="ReplacementId">Who comes.</param>
/// <param name="Reason">Required.</param>
/// <param name="AgreedAt">When the replacement agreed on the phone. Not in the future.</param>
public sealed record PanditExchange(Guid PanditId, Guid ReplacementId, string? Reason, DateTimeOffset AgreedAt);

/// <summary>For administrators only: the API must check its policy before it calls a method. Every step has an audit record, also one that was refused.</summary>
public interface IBookingAdministration
{
    /// <summary>The latest start first. With <see cref="BookingSearch.Attention"/> the nearest.</summary>
    Task<BookingPage<AdminBookingSummary>> SearchAsync(BookingSearch search, BookingPaging paging, CancellationToken cancellationToken = default);
    Task<AdminBookingView> GetAsync(Guid bookingId, CancellationToken cancellationToken = default);
    /// <summary>Name, phone number, address and instructions (B12).</summary>
    /// <param name="administrator">Who asks.</param>
    /// <param name="isPermitted">Whether the account has the permission now. Without it: 403 <c>booking_contact_forbidden</c>, and that is audited too.</param>
    /// <param name="bookingId">The booking.</param>
    /// <param name="cancellationToken">Of the request.</param>
    Task<BookingContact> ReadContactAsync(AuditActor administrator, bool isPermitted, Guid bookingId, CancellationToken cancellationToken = default);
    /// <summary>Who could take over at this moment. Empty if nobody can, or if the booking no longer allows an exchange.</summary>
    Task<IReadOnlyList<BookingReplacementView>> ListReplacementsAsync(Guid bookingId, CancellationToken cancellationToken = default);
    Task<PoojaBooking> ExchangeAsync(AuditActor administrator, Guid bookingId, PanditExchange exchange, string? ifMatch, CancellationToken cancellationToken = default);
    Task<PoojaBooking> CancelAsync(AuditActor administrator, Guid bookingId, string? reason, string? ifMatch, CancellationToken cancellationToken = default);
    Task<PoojaBooking> FinishAsync(AuditActor administrator, Guid bookingId, BookingEnd outcome, string? ifMatch, CancellationToken cancellationToken = default);
}

public sealed record BookingExpiryRun(int Ended, int Failed);

/// <summary>Ends requests and moves that nobody answered in time. It can run several times and on several servers at once.</summary>
public interface IBookingExpiry
{
    Task<BookingExpiryRun> RunAsync(int limit, CancellationToken cancellationToken = default);
}
