using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Pandit.Application;

/// <param name="Kind">What it means.</param>
/// <param name="FirstDate">The first day.</param>
/// <param name="LastDate">Included.</param>
/// <param name="StartMinute">Only for an entry with times.</param>
/// <param name="EndMinute">Likewise.</param>
public sealed record CalendarEntryInput(CalendarEntryKind Kind, DateOnly FirstDate, DateOnly LastDate, int? StartMinute, int? EndMinute);

/// <summary>One change of a schedule.</summary>
/// <param name="Version">The version that it led to.</param>
/// <param name="Action">What was changed.</param>
/// <param name="ActorKind">On whose side.</param>
/// <param name="ActorUserId">For administrators only.</param>
/// <param name="Summary">The new hours, the entry or the settings, in a short form. Long lists are cut off in it; see <see cref="ScheduleChangeLists"/>.</param>
/// <param name="AtUtc">When.</param>
public sealed record ScheduleChange(long Version, ScheduleAction Action, ScheduleActorKind ActorKind, Guid ActorUserId, string Summary, DateTimeOffset AtUtc);

public sealed record NamedPooja(Guid PoojaId, string Name);

public sealed record BeforeAndAfter<T>(IReadOnlyList<T> Before, IReadOnlyList<T> After);

/// <summary>One change with the whole lists before and after it, from its audit record, which can never be changed or deleted.</summary>
/// <param name="Change">The change.</param>
/// <param name="ServiceArea">Null if this was not about PIN codes, or if the record does not hold all of them.</param>
/// <param name="Poojas">Likewise for Poojas. With the names of today.</param>
public sealed record ScheduleChangeLists(ScheduleChange Change, BeforeAndAfter<string>? ServiceArea, BeforeAndAfter<NamedPooja>? Poojas);

/// <param name="PoojaId">The Pooja.</param>
/// <param name="Name">As customers know it, or its first draft.</param>
/// <param name="IsPublished">Whether customers can see it now. There are no times for any other one.</param>
public sealed record PerformedPooja(Guid PoojaId, string Name, bool IsPublished);

/// <param name="PanditId">The Pandit.</param>
/// <param name="Schedule">Hours, settings, area, Poojas and the exceptions that end today or later.</param>
/// <param name="Version">1 until something is entered.</param>
/// <param name="LastChange">Null until then.</param>
public sealed record PanditScheduleDetails(Guid PanditId, PanditSchedule Schedule, long Version, ScheduleChange? LastChange)
{
    /// <summary>The Poojas of the schedule by name.</summary>
    public IReadOnlyList<PerformedPooja> Poojas { get; init; } = [];

    public string ETag => PanditETag.Schedule(Version);
}

