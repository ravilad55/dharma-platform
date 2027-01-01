using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Dharma.Booking.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Booking.Application;

/// <summary>
/// All steps of bookings. Each is one transaction: account, booking, Pooja and then all Pandits are locked, always in this order, and only then it is
/// decided. Who is asked is chosen before the locks and checked again under them; if somebody was faster, the command starts again.
/// </summary>
internal sealed partial class BookingService(IBookingTransactions transactions, IBookingStore reads, ICeremonyPlanner planner, IPartnerMembers members, TimeProvider clock) : ICustomerBookings, IPanditBookings, IBookingAdministration, IBookingExpiry
{
    private const string Target = "pooja_booking";
    private static readonly IReadOnlyDictionary<Guid, AvailablePandit?> Nobody = new Dictionary<Guid, AvailablePandit?>();

    // ---- customers ----

    public Task<PoojaBooking> RequestAsync(Guid customerUserId, BookingRequest request, string? key, CancellationToken cancellationToken = default)
    {
        var input = Checked(request);
        var requestKey = RequireKey(key);
        var fingerprint = FingerprintOf(input);
        return transactions.RunAsync(async (unit, ct) =>
        {
            if (!await unit.Store.LockCustomerAsync(customerUserId, ct)) throw new BookingException("account_inactive", 403, "This account is not active.");
            if (await unit.Store.FindRequestAsync(customerUserId, requestKey, ct) is { } earlier) return await RepeatedAsync(unit, earlier, fingerprint, ct);
            var now = unit.Now;
            var (waiting, future) = await unit.Store.CountOpenAsync(customerUserId, now, ct);
            if (waiting >= BookingRules.MaxWaiting) throw new BookingException("booking_limit", 409, $"{BookingRules.MaxWaiting} requests are waiting for an answer already. Wait for one of them, or cancel one.");
            if (future >= BookingRules.MaxFuture) throw new BookingException("booking_limit", 409, $"There are {BookingRules.MaxFuture} future bookings already, which is the limit.");

            await unit.Planner.LockPoojaAsync(input.PoojaId, ct);
            var offer = await unit.Planner.FindOfferAsync(input.PoojaId, ct) ?? throw new BookingException("pooja_not_found", 404, "This Pooja is not offered.");
            if (offer.RevisionId != input.RevisionId) throw new BookingException("pooja_changed", 409, "This Pooja was changed since you opened it. Look at it again before you book.");
            var charges = input.ChargeIds.Select(id => offer.Charges.SingleOrDefault(charge => charge.Id == id) ?? throw BookingException.Invalid("chargeIds")).ToArray();
            if (!unit.Planner.IsStart(input.StartsAt, now)) throw BookingException.NotAvailable();

            var need = new CeremonyNeed(offer.PoojaId, input.PostalCode, input.StartsAt, offer.DurationMinutes, null);
            var chosen = await ChooseAsync(unit, need, offer.RequiredPandits, [], ct);
            if (chosen.Count < offer.RequiredPandits) throw BookingException.NotAvailable();
            await unit.Planner.LockPanditsAsync(chosen, ct);
            var free = await unit.Planner.ListFreeAsync(need, chosen.ToDictionary(id => id, _ => (int?)null), ct);
            if (free.Count < chosen.Count) throw new TimeTakenException();

            var terms = new BookingTerms(offer.PoojaId, offer.RevisionId, offer.Name, offer.DurationMinutes, offer.RequiredPandits, offer.BasePriceMinor + charges.Sum(charge => charge.AmountMinor));
            var booking = PoojaBooking.Request(Guid.NewGuid(), customerUserId, terms, input.PostalCode, input.City, input.StartsAt, [.. chosen.Select(id => new AvailablePandit(id, free[id]))], unit.Now);
            unit.Store.StageNew(booking, charges, offer, unit.Planner.TimeZoneId, input.Contact, new BookingKey(booking.Id, fingerprint), requestKey);
            return booking;
        }, cancellationToken);
    }

    public Task<PoojaBooking> CancelAsync(Guid customerUserId, Guid bookingId, string? reason, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var expected = BookingETag.Require(ifMatch);
        return transactions.RunAsync(async (unit, ct) =>
        {
            var booking = await OwnAsync(unit, customerUserId, bookingId, ct);
            if (booking.State == BookingState.Cancelled) return booking;
            RequireVersion(booking, expected);
            return await SaveAsync(unit, booking, booking.Cancel(new BookingActor(BookingActorKind.Customer, customerUserId), reason, unit.Now), ct);
        }, cancellationToken);
    }

