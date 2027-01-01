using System.Text.Json;
using Dharma.Booking.Application;
using Dharma.Booking.Domain;
using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

/// <inheritdoc cref="IBookingStore"/>
internal sealed class EfBookingStore(DharmaDbContext dbContext, PartnerLockOrder order) : IBookingStore
{
    public async Task<bool> LockCustomerAsync(Guid userId, CancellationToken cancellationToken)
    {
        order.Before(PartnerLock.User);
        return (await dbContext.Database.SqlQuery<bool>($"SELECT `IsActive` AS `Value` FROM `users` WHERE `Id` = {userId} FOR UPDATE").ToListAsync(cancellationToken)).SingleOrDefault();
    }

    public async Task<PoojaBooking?> LockAsync(Guid bookingId, CancellationToken cancellationToken)
    {
        order.Before(PartnerLock.Booking);
        // Everything else about a booking is changed only under this lock.
        return (await dbContext.PoojaBookings.FromSql($"SELECT * FROM `pooja_bookings` WHERE `Id` = {bookingId} FOR UPDATE").ToListAsync(cancellationToken)).SingleOrDefault() is { } row ? await ReadAsync(row, cancellationToken) : null;
    }

    public async Task<PoojaBooking?> GetAsync(Guid bookingId, CancellationToken cancellationToken) =>
        await dbContext.PoojaBookings.AsNoTracking().SingleOrDefaultAsync(row => row.Id == bookingId, cancellationToken) is { } row ? await ReadAsync(row, cancellationToken) : null;

    public async Task<BookingKey?> FindRequestAsync(Guid customerUserId, string key, CancellationToken cancellationToken)
    {
        if (await dbContext.PoojaBookings.AsNoTracking().Where(row => row.CustomerUserId == customerUserId && row.RequestKey == key).Select(row => (Guid?)row.Id).SingleOrDefaultAsync(cancellationToken) is not { } id) return null;
        // Without the contact data nobody can say any more whether it was the same request.
        return new BookingKey(id, await dbContext.PoojaBookingContacts.AsNoTracking().Where(row => row.BookingId == id).Select(row => row.RequestFingerprint).SingleOrDefaultAsync(cancellationToken) ?? "");
    }

    public async Task<BookingKey?> FindMoveAsync(Guid bookingId, string key, CancellationToken cancellationToken) =>
        await dbContext.PoojaBookingMoves.AsNoTracking().Where(row => row.BookingId == bookingId && row.RequestKey == key).Select(row => new BookingKey(row.BookingId, row.RequestFingerprint)).SingleOrDefaultAsync(cancellationToken);

    public async Task<(int Waiting, int Future)> CountOpenAsync(Guid customerUserId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // No open booking starts in the past, except confirmed ones that nobody has finished.
        var open = await dbContext.PoojaBookings.AsNoTracking().Where(row => row.CustomerUserId == customerUserId && row.StartsAtUtc > now && (row.State == BookingState.Confirmed || (row.State == BookingState.Requested && row.DeadlineUtc > now)))
            .Select(row => row.State).ToListAsync(cancellationToken);
        return (open.Count(state => state == BookingState.Requested), open.Count);
    }

    public async Task<IReadOnlyDictionary<Guid, PanditLoad>> ListLoadsAsync(IReadOnlyCollection<Guid> panditIds, DateTimeOffset from, DateTimeOffset until, CancellationToken cancellationToken)
    {
        var counts = await dbContext.PoojaBookingAssignments.AsNoTracking()
            .Where(row => panditIds.Contains(row.PanditId) && (row.State == AssignmentState.Asked || row.State == AssignmentState.Accepted) && row.EndsAtUtc > from && row.StartsAtUtc >= from && row.StartsAtUtc < until)
            .GroupBy(row => row.PanditId).Select(group => new { group.Key, Count = group.Count() }).ToDictionaryAsync(group => group.Key, group => group.Count, cancellationToken);
        var asked = await dbContext.PoojaBookingAssignments.AsNoTracking().Where(row => panditIds.Contains(row.PanditId))
            .GroupBy(row => row.PanditId).Select(group => new { group.Key, Last = group.Max(row => row.AskedAtUtc) }).ToDictionaryAsync(group => group.Key, group => group.Last, cancellationToken);
        return panditIds.ToDictionary(id => id, id => new PanditLoad(counts.GetValueOrDefault(id), asked.TryGetValue(id, out var last) ? last : null));
    }