/// <summary>
/// The schedules of all Pandits. For administrators only: the API must check its administrator policy before it calls a method. Every change is one
/// transaction with its audit record and its entry in the history, and compares the version that the caller saw. A change after which a reserved
/// ceremony would lie outside the working time is refused with 409 <c>schedule_time_reserved</c>.
/// </summary>
public interface IPanditScheduleAdministration
{
    Task<PanditScheduleDetails> GetAsync(Guid panditId, CancellationToken cancellationToken = default);
    /// <summary>Only administrators change these two.</summary>
    Task<PanditScheduleDetails> SetSettingsAsync(AuditActor administrator, Guid panditId, string? timeZoneId, int travelBufferMinutes, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>The whole week.</summary>
    Task<PanditScheduleDetails> SetHoursAsync(AuditActor administrator, Guid panditId, IReadOnlyCollection<WorkingPeriod> periods, string? ifMatch, CancellationToken cancellationToken = default);
    Task<PanditScheduleDetails> AddEntryAsync(AuditActor administrator, Guid panditId, CalendarEntryInput entry, string? ifMatch, CancellationToken cancellationToken = default);
    Task<PanditScheduleDetails> CancelEntryAsync(AuditActor administrator, Guid panditId, Guid entryId, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>All PIN codes, or none. Only administrators change these and the Poojas. Confirmed ceremonies stay.</summary>
    Task<PanditScheduleDetails> SetServiceAreaAsync(AuditActor administrator, Guid panditId, IReadOnlyCollection<string?> postalCodes, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>All Poojas, or none. A new one must not be archived, but need not be published yet. Refusals: 404 <c>pooja_not_found</c>, 409 <c>pooja_archived</c>.</summary>
    Task<PanditScheduleDetails> SetPoojasAsync(AuditActor administrator, Guid panditId, IReadOnlyCollection<Guid> poojaIds, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>The newest first.</summary>
    Task<IReadOnlyList<ScheduleChange>> ListChangesAsync(Guid panditId, CancellationToken cancellationToken = default);
    /// <summary>The change that led to this version, in full. 404 <c>schedule_change_not_found</c>.</summary>
    Task<ScheduleChangeLists> GetChangeAsync(Guid panditId, long version, CancellationToken cancellationToken = default);
}

/// <summary>
/// The own schedule of a Pandit (decision N7). The membership is read on every call, and again under a lock for a change. Without an active one the
/// Pandit does not exist for the caller, also for an administrator. There is deliberately no method for time zone, travel pause, area and Poojas.
/// After 200 changes on one day a further one is refused with 429 <c>schedule_change_limit</c>.
/// </summary>
public interface IOwnPanditSchedule
{
    Task<PanditScheduleDetails> GetAsync(Guid userId, Guid panditId, CancellationToken cancellationToken = default);
    Task<PanditScheduleDetails> SetHoursAsync(AuditActor pandit, Guid panditId, IReadOnlyCollection<WorkingPeriod> periods, string? ifMatch, CancellationToken cancellationToken = default);
    Task<PanditScheduleDetails> AddEntryAsync(AuditActor pandit, Guid panditId, CalendarEntryInput entry, string? ifMatch, CancellationToken cancellationToken = default);
    Task<PanditScheduleDetails> CancelEntryAsync(AuditActor pandit, Guid panditId, Guid entryId, string? ifMatch, CancellationToken cancellationToken = default);
}

/// <summary>The tables of the schedules. Locks and stages work inside the transaction of <see cref="IPanditTransactions"/>.</summary>
internal interface IPanditScheduleStore
{
    /// <summary>
    /// Locks the row of the Pandit, which is the lock for everything about the time of a Pandit: a schedule may not exist yet. False for an unknown
    /// Pandit and one of the old catalogue.
    /// </summary>
    Task<bool> LockAsync(Guid panditId, CancellationToken cancellationToken);
    /// <param name="panditId">The Pandit. It must be locked before a decision.</param>
    /// <param name="entriesFrom">Leaves out exceptions that ended before this day.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<PanditScheduleDetails> GetAsync(Guid panditId, DateOnly entriesFrom, CancellationToken cancellationToken);
    /// <summary>Everything that differs between the two, and the change itself. The version increases by one.</summary>
    Task StageAsync(PanditScheduleDetails before, PanditScheduleDetails after, CancellationToken cancellationToken);
    Task<IReadOnlyList<ScheduleChange>> ListChangesAsync(Guid panditId, CancellationToken cancellationToken);
    Task<ScheduleChange?> FindChangeAsync(Guid panditId, long version, CancellationToken cancellationToken);
    /// <summary>The values before and after in the audit record that was saved together with this change. Null if there is none.</summary>
    Task<(IReadOnlyDictionary<string, string?> Before, IReadOnlyDictionary<string, string?> After)?> FindRecordedAsync(Guid panditId, ScheduleChange change, CancellationToken cancellationToken);
    /// <summary>Whether the Pandit has made at least so many changes since then. Those of administrators do not count.</summary>
    Task<bool> HasOwnChangesAsync(Guid panditId, int count, DateTimeOffset since, CancellationToken cancellationToken);
    /// <summary>Who performs the Pooja and comes to the PIN code, whatever else stands in the way.</summary>
    Task<IReadOnlyList<Guid>> ListCandidatesAsync(Guid poojaId, string postalCode, CancellationToken cancellationToken);
    /// <summary>What these Pandits perform and where they come to. Those without either may be missing.</summary>
    Task<IReadOnlyDictionary<Guid, (IReadOnlySet<Guid> PoojaIds, IReadOnlySet<string> PostalCodes)>> ListServicesAsync(IReadOnlyCollection<Guid> panditIds, CancellationToken cancellationToken);
    /// <summary>For the calculation of times: settings, hours and the exceptions that touch these days, but neither area nor Poojas. A Pandit without a schedule is missing.</summary>
    Task<IReadOnlyDictionary<Guid, PanditSchedule>> ListAsync(IReadOnlyCollection<Guid> panditIds, DateOnly entriesFrom, DateOnly entriesUntil, CancellationToken cancellationToken);
}

/// <summary>
/// The time that ceremonies occupy, for the rule that no change of a schedule may leave one outside the working time, and for the calculation of free
/// times. It reads the stored bookings: those that wait for an answer, the confirmed ones, and in addition the new time of an open move.
/// </summary>
internal interface IPanditReservedTimes
{
    /// <summary>
    /// Ceremonies of these Pandits that end after the moment. For a change it is called inside its transaction, after the
    /// lock of the Pandit, and for the calculation inside its snapshot, so it must read through the database context of its scope.
    /// </summary>
    Task<ILookup<Guid, ReservedTime>> ListAsync(IReadOnlyCollection<Guid> panditIds, DateTimeOffset endingAfter, CancellationToken cancellationToken);
}