    public Task<PoojaBooking> RequestMoveAsync(Guid customerUserId, Guid bookingId, DateTimeOffset startsAt, string? key, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var expected = BookingETag.Require(ifMatch);
        var requestKey = RequireKey(key);
        var start = startsAt.ToUniversalTime();
        var fingerprint = Hash(start.UtcTicks.ToString(CultureInfo.InvariantCulture));
        return transactions.RunAsync(async (unit, ct) =>
        {
            var booking = await OwnAsync(unit, customerUserId, bookingId, ct);
            if (await unit.Store.FindMoveAsync(bookingId, requestKey, ct) is { } earlier) return earlier.Fingerprint == fingerprint ? booking : throw KeyReused();
            RequireVersion(booking, expected);
            booking.RequireMovable(unit.Now);
            if (start == booking.StartsAtUtc || !unit.Planner.IsStart(start, unit.Now)) throw BookingException.NotAvailable();
            var ids = booking.Active.Select(assignment => assignment.PanditId).ToArray();
            await unit.Planner.LockPanditsAsync(ids, ct);
            var free = await unit.Planner.ListFreeAsync(NeedOf(booking) with { StartsAtUtc = start, ChecksServices = false }, ids.ToDictionary(id => id, _ => (int?)null), ct);
            // Only the same Pandits can move, so there is nobody else to ask (B6).
            if (free.Count < ids.Length) throw BookingException.NotAvailable();
            return await SaveAsync(unit, booking, booking.RequestMove(Guid.NewGuid(), start, [.. free.Select(pandit => new AvailablePandit(pandit.Key, pandit.Value))], unit.Now), ct, (requestKey, fingerprint));
        }, cancellationToken);
    }

    // ---- Pandits ----

    public Task<PoojaBooking> AcceptAsync(Guid userId, Guid panditId, Guid bookingId, string? ifMatch, CancellationToken cancellationToken = default) =>
        AsPanditAsync(userId, panditId, bookingId, ifMatch, (booking, own) => own.State == AssignmentState.Accepted, async (unit, booking, actor, ct) =>
        {
            booking = RequireAnswerable(booking, panditId, unit.Now);
            await unit.Planner.LockPoojaAsync(booking.Terms.PoojaId, ct);
            if (await unit.Planner.FindOfferAsync(booking.Terms.PoojaId, ct) is null) return booking.Withdraw(actor, unit.Now);
            var pauses = booking.Active.ToDictionary(assignment => assignment.PanditId, assignment => (int?)assignment.PauseMinutes);
            // Who no longer fits is replaced like somebody who declined. Chosen before the locks, because nobody may be locked afterwards.
            var need = NeedOf(booking);
            var unfit = pauses.Keys.Except((await unit.Planner.ListFreeAsync(need, pauses, ct)).Keys).ToHashSet();
            var others = unfit.Count == 0 ? [] : await ChooseAsync(unit, need, unfit.Count, booking.Assignments, ct);
            await unit.Planner.LockPanditsAsync([.. pauses.Keys, .. others], ct);
            var free = await unit.Planner.ListFreeAsync(need, pauses.Concat(others.Select(id => KeyValuePair.Create(id, (int?)null))).ToDictionary(), ct);
            if (!pauses.Keys.Where(id => !free.ContainsKey(id)).ToHashSet().SetEquals(unfit) || others.Any(id => !free.ContainsKey(id))) throw new TimeTakenException();
            var replacements = unfit.Count == 0 ? Nobody
                : unfit.Select((id, index) => (id, Other: index < others.Count ? new AvailablePandit(others[index], free[others[index]]) : null)).ToDictionary(pair => pair.id, pair => pair.Other);
            return booking.Accept(panditId, actor, replacements, unit.Now);
        }, cancellationToken);

