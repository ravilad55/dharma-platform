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
/// <param name="Summary">The new hours, the entry or the settings, in a short form.</param>
/// <param name="AtUtc">When.</param>
public sealed record ScheduleChange(long Version, ScheduleAction Action, ScheduleActorKind ActorKind, Guid ActorUserId, string Summary, DateTimeOffset AtUtc);

/// <param name="PanditId">The Pandit.</param>
/// <param name="Schedule">Hours, settings and the exceptions that end today or later.</param>
/// <param name="Version">1 until something is entered.</param>
/// <param name="LastChange">Null until then.</param>
public sealed record PanditScheduleDetails(Guid PanditId, PanditSchedule Schedule, long Version, ScheduleChange? LastChange)
{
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
    /// <summary>The newest first.</summary>
    Task<IReadOnlyList<ScheduleChange>> ListChangesAsync(Guid panditId, CancellationToken cancellationToken = default);
}

/// <summary>
/// The own schedule of a Pandit (decision N7). The membership is read on every call, and again under a lock for a change. Without an active one the
/// Pandit does not exist for the caller, also for an administrator. There is deliberately no method for time zone and travel pause.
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
}

/// <summary>
/// The time that ceremonies occupy, for the rule that no change of a schedule may leave one outside the working time. Bookings do not exist before
/// phase 5; until then the answer is always empty (<c>NoPanditReservedTimes</c>). Phase 5 must replace it together with its first booking, and an
/// architecture test insists on that.
/// </summary>
internal interface IPanditReservedTimes
{
    /// <summary>Ceremonies that end after the moment, without the pause for travel. Called inside the transaction, after the lock of the Pandit.</summary>
    Task<IReadOnlyList<TimeSpanUtc>> ListAsync(Guid panditId, DateTimeOffset endingAfter, CancellationToken cancellationToken);
}
