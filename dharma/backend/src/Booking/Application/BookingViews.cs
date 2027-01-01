using System.Globalization;
using System.Text.RegularExpressions;
using Dharma.Booking.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Booking.Application;

// What the three sides read. Each has types of its own, so that nothing reaches a side by accident: customers learn nothing about Pandits, Pandits
// nothing about price, reasons and each other, and administrators get contact data only from a method of its own.

/// <summary>The words of states in the API.</summary>
public static class BookingCodes
{
    /// <summary>A request whose deadline has passed is over, also before the worker has ended it.</summary>
    public static string Of(BookingState state, DateTimeOffset deadline, DateTimeOffset now) => state switch
    {
        BookingState.Requested => now >= deadline ? "expired" : "requested",
        BookingState.Confirmed => "confirmed",
        BookingState.Declined => "declined",
        BookingState.Expired => "expired",
        BookingState.Cancelled => "cancelled",
        BookingState.Completed => "completed",
        BookingState.NotHeld => "not_held",
        _ => throw new ArgumentOutOfRangeException(nameof(state))
    };

    public static string Of(AssignmentState state) => Snake(state);
    public static string Of(BookingActorKind kind) => Snake(kind);
    public static string Of(BookingStepKind kind) => Snake(kind);
    public static string Of(BookingAbsence absence) => Snake(absence);

    internal static string Of(BookingMove move, DateTimeOffset now) => move.State == MoveState.Waiting && now >= move.DeadlineUtc ? "expired" : Snake(move.State);

    /// <summary>Only what is meant exactly: neither a number nor another spelling.</summary>
    public static T Require<T>(string? code, string field) where T : struct, Enum =>
        Enum.GetValues<T>().Where(value => Snake(value) == code).Select(value => (T?)value).SingleOrDefault() ?? throw BookingException.Invalid(field);

    /// <summary><c>completed</c> stands alone, <c>not_held</c> needs who was absent.</summary>
    public static BookingEnd RequireEnd(string? outcome, string? absent) => outcome switch
    {
        "completed" when absent is null => new BookingEnd(null),
        "not_held" => new BookingEnd(Require<BookingAbsence>(absent, "absent")),
        "completed" => throw BookingException.Invalid("absent"),
        _ => throw BookingException.Invalid("outcome")
    };

    private static string Snake<T>(T value) where T : struct, Enum => string.Concat(value.ToString().Select((letter, index) => char.IsUpper(letter) ? (index == 0 ? "" : "_") + char.ToLowerInvariant(letter) : letter.ToString()));
}