    public async Task<IReadOnlyList<Guid>> ListOverdueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken)
    {
        var requests = await dbContext.PoojaBookings.AsNoTracking().Where(row => row.State == BookingState.Requested && row.DeadlineUtc <= now).OrderBy(row => row.DeadlineUtc).Select(row => row.Id).Take(limit).ToListAsync(cancellationToken);
        var moves = await dbContext.PoojaBookingMoves.AsNoTracking().Where(row => row.State == MoveState.Waiting && row.DeadlineUtc <= now).OrderBy(row => row.DeadlineUtc).Select(row => row.BookingId).Take(limit).ToListAsync(cancellationToken);
        return [.. requests.Concat(moves).Distinct().Take(limit)];
    }

    public async Task<BookingRecord?> ReadAsync(Guid bookingId, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            if (await dbContext.PoojaBookings.AsNoTracking().SingleOrDefaultAsync(row => row.Id == bookingId, cancellationToken) is not { } row) return null;
            var booking = await ReadAsync(row, cancellationToken);
            var charges = await dbContext.PoojaBookingCharges.AsNoTracking().Where(charge => charge.BookingId == bookingId).OrderBy(charge => charge.Position).Select(charge => new BookingChargeView(charge.Name, charge.AmountMinor)).ToListAsync(cancellationToken);
            var samagri = await dbContext.PoojaBookingSamagri.AsNoTracking().Where(item => item.BookingId == bookingId).OrderBy(item => item.Position)
                .Select(item => new CeremonySamagri(item.Name, item.Description, item.Quantity, item.Unit, item.IsMandatory, item.SuppliedBy)).ToListAsync(cancellationToken);
            // Read last. Every step writes one row, so a change between the reads shows here.
            var history = await dbContext.PoojaBookingEvents.AsNoTracking().Where(step => step.BookingId == bookingId).OrderBy(step => step.BookingVersion).ToListAsync(cancellationToken);
            if (history[^1].BookingVersion == row.Version)
                return new BookingRecord(booking, row.TimeZoneId, row.BasePriceMinor, charges, samagri, [.. history.Select(step => new BookingStep(step.Kind, new BookingActor(step.ActorKind, step.ActorUserId), step.PanditId, step.OtherPanditId, step.CreatedAtUtc))]);
        }
        throw new BookingException("booking_busy", 409, "This is being changed by someone else right now. Reload and try again.");
    }

    public async Task<BookingContact?> FindContactAsync(Guid bookingId, CancellationToken cancellationToken) =>
        await dbContext.PoojaBookingContacts.AsNoTracking().Where(row => row.BookingId == bookingId)
            .Select(row => new BookingContact(row.ContactName, row.ContactPhone, row.AddressLine1, row.AddressLine2, row.State, row.Instructions)).SingleOrDefaultAsync(cancellationToken);

    public Task<(IReadOnlyList<BookingLine> Items, int TotalCount)> ListOfCustomerAsync(Guid customerUserId, DateTimeOffset now, BookingPaging paging, CancellationToken cancellationToken) =>
        PageAsync(dbContext.PoojaBookings.AsNoTracking().Where(row => row.CustomerUserId == customerUserId).OrderByDescending(row => row.StartsAtUtc).ThenBy(row => row.Id), now, paging, cancellationToken);

    public async Task<(IReadOnlyList<PanditBookingLine> Items, int TotalCount)> ListOfPanditAsync(Guid panditId, PanditBookingFilter filter, DateTimeOffset now, BookingPaging paging, CancellationToken cancellationToken)
    {
        // At most one row for each booking: only one assignment of a Pandit can be active, and only what was active then is released by a cancellation.
        var own = dbContext.PoojaBookingAssignments.AsNoTracking().Where(row => row.PanditId == panditId).Join(dbContext.PoojaBookings, row => row.BookingId, booking => booking.Id, (row, booking) => new { Own = row, Booking = booking });
        var owed = dbContext.PoojaBookingMoves.Where(move => move.State == MoveState.Waiting && move.DeadlineUtc > now).Join(dbContext.PoojaBookingMoveAnswers.Where(answer => answer.PanditId == panditId && answer.AcceptedAtUtc == null), move => move.Id, answer => answer.MoveId, (move, _) => move.BookingId);
        own = filter switch
        {
            PanditBookingFilter.Open => own.Where(row => (row.Own.State == AssignmentState.Asked || row.Own.State == AssignmentState.Accepted) && (row.Booking.State == BookingState.Confirmed || (row.Booking.State == BookingState.Requested && row.Booking.DeadlineUtc > now))),
            PanditBookingFilter.Waiting => own.Where(row => (row.Own.State == AssignmentState.Asked && row.Booking.State == BookingState.Requested && row.Booking.DeadlineUtc > now)
                || (row.Own.State == AssignmentState.Accepted && row.Booking.State == BookingState.Confirmed && owed.Contains(row.Booking.Id))),
            _ => own.Where(row => (row.Own.State == AssignmentState.Accepted && (row.Booking.State == BookingState.Completed || row.Booking.State == BookingState.NotHeld)) || (row.Own.State == AssignmentState.Released && row.Booking.State == BookingState.Cancelled))
        };
        var ordered = filter == PanditBookingFilter.Past ? own.OrderByDescending(row => row.Booking.StartsAtUtc).ThenBy(row => row.Booking.Id) : own.OrderBy(row => row.Booking.StartsAtUtc).ThenBy(row => row.Booking.Id);
        var total = await own.CountAsync(cancellationToken);
        var rows = await ordered.Skip(paging.Skip).Take(paging.PageSize).Select(row => new { row.Booking, row.Own.State, row.Own.IsLead, Owes = owed.Contains(row.Booking.Id) }).ToListAsync(cancellationToken);
        var moves = await ListMoveDeadlinesAsync([.. rows.Select(row => row.Booking.Id)], now, cancellationToken);
        return ([.. rows.Select(row => new PanditBookingLine(ToLine(row.Booking, moves), row.State, row.IsLead, row.Owes))], total);
    }

    public Task<(IReadOnlyList<BookingLine> Items, int TotalCount)> SearchAsync(BookingSearch search, IReadOnlyCollection<Guid>? only, DateTimeOffset now, BookingPaging paging, CancellationToken cancellationToken)
    {
        var rows = dbContext.PoojaBookings.AsNoTracking();
        // A request whose deadline has passed is an expired one, also before the worker has seen it.
        if (search.State == BookingState.Requested) rows = rows.Where(row => row.State == BookingState.Requested && row.DeadlineUtc > now);
        else if (search.State == BookingState.Expired) rows = rows.Where(row => row.State == BookingState.Expired || (row.State == BookingState.Requested && row.DeadlineUtc <= now));
        else if (search.State is { } state) rows = rows.Where(row => row.State == state);
        if (search.From is { } from) rows = rows.Where(row => row.StartsAtUtc >= from);
        if (search.Until is { } until) rows = rows.Where(row => row.StartsAtUtc < until);
        if (search.CustomerUserId is { } customer) rows = rows.Where(row => row.CustomerUserId == customer);
        if (search.PoojaId is { } pooja) rows = rows.Where(row => row.PoojaId == pooja);
        if (search.PostalCode is { } code) rows = rows.Where(row => row.PostalCode == code);
        if (search.PanditId is { } pandit) rows = rows.Where(row => dbContext.PoojaBookingAssignments.Any(assignment => assignment.BookingId == row.Id && assignment.PanditId == pandit));
        if (search.Attention == BookingAttention.PanditUnavailable)
            rows = rows.Where(row => row.State == BookingState.Confirmed && dbContext.PoojaBookingAssignments.Any(assignment => assignment.BookingId == row.Id && assignment.State == AssignmentState.Accepted && assignment.UnavailableAtUtc != null));
        if (search.Attention == BookingAttention.EndNotRecorded) rows = rows.Where(row => row.State == BookingState.Confirmed && row.EndsAtUtc <= now);
        if (only is not null) rows = rows.Where(row => only.Contains(row.Id));
        return PageAsync(search.Attention is null ? rows.OrderByDescending(row => row.StartsAtUtc).ThenBy(row => row.Id) : rows.OrderBy(row => row.StartsAtUtc).ThenBy(row => row.Id), now, paging, cancellationToken);
    }

    public async Task<IReadOnlyList<BookedService>> ListFutureServicesAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        await dbContext.PoojaBookings.AsNoTracking().Where(row => row.State == BookingState.Confirmed && row.EndsAtUtc > now)
            .Join(dbContext.PoojaBookingAssignments.Where(row => row.State == AssignmentState.Accepted), row => row.Id, row => row.BookingId, (booking, own) => new BookedService(booking.Id, own.PanditId, booking.PoojaId, booking.PostalCode)).ToListAsync(cancellationToken);

    private async Task<(IReadOnlyList<BookingLine> Items, int TotalCount)> PageAsync(IQueryable<PoojaBookingRecord> ordered, DateTimeOffset now, BookingPaging paging, CancellationToken cancellationToken)
    {
        var total = await ordered.CountAsync(cancellationToken);
        var rows = await ordered.Skip(paging.Skip).Take(paging.PageSize).ToListAsync(cancellationToken);
        var moves = await ListMoveDeadlinesAsync([.. rows.Select(row => row.Id)], now, cancellationToken);
        return ([.. rows.Select(row => ToLine(row, moves))], total);
    }

    private async Task<Dictionary<Guid, DateTimeOffset>> ListMoveDeadlinesAsync(Guid[] bookingIds, DateTimeOffset now, CancellationToken cancellationToken) => bookingIds.Length == 0 ? []
        : await dbContext.PoojaBookingMoves.AsNoTracking().Where(move => bookingIds.Contains(move.BookingId) && move.State == MoveState.Waiting && move.DeadlineUtc > now).ToDictionaryAsync(move => move.BookingId, move => move.DeadlineUtc, cancellationToken);

    private static BookingLine ToLine(PoojaBookingRecord row, Dictionary<Guid, DateTimeOffset> moves) => new(row.Id, row.CustomerUserId, row.PoojaName, row.State, row.StartsAtUtc, row.EndsAtUtc, row.TimeZoneId, row.DeadlineUtc, row.PostalCode, row.City,
        row.RequiredPandits, row.PriceMinor, moves.TryGetValue(row.Id, out var deadline) ? deadline : null);

    public void StageNew(PoojaBooking booking, IReadOnlyList<CeremonyCharge> charges, CeremonyOffer offer, string timeZoneId, BookingContact contact, BookingKey key, string requestKey)
    {
        var (terms, now) = (booking.Terms, booking.CreatedAtUtc);
        var record = new PoojaBookingRecord
        {
            Id = booking.Id, CustomerUserId = booking.CustomerUserId, PoojaId = terms.PoojaId, RevisionId = terms.RevisionId, PoojaName = terms.PoojaName, DurationMinutes = terms.DurationMinutes, RequiredPandits = terms.RequiredPandits,
            BasePriceMinor = offer.BasePriceMinor, PriceMinor = terms.PriceMinor, TimeZoneId = timeZoneId, PostalCode = booking.PostalCode, City = booking.City, DeadlineUtc = booking.DeadlineUtc, RequestKey = requestKey, CreatedAtUtc = now
        };
        Write(record, booking);
        dbContext.PoojaBookings.Add(record);
        dbContext.PoojaBookingContacts.Add(new PoojaBookingContactRecord
        {
            BookingId = booking.Id, ContactName = contact.Name, ContactPhone = contact.Phone, AddressLine1 = contact.AddressLine1, AddressLine2 = contact.AddressLine2, State = contact.State, Instructions = contact.Instructions,
            RequestFingerprint = key.Fingerprint, CreatedAtUtc = now
        });
        dbContext.PoojaBookingCharges.AddRange(charges.Select((charge, index) => new PoojaBookingChargeRecord { BookingId = booking.Id, Position = index + 1, Name = charge.Name, AmountMinor = charge.AmountMinor }));
        dbContext.PoojaBookingSamagri.AddRange(offer.Samagri.Select((item, index) => new PoojaBookingSamagriRecord
        {
            BookingId = booking.Id, Position = index + 1, Name = item.Name, Description = item.Description, Quantity = item.Quantity, Unit = item.Unit, IsMandatory = item.IsMandatory, SuppliedBy = item.SuppliedBy
        }));
        foreach (var assignment in booking.Assignments) dbContext.PoojaBookingAssignments.Add(ToRecord(booking, assignment));
        dbContext.PoojaBookingQuarters.AddRange(booking.Held().Select(quarter => ToRecord(booking, quarter)));
        StageHistory(null, booking);
    }

    public async Task StageStepAsync(PoojaBooking before, PoojaBooking after, (string Key, string Fingerprint)? moveKey, CancellationToken cancellationToken)
    {
        if (after.Version != before.Version + 1 || after.Step is null) throw new InvalidOperationException("One step at a time.");
        var id = before.Id;
        Write(dbContext.PoojaBookings.Local.Single(row => row.Id == id), after);

        var stored = await dbContext.PoojaBookingAssignments.Where(row => row.BookingId == id).ToDictionaryAsync(row => row.Id, cancellationToken);
        foreach (var assignment in after.Assignments)
        {
            if (!stored.TryGetValue(assignment.Id, out var record)) dbContext.PoojaBookingAssignments.Add(ToRecord(after, assignment));
            else Write(record, after, assignment);
        }

        if (after.Move is { } move)
        {
            var record = await dbContext.PoojaBookingMoves.SingleOrDefaultAsync(row => row.Id == move.Id, cancellationToken);
            if (record is null)
            {
                var (key, fingerprint) = moveKey ?? throw new InvalidOperationException("A new move needs its key.");
                dbContext.PoojaBookingMoves.Add(record = new PoojaBookingMoveRecord
                {
                    Id = move.Id, BookingId = id, Number = move.Number, FromStartsAtUtc = move.FromStartsAtUtc, StartsAtUtc = move.StartsAtUtc, EndsAtUtc = move.StartsAtUtc.AddMinutes(after.Terms.DurationMinutes),
                    DeadlineUtc = move.DeadlineUtc, RequestKey = key, RequestFingerprint = fingerprint, RequestedAtUtc = move.RequestedAtUtc
                });
                dbContext.PoojaBookingMoveAnswers.AddRange(move.Answers.Select(answer => new PoojaBookingMoveAnswerRecord { MoveId = move.Id, PanditId = answer.PanditId, PauseMinutes = answer.PauseMinutes }));
            }
            else
            {
                var accepted = move.Answers.ToDictionary(answer => answer.PanditId, answer => answer.AcceptedAtUtc);
                foreach (var answer in await dbContext.PoojaBookingMoveAnswers.Where(row => row.MoveId == move.Id).ToListAsync(cancellationToken)) answer.AcceptedAtUtc = accepted[answer.PanditId];
            }
            (record.State, record.EndedAtUtc) = (move.State, move.EndedAtUtc);
        }

        // Exactly the difference: a time that the booking keeps is never let go, not even for a moment.
        var (held, holds) = (before.Held(), after.Held());
        var released = held.Except(holds).ToHashSet();
        if (released.Count > 0)
        {
            var rows = (await dbContext.PoojaBookingQuarters.Where(row => row.BookingId == id).ToListAsync(cancellationToken)).Where(row => released.Contains(new HeldQuarter(row.PanditId, row.StartsAtUtc))).ToList();
            if (rows.Count != released.Count) throw new InvalidOperationException("The held time of a booking does not match its assignments.");
            dbContext.PoojaBookingQuarters.RemoveRange(rows);
        }
        dbContext.PoojaBookingQuarters.AddRange(holds.Except(held).Select(quarter => ToRecord(after, quarter)));
        StageHistory(before, after);
    }

    /// <summary>One row and one event for each version. Both hold ids only.</summary>
    private void StageHistory(PoojaBooking? before, PoojaBooking after)
    {
        var step = after.Step!;
        dbContext.PoojaBookingEvents.Add(new PoojaBookingEventRecord
        {
            Id = Guid.NewGuid(), BookingId = after.Id, BookingVersion = after.Version, Kind = step.Kind, FromState = before?.State, ToState = after.State, ActorKind = step.Actor.Kind, ActorUserId = step.Actor.UserId,
            PanditId = step.PanditId, OtherPanditId = step.OtherPanditId, CreatedAtUtc = step.AtUtc
        });
        dbContext.Outbox.Add(new OutboxRecord
        {
            // Nobody hands these over yet: no provider for messages is chosen, so no attempt is planned.
            Id = Guid.NewGuid(), EventType = "pooja_booking." + step.Kind, OccurredAt = step.AtUtc, IdempotencyKey = FormattableString.Invariant($"pooja_booking:{after.Id}:{after.Version}"),
            Payload = JsonSerializer.Serialize(new { bookingId = after.Id, version = after.Version, panditId = step.PanditId, otherPanditId = step.OtherPanditId })
        });
    }

    private async Task<PoojaBooking> ReadAsync(PoojaBookingRecord row, CancellationToken cancellationToken)
    {
        var assignments = await dbContext.PoojaBookingAssignments.AsNoTracking().Where(assignment => assignment.BookingId == row.Id).OrderBy(assignment => assignment.AskedAtUtc).ThenByDescending(assignment => assignment.IsLead).ThenBy(assignment => assignment.Id).ToListAsync(cancellationToken);
        var move = await dbContext.PoojaBookingMoves.AsNoTracking().Where(other => other.BookingId == row.Id).OrderByDescending(other => other.Number).FirstOrDefaultAsync(cancellationToken);
        var answers = move is null ? [] : await dbContext.PoojaBookingMoveAnswers.AsNoTracking().Where(answer => answer.MoveId == move.Id).ToListAsync(cancellationToken);
        return new PoojaBooking
        {
            Id = row.Id, CustomerUserId = row.CustomerUserId, Terms = new BookingTerms(row.PoojaId, row.RevisionId, row.PoojaName, row.DurationMinutes, row.RequiredPandits, row.PriceMinor), PostalCode = row.PostalCode, City = row.City,
            StartsAtUtc = row.StartsAtUtc, State = row.State, DeadlineUtc = row.DeadlineUtc, Version = row.Version, CreatedAtUtc = row.CreatedAtUtc, EndedAtUtc = row.EndedAtUtc, EndReason = row.EndReason, Absence = row.Absence,
            Assignments = [.. assignments.Select(assignment => new BookingAssignment(assignment.Id, assignment.PanditId, assignment.IsLead, assignment.State, assignment.PauseMinutes, assignment.AskedAtUtc)
            {
                AcceptedAtUtc = assignment.AcceptedAtUtc, EndedAtUtc = assignment.EndedAtUtc, UnavailableAtUtc = assignment.UnavailableAtUtc, Reason = assignment.Reason,
                Agreement = assignment is { AgreementConfirmedByUserId: { } by, AgreedAtUtc: { } at } ? new PhoneAgreement(by, at) : null
            })],
            Move = move is null ? null : new BookingMove(move.Id, move.Number, move.FromStartsAtUtc, move.StartsAtUtc, move.DeadlineUtc, move.State,
                [.. answers.Select(answer => new MoveAnswer(answer.PanditId, answer.PauseMinutes, answer.AcceptedAtUtc))], move.RequestedAtUtc, move.EndedAtUtc)
        };
    }

    private static void Write(PoojaBookingRecord record, PoojaBooking booking)
    {
        (record.StartsAtUtc, record.EndsAtUtc, record.State, record.EndedAtUtc, record.EndReason, record.Absence) = (booking.StartsAtUtc, booking.EndsAtUtc, booking.State, booking.EndedAtUtc, booking.EndReason, booking.Absence);
        (record.Version, record.UpdatedAtUtc) = (booking.Version, booking.Step!.AtUtc);
    }

    private static void Write(PoojaBookingAssignmentRecord record, PoojaBooking booking, BookingAssignment assignment)
    {
        // Somebody who left before the booking moved keeps the time of then.
        if (assignment.IsActive) (record.StartsAtUtc, record.EndsAtUtc) = (booking.StartsAtUtc, booking.EndsAtUtc);
        (record.State, record.PauseMinutes, record.AcceptedAtUtc, record.EndedAtUtc, record.UnavailableAtUtc, record.Reason) =
            (assignment.State, assignment.PauseMinutes, assignment.AcceptedAtUtc, assignment.EndedAtUtc, assignment.UnavailableAtUtc, assignment.Reason);
    }

    private static PoojaBookingAssignmentRecord ToRecord(PoojaBooking booking, BookingAssignment assignment)
    {
        var record = new PoojaBookingAssignmentRecord
        {
            Id = assignment.Id, BookingId = booking.Id, PanditId = assignment.PanditId, IsLead = assignment.IsLead, AskedAtUtc = assignment.AskedAtUtc,
            AgreementConfirmedByUserId = assignment.Agreement?.ConfirmedByUserId, AgreedAtUtc = assignment.Agreement?.AgreedAtUtc
        };
        Write(record, booking, assignment);
        return record;
    }

    private static PoojaBookingQuarterRecord ToRecord(PoojaBooking booking, HeldQuarter quarter) => new() { BookingId = booking.Id, PanditId = quarter.PanditId, StartsAtUtc = quarter.StartsAtUtc };
}

