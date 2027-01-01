namespace Dharma.Booking.Domain;

public enum BookingState
{
    /// <summary>The time is held, and the Pandits have not all accepted yet.</summary>
    Requested = 1,
    Confirmed = 2,
    /// <summary>Somebody declined and nobody else is free, or the Pooja was withdrawn.</summary>
    Declined = 3,
    Expired = 4,
    Cancelled = 5,
    Completed = 6,
    NotHeld = 7
}

/// <summary>Only the first two occupy time.</summary>
public enum AssignmentState
{
    Asked = 1,
    Accepted = 2,
    Declined = 3,
    /// <summary>By an administrator, or by the system because the Pandit no longer fits.</summary>
    Replaced = 4,
    /// <summary>The booking ended before the ceremony.</summary>
    Released = 5
}

public enum MoveState
{
    Waiting = 1,
    Accepted = 2,
    /// <summary>By a Pandit, or because one is no longer available.</summary>
    Declined = 3,
    Expired = 4,
    /// <summary>The booking was cancelled or a Pandit was exchanged meanwhile.</summary>
    Ended = 5
}

public enum BookingActorKind
{
    Customer = 1,
    Pandit = 2,
    Administrator = 3,
    System = 4
}

/// <summary>Who did not come.</summary>
public enum BookingAbsence
{
    /// <summary>Everybody was there, or another reason.</summary>
    None = 1,
    Customer = 2,
    Pandit = 3,
    Both = 4
}

/// <summary>One step in the life of a booking. Each leads to one version, one row in the history and one event.</summary>
public enum BookingStepKind
{
    Requested = 1,
    PanditAccepted = 2,
    /// <summary>Somebody declined, and another Pandit is asked.</summary>
    PanditDeclined = 3,
    PanditReplaced = 4,
    Confirmed = 5,
    Declined = 6,
    Expired = 7,
    Cancelled = 8,
    UnavailabilityReported = 9,
    MoveRequested = 10,
    MoveAnswered = 11,
    Moved = 12,
    MoveDeclined = 13,
    MoveExpired = 14,
    Completed = 15,
    NotHeld = 16
}

/// <summary>A step that the rules do not allow.</summary>
public sealed class BookingRuleException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>Decisions B1 to B11 as numbers.</summary>
public static class BookingRules
{
    public static readonly TimeSpan AnswerTime = TimeSpan.FromHours(12);
    public static readonly TimeSpan ContactTime = TimeSpan.FromHours(24);
    /// <summary>On each side of a ceremony: 30 days in all.</summary>
    public static readonly TimeSpan FairnessReach = TimeSpan.FromDays(15);
    public const int MaxWaiting = 3;
    /// <summary>Waiting ones included, so that a confirmation never exceeds it.</summary>
    public const int MaxFuture = 10;
    public const int MaxMoves = 2;
    public const int QuarterMinutes = 15;
    public const int MaxDurationMinutes = 24 * 60;
    public const int MaxReasonLength = 500;
}

/// <summary>What was agreed. It is a copy and never changes, whatever happens to the catalogue.</summary>
public sealed record BookingTerms(Guid PoojaId, Guid RevisionId, string PoojaName, int DurationMinutes, int RequiredPandits, long PriceMinor);

/// <param name="Kind">On whose side.</param>
/// <param name="UserId">The account. Null exactly for the system.</param>
public sealed record BookingActor(BookingActorKind Kind, Guid? UserId)
{
    public static BookingActor System { get; } = new(BookingActorKind.System, null);
}

/// <param name="Kind">What happened.</param>
/// <param name="Actor">Who did it.</param>
/// <param name="PanditId">The Pandit it is about, if it is about one.</param>
/// <param name="OtherPanditId">Who takes the place.</param>
/// <param name="AtUtc">When.</param>
public sealed record BookingStep(BookingStepKind Kind, BookingActor Actor, Guid? PanditId, Guid? OtherPanditId, DateTimeOffset AtUtc);

