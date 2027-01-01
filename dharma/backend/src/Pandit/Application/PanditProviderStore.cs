using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Pandit.Application;

/// <summary>
/// The tables of Pandit providers. Locks and stages work inside the transaction of <see cref="IPanditTransactions"/>; everything staged is saved with
/// it. The lock order is organisation, provider, memberships, accounts, Pandit. Pandits of the old catalogue have no provider and are never returned.
/// </summary>
internal interface IPanditStore
{
    /// <summary>The organisation of a Pandit never changes, so it is read without a lock.</summary>
    Task<Guid?> FindOrganizationAsync(Guid panditId, CancellationToken cancellationToken);
    Task<(PanditProvider Provider, long Version)?> LockProviderAsync(Guid organizationId, CancellationToken cancellationToken);
    /// <summary>Exclusively, so that two Pandits never get the same account at the same time and one administrator's creations wait for each other.</summary>
    Task LockAccountExclusivelyAsync(Guid userId, CancellationToken cancellationToken);
    /// <param name="provider">Its provider, locked before.</param>
    /// <param name="providerVersion">Its version.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<PanditDetails?> LockPanditAsync(PanditProvider provider, long providerVersion, CancellationToken cancellationToken);

    /// <summary>The creation with this key. Lock the administrator's account exclusively before a decision on it.</summary>
    Task<PanditCreation?> FindCreationAsync(string requestKey, CancellationToken cancellationToken);
    /// <summary>The key is unique, also without the lock.</summary>
    void StageCreation(PanditCreation creation, Guid createdByUserId, DateTimeOffset now);

    void StageNew(PanditDetails pandit, Guid createdByUserId, DateTimeOffset now);
    /// <summary>Only the profile. The version increases by one.</summary>
    PanditDetails StageProfile(PanditDetails pandit, PanditProfile profile, DateTimeOffset now);
    /// <summary>Only the status of the provider. The version increases by one.</summary>
    PanditDetails StageProvider(PanditDetails pandit, PanditProvider provider, DateTimeOffset now);
    /// <summary>Only the present state of the verification. The version increases by one.</summary>
    PanditDetails StageVerification(PanditDetails pandit, PanditVerification verification, DateTimeOffset now);
    void StageStep(Guid panditId, VerificationStep step);

    Task<PanditDetails?> GetAsync(Guid panditId, CancellationToken cancellationToken);
    Task<(IReadOnlyList<PanditDetails> Items, int TotalCount)> SearchAsync(PanditSearch query, CancellationToken cancellationToken);
    /// <summary>The Pandits of those organisations that are Pandit providers, by name.</summary>
    Task<IReadOnlyList<PanditDetails>> ListByOrganizationsAsync(IReadOnlyCollection<Guid> organizationIds, CancellationToken cancellationToken);
    /// <summary>Those that have a provider, by name.</summary>
    Task<IReadOnlyList<PanditDetails>> ListAsync(IReadOnlyCollection<Guid> panditIds, CancellationToken cancellationToken);
    Task<IReadOnlyList<VerificationStep>> ListStepsAsync(Guid panditId, CancellationToken cancellationToken);
}

/// <summary>What is audited about a command.</summary>
internal sealed record PanditCommand(AuditActor Actor, string Action, string TargetType, Guid TargetId)
{
    public const string Pandit = "pandit";
    public const string Member = "partner_membership";
    public const string Pooja = "pooja";
    public const string PoojaCategory = "pooja_category";

    /// <summary>Of the codes for a lock that could not be had and for an unconfirmed commit.</summary>
    public string Prefix { get; init; } = "pandit";
    /// <summary>The answer (409) if a unique value is taken already. Without it, that is an unexpected error.</summary>
    public string? DuplicateCode { get; init; }
}

/// <summary>What one command works with, inside its transaction.</summary>
internal sealed record PanditUnit(PanditCommand Command, IPanditStore Store, IPartnerMembers Members, IAdminAuditTrail Audit, TimeProvider Clock, IPoojaStore Poojas, IPoojaCatalogue Catalogue, IRetailProductReferences Products,
    IPanditScheduleStore Schedules, IPanditReservedTimes Reserved)
{
    /// <summary>In microseconds, as MySQL stores it. Read it after the locks, because a command may have waited.</summary>
    public DateTimeOffset Now => EntityVersion.Truncate(Clock.GetUtcNow());

    /// <summary>Records the success. It is committed or rolled back together with the change.</summary>
    public void Record(Guid panditId, DateTimeOffset now, IReadOnlyDictionary<string, string?>? before, IReadOnlyDictionary<string, string?> after) =>
        Record(now, before, new Dictionary<string, string?>(after, StringComparer.Ordinal) { ["panditId"] = panditId.ToString() });

    /// <inheritdoc cref="Record(Guid, DateTimeOffset, IReadOnlyDictionary{string, string?}?, IReadOnlyDictionary{string, string?})"/>
    public void Record(DateTimeOffset now, IReadOnlyDictionary<string, string?>? before, IReadOnlyDictionary<string, string?> after) =>
        Audit.Stage(AdminAuditEntry.Create(Command.Actor, Command.Action, Command.TargetType, Command.TargetId.ToString(), AdminAuditOutcome.Succeeded, now, before: before, after: after));

    /// <summary>The administrator's account, locked. It is stored with decisions, so it must exist.</summary>
    public async Task RequireActiveAdministratorAsync(CancellationToken cancellationToken)
    {
        if (await Members.LockAccountAsync(Command.Actor.UserId, cancellationToken) is not true) throw new PanditException("actor_inactive", 403, "This account is not active.");
    }
}

/// <summary>
/// Runs a command in one <c>READ COMMITTED</c> transaction with its own database context, together with its audit record. It is not repeated by
/// itself. Refusals and failures are recorded separately, after the rollback.
/// </summary>
internal interface IPanditTransactions
{
    /// <exception cref="PanditException">
    /// Every refusal: also those of the domain, an outdated version (412), a lock that could not be had in time (409 <c>pandit_busy</c>) and an
    /// unconfirmed commit (503 <c>pandit_outcome_unknown</c>), both with the prefix of the command.
    /// </exception>
    Task<T> RunAsync<T>(PanditCommand command, Func<PanditUnit, CancellationToken, Task<T>> work, CancellationToken cancellationToken);
}