/// <inheritdoc cref="IPanditReservedTimes"/>
/// <remarks>The one connection between bookings and schedules. A request whose deadline has passed counts until it is ended, because its quarters are still held.</remarks>
internal sealed class EfPanditReservedTimes(DharmaDbContext dbContext) : IPanditReservedTimes
{
    public async Task<ILookup<Guid, ReservedTime>> ListAsync(IReadOnlyCollection<Guid> panditIds, DateTimeOffset endingAfter, CancellationToken cancellationToken)
    {
        var ceremonies = await dbContext.PoojaBookingAssignments.AsNoTracking()
            .Where(row => panditIds.Contains(row.PanditId) && (row.State == AssignmentState.Asked || row.State == AssignmentState.Accepted) && row.EndsAtUtc > endingAfter)
            .Select(row => new { row.PanditId, row.StartsAtUtc, row.EndsAtUtc, row.PauseMinutes, row.BookingId }).ToListAsync(cancellationToken);
        var moves = await dbContext.PoojaBookingMoveAnswers.AsNoTracking().Where(row => panditIds.Contains(row.PanditId))
            .Join(dbContext.PoojaBookingMoves.Where(move => move.State == MoveState.Waiting && move.EndsAtUtc > endingAfter), answer => answer.MoveId, move => move.Id,
                (answer, move) => new { answer.PanditId, move.StartsAtUtc, move.EndsAtUtc, answer.PauseMinutes, move.BookingId }).ToListAsync(cancellationToken);
        return ceremonies.Concat(moves).ToLookup(row => row.PanditId, row => new ReservedTime(new TimeSpanUtc(row.StartsAtUtc, row.EndsAtUtc), row.PauseMinutes, row.BookingId));
    }
}