    public Task<PoojaBooking> DeclineAsync(Guid userId, Guid panditId, Guid bookingId, string? reason, string? ifMatch, CancellationToken cancellationToken = default) =>
        AsPanditAsync(userId, panditId, bookingId, ifMatch, (_, own) => own.State == AssignmentState.Declined, async (unit, booking, actor, ct) =>
        {
            booking = RequireAnswerable(booking, panditId, unit.Now);
            await unit.Planner.LockPoojaAsync(booking.Terms.PoojaId, ct);
            AvailablePandit? replacement = null;
            if (await unit.Planner.FindOfferAsync(booking.Terms.PoojaId, ct) is not null)
            {
                var need = NeedOf(booking);
                var other = await ChooseAsync(unit, need, 1, booking.Assignments, ct);
                if (other.Count == 1)
                {
                    await unit.Planner.LockPanditsAsync([panditId, other[0]], ct);
                    if (!(await unit.Planner.ListFreeAsync(need, new Dictionary<Guid, int?> { [other[0]] = null }, ct)).TryGetValue(other[0], out var pause)) throw new TimeTakenException();
                    replacement = new AvailablePandit(other[0], pause);
                }
            }
            return booking.Decline(panditId, actor, reason, replacement, unit.Now);
        }, cancellationToken);

    public Task<PoojaBooking> ReportUnavailableAsync(Guid userId, Guid panditId, Guid bookingId, string? reason, string? ifMatch, CancellationToken cancellationToken = default) =>
        AsPanditAsync(userId, panditId, bookingId, ifMatch, (_, own) => own is { IsActive: true, UnavailableAtUtc: not null }, (unit, booking, actor, _) => Task.FromResult(booking.ReportUnavailable(panditId, actor, reason, unit.Now)), cancellationToken);

    public Task<PoojaBooking> AnswerMoveAsync(Guid userId, Guid panditId, Guid bookingId, bool accept, string? ifMatch, CancellationToken cancellationToken = default) =>
        AsPanditAsync(userId, panditId, bookingId, ifMatch, (booking, own) => own.IsActive && IsAnswered(booking, panditId, accept), async (unit, booking, actor, ct) =>
        {
            if (!accept) return booking.DeclineMove(panditId, actor, unit.Now);
            if (booking.OpenMove is not { } move) return booking.AcceptMove(panditId, actor, allFit: false, unit.Now);
            var pauses = move.Answers.ToDictionary(answer => answer.PanditId, answer => (int?)answer.PauseMinutes);
            await unit.Planner.LockPanditsAsync(pauses.Keys, ct);
            var free = await unit.Planner.ListFreeAsync(NeedOf(booking) with { StartsAtUtc = move.StartsAtUtc, ChecksServices = false }, pauses, ct);
            return booking.AcceptMove(panditId, actor, free.Count == pauses.Count, unit.Now);
        }, cancellationToken);

    public Task<PoojaBooking> FinishAsync(Guid userId, Guid panditId, Guid bookingId, BookingEnd outcome, string? ifMatch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return AsPanditAsync(userId, panditId, bookingId, ifMatch, (booking, own) => own.IsActive && IsFinished(booking, outcome), (unit, booking, actor, _) => Task.FromResult(booking.Finish(panditId, actor, outcome.Absence, unit.Now)), cancellationToken);
    }

    // ---- administrators ----

    public Task<PoojaBooking> ExchangeAsync(AuditActor administrator, Guid bookingId, PanditExchange exchange, string? ifMatch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        return AsAdministratorAsync(administrator, "pooja_booking.exchange", bookingId, ifMatch,
            booking => booking.Active.Any(assignment => assignment.PanditId == exchange.ReplacementId && assignment.Agreement is not null) && booking.Assignments.Any(assignment => assignment.PanditId == exchange.PanditId && assignment.State == AssignmentState.Replaced),
            async (unit, booking, actor, ct) =>
            {
                var agreedAt = EntityVersion.Truncate(exchange.AgreedAt);
                if (agreedAt > unit.Now || agreedAt < booking.CreatedAtUtc) throw BookingException.Invalid("agreedAt");
                await unit.Planner.LockPanditsAsync([exchange.PanditId, exchange.ReplacementId], ct);
                if (!(await unit.Planner.ListFreeAsync(NeedOf(booking), new Dictionary<Guid, int?> { [exchange.ReplacementId] = null }, ct)).TryGetValue(exchange.ReplacementId, out var pause))
                    throw new BookingException("replacement_not_available", 409, "This Pandit cannot take over the ceremony: not ready, not free, or not for this Pooja and PIN code.");
                return booking.Exchange(exchange.PanditId, new AvailablePandit(exchange.ReplacementId, pause), new PhoneAgreement(administrator.UserId, agreedAt), actor, exchange.Reason, unit.Now);
            }, cancellationToken);
    }

