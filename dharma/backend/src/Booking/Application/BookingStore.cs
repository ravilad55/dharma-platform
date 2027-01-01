using Dharma.Booking.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Booking.Application;

/// <summary>The time was taken by somebody else between the choice and the lock. The command is repeated from the beginning.</summary>
internal sealed class TimeTakenException() : Exception("Another transaction was faster.");

internal sealed record BookingKey(Guid BookingId, string Fingerprint);

/// <param name="Ceremonies">In the 30 days around the ceremony (B11).</param>
/// <param name="LastAskedAtUtc">Null if never.</param>
internal sealed record PanditLoad(int Ceremonies, DateTimeOffset? LastAskedAtUtc);

/// <summary>A booking as it is read, with the copies of what was agreed and its history. Contact data is not part of it.</summary>
internal sealed record BookingRecord(PoojaBooking Booking, string TimeZoneId, long BasePriceMinor, IReadOnlyList<BookingChargeView> Charges, IReadOnlyList<CeremonySamagri> Samagri, IReadOnlyList<BookingStep> History);

/// <param name="MoveDeadlineUtc">Of a move that is waiting.</param>
internal sealed record BookingLine(Guid Id, Guid CustomerUserId, string PoojaName, BookingState State, DateTimeOffset StartsAtUtc, DateTimeOffset EndsAtUtc, string TimeZoneId, DateTimeOffset DeadlineUtc, string PostalCode, string City, int RequiredPandits,
    long PriceMinor, DateTimeOffset? MoveDeadlineUtc);

/// <param name="Line">The booking.</param>
/// <param name="State">Of this Pandit.</param>
/// <param name="IsLead">Whether this Pandit leads.</param>
/// <param name="OwesMoveAnswer">Whether a move waits for exactly this Pandit.</param>
internal sealed record PanditBookingLine(BookingLine Line, AssignmentState State, bool IsLead, bool OwesMoveAnswer);

internal sealed record BookedService(Guid BookingId, Guid PanditId, Guid PoojaId, string PostalCode);

/// <summary>The tables of the bookings. Locks and stages work inside the transaction of <see cref="IBookingTransactions"/>.</summary>
internal interface IBookingStore
{
    /// <summary>Exclusively, so that the requests of one customer wait for each other. False if the account is not active.</summary>
    Task<bool> LockCustomerAsync(Guid userId, CancellationToken cancellationToken);
    Task<PoojaBooking?> LockAsync(Guid bookingId, CancellationToken cancellationToken);
    Task<PoojaBooking?> GetAsync(Guid bookingId, CancellationToken cancellationToken);
    Task<BookingKey?> FindRequestAsync(Guid customerUserId, string key, CancellationToken cancellationToken);
    Task<BookingKey?> FindMoveAsync(Guid bookingId, string key, CancellationToken cancellationToken);
    /// <summary>Waiting: requested, and the deadline has not passed. Future: these, and confirmed ones that have not started.</summary>
    Task<(int Waiting, int Future)> CountOpenAsync(Guid customerUserId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<Guid, PanditLoad>> ListLoadsAsync(IReadOnlyCollection<Guid> panditIds, DateTimeOffset from, DateTimeOffset until, CancellationToken cancellationToken);
    Task<IReadOnlyList<Guid>> ListOverdueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken);

    /// <summary>All parts belong to one version, also without a lock.</summary>
    Task<BookingRecord?> ReadAsync(Guid bookingId, CancellationToken cancellationToken);
    /// <summary>Ask only after it is decided that the caller may read it. Null if it was deleted.</summary>
    Task<BookingContact?> FindContactAsync(Guid bookingId, CancellationToken cancellationToken);
    /// <summary>The latest start first.</summary>
    Task<(IReadOnlyList<BookingLine> Items, int TotalCount)> ListOfCustomerAsync(Guid customerUserId, DateTimeOffset now, BookingPaging paging, CancellationToken cancellationToken);
    Task<(IReadOnlyList<PanditBookingLine> Items, int TotalCount)> ListOfPanditAsync(Guid panditId, PanditBookingFilter filter, DateTimeOffset now, BookingPaging paging, CancellationToken cancellationToken);
    /// <param name="search">What is looked for.</param>
    /// <param name="only">For what the tables of the bookings do not know. Null: no restriction.</param>
    /// <param name="now">The time.</param>
    /// <param name="paging">The page.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<(IReadOnlyList<BookingLine> Items, int TotalCount)> SearchAsync(BookingSearch search, IReadOnlyCollection<Guid>? only, DateTimeOffset now, BookingPaging paging, CancellationToken cancellationToken);
    /// <summary>Of all confirmed bookings that are not over. At most 90 days lie ahead.</summary>
    Task<IReadOnlyList<BookedService>> ListFutureServicesAsync(DateTimeOffset now, CancellationToken cancellationToken);

    void StageNew(PoojaBooking booking, IReadOnlyList<CeremonyCharge> charges, CeremonyOffer offer, string timeZoneId, BookingContact contact, BookingKey key, string requestKey);
    /// <summary>Everything that differs, the held quarters, one row of the history and one event.</summary>
    /// <param name="before">As it was locked.</param>
    /// <param name="after">One step later.</param>
    /// <param name="moveKey">Only for a new move.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    Task StageStepAsync(PoojaBooking before, PoojaBooking after, (string Key, string Fingerprint)? moveKey, CancellationToken cancellationToken);
}

internal sealed record BookingUnit(IBookingStore Store, ICeremonyPlanner Planner, IPartnerMembers Members, IAdminAuditTrail Audit, TimeProvider Clock)
{
    /// <summary>In microseconds, as MySQL stores it. Read it after the locks, because a command may have waited.</summary>
    public DateTimeOffset Now => EntityVersion.Truncate(Clock.GetUtcNow());
}

/// <summary>
/// Runs a command in a scope and a <c>READ COMMITTED</c> transaction of its own. After a lost race it repeats the whole command, at most three times;
/// nothing of the earlier attempts is saved.
/// </summary>
internal interface IBookingTransactions
{
    Task<T> RunAsync<T>(Func<BookingUnit, CancellationToken, Task<T>> work, CancellationToken cancellationToken);
    /// <summary>For a step that was refused or failed: in a transaction of its own. If it cannot be written, that is logged, and the caller still gets the original answer.</summary>
    Task RecordAsync(AdminAuditEntry refusal);
}