/// <param name="Id">The assignment.</param>
/// <param name="PanditId">The Pandit.</param>
/// <param name="IsLead">Exactly one active assignment leads.</param>
/// <param name="State">Where it stands.</param>
/// <param name="PauseMinutes">For travel, as agreed. A later change of the schedule does not touch it.</param>
/// <param name="AskedAtUtc">When the system or an administrator chose the Pandit.</param>
public sealed record BookingAssignment(Guid Id, Guid PanditId, bool IsLead, AssignmentState State, int PauseMinutes, DateTimeOffset AskedAtUtc)
{
    public DateTimeOffset? AcceptedAtUtc { get; init; }
    public DateTimeOffset? EndedAtUtc { get; init; }
    /// <summary>Since when the Pandit cannot come (B4).</summary>
    public DateTimeOffset? UnavailableAtUtc { get; init; }
    /// <summary>Why the Pandit declined, cannot come or was exchanged. For administrators.</summary>
    public string? Reason { get; init; }
    /// <summary>Only for a Pandit whom an administrator put in: who confirmed the agreement by phone, and when (B3).</summary>
    public PhoneAgreement? Agreement { get; init; }

    public bool IsActive => State is AssignmentState.Asked or AssignmentState.Accepted;
}

public sealed record PhoneAgreement(Guid ConfirmedByUserId, DateTimeOffset AgreedAtUtc);

public sealed record MoveAnswer(Guid PanditId, int PauseMinutes, DateTimeOffset? AcceptedAtUtc);

/// <summary>The wish for another time. Until all Pandits accept it, the old time stays valid.</summary>
public sealed record BookingMove(Guid Id, int Number, DateTimeOffset FromStartsAtUtc, DateTimeOffset StartsAtUtc, DateTimeOffset DeadlineUtc, MoveState State, IReadOnlyList<MoveAnswer> Answers, DateTimeOffset RequestedAtUtc, DateTimeOffset? EndedAtUtc);

/// <summary>Somebody who can take part, with the pause of the schedule.</summary>
public sealed record AvailablePandit(Guid PanditId, int PauseMinutes);

/// <summary>A quarter of an hour of one Pandit. Ceremonies consist of whole quarters, so two of them overlap exactly if they share one.</summary>
public readonly record struct HeldQuarter(Guid PanditId, DateTimeOffset StartsAtUtc);

/// <summary>
/// One booking. Every step returns the next version and describes itself in <see cref="Step"/>. Whether Pandits are free is decided by the caller under
/// their locks; here are the rules about states, people and time.
/// </summary>
public sealed record PoojaBooking
{
    public const string StepNotPossible = "booking_step_not_possible";
    public const string DeadlinePassed = "booking_deadline_passed";
    public const string HasStarted = "booking_has_started";
    public const string NotOver = "booking_not_over";
    public const string NoMovesLeft = "booking_move_limit";
    public const string MoveOpen = "booking_move_open";
    public const string OnlyLead = "booking_only_lead";
    public const string ReasonInvalid = "reason_invalid";

