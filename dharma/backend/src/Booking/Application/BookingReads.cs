using Dharma.Booking.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Booking.Application;

/// <summary>What each side reads. Nothing here changes a booking; the only thing written is the audit record of contact data.</summary>
internal sealed partial class BookingService
{
    private const string Currency = "INR";

    private DateTimeOffset Now => EntityVersion.Truncate(clock.GetUtcNow());

    // ---- customers ----

    public async Task<BookingPage<CustomerBookingSummary>> ListAsync(Guid customerUserId, BookingPaging paging, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paging);
        var now = Now;
        var (items, total) = await reads.ListOfCustomerAsync(customerUserId, now, paging.Checked(), cancellationToken);
        return new([.. items.Select(line => new CustomerBookingSummary(line.Id, StatusOf(line, now), line.PoojaName, StartOf(line), EndOf(line), line.TimeZoneId, AnswerByOf(line, now), line.PostalCode, line.City, line.PriceMinor, Currency, line.MoveDeadlineUtc is not null))],
            paging.Page, paging.PageSize, total);
    }

    public async Task<CustomerBookingView> GetAsync(Guid customerUserId, Guid bookingId, CancellationToken cancellationToken = default)
    {
        if (await reads.ReadAsync(bookingId, cancellationToken) is not { } record || record.Booking.CustomerUserId != customerUserId) throw BookingException.NotFound();
        var (booking, now) = (record.Booking, Now);
        var cancelledBy = record.History.LastOrDefault(step => step.Kind == BookingStepKind.Cancelled)?.Actor.Kind;
        return new CustomerBookingView(booking.Id, VersionOf(booking), StatusOf(booking, now), booking.Terms.PoojaId, booking.Terms.RevisionId, booking.Terms.PoojaName, At(booking.StartsAtUtc, record), At(booking.EndsAtUtc, record), record.TimeZoneId,
            booking.Terms.DurationMinutes, booking.Terms.RequiredPandits, booking.PostalCode, booking.City, await reads.FindContactAsync(bookingId, cancellationToken), record.BasePriceMinor, record.Charges, booking.Terms.PriceMinor, Currency, record.Samagri,
            AnswerByOf(booking, now), booking.CreatedAtUtc, cancelledBy is { } by ? BookingCodes.Of(by) : null, cancelledBy == BookingActorKind.Customer ? booking.EndReason : null, MoveOf(record, now), BookingRules.MaxMoves - (booking.Move?.Number ?? 0));
    }

    // ---- Pandits ----

    public async Task<BookingPage<PanditBookingSummary>> ListAsync(Guid userId, Guid panditId, PanditBookingFilter filter, BookingPaging paging, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paging);
        await RequireMemberAsync(userId, panditId, cancellationToken);
        var now = Now;
        var (items, total) = await reads.ListOfPanditAsync(panditId, filter, now, paging.Checked(), cancellationToken);
        return new([.. items.Select(item =>
        {
            var line = item.Line;
            DateTimeOffset? answerBy = item.State == AssignmentState.Asked ? AnswerByOf(line, now) : item.OwesMoveAnswer ? line.MoveDeadlineUtc : null;
            return new PanditBookingSummary(line.Id, StatusOf(line, now), BookingCodes.Of(item.State), item.IsLead, answerBy is not null, answerBy, line.PoojaName, StartOf(line), EndOf(line), line.TimeZoneId, line.PostalCode, line.City);
        })], paging.Page, paging.PageSize, total);
    }

    public async Task<PanditBookingView> GetAsync(Guid userId, Guid panditId, Guid bookingId, CancellationToken cancellationToken = default)
    {
        await RequireMemberAsync(userId, panditId, cancellationToken);
        var record = await reads.ReadAsync(bookingId, cancellationToken);
        if (record?.Booking.Assignments.LastOrDefault(assignment => assignment.PanditId == panditId) is not { } own) throw BookingException.NotFound();
        var (booking, now) = (record.Booking, Now);
        // Whoever declined or was replaced learns nothing about how it went on.
        var takesPart = own.IsActive || (own.State == AssignmentState.Released && booking.State == BookingState.Cancelled);
        var showsContact = booking.ShowsContactTo(panditId, now);
        var move = own.IsActive && booking.OpenMove is { } open && now < open.DeadlineUtc ? open : null;
        bool? hasAccepted = move is null ? null : move.Answers.Any(answer => answer.PanditId == panditId && answer.AcceptedAtUtc is not null);
        return new PanditBookingView(booking.Id, VersionOf(booking), takesPart ? StatusOf(booking, now) : "closed", BookingCodes.Of(own.State), own.IsLead, own.IsActive ? AnswerByOf(booking, now) : null, booking.Terms.PoojaName,
            At(booking.StartsAtUtc, record), At(booking.EndsAtUtc, record), record.TimeZoneId, booking.Terms.DurationMinutes, booking.Terms.RequiredPandits, booking.PostalCode, booking.City, record.Samagri,
            showsContact ? await reads.FindContactAsync(bookingId, cancellationToken) : null, showsContact ? booking.EndsAtUtc + BookingRules.ContactTime : null, own.IsActive ? own.UnavailableAtUtc : null,
            move is null ? null : MoveOf(record, now), hasAccepted);
    }

    // ---- administrators ----

    public async Task<BookingPage<AdminBookingSummary>> SearchAsync(BookingSearch search, BookingPaging paging, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(search);
        ArgumentNullException.ThrowIfNull(paging);
        if (search.PostalCode is { } code && !PostalCode().IsMatch(code)) throw BookingException.Invalid("postalCode");
        if (search is { From: { } from, Until: { } until } && from >= until) throw BookingException.Invalid("until");
        var now = Now;
        var only = search.Attention == BookingAttention.PanditNoLongerMatches ? await ListNoLongerMatchingAsync(now, cancellationToken) : null;
        var (items, total) = await reads.SearchAsync(search, only, now, paging.Checked(), cancellationToken);
        return new([.. items.Select(line => new AdminBookingSummary(line.Id, StatusOf(line, now), line.CustomerUserId, line.PoojaName, StartOf(line), EndOf(line), line.TimeZoneId, AnswerByOf(line, now), line.PostalCode, line.City, line.RequiredPandits, line.PriceMinor, Currency,
            line.MoveDeadlineUtc is not null))], paging.Page, paging.PageSize, total);
    }

    public async Task<AdminBookingView> GetAsync(Guid bookingId, CancellationToken cancellationToken = default)
    {
        var record = await reads.ReadAsync(bookingId, cancellationToken) ?? throw BookingException.NotFound();
        var (booking, now) = (record.Booking, Now);
        var pandits = await planner.DescribeAsync([.. booking.Assignments.Select(assignment => assignment.PanditId).Distinct()], cancellationToken);
        return new AdminBookingView(booking.Id, VersionOf(booking), StatusOf(booking, now), booking.CustomerUserId, booking.Terms.PoojaId, booking.Terms.RevisionId, booking.Terms.PoojaName, At(booking.StartsAtUtc, record), At(booking.EndsAtUtc, record),
            record.TimeZoneId, booking.Terms.DurationMinutes, booking.Terms.RequiredPandits, booking.PostalCode, booking.City, record.BasePriceMinor, record.Charges, booking.Terms.PriceMinor, Currency, record.Samagri, booking.DeadlineUtc, booking.CreatedAtUtc,
            booking.EndedAtUtc, booking.EndReason, booking.Absence is { } absence ? BookingCodes.Of(absence) : null,
            [.. booking.Assignments.Select(assignment =>
            {
                var today = pandits.GetValueOrDefault(assignment.PanditId);
                return new AdminBookingPandit(assignment.PanditId, today?.DisplayName, assignment.IsLead, BookingCodes.Of(assignment.State), assignment.AskedAtUtc, assignment.AcceptedAtUtc, assignment.EndedAtUtc, assignment.UnavailableAtUtc, assignment.Reason,
                    assignment.Agreement?.ConfirmedByUserId, assignment.Agreement?.AgreedAtUtc, today?.PoojaIds.Contains(booking.Terms.PoojaId) ?? false, today?.PostalCodes.Contains(booking.PostalCode) ?? false);
            })], MoveOf(record, now), [.. record.History.Select(step => new BookingHistoryView(BookingCodes.Of(step.Kind), BookingCodes.Of(step.Actor.Kind), step.Actor.UserId, step.PanditId, step.OtherPanditId, step.AtUtc))]);
    }

    public async Task<BookingContact> ReadContactAsync(AuditActor administrator, bool isPermitted, Guid bookingId, CancellationToken cancellationToken = default)
    {
        const string Action = "pooja_booking.contact.read";
        ArgumentNullException.ThrowIfNull(administrator);
        return await AuditedAsync(administrator, Action, bookingId, async () =>
        {
            if (!isPermitted) throw new BookingException("booking_contact_forbidden", 403, "Reading contact data needs a permission of its own.");
            // The record and the data belong to one transaction: without a stored record nobody gets the data.
            return await transactions.RunAsync(async (unit, ct) =>
            {
                if (await unit.Members.LockAccountAsync(administrator.UserId, ct) is not true) throw new BookingException("actor_inactive", 403, "This account is not active.");
                var contact = await unit.Store.FindContactAsync(bookingId, ct) ?? throw BookingException.NotFound();
                unit.Audit.Stage(AdminAuditEntry.Create(administrator, Action, Target, bookingId.ToString(), AdminAuditOutcome.Succeeded, unit.Now));
                return contact;
            }, cancellationToken);
        });
    }

    public async Task<IReadOnlyList<BookingReplacementView>> ListReplacementsAsync(Guid bookingId, CancellationToken cancellationToken = default)
    {
        var booking = await reads.GetAsync(bookingId, cancellationToken) ?? throw BookingException.NotFound();
        if (booking.State != BookingState.Confirmed || Now >= booking.StartsAtUtc) return [];
        var need = NeedOf(booking);
        var candidates = (await planner.ListCandidatesAsync(need, cancellationToken)).Except(booking.Active.Select(assignment => assignment.PanditId)).ToDictionary(id => id, _ => (int?)null);
        if (candidates.Count == 0) return [];
        var free = await planner.ListFreeAsync(need, candidates, cancellationToken);
        return [.. (await planner.DescribeAsync([.. free.Keys], cancellationToken)).Select(pandit => new BookingReplacementView(pandit.Key, pandit.Value.DisplayName)).OrderBy(pandit => pandit.DisplayName, StringComparer.Ordinal).ThenBy(pandit => pandit.PanditId)];
    }

    /// <summary>The bookings know who takes part, and only the Pandit module knows what these perform today.</summary>
    private async Task<IReadOnlyCollection<Guid>> ListNoLongerMatchingAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var booked = await reads.ListFutureServicesAsync(now, cancellationToken);
        var pandits = await planner.DescribeAsync([.. booked.Select(service => service.PanditId).Distinct()], cancellationToken);
        return [.. booked.Where(service => !(pandits.GetValueOrDefault(service.PanditId) is { } today && today.PoojaIds.Contains(service.PoojaId) && today.PostalCodes.Contains(service.PostalCode))).Select(service => service.BookingId).Distinct()];
    }

    // ---- shared ----

    /// <summary>An unknown Pandit and one of somebody else are the same.</summary>
    private async Task RequireMemberAsync(Guid userId, Guid panditId, CancellationToken cancellationToken)
    {
        if (await planner.FindOrganizationAsync(panditId, cancellationToken) is not { } organizationId || await members.FindActiveMemberAsync(organizationId, userId, cancellationToken) is null) throw BookingException.NotFound();
    }

    private static string VersionOf(PoojaBooking booking) => BookingETag.Of(booking).Trim('"');
    private static string StatusOf(BookingLine line, DateTimeOffset now) => BookingCodes.Of(line.State, line.DeadlineUtc, now);
    private static string StatusOf(PoojaBooking booking, DateTimeOffset now) => BookingCodes.Of(booking.State, booking.DeadlineUtc, now);
    private static DateTimeOffset StartOf(BookingLine line) => BookingTimes.At(line.StartsAtUtc, line.TimeZoneId);
    private static DateTimeOffset EndOf(BookingLine line) => BookingTimes.At(line.EndsAtUtc, line.TimeZoneId);
    private static DateTimeOffset At(DateTimeOffset utc, BookingRecord record) => BookingTimes.At(utc, record.TimeZoneId);
    private static DateTimeOffset? AnswerByOf(BookingLine line, DateTimeOffset now) => line.State == BookingState.Requested && now < line.DeadlineUtc ? line.DeadlineUtc : null;
    private static DateTimeOffset? AnswerByOf(PoojaBooking booking, DateTimeOffset now) => booking.State == BookingState.Requested && now < booking.DeadlineUtc ? booking.DeadlineUtc : null;

    private static BookingMoveView? MoveOf(BookingRecord record, DateTimeOffset now) => record.Booking.Move is not { } move ? null
        : new BookingMoveView(At(move.StartsAtUtc, record), At(move.StartsAtUtc.AddMinutes(record.Booking.Terms.DurationMinutes), record), move.DeadlineUtc, BookingCodes.Of(move, now));
}
