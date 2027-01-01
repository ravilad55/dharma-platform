namespace Dharma.SharedKernel.Abstractions;

/// <summary>An additional charge that a customer can choose.</summary>
public sealed record CeremonyCharge(Guid Id, string Name, long AmountMinor);

/// <param name="Name">What is needed.</param>
/// <param name="Description">How to prepare it.</param>
/// <param name="Quantity">Optional.</param>
/// <param name="Unit">Only with a quantity.</param>
/// <param name="IsMandatory">Otherwise it is optional.</param>
/// <param name="SuppliedBy"><c>customer</c>, <c>dharma</c> or <c>pandit</c>.</param>
public sealed record CeremonySamagri(string Name, string? Description, decimal? Quantity, string? Unit, bool IsMandatory, string SuppliedBy);

/// <summary>What customers can book now: the released revision of a published Pooja. It never changes, so a booking copies it.</summary>
public sealed record CeremonyOffer(Guid PoojaId, Guid RevisionId, string Name, int DurationMinutes, int RequiredPandits, long BasePriceMinor, IReadOnlyList<CeremonyCharge> Charges, IReadOnlyList<CeremonySamagri> Samagri);

/// <summary>For administrators.</summary>
/// <param name="DisplayName">The public name.</param>
/// <param name="PoojaIds">What the Pandit performs today.</param>
/// <param name="PostalCodes">Where the Pandit comes to today.</param>
public sealed record CeremonyPandit(string DisplayName, IReadOnlySet<Guid> PoojaIds, IReadOnlySet<string> PostalCodes);

/// <param name="PoojaId">The Pooja.</param>
/// <param name="PostalCode">Of the place.</param>
/// <param name="StartsAtUtc">The start.</param>
/// <param name="DurationMinutes">In steps of 15.</param>
/// <param name="BookingId">The booking that it is for. What this one holds already does not stand in its way.</param>
public sealed record CeremonyNeed(Guid PoojaId, string PostalCode, DateTimeOffset StartsAtUtc, int DurationMinutes, Guid? BookingId)
{
    /// <summary>False for a booking that moves with its own Pandits: taking away a PIN code or a Pooja never touches what was confirmed.</summary>
    public bool ChecksServices { get; init; } = true;
}

/// <summary>
/// What the bookings need to know about Pandits and Poojas. The Pandit module answers by its own rules. Locks and reads belong to the transaction of
/// the caller, which must be <c>READ COMMITTED</c>, so that a read after a lock sees what the others committed.
/// <para>The lock order is membership, account, booking, Pooja, Pandits. All Pandits are locked with one call.</para>
/// </summary>
public interface ICeremonyPlanner
{
    /// <summary>The IANA name for dates at the place of the ceremony.</summary>
    string TimeZoneId { get; }
    /// <summary>Whether ceremonies begin at this moment, and whether it is neither too near nor too far away.</summary>
    bool IsStart(DateTimeOffset startsAt, DateTimeOffset now);
    /// <summary>Shared. Until the commit nobody can withdraw the Pooja.</summary>
    Task LockPoojaAsync(Guid poojaId, CancellationToken cancellationToken);
    /// <summary>Null if customers cannot see the Pooja now.</summary>
    Task<CeremonyOffer?> FindOfferAsync(Guid poojaId, CancellationToken cancellationToken);
    /// <summary>Null for an unknown Pandit.</summary>
    Task<Guid?> FindOrganizationAsync(Guid panditId, CancellationToken cancellationToken);
    /// <summary>Who performs the Pooja and comes to the place, whatever else stands in the way.</summary>
    Task<IReadOnlyList<Guid>> ListCandidatesAsync(CeremonyNeed need, CancellationToken cancellationToken);
    /// <summary>Without a lock, for reading only. Unknown ones are missing.</summary>
    Task<IReadOnlyDictionary<Guid, CeremonyPandit>> DescribeAsync(IReadOnlyCollection<Guid> panditIds, CancellationToken cancellationToken);
    /// <summary>In ascending order of the id. The same lock as for every change of schedule, verification, provider and member.</summary>
    Task LockPanditsAsync(IReadOnlyCollection<Guid> panditIds, CancellationToken cancellationToken);
    /// <summary>Those who can do it: ready, at work during the whole ceremony, and with a sufficient pause before and after every other one.</summary>
    /// <param name="need">The ceremony.</param>
    /// <param name="pauses">The Pandits, each with the pause that is agreed already, or null for the one of the schedule.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The pause in minutes for each of them.</returns>
    Task<IReadOnlyDictionary<Guid, int>> ListFreeAsync(CeremonyNeed need, IReadOnlyDictionary<Guid, int?> pauses, CancellationToken cancellationToken);
}
