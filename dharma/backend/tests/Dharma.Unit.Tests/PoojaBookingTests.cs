using Dharma.Booking.Domain;

namespace Dharma.Unit.Tests;

/// <summary>The rules of a booking without a database: states, people, time and what is held.</summary>
public sealed class PoojaBookingTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 5, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Start = new(2027, 1, 20, 4, 30, 0, TimeSpan.Zero);
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid(), D = Guid.NewGuid(), Customer = Guid.NewGuid();
    private static readonly BookingActor Pandit = new(BookingActorKind.Pandit, Guid.NewGuid()), Administrator = new(BookingActorKind.Administrator, Guid.NewGuid()), Buyer = new(BookingActorKind.Customer, Customer);
    private static readonly Dictionary<Guid, AvailablePandit?> Nobody = [];
    private static readonly PhoneAgreement Agreed = new(Guid.NewGuid(), Now);

    private static AvailablePandit Free(Guid id, int pause = 60) => new(id, pause);
    private static PoojaBooking Requested(params Guid[] pandits) => PoojaBooking.Request(Guid.NewGuid(), Customer, new BookingTerms(Guid.NewGuid(), Guid.NewGuid(), "Satyanarayan", 120, pandits.Length, 210_000), "411001", "Pune", Start, [.. pandits.Select(id => Free(id))], Now);
    private static PoojaBooking Confirmed(params Guid[] pandits) => pandits.Aggregate(Requested(pandits), (booking, id) => booking.Accept(id, Pandit, Nobody, Now));
    private static PoojaBooking Moving(params Guid[] pandits) => Confirmed(pandits).RequestMove(Guid.NewGuid(), Start.AddHours(1), [.. pandits.Select(id => Free(id, 30))], Now);
    private static void Refused(string code, Action step) => Assert.Equal(code, Assert.Throws<BookingRuleException>(step).Code);

    private static PoojaBooking In(BookingState state) => state switch
    {
        BookingState.Requested => Requested(A),
        BookingState.Confirmed => Confirmed(A),
        BookingState.Declined => Requested(A).Decline(A, Pandit, null, null, Now),
        BookingState.Expired => Requested(A).Expire(Now.AddHours(12)),
        BookingState.Cancelled => Requested(A).Cancel(Buyer, "reason", Now),
        BookingState.Completed => Confirmed(A).Finish(A, Pandit, null, Start.AddHours(2)),
        _ => Confirmed(A).Finish(A, Pandit, BookingAbsence.Customer, Start.AddHours(2))
    };

    public static TheoryData<BookingState> Final => new() { BookingState.Declined, BookingState.Expired, BookingState.Cancelled, BookingState.Completed, BookingState.NotHeld };

    /// <summary>Nothing opens a booking again, and a final booking holds no time that somebody else could need.</summary>
    [Theory, MemberData(nameof(Final))]
    public void AFinalState_IsFinal(BookingState state)
    {
        var booking = In(state);
        Assert.Equal(state, booking.State);
        Assert.NotNull(booking.EndedAtUtc);
        Action[] steps =
        [
            () => booking.Accept(A, Pandit, Nobody, Now), () => booking.Decline(A, Pandit, null, Free(B), Now), () => booking.Withdraw(Pandit, Now), () => booking.Expire(Now.AddDays(1)), () => booking.Cancel(Buyer, "reason", Now),
            () => booking.ReportUnavailable(A, Pandit, "reason", Now), () => booking.Exchange(A, Free(B), Agreed, Administrator, "reason", Now), () => booking.RequestMove(Guid.NewGuid(), Start.AddHours(1), [Free(A)], Now),
            () => booking.AcceptMove(A, Pandit, true, Now), () => booking.DeclineMove(A, Pandit, Now), () => booking.ExpireMove(Now.AddDays(1)), () => booking.Finish(null, Administrator, null, Start.AddHours(3))
        ];
        foreach (var step in steps) Refused(PoojaBooking.StepNotPossible, step);
        Assert.Equal(state is BookingState.Completed or BookingState.NotHeld ? 8 : 0, booking.Held().Count);
    }

    [Fact]
    public void TheLastAcceptanceConfirms_AndEveryStepIsOneVersion()
    {
        var booking = Requested(A, B);
        Assert.Equal((1L, BookingStepKind.Requested, Now.AddHours(12), 16), (booking.Version, booking.Step!.Kind, booking.DeadlineUtc, booking.Held().Count));
        Assert.Equal([true, false], booking.Assignments.Select(assignment => assignment.IsLead));
        booking = booking.Accept(B, Pandit, Nobody, Now.AddHours(1));
        Assert.Equal((2L, BookingStepKind.PanditAccepted, BookingState.Requested), (booking.Version, booking.Step!.Kind, booking.State));
        Refused(PoojaBooking.StepNotPossible, () => booking.Accept(B, Pandit, Nobody, Now));
        booking = booking.Accept(A, Pandit, Nobody, Now.AddHours(12).AddTicks(-1));
        Assert.Equal((3L, BookingStepKind.Confirmed, BookingState.Confirmed), (booking.Version, booking.Step!.Kind, booking.State));
        Refused(PoojaBooking.StepNotPossible, () => Requested(A).Accept(B, Pandit, Nobody, Now));
    }

    /// <summary>B1: twelve hours for everybody together, whoever is asked later.</summary>
    [Fact]
    public void TheDeadline_NeverStartsAgain()
    {
        var late = Now.AddHours(11);
        var booking = Requested(A).Decline(A, Pandit, " no time ", Free(B, 45), late);
        Assert.Equal((Now.AddHours(12), late), (booking.DeadlineUtc, booking.Active.Single().AskedAtUtc));
        Assert.Equal((B, true, AssignmentState.Asked, 45), (booking.Active.Single().PanditId, booking.Active.Single().IsLead, booking.Active.Single().State, booking.Active.Single().PauseMinutes));
        Assert.Equal((AssignmentState.Declined, "no time"), (booking.Assignments[0].State, booking.Assignments[0].Reason));
        Assert.Equal((A, B), (booking.Step!.PanditId, booking.Step.OtherPanditId));
        Refused(PoojaBooking.DeadlinePassed, () => booking.Accept(B, Pandit, Nobody, Now.AddHours(12)));
        Refused(PoojaBooking.DeadlinePassed, () => booking.Decline(B, Pandit, null, null, Now.AddHours(12)));
        Refused(PoojaBooking.DeadlinePassed, () => booking.Cancel(Buyer, "reason", Now.AddHours(12)));
        Refused(PoojaBooking.StepNotPossible, () => booking.Expire(Now.AddHours(12).AddTicks(-1)));
        Assert.Equal(BookingState.Expired, booking.Expire(Now.AddHours(12)).State);
        // B1 is also why a ceremony cannot begin before the time to answer is over.
        Assert.Throws<ArgumentException>(() => PoojaBooking.Request(Guid.NewGuid(), Customer, booking.Terms, "411001", "Pune", Now.AddHours(11), [Free(A)], Now));
    }

    /// <summary>B2: an acceptance can be taken back until everybody has accepted; without another Pandit everybody is released.</summary>
    [Fact]
    public void WithoutAReplacement_TheRequestEnds_AndEverybodyIsFree()
    {
        var booking = Requested(A, B).Accept(A, Pandit, Nobody, Now).Decline(A, Pandit, null, null, Now);
        Assert.Equal((BookingState.Declined, 0), (booking.State, booking.Held().Count));
        Assert.Equal([AssignmentState.Declined, AssignmentState.Released], booking.Assignments.Select(assignment => assignment.State));
        Refused(PoojaBooking.StepNotPossible, () => Confirmed(A).Decline(A, Pandit, null, Free(B), Now));
    }

    /// <summary>Whoever does not fit any more at the last acceptance is replaced, or the request ends.</summary>
    [Fact]
    public void AnAcceptance_ReplacesEverybodyWhoNoLongerFits()
    {
        var accepted = Requested(A, B).Accept(A, Pandit, Nobody, Now);
        var replaced = accepted.Accept(B, Pandit, new Dictionary<Guid, AvailablePandit?> { [A] = Free(C) }, Now);
        Assert.Equal((BookingState.Requested, BookingStepKind.PanditAccepted), (replaced.State, replaced.Step!.Kind));
        Assert.Equal([B, C], replaced.Active.Select(assignment => assignment.PanditId).Order().ToArray().OrderBy(id => id == C));
        Assert.True(replaced.Active.Single(assignment => assignment.PanditId == C).IsLead);
        var itself = accepted.Accept(B, Pandit, new Dictionary<Guid, AvailablePandit?> { [B] = Free(C) }, Now);
        Assert.Equal((BookingState.Requested, BookingStepKind.PanditReplaced, (Guid?)C), (itself.State, itself.Step!.Kind, itself.Step.OtherPanditId));
        var ended = accepted.Accept(B, Pandit, new Dictionary<Guid, AvailablePandit?> { [A] = null }, Now);
        Assert.Equal((BookingState.Declined, 0), (ended.State, ended.Held().Count));
        Assert.Equal([AssignmentState.Replaced, AssignmentState.Released], ended.Assignments.Select(assignment => assignment.State));
    }

    /// <summary>B3: only who comes changes, and it is recorded who confirmed the call, and when.</summary>
    [Fact]
    public void AnExchange_KeepsTimePlaceAndPrice()
    {
        var before = Confirmed(A, B).ReportUnavailable(A, Pandit, "ill", Now.AddHours(1));
        Assert.Equal((BookingState.Confirmed, 16), (before.State, before.Held().Count));
        var after = before.Exchange(A, Free(C, 30), Agreed, Administrator, "called", Now.AddHours(2));
        Assert.Equal((before.StartsAtUtc, before.PostalCode, before.City, before.Terms, BookingState.Confirmed), (after.StartsAtUtc, after.PostalCode, after.City, after.Terms, after.State));
        var replacement = after.Active.Single(assignment => assignment.PanditId == C);
        Assert.Equal((true, AssignmentState.Accepted, Agreed, 30), (replacement.IsLead, replacement.State, replacement.Agreement, replacement.PauseMinutes));
        Assert.Equal((AssignmentState.Replaced, "ill"), (after.Assignments[0].State, after.Assignments[0].Reason));
        Assert.DoesNotContain(after.Held(), quarter => quarter.PanditId == A);
        Refused(PoojaBooking.StepNotPossible, () => before.Exchange(A, Free(B), Agreed, Administrator, "called", Now));
        Refused(PoojaBooking.ReasonInvalid, () => before.Exchange(A, Free(C), Agreed, Administrator, " ", Now));
        Refused(PoojaBooking.HasStarted, () => before.Exchange(A, Free(C), Agreed, Administrator, "called", Start));
        Refused(PoojaBooking.StepNotPossible, () => Requested(A).Exchange(A, Free(C), Agreed, Administrator, "called", Now));
        // A new time was agreed with other people.
        var moving = Moving(A).Exchange(A, Free(C), Agreed, Administrator, "called", Now);
        Assert.Equal((MoveState.Ended, 8), (moving.Move!.State, moving.Held().Count));
    }

    /// <summary>B5: until the exact start, always with a reason.</summary>
    [Fact]
    public void ACancellation_IsPossibleUntilTheStart()
    {
        Assert.Equal(BookingState.Cancelled, Confirmed(A).Cancel(Buyer, " changed ", Start.AddTicks(-1)).State);
        Assert.Equal("changed", Confirmed(A).Cancel(Buyer, " changed ", Now).EndReason);
        Refused(PoojaBooking.HasStarted, () => Confirmed(A).Cancel(Buyer, "changed", Start));
        foreach (var reason in new[] { null, "", "  ", new string('x', BookingRules.MaxReasonLength + 1) }) Refused(PoojaBooking.ReasonInvalid, () => Confirmed(A).Cancel(Buyer, reason, Now));
    }

    /// <summary>B6: the old time stays until all have accepted; at most two requests.</summary>
    [Fact]
    public void AMove_HoldsBothTimes_AndHappensWithTheLastAcceptance()
    {
        var moving = Moving(A, B);
        Assert.Equal((Start, 24, Now.AddHours(12), 1), (moving.StartsAtUtc, moving.Held().Count, moving.Move!.DeadlineUtc, moving.Move.Number));
        Refused(PoojaBooking.MoveOpen, () => moving.RequestMove(Guid.NewGuid(), Start.AddHours(3), [Free(A), Free(B)], Now));
        var half = moving.AcceptMove(A, Pandit, true, Now);
        Assert.Equal((Start, 24, BookingStepKind.MoveAnswered), (half.StartsAtUtc, half.Held().Count, half.Step!.Kind));
        var moved = half.AcceptMove(B, Pandit, true, Now);
        Assert.Equal((Start.AddHours(1), 16, MoveState.Accepted, BookingStepKind.Moved), (moved.StartsAtUtc, moved.Held().Count, moved.Move!.State, moved.Step!.Kind));
        Assert.All(moved.Active, assignment => Assert.Equal(30, assignment.PauseMinutes));
        foreach (var failed in new[] { half.DeclineMove(B, Pandit, Now), half.AcceptMove(B, Pandit, false, Now), half.ExpireMove(Now.AddHours(12)) })
            Assert.Equal((Start, 16, BookingState.Confirmed, 60), (failed.StartsAtUtc, failed.Held().Count, failed.State, failed.Active.First().PauseMinutes));
        var second = half.DeclineMove(B, Pandit, Now).RequestMove(Guid.NewGuid(), Start.AddHours(5), [Free(A), Free(B)], Now);
        Assert.Equal(2, second.Move!.Number);
        Refused(PoojaBooking.NoMovesLeft, () => second.DeclineMove(A, Pandit, Now).RequireMovable(Now));
        Refused(PoojaBooking.DeadlinePassed, () => moving.AcceptMove(A, Pandit, true, Now.AddHours(12)));
        // Never longer than until the old start.
        Assert.Equal(Start, Confirmed(A).RequestMove(Guid.NewGuid(), Start.AddDays(1), [Free(A)], Start.AddHours(-2)).Move!.DeadlineUtc);
        Assert.Throws<ArgumentException>(() => Confirmed(A).RequestMove(Guid.NewGuid(), Start.AddDays(1), [Free(B)], Now));
        Refused(PoojaBooking.StepNotPossible, () => Confirmed(A).RequestMove(Guid.NewGuid(), Start, [Free(A)], Now));
        Refused(PoojaBooking.HasStarted, () => Confirmed(A).RequireMovable(Start));
    }

    /// <summary>B7: nobody before the confirmation, and never anybody who left.</summary>
    [Fact]
    public void ContactData_AreShownToThePanditsOfAConfirmedBooking_UntilADayAfterTheEnd()
    {
        var (end, confirmed) = (Start.AddHours(2), Confirmed(A, B));
        Assert.False(Requested(A).ShowsContactTo(A, Now));
        Assert.False(Requested(A, B).Accept(A, Pandit, Nobody, Now).ShowsContactTo(A, Now));
        Assert.True(confirmed.ShowsContactTo(A, Now) && confirmed.ShowsContactTo(B, end.AddHours(24).AddTicks(-1)));
        Assert.False(confirmed.ShowsContactTo(A, end.AddHours(24)) || confirmed.ShowsContactTo(C, Now));
        var exchanged = confirmed.Exchange(A, Free(C), Agreed, Administrator, "called", Now);
        Assert.Equal((false, true, true), (exchanged.ShowsContactTo(A, Now), exchanged.ShowsContactTo(B, Now), exchanged.ShowsContactTo(C, Now)));
        Assert.False(confirmed.Cancel(Buyer, "reason", Now).ShowsContactTo(A, Now));
        Assert.True(confirmed.Finish(A, Pandit, null, end).ShowsContactTo(B, end.AddHours(1)));
        Assert.False(confirmed.Finish(A, Pandit, null, end).ShowsContactTo(B, end.AddHours(24)));
    }

    /// <summary>B8: after the planned end, by the lead or an administrator.</summary>
    [Fact]
    public void TheResult_IsRecordedAfterTheEnd_ByTheLeadOrAnAdministrator()
    {
        var (end, booking) = (Start.AddHours(2), Confirmed(A, B));
        Refused(PoojaBooking.NotOver, () => booking.Finish(A, Pandit, null, end.AddTicks(-1)));
        Refused(PoojaBooking.OnlyLead, () => booking.Finish(B, Pandit, null, end));
        Assert.Equal((BookingState.Completed, null), (booking.Finish(A, Pandit, null, end).State, booking.Finish(A, Pandit, null, end).Absence));
        foreach (var absence in Enum.GetValues<BookingAbsence>()) Assert.Equal((BookingState.NotHeld, absence), (booking.Finish(null, Administrator, absence, end).State, booking.Finish(null, Administrator, absence, end).Absence));
        Refused(PoojaBooking.StepNotPossible, () => booking.Finish(null, Administrator, (BookingAbsence)99, end));
        Refused(PoojaBooking.StepNotPossible, () => Requested(A).Finish(null, Administrator, null, end));
    }

    [Fact]
    public void OnlyWholeQuartersAndCompleteTeams_CanBeBooked()
    {
        var terms = Requested(A).Terms;
        void Invalid(BookingTerms changed, DateTimeOffset start, params Guid[] pandits) => Assert.ThrowsAny<ArgumentException>(() => PoojaBooking.Request(Guid.NewGuid(), Customer, changed, "411001", "Pune", start, [.. pandits.Select(id => Free(id))], Now));
        Invalid(terms, Start.AddMinutes(1), A);
        Invalid(terms, Start.AddTicks(1), A);
        foreach (var minutes in new[] { 0, 10, 20, 24 * 60 + 15 }) Invalid(terms with { DurationMinutes = minutes }, Start, A);
        Invalid(terms with { RequiredPandits = 2 }, Start, A);
        Invalid(terms with { RequiredPandits = 2 }, Start, A, A);
        Invalid(terms, Start, A, D);
    }
}