    public required Guid Id { get; init; }
    public required Guid CustomerUserId { get; init; }
    public required BookingTerms Terms { get; init; }
    public required string PostalCode { get; init; }
    public required string City { get; init; }
    public required DateTimeOffset StartsAtUtc { get; init; }
    public required BookingState State { get; init; }
    /// <summary>Of the request. It never starts again (B1).</summary>
    public required DateTimeOffset DeadlineUtc { get; init; }
    public required long Version { get; init; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset? EndedAtUtc { get; init; }
    public string? EndReason { get; init; }
    public BookingAbsence? Absence { get; init; }
    public required IReadOnlyList<BookingAssignment> Assignments { get; init; }
    /// <summary>The latest one.</summary>
    public BookingMove? Move { get; init; }
    /// <summary>What led to this version. Null if it was read.</summary>
    public BookingStep? Step { get; init; }

    public DateTimeOffset EndsAtUtc => StartsAtUtc.AddMinutes(Terms.DurationMinutes);
    public IEnumerable<BookingAssignment> Active => Assignments.Where(assignment => assignment.IsActive);
    public BookingMove? OpenMove => Move is { State: MoveState.Waiting } open ? open : null;

    /// <summary>Also without the worker that ends it.</summary>
    public bool IsOverdue(DateTimeOffset now) => State == BookingState.Requested && now >= DeadlineUtc;

    /// <param name="id">Of the booking.</param>
    /// <param name="customerUserId">Who asks.</param>
    /// <param name="terms">What is agreed.</param>
    /// <param name="postalCode">Of the place.</param>
    /// <param name="city">Likewise.</param>
    /// <param name="startsAtUtc">A whole quarter of an hour.</param>
    /// <param name="pandits">As many as the Pooja needs. The first one leads.</param>
    /// <param name="now">The time.</param>
    public static PoojaBooking Request(Guid id, Guid customerUserId, BookingTerms terms, string postalCode, string city, DateTimeOffset startsAtUtc, IReadOnlyList<AvailablePandit> pandits, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(pandits);
        if (pandits.Count != terms.RequiredPandits || pandits.DistinctBy(pandit => pandit.PanditId).Count() != pandits.Count) throw new ArgumentException("A booking needs exactly the Pandits of its Pooja.", nameof(pandits));
        if (terms.DurationMinutes is < BookingRules.QuarterMinutes or > BookingRules.MaxDurationMinutes || terms.DurationMinutes % BookingRules.QuarterMinutes != 0) throw new ArgumentException("A ceremony takes whole quarters of an hour.", nameof(terms));
        var deadline = now + BookingRules.AnswerTime;
        RequireWholeQuarter(startsAtUtc);
        if (deadline > startsAtUtc) throw new ArgumentException("The Pandits need time to answer before the ceremony.", nameof(startsAtUtc));
        return new PoojaBooking
        {
            Id = id, CustomerUserId = customerUserId, Terms = terms, PostalCode = postalCode, City = city, StartsAtUtc = startsAtUtc, State = BookingState.Requested, DeadlineUtc = deadline, Version = 1, CreatedAtUtc = now,
            Assignments = [.. pandits.Select((pandit, index) => new BookingAssignment(Guid.NewGuid(), pandit.PanditId, index == 0, AssignmentState.Asked, pandit.PauseMinutes, now))],
            Step = new BookingStep(BookingStepKind.Requested, new BookingActor(BookingActorKind.Customer, customerUserId), null, null, now)
        };
    }

    /// <summary>
    /// A Pandit accepts. Whoever no longer fits at this moment is replaced, also the one who accepts. The last acceptance confirms.
    /// </summary>
    /// <param name="panditId">Who accepts.</param>
    /// <param name="actor">The account.</param>
    /// <param name="replacements">For everybody active who no longer fits: who takes the place, or null if there is nobody.</param>
    /// <param name="now">The time.</param>
    public PoojaBooking Accept(Guid panditId, BookingActor actor, IReadOnlyDictionary<Guid, AvailablePandit?> replacements, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(replacements);
        RequireWaiting(now);
        var own = RequireAsked(panditId);
        if (replacements.Values.Any(replacement => replacement is null)) return End(BookingState.Declined, BookingStepKind.Declined, actor, panditId, now, ended: replacements.Keys, endedState: AssignmentState.Replaced);
        var assignments = Assignments.SelectMany(assignment => !assignment.IsActive ? [assignment]
            : replacements.TryGetValue(assignment.PanditId, out var replacement) ? Exchanged(assignment, AssignmentState.Replaced, null, replacement!, now)
            : assignment.Id == own.Id ? [assignment with { State = AssignmentState.Accepted, AcceptedAtUtc = now }]
            : (BookingAssignment[])[assignment]).ToArray();
        var confirmed = assignments.Where(assignment => assignment.IsActive).All(assignment => assignment.State == AssignmentState.Accepted);
        var kind = confirmed ? BookingStepKind.Confirmed : replacements.ContainsKey(panditId) ? BookingStepKind.PanditReplaced : BookingStepKind.PanditAccepted;
        return Next(kind, actor, panditId, replacements.GetValueOrDefault(panditId)?.PanditId, now) with { Assignments = assignments, State = confirmed ? BookingState.Confirmed : BookingState.Requested };
    }

    /// <param name="panditId">Who declines.</param>
    /// <param name="actor">The account.</param>
    /// <param name="reason">Optional.</param>
    /// <param name="replacement">Who is asked instead. Null ends the request.</param>
    /// <param name="now">The time.</param>
    public PoojaBooking Decline(Guid panditId, BookingActor actor, string? reason, AvailablePandit? replacement, DateTimeOffset now)
    {
        RequireWaiting(now);
        // An acceptance can still be taken back, as long as nothing is confirmed.
        var own = RequireActive(panditId);
        var text = Text(reason, required: false);
        if (replacement is null) return End(BookingState.Declined, BookingStepKind.Declined, actor, panditId, now, [panditId], AssignmentState.Declined, text);
        return Next(BookingStepKind.PanditDeclined, actor, panditId, replacement.PanditId, now) with
        {
            Assignments = [.. Assignments.SelectMany(assignment => assignment.Id == own.Id ? Exchanged(assignment, AssignmentState.Declined, text, replacement, now) : [assignment])]
        };
    }

    /// <summary>The Pooja was withdrawn before everybody had accepted.</summary>
    public PoojaBooking Withdraw(BookingActor actor, DateTimeOffset now)
    {
        RequireWaiting(now);
        return End(BookingState.Declined, BookingStepKind.Declined, actor, null, now, [], AssignmentState.Released);
    }

    public PoojaBooking Expire(DateTimeOffset now) =>
        IsOverdue(now) ? End(BookingState.Expired, BookingStepKind.Expired, BookingActor.System, null, now, [], AssignmentState.Released) : throw NotPossible();

    /// <summary>Until the start, with a reason (B5).</summary>
    public PoojaBooking Cancel(BookingActor actor, string? reason, DateTimeOffset now)
    {
        if (State is not (BookingState.Requested or BookingState.Confirmed)) throw NotPossible();
        // Nobody can cancel what is over already, even if the worker has not seen it yet.
        if (IsOverdue(now)) throw Late();
        RequireBeforeStart(now);
        return End(BookingState.Cancelled, BookingStepKind.Cancelled, actor, null, now, [], AssignmentState.Released) with { EndReason = Text(reason, required: true) };
    }

    /// <summary>The booking stays confirmed until an administrator has exchanged the Pandit or cancelled it (B4).</summary>
    public PoojaBooking ReportUnavailable(Guid panditId, BookingActor actor, string? reason, DateTimeOffset now)
    {
        if (State != BookingState.Confirmed) throw NotPossible();
        if (now >= EndsAtUtc) throw Started();
        var own = RequireActive(panditId);
        var text = Text(reason, required: true);
        return Next(BookingStepKind.UnavailabilityReported, actor, panditId, null, now) with { Assignments = [.. Assignments.Select(assignment => assignment.Id == own.Id ? assignment with { UnavailableAtUtc = now, Reason = text } : assignment)] };
    }

    /// <summary>Time, place and price stay. A move that is still open ends, because only the same Pandits can move (B3, B6).</summary>
    public PoojaBooking Exchange(Guid panditId, AvailablePandit replacement, PhoneAgreement agreement, BookingActor actor, string? reason, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        ArgumentNullException.ThrowIfNull(agreement);
        if (State != BookingState.Confirmed) throw NotPossible();
        RequireBeforeStart(now);
        var own = RequireActive(panditId);
        if (Active.Any(assignment => assignment.PanditId == replacement.PanditId)) throw NotPossible();
        var text = Text(reason, required: true);
        return Next(BookingStepKind.PanditReplaced, actor, panditId, replacement.PanditId, now) with
        {
            Assignments = [.. Assignments.SelectMany(assignment => assignment.Id != own.Id ? [assignment] : new[]
            {
                // What the Pandit reported stays readable; the reason of the administrator is in the audit record.
                assignment with { State = AssignmentState.Replaced, EndedAtUtc = now, Reason = assignment.Reason ?? text },
                new BookingAssignment(Guid.NewGuid(), replacement.PanditId, assignment.IsLead, AssignmentState.Accepted, replacement.PauseMinutes, now) { AcceptedAtUtc = now, Agreement = agreement }
            })],
            Move = EndedMove(MoveState.Ended, now)
        };
    }

    /// <param name="id">Of the move.</param>
    /// <param name="startsAtUtc">The new start.</param>
    /// <param name="pandits">All active Pandits, with the pauses that apply at the new time.</param>
    /// <param name="now">The time.</param>
    public PoojaBooking RequestMove(Guid id, DateTimeOffset startsAtUtc, IReadOnlyCollection<AvailablePandit> pandits, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(pandits);
        RequireMovable(now);
        RequireWholeQuarter(startsAtUtc);
        if (startsAtUtc == StartsAtUtc) throw NotPossible();
        if (!Active.Select(assignment => assignment.PanditId).ToHashSet().SetEquals(pandits.Select(pandit => pandit.PanditId))) throw new ArgumentException("A booking moves with exactly its own Pandits.", nameof(pandits));
        var deadline = now + BookingRules.AnswerTime;
        return Next(BookingStepKind.MoveRequested, new BookingActor(BookingActorKind.Customer, CustomerUserId), null, null, now) with
        {
            Move = new BookingMove(id, (Move?.Number ?? 0) + 1, StartsAtUtc, startsAtUtc, deadline < StartsAtUtc ? deadline : StartsAtUtc, MoveState.Waiting, [.. pandits.Select(pandit => new MoveAnswer(pandit.PanditId, pandit.PauseMinutes, null))], now, null)
        };
    }

    /// <summary>Before anything is asked about Pandits.</summary>
    public void RequireMovable(DateTimeOffset now)
    {
        if (State != BookingState.Confirmed) throw NotPossible();
        RequireBeforeStart(now);
        if (OpenMove is not null) throw new BookingRuleException(MoveOpen, "Another new time is still waiting for an answer.");
        if (Move?.Number >= BookingRules.MaxMoves) throw new BookingRuleException(NoMovesLeft, $"A booking can be moved {BookingRules.MaxMoves} times.");
    }

    /// <summary>The last acceptance moves the booking.</summary>
    /// <param name="panditId">Who accepts.</param>
    /// <param name="actor">The account.</param>
    /// <param name="allFit">Whether all Pandits can still come at the new time. Otherwise the move fails and the old time stays.</param>
    /// <param name="now">The time.</param>
    public PoojaBooking AcceptMove(Guid panditId, BookingActor actor, bool allFit, DateTimeOffset now)
    {
        var move = RequireOpenMove(panditId, now);
        if (!allFit) return Next(BookingStepKind.MoveDeclined, actor, panditId, null, now) with { Move = EndedMove(MoveState.Declined, now) };
        var answers = move.Answers.Select(answer => answer.PanditId == panditId ? answer with { AcceptedAtUtc = answer.AcceptedAtUtc ?? now } : answer).ToArray();
        if (answers.Any(answer => answer.AcceptedAtUtc is null)) return Next(BookingStepKind.MoveAnswered, actor, panditId, null, now) with { Move = move with { Answers = answers } };
        var pauses = answers.ToDictionary(answer => answer.PanditId, answer => answer.PauseMinutes);
        return Next(BookingStepKind.Moved, actor, panditId, null, now) with
        {
            StartsAtUtc = move.StartsAtUtc,
            Move = move with { Answers = answers, State = MoveState.Accepted, EndedAtUtc = now },
            // Whoever could not come at the old time has agreed to the new one.
            Assignments = [.. Assignments.Select(assignment => assignment.IsActive ? assignment with { PauseMinutes = pauses[assignment.PanditId], UnavailableAtUtc = null, Reason = null } : assignment)]
        };
    }

    public PoojaBooking DeclineMove(Guid panditId, BookingActor actor, DateTimeOffset now)
    {
        RequireOpenMove(panditId, now);
        return Next(BookingStepKind.MoveDeclined, actor, panditId, null, now) with { Move = EndedMove(MoveState.Declined, now) };
    }

    public PoojaBooking ExpireMove(DateTimeOffset now) => OpenMove is { } move && now >= move.DeadlineUtc
        ? Next(BookingStepKind.MoveExpired, BookingActor.System, null, null, now) with { Move = EndedMove(MoveState.Expired, now) }
        : throw NotPossible();

    /// <summary>After the planned end, by an administrator or the Pandit who leads (B8). Nothing is completed by itself.</summary>
    /// <param name="panditId">The Pandit who records it, or null for an administrator.</param>
    /// <param name="actor">The account.</param>
    /// <param name="absence">Null if the ceremony took place, otherwise who was absent.</param>
    /// <param name="now">The time.</param>
    public PoojaBooking Finish(Guid? panditId, BookingActor actor, BookingAbsence? absence, DateTimeOffset now)
    {
        if (State != BookingState.Confirmed) throw NotPossible();
        if (panditId is { } id && !RequireActive(id).IsLead) throw new BookingRuleException(OnlyLead, "Only the Pandit who leads records how the ceremony ended.");
        if (now < EndsAtUtc) throw new BookingRuleException(NotOver, "The planned end of the ceremony has not been reached yet.");
        if (absence is { } given && !Enum.IsDefined(given)) throw NotPossible();
        return Next(absence is null ? BookingStepKind.Completed : BookingStepKind.NotHeld, actor, panditId, null, now) with
        {
            State = absence is null ? BookingState.Completed : BookingState.NotHeld, Absence = absence, EndedAtUtc = now, Move = EndedMove(MoveState.Expired, now)
        };
    }

    /// <summary>Everything that this booking occupies: the time of the active Pandits and, in addition, that of an open move.</summary>
    public IReadOnlySet<HeldQuarter> Held()
    {
        var held = new HashSet<HeldQuarter>();
        foreach (var assignment in Active) Hold(held, assignment.PanditId, StartsAtUtc);
        if (OpenMove is { } move) foreach (var answer in move.Answers) Hold(held, answer.PanditId, move.StartsAtUtc);
        return held;
    }

    /// <summary>Whether this Pandit may read name, phone number, address and instructions now (B7).</summary>
    public bool ShowsContactTo(Guid panditId, DateTimeOffset now) =>
        State is BookingState.Confirmed or BookingState.Completed or BookingState.NotHeld && now < EndsAtUtc + BookingRules.ContactTime && Active.Any(assignment => assignment.PanditId == panditId);

    private void Hold(HashSet<HeldQuarter> held, Guid panditId, DateTimeOffset start)
    {
        for (var minute = 0; minute < Terms.DurationMinutes; minute += BookingRules.QuarterMinutes) held.Add(new HeldQuarter(panditId, start.AddMinutes(minute)));
    }

    private PoojaBooking Next(BookingStepKind kind, BookingActor actor, Guid? panditId, Guid? otherPanditId, DateTimeOffset now) =>
        this with { Version = Version + 1, Step = new BookingStep(kind, actor, panditId, otherPanditId, now) };

    private PoojaBooking End(BookingState state, BookingStepKind kind, BookingActor actor, Guid? panditId, DateTimeOffset now, IEnumerable<Guid> ended, AssignmentState endedState, string? reason = null)
    {
        var named = ended.ToHashSet();
        return Next(kind, actor, panditId, null, now) with
        {
            State = state, EndedAtUtc = now, Move = EndedMove(MoveState.Ended, now),
            Assignments = [.. Assignments.Select(assignment => !assignment.IsActive ? assignment
                : named.Contains(assignment.PanditId) ? assignment with { State = endedState, EndedAtUtc = now, Reason = reason ?? assignment.Reason }
                : assignment with { State = AssignmentState.Released, EndedAtUtc = now })]
        };
    }

    private BookingMove? EndedMove(MoveState state, DateTimeOffset now) => OpenMove is { } open ? open with { State = state, EndedAtUtc = now } : Move;

    private static BookingAssignment[] Exchanged(BookingAssignment assignment, AssignmentState state, string? reason, AvailablePandit replacement, DateTimeOffset now) =>
    [
        assignment with { State = state, EndedAtUtc = now, Reason = reason },
        new BookingAssignment(Guid.NewGuid(), replacement.PanditId, assignment.IsLead, AssignmentState.Asked, replacement.PauseMinutes, now)
    ];

    private void RequireWaiting(DateTimeOffset now)
    {
        if (State != BookingState.Requested) throw NotPossible();
        if (IsOverdue(now)) throw Late();
    }

    private void RequireBeforeStart(DateTimeOffset now)
    {
        if (now >= StartsAtUtc) throw Started();
    }

    private BookingAssignment RequireActive(Guid panditId) => Active.SingleOrDefault(assignment => assignment.PanditId == panditId) ?? throw NotPossible();

    private BookingAssignment RequireAsked(Guid panditId) => RequireActive(panditId) is { State: AssignmentState.Asked } asked ? asked : throw NotPossible();

    private BookingMove RequireOpenMove(Guid panditId, DateTimeOffset now)
    {
        if (State != BookingState.Confirmed || OpenMove is not { } move || move.Answers.All(answer => answer.PanditId != panditId)) throw NotPossible();
        return now < move.DeadlineUtc ? move : throw Late();
    }

    private static void RequireWholeQuarter(DateTimeOffset time)
    {
        if (time.Offset != TimeSpan.Zero || time.Ticks % (BookingRules.QuarterMinutes * TimeSpan.TicksPerMinute) != 0) throw new ArgumentException("A ceremony starts at a whole quarter of an hour, in UTC.", nameof(time));
    }

    private static string? Text(string? reason, bool required)
    {
        var text = reason?.Trim();
        if (string.IsNullOrEmpty(text)) return required ? throw new BookingRuleException(ReasonInvalid, "A reason is required.") : null;
        return text.Length <= BookingRules.MaxReasonLength && !text.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t')) ? text
            : throw new BookingRuleException(ReasonInvalid, $"A reason has at most {BookingRules.MaxReasonLength} characters.");
    }

    private static BookingRuleException NotPossible() => new(StepNotPossible, "The present state of the booking does not allow this.");
    private static BookingRuleException Late() => new(DeadlinePassed, "The time to answer is over.");
    private static BookingRuleException Started() => new(HasStarted, "The ceremony has started already.");
}