/// <summary>Times in requests and answers.</summary>
public static partial class BookingTimes
{
    /// <summary>With an offset. A time without one would be read as the time of the server, which is nobody's.</summary>
    public static DateTimeOffset Require(string? text, string field) =>
        text is not null && WithOffset().IsMatch(text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : throw BookingException.Invalid(field);

    /// <summary>As the clock shows it at the place of the ceremony.</summary>
    internal static DateTimeOffset At(DateTimeOffset utc, string timeZoneId) => TimeZoneInfo.ConvertTime(utc, TimeZoneInfo.FindSystemTimeZoneById(timeZoneId));

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}(:[0-9]{2}(\.[0-9]{1,7})?)?(Z|[+-][0-9]{2}:[0-9]{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex WithOffset();
}

/// <summary>The newest or the nearest first, as each list says.</summary>
public sealed record BookingPage<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

public sealed record BookingPaging(int Page, int PageSize)
{
    public const int DefaultSize = 20;
    public const int MaxSize = 50;

    internal int Skip => (Page - 1) * PageSize;

    internal BookingPaging Checked() => Page < 1 || !Paging.OffsetFits(Page, Math.Max(PageSize, 1)) ? throw BookingException.Invalid("page") : PageSize is < 1 or > MaxSize ? throw BookingException.Invalid("pageSize") : this;
}

public sealed record BookingChargeView(string Name, long AmountMinor);

/// <summary>A wish for another time.</summary>
/// <param name="StartsAt">The new start.</param>
/// <param name="EndsAt">The new end.</param>
/// <param name="AnswerBy">Until then all Pandits must accept.</param>
/// <param name="Status"><c>waiting</c>, <c>accepted</c>, <c>declined</c>, <c>expired</c> or <c>ended</c>. Only <c>accepted</c> has changed the booking.</param>
public sealed record BookingMoveView(DateTimeOffset StartsAt, DateTimeOffset EndsAt, DateTimeOffset AnswerBy, string Status);

// ---- customers ----

/// <param name="Id">The booking.</param>
/// <param name="Status"><c>requested</c>, <c>confirmed</c>, <c>declined</c>, <c>expired</c>, <c>cancelled</c>, <c>completed</c> or <c>not_held</c>.</param>
/// <param name="PoojaName">As it was when it was booked.</param>
/// <param name="StartsAt">With the offset of the place.</param>
/// <param name="EndsAt">Likewise.</param>
/// <param name="TimeZone">Of the place.</param>
/// <param name="AnswerBy">Only while it is requested.</param>
/// <param name="PostalCode">Of the place.</param>
/// <param name="City">Of the place.</param>
/// <param name="TotalPriceMinor">Paise.</param>
/// <param name="Currency">Always <c>INR</c>.</param>
/// <param name="HasOpenMove">Whether a new time is waiting for an answer.</param>
public sealed record CustomerBookingSummary(Guid Id, string Status, string PoojaName, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string TimeZone, DateTimeOffset? AnswerBy, string PostalCode, string City, long TotalPriceMinor, string Currency, bool HasOpenMove);

/// <param name="Id">The booking.</param>
/// <param name="Version">For <c>If-Match</c>.</param>
/// <param name="Status">As in the list.</param>
/// <param name="PoojaId">The Pooja.</param>
/// <param name="RevisionId">What was booked. It never changes.</param>
/// <param name="PoojaName">As it was then.</param>
/// <param name="StartsAt">With the offset of the place.</param>
/// <param name="EndsAt">Likewise.</param>
/// <param name="TimeZone">Of the place.</param>
/// <param name="DurationMinutes">How long it takes.</param>
/// <param name="RequiredPandits">How many Pandits perform it. Who they are is not said.</param>
/// <param name="PostalCode">Of the place.</param>
/// <param name="City">Of the place.</param>
/// <param name="Contact">What the customer entered. Missing once it is deleted.</param>
/// <param name="BasePriceMinor">Paise.</param>
/// <param name="Charges">Those that were chosen.</param>
/// <param name="TotalPriceMinor">Paise, with the charges.</param>
/// <param name="Currency">Always <c>INR</c>.</param>
/// <param name="Samagri">What is needed, and who brings it.</param>
/// <param name="AnswerBy">Only while it is requested.</param>
/// <param name="CreatedAt">When it was requested.</param>
/// <param name="CancelledBy"><c>customer</c> or <c>administrator</c>.</param>
/// <param name="CancelReason">Only the customer's own.</param>
/// <param name="Move">The latest wish for another time.</param>
/// <param name="MovesLeft">How many more wishes are possible.</param>
public sealed record CustomerBookingView(Guid Id, string Version, string Status, Guid PoojaId, Guid RevisionId, string PoojaName, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string TimeZone, int DurationMinutes, int RequiredPandits,
    string PostalCode, string City, BookingContact? Contact, long BasePriceMinor, IReadOnlyList<BookingChargeView> Charges, long TotalPriceMinor, string Currency, IReadOnlyList<CeremonySamagri> Samagri, DateTimeOffset? AnswerBy,
    DateTimeOffset CreatedAt, string? CancelledBy, string? CancelReason, BookingMoveView? Move, int MovesLeft);

// ---- Pandits ----

public enum PanditBookingFilter
{
    /// <summary>Requested and confirmed ones, the nearest first. A confirmed one stays here until its end is recorded.</summary>
    Open = 1,
    /// <summary>Only those that wait for an answer of this Pandit, about the booking or about a new time.</summary>
    Waiting = 2,
    /// <summary>Completed, not held and cancelled ones, the latest first.</summary>
    Past = 3
}

/// <param name="Id">The booking.</param>
/// <param name="Status">As for customers.</param>
/// <param name="Assignment"><c>asked</c> or <c>accepted</c>, or <c>released</c> after a cancellation.</param>
/// <param name="IsLead">Whether this Pandit leads.</param>
/// <param name="NeedsAnswer">Whether the booking or a new time waits for this Pandit.</param>
/// <param name="AnswerBy">Until when, if it does.</param>
/// <param name="PoojaName">The Pooja.</param>
/// <param name="StartsAt">With the offset of the place.</param>
/// <param name="EndsAt">Likewise.</param>
/// <param name="TimeZone">Of the place.</param>
/// <param name="PostalCode">Of the place.</param>
/// <param name="City">Of the place.</param>
public sealed record PanditBookingSummary(Guid Id, string Status, string Assignment, bool IsLead, bool NeedsAnswer, DateTimeOffset? AnswerBy, string PoojaName, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string TimeZone, string PostalCode, string City);

/// <param name="Id">The booking.</param>
/// <param name="Version">For <c>If-Match</c>.</param>
/// <param name="Status">As for customers, or <c>closed</c> for somebody who no longer takes part.</param>
/// <param name="Assignment"><c>asked</c>, <c>accepted</c>, <c>declined</c>, <c>replaced</c> or <c>released</c>.</param>
/// <param name="IsLead">Whether this Pandit leads, and so records the end.</param>
/// <param name="AnswerBy">Only while the booking is requested.</param>
/// <param name="PoojaName">The Pooja.</param>
/// <param name="StartsAt">With the offset of the place.</param>
/// <param name="EndsAt">Likewise.</param>
/// <param name="TimeZone">Of the place.</param>
/// <param name="DurationMinutes">How long it takes.</param>
/// <param name="RequiredPandits">How many take part. The others are not named.</param>
/// <param name="PostalCode">Of the place.</param>
/// <param name="City">Of the place.</param>
/// <param name="Samagri">What is needed, and who brings it.</param>
/// <param name="Contact">From the confirmation until 24 hours after the planned end (B7).</param>
/// <param name="ContactUntil">When it disappears.</param>
/// <param name="UnavailableSince">When this Pandit reported not to be able to come.</param>
/// <param name="Move">A new time that waits for an answer.</param>
/// <param name="HasAcceptedMove">Whether this Pandit has accepted it. Null without one.</param>
public sealed record PanditBookingView(Guid Id, string Version, string Status, string Assignment, bool IsLead, DateTimeOffset? AnswerBy, string PoojaName, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string TimeZone, int DurationMinutes,
    int RequiredPandits, string PostalCode, string City, IReadOnlyList<CeremonySamagri> Samagri, BookingContact? Contact, DateTimeOffset? ContactUntil, DateTimeOffset? UnavailableSince, BookingMoveView? Move, bool? HasAcceptedMove);

// ---- administrators ----

/// <summary>What needs somebody's attention.</summary>
public enum BookingAttention
{
    /// <summary>A Pandit of a confirmed booking reported not to be able to come (B4).</summary>
    PanditUnavailable = 1,
    /// <summary>A Pandit of a future booking no longer performs the Pooja or no longer comes to the PIN code. The booking stays valid.</summary>
    PanditNoLongerMatches = 2,
    /// <summary>The planned end has passed, and nobody has recorded how the ceremony ended (B8).</summary>
    EndNotRecorded = 3
}

/// <param name="State">Null for all.</param>
/// <param name="Attention">Null for all.</param>
/// <param name="From">Start at this moment or later.</param>
/// <param name="Until">Start before this moment.</param>
/// <param name="PanditId">Who takes part, or did.</param>
/// <param name="CustomerUserId">Whose booking it is.</param>
/// <param name="PoojaId">The Pooja.</param>
/// <param name="PostalCode">Of the place.</param>
public sealed record BookingSearch(BookingState? State = null, BookingAttention? Attention = null, DateTimeOffset? From = null, DateTimeOffset? Until = null, Guid? PanditId = null, Guid? CustomerUserId = null, Guid? PoojaId = null, string? PostalCode = null);

/// <param name="Id">The booking.</param>
/// <param name="Status">As for customers.</param>
/// <param name="CustomerUserId">The account. Its name is not in lists.</param>
/// <param name="PoojaName">The Pooja.</param>
/// <param name="StartsAt">With the offset of the place.</param>
/// <param name="EndsAt">Likewise.</param>
/// <param name="TimeZone">Of the place.</param>
/// <param name="AnswerBy">Only while it is requested.</param>
/// <param name="PostalCode">Of the place.</param>
/// <param name="City">Of the place.</param>
/// <param name="RequiredPandits">How many take part.</param>
/// <param name="TotalPriceMinor">Paise.</param>
/// <param name="Currency">Always <c>INR</c>.</param>
/// <param name="HasOpenMove">Whether a new time is waiting for an answer.</param>
public sealed record AdminBookingSummary(Guid Id, string Status, Guid CustomerUserId, string PoojaName, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string TimeZone, DateTimeOffset? AnswerBy, string PostalCode, string City, int RequiredPandits,
    long TotalPriceMinor, string Currency, bool HasOpenMove);

/// <param name="PanditId">The Pandit.</param>
/// <param name="DisplayName">As it is today.</param>
/// <param name="IsLead">Exactly one active Pandit leads.</param>
/// <param name="Assignment"><c>asked</c>, <c>accepted</c>, <c>declined</c>, <c>replaced</c> or <c>released</c>.</param>
/// <param name="AskedAt">When.</param>
/// <param name="AcceptedAt">When.</param>
/// <param name="EndedAt">When.</param>
/// <param name="UnavailableSince">When the Pandit reported not to be able to come.</param>
/// <param name="Reason">Why the Pandit declined, cannot come or was exchanged.</param>
/// <param name="AgreementConfirmedBy">Only after an exchange: the administrator who spoke with the Pandit (B3).</param>
/// <param name="AgreedAt">When the Pandit agreed.</param>
/// <param name="PerformsPooja">Today.</param>
/// <param name="ServesPostalCode">Today.</param>
public sealed record AdminBookingPandit(Guid PanditId, string? DisplayName, bool IsLead, string Assignment, DateTimeOffset AskedAt, DateTimeOffset? AcceptedAt, DateTimeOffset? EndedAt, DateTimeOffset? UnavailableSince, string? Reason,
    Guid? AgreementConfirmedBy, DateTimeOffset? AgreedAt, bool PerformsPooja, bool ServesPostalCode);

/// <param name="Step">What happened, for example <c>confirmed</c>.</param>
/// <param name="By"><c>customer</c>, <c>pandit</c>, <c>administrator</c> or <c>system</c>.</param>
/// <param name="ByUserId">The account.</param>
/// <param name="PanditId">Whom it is about.</param>
/// <param name="OtherPanditId">Who took the place.</param>
/// <param name="At">When.</param>
public sealed record BookingHistoryView(string Step, string By, Guid? ByUserId, Guid? PanditId, Guid? OtherPanditId, DateTimeOffset At);

/// <summary>Everything except name, phone number, address and instructions.</summary>
public sealed record AdminBookingView(Guid Id, string Version, string Status, Guid CustomerUserId, Guid PoojaId, Guid RevisionId, string PoojaName, DateTimeOffset StartsAt, DateTimeOffset EndsAt, string TimeZone, int DurationMinutes, int RequiredPandits,
    string PostalCode, string City, long BasePriceMinor, IReadOnlyList<BookingChargeView> Charges, long TotalPriceMinor, string Currency, IReadOnlyList<CeremonySamagri> Samagri, DateTimeOffset AnswerBy, DateTimeOffset CreatedAt,
    DateTimeOffset? EndedAt, string? CancelReason, string? Absent, IReadOnlyList<AdminBookingPandit> Pandits, BookingMoveView? Move, IReadOnlyList<BookingHistoryView> History);

/// <summary>Somebody who could take over now. Nothing is reserved.</summary>
public sealed record BookingReplacementView(Guid PanditId, string DisplayName);