    public Task<PoojaBooking> CancelAsync(AuditActor administrator, Guid bookingId, string? reason, string? ifMatch, CancellationToken cancellationToken = default) =>
        AsAdministratorAsync(administrator, "pooja_booking.cancel", bookingId, ifMatch, booking => booking.State == BookingState.Cancelled, (unit, booking, actor, _) => Task.FromResult(booking.Cancel(actor, reason, unit.Now)), cancellationToken);

    public Task<PoojaBooking> FinishAsync(AuditActor administrator, Guid bookingId, BookingEnd outcome, string? ifMatch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return AsAdministratorAsync(administrator, "pooja_booking.finish", bookingId, ifMatch, booking => IsFinished(booking, outcome), (unit, booking, actor, _) => Task.FromResult(booking.Finish(null, actor, outcome.Absence, unit.Now)), cancellationToken);
    }

    // ---- deadlines ----

    public async Task<BookingExpiryRun> RunAsync(int limit, CancellationToken cancellationToken = default)
    {
        var (ended, failed) = (0, 0);
        foreach (var id in await reads.ListOverdueAsync(EntityVersion.Truncate(clock.GetUtcNow()), limit, cancellationToken))
        {
            try
            {
                ended += await transactions.RunAsync(async (unit, ct) =>
                {
                    // Somebody may have answered, cancelled or ended it since.
                    if (await unit.Store.LockAsync(id, ct) is not { } booking) return 0;
                    var now = unit.Now;
                    var after = booking.IsOverdue(now) ? booking.Expire(now) : booking.State == BookingState.Confirmed && booking.OpenMove is { } move && now >= move.DeadlineUtc ? booking.ExpireMove(now) : null;
                    if (after is null) return 0;
                    await SaveAsync(unit, booking, after, ct);
                    return 1;
                }, cancellationToken);
            }
            // One that is busy must not keep the others waiting. The next run tries it again.
            catch (BookingException) { failed++; }
        }
        return new BookingExpiryRun(ended, failed);
    }

    // ---- shared ----

    private Task<PoojaBooking> AsPanditAsync(Guid userId, Guid panditId, Guid bookingId, string? ifMatch, Func<PoojaBooking, BookingAssignment, bool> isDone,
        Func<BookingUnit, PoojaBooking, BookingActor, CancellationToken, Task<PoojaBooking>> step, CancellationToken cancellationToken)
    {
        var expected = BookingETag.Require(ifMatch);
        return transactions.RunAsync(async (unit, ct) =>
        {
            // The membership is locked, so that an account that loses the profile cannot answer any more.
            var organizationId = await unit.Planner.FindOrganizationAsync(panditId, ct) ?? throw BookingException.NotFound();
            if (await unit.Members.LockActiveMemberAsync(organizationId, userId, ct) is null) throw BookingException.NotFound();
            var booking = await unit.Store.LockAsync(bookingId, ct);
            if (booking?.Assignments.LastOrDefault(assignment => assignment.PanditId == panditId) is not { } own) throw BookingException.NotFound();
            if (isDone(booking, own)) return booking;
            RequireVersion(booking, expected);
            return await SaveAsync(unit, booking, await step(unit, booking, new BookingActor(BookingActorKind.Pandit, userId), ct), ct);
        }, cancellationToken);
    }

    private Task<PoojaBooking> AsAdministratorAsync(AuditActor administrator, string action, Guid bookingId, string? ifMatch, Func<PoojaBooking, bool> isDone,
        Func<BookingUnit, PoojaBooking, BookingActor, CancellationToken, Task<PoojaBooking>> step, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(administrator);
        var expected = BookingETag.Require(ifMatch);
        return AuditedAsync(administrator, action, bookingId, () => transactions.RunAsync(async (unit, ct) =>
        {
            if (await unit.Members.LockAccountAsync(administrator.UserId, ct) is not true) throw new BookingException("actor_inactive", 403, "This account is not active.");
            var booking = await unit.Store.LockAsync(bookingId, ct) ?? throw BookingException.NotFound();
            if (isDone(booking)) return booking;
            RequireVersion(booking, expected);
            var after = await SaveAsync(unit, booking, await step(unit, booking, new BookingActor(BookingActorKind.Administrator, administrator.UserId), ct), ct);
            // Ids and states only. The audit can never be changed, so no text that somebody typed is in it.
            static Dictionary<string, string?> Values(PoojaBooking booking) => new()
            {
                ["version"] = booking.Version.ToString(CultureInfo.InvariantCulture), ["state"] = booking.State.ToString(), ["pandits"] = string.Join(',', booking.Active.Select(assignment => assignment.PanditId))
            };
            unit.Audit.Stage(AdminAuditEntry.Create(administrator, action, Target, bookingId.ToString(), AdminAuditOutcome.Succeeded, after.Step!.AtUtc, before: Values(booking), after: Values(after)));
            return after;
        }, cancellationToken));
    }

    /// <summary>
    /// A success is recorded in the transaction of the step. Here are the others: refused by a rule, or failed. Wrong input and unknown bookings are not
    /// recorded, and neither is an unconfirmed commit, because success and failure could both be false.
    /// </summary>
    private async Task<T> AuditedAsync<T>(AuditActor administrator, string action, Guid bookingId, Func<Task<T>> step)
    {
        Task RecordAsync(AdminAuditOutcome outcome, string code) => transactions.RecordAsync(AdminAuditEntry.Create(administrator, action, Target, bookingId.ToString(), outcome, clock.GetUtcNow(), code));
        try
        {
            return await step();
        }
        catch (BookingException refusal)
        {
            if (refusal.Status is 403 or 409 or 412) await RecordAsync(refusal.Code == "booking_busy" ? AdminAuditOutcome.Failed : AdminAuditOutcome.Denied, refusal.Code);
            throw;
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            await RecordAsync(AdminAuditOutcome.Failed, "unexpected_error");
            throw;
        }
    }

    private static async Task<PoojaBooking> OwnAsync(BookingUnit unit, Guid customerUserId, Guid bookingId, CancellationToken cancellationToken) =>
        !await unit.Store.LockCustomerAsync(customerUserId, cancellationToken) ? throw new BookingException("account_inactive", 403, "This account is not active.")
        : await unit.Store.LockAsync(bookingId, cancellationToken) is { } booking && booking.CustomerUserId == customerUserId ? booking : throw BookingException.NotFound();

    private static async Task<PoojaBooking> SaveAsync(BookingUnit unit, PoojaBooking before, PoojaBooking after, CancellationToken cancellationToken, (string, string)? moveKey = null)
    {
        await unit.Store.StageStepAsync(before, after, moveKey, cancellationToken);
        return after;
    }

    private static async Task<PoojaBooking> RepeatedAsync(BookingUnit unit, BookingKey earlier, string fingerprint, CancellationToken cancellationToken) =>
        earlier.Fingerprint == fingerprint ? (await unit.Store.GetAsync(earlier.BookingId, cancellationToken))! : throw KeyReused();

    /// <summary>Decision B11: the fewest ceremonies in the 30 days around the date, then whoever was asked longest ago, then the smaller id.</summary>
    private static async Task<IReadOnlyList<Guid>> ChooseAsync(BookingUnit unit, CeremonyNeed need, int count, IReadOnlyList<BookingAssignment> earlier, CancellationToken cancellationToken)
    {
        // Nobody is asked twice for the same booking (B2).
        var candidates = (await unit.Planner.ListCandidatesAsync(need, cancellationToken)).Except(earlier.Select(assignment => assignment.PanditId)).ToArray();
        if (candidates.Length == 0) return [];
        var free = await unit.Planner.ListFreeAsync(need, candidates.ToDictionary(id => id, _ => (int?)null), cancellationToken);
        var loads = await unit.Store.ListLoadsAsync([.. free.Keys], need.StartsAtUtc - BookingRules.FairnessReach, need.StartsAtUtc + BookingRules.FairnessReach, cancellationToken);
        return [.. free.Keys.OrderBy(id => loads[id].Ceremonies).ThenBy(id => loads[id].LastAskedAtUtc ?? DateTimeOffset.MinValue).ThenBy(id => id.ToString(), StringComparer.Ordinal).Take(count)];
    }

    private static CeremonyNeed NeedOf(PoojaBooking booking) => new(booking.Terms.PoojaId, booking.PostalCode, booking.StartsAtUtc, booking.Terms.DurationMinutes, booking.Id);

    /// <summary>Everything that makes an answer impossible, before anybody else is locked for it.</summary>
    private static PoojaBooking RequireAnswerable(PoojaBooking booking, Guid panditId, DateTimeOffset now)
    {
        if (booking.State != BookingState.Requested || booking.Active.All(assignment => assignment.PanditId != panditId)) throw new BookingRuleException(PoojaBooking.StepNotPossible, "The present state of the booking does not allow this.");
        return booking.IsOverdue(now) ? throw new BookingRuleException(PoojaBooking.DeadlinePassed, "The time to answer is over.") : booking;
    }

    private static bool IsAnswered(PoojaBooking booking, Guid panditId, bool accept) => booking.Move is { } move && (accept
        ? move.State is MoveState.Waiting or MoveState.Accepted && move.Answers.Any(answer => answer.PanditId == panditId && answer.AcceptedAtUtc is not null)
        : move.State == MoveState.Declined);

    private static bool IsFinished(PoojaBooking booking, BookingEnd outcome) => booking.State == (outcome.Absence is null ? BookingState.Completed : BookingState.NotHeld) && booking.Absence == outcome.Absence;

    private static void RequireVersion(PoojaBooking booking, long expected)
    {
        if (booking.Version != expected) throw new BookingException("version_mismatch", 412, "The booking was changed since you loaded it. Reload and try again.");
    }

    private static BookingException KeyReused() => new("idempotency_key_reused", 409, "This Idempotency-Key was used for another request.");

    private static string RequireKey(string? key) => key is not null && Key().IsMatch(key) ? key : throw new BookingException("idempotency_key_invalid", 400, "The Idempotency-Key header is required: 16 to 100 letters, digits, hyphens or underscores.");

    private static BookingRequest Checked(BookingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var contact = request.Contact ?? throw BookingException.Invalid("contact");
        static string Line(string? text, int longest, string field) => Optional(text, longest, field) ?? throw BookingException.Invalid(field);
        static string? Optional(string? text, int longest, string field, bool lines = false)
        {
            var trimmed = text?.Trim();
            if (string.IsNullOrEmpty(trimmed)) return null;
            return trimmed.Length <= longest && !trimmed.Any(character => char.IsControl(character) && !(lines && character is '\r' or '\n' or '\t')) ? trimmed : throw BookingException.Invalid(field);
        }
        if (request.PostalCode is null || !PostalCode().IsMatch(request.PostalCode)) throw BookingException.Invalid("postalCode");
        if (contact.Phone is null || !Phone().IsMatch(contact.Phone)) throw BookingException.Invalid("contact.phone");
        var charges = request.ChargeIds ?? [];
        if (charges.Distinct().Count() != charges.Count) throw BookingException.Invalid("chargeIds");
        return request with
        {
            StartsAt = request.StartsAt.ToUniversalTime(), City = Line(request.City, 100, "city"), ChargeIds = [.. charges.Order()],
            Contact = new BookingContact(Line(contact.Name, 200, "contact.name"), contact.Phone, Line(contact.AddressLine1, 300, "contact.addressLine1"), Optional(contact.AddressLine2, 300, "contact.addressLine2"),
                Line(contact.State, 100, "contact.state"), Optional(contact.Instructions, 1000, "contact.instructions", lines: true))
        };
    }

    /// <summary>A hash, so that the table of bookings holds no contact data.</summary>
    private static string FingerprintOf(BookingRequest input) => Hash(string.Join('\u001f', new[]
    {
        input.PoojaId.ToString(), input.RevisionId.ToString(), string.Join(',', input.ChargeIds), input.StartsAt.UtcTicks.ToString(CultureInfo.InvariantCulture), input.PostalCode, input.City,
        input.Contact.Name, input.Contact.Phone, input.Contact.AddressLine1, input.Contact.AddressLine2 ?? "", input.Contact.State, input.Contact.Instructions ?? ""
    }));

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    [GeneratedRegex("^[A-Za-z0-9_-]{16,100}$", RegexOptions.CultureInvariant)]
    private static partial Regex Key();
    [GeneratedRegex("^[1-9][0-9]{5}$", RegexOptions.CultureInvariant)]
    private static partial Regex PostalCode();
    [GeneratedRegex(@"^\+[1-9][0-9]{7,14}$", RegexOptions.CultureInvariant)]
    private static partial Regex Phone();
}
