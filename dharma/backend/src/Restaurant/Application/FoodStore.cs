using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Restaurant.Application;

/// <summary>
/// The food tables. Locks and stages work inside the transaction of <see cref="IFoodTransactions"/>; everything staged is saved with it. The lock
/// order is that of <see cref="IPartnerMembers"/>.
/// </summary>
internal interface IFoodStore
{
    /// <summary>The business of an outlet always comes from here and never from a request.</summary>
    Task<Guid?> FindBusinessOfOutletAsync(Guid outletId, CancellationToken cancellationToken);
    Task<FoodBusinessDetails?> LockBusinessAsync(Guid businessId, bool forChange, CancellationToken cancellationToken);
    Task<int> CountOutletsNotArchivedAsync(Guid businessId, CancellationToken cancellationToken);
    /// <param name="outletId">The outlet.</param>
    /// <param name="business">Its business, locked before.</param>
    /// <param name="now">Closures that ended before are left out.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<FoodOutletDetails?> LockOutletAsync(Guid outletId, FoodBusiness business, DateTimeOffset now, CancellationToken cancellationToken);
    /// <summary>Those of the outlets that belong to the business and are not archived (shared locks).</summary>
    Task<IReadOnlyCollection<Guid>> LockOutletsForAssignmentAsync(Guid businessId, IReadOnlyCollection<Guid> outletIds, CancellationToken cancellationToken);
    Task<IReadOnlyList<Guid>> GetAssignedOutletsAsync(Guid membershipId, CancellationToken cancellationToken);
    Task<(FoodClosure Closure, bool IsCancelled)?> FindClosureAsync(Guid outletId, Guid closureId, CancellationToken cancellationToken);

    void StageNewBusiness(FoodBusinessDetails business, DateTimeOffset now);
    void StageBusiness(FoodBusinessDetails business, DateTimeOffset now);
    void StageNewOutlet(FoodOutletDetails outlet, DateTimeOffset now);
    /// <summary>Everything except hours, closures, the delivery area and the pause.</summary>
    void StageOutlet(FoodOutletDetails outlet, DateTimeOffset now);
    /// <summary>Only the pause columns and their version.</summary>
    void StagePause(Guid outletId, FoodPauseDetails pause, DateTimeOffset now);
    /// <summary>Replaces the whole week.</summary>
    Task StageHoursAsync(Guid outletId, OpeningHours hours, CancellationToken cancellationToken);
    /// <summary>Replaces the whole area. PIN codes that stay keep the time and the member that added them.</summary>
    Task StageDeliveryAreaAsync(Guid outletId, DeliveryArea area, Guid addedByUserId, DateTimeOffset now, CancellationToken cancellationToken);
    void StageNewClosure(Guid outletId, FoodClosure closure, DateTimeOffset now);
    Task StageClosureCancellationAsync(Guid closureId, DateTimeOffset now, CancellationToken cancellationToken);
    /// <summary>Replaces the assignments of a member.</summary>
    Task StageAssignmentsAsync(Guid membershipId, Guid businessId, IReadOnlyCollection<Guid> outletIds, DateTimeOffset now, CancellationToken cancellationToken);

    Task<FoodBusinessDetails?> GetBusinessAsync(Guid businessId, CancellationToken cancellationToken);
    Task<FoodOutletDetails?> GetOutletAsync(Guid outletId, DateTimeOffset now, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> GetAssignmentsAsync(Guid businessId, CancellationToken cancellationToken);
    /// <summary>Neither rejected nor archived.</summary>
    Task<IReadOnlyList<FoodBusiness>> ListOpenBusinessesAsync(CancellationToken cancellationToken);
    /// <summary>One page, oldest application first, and the number of all matches.</summary>
    Task<(IReadOnlyList<(FoodBusinessDetails Details, DateTimeOffset CreatedAtUtc)> Items, int TotalCount)> ListBusinessesAsync(FoodBusinessQuery query, CancellationToken cancellationToken);
    /// <summary>Those that exist, in any order.</summary>
    Task<IReadOnlyList<FoodBusinessDetails>> GetBusinessesAsync(IReadOnlyCollection<Guid> businessIds, CancellationToken cancellationToken);
    /// <param name="businessId">Only outlets of this business.</param>
    /// <param name="only">Null for all of them. Otherwise only these.</param>
    /// <param name="includeArchived">For administrators.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<IReadOnlyList<FoodOutletSummary>> ListOutletsAsync(Guid businessId, IReadOnlyCollection<Guid>? only, bool includeArchived, CancellationToken cancellationToken);
}

/// <summary>What is audited about a command.</summary>
internal sealed record FoodCommand(AuditActor Actor, string Action, string TargetType, Guid TargetId)
{
    public const string Business = "food_business";
    public const string Outlet = "food_outlet";
    public const string Member = "partner_membership";
    /// <summary>Its id is the outlet's.</summary>
    public const string Menu = "food_menu";
    public const string MenuCategory = "food_menu_category";
    public const string MenuItem = "food_menu_item";
    public const string Order = "food_order";
}

/// <summary>What one command works with, inside its transaction.</summary>
internal sealed record FoodUnit(FoodCommand Command, IFoodStore Store, IFoodMenuStore Menus, IPartnerMembers Members, IFoodPartnerOrderStore Received, IAdminAuditTrail Audit, TimeProvider Clock)
{
    /// <summary>In microseconds, as MySQL stores it. Read it after the locks, because a command may have waited.</summary>
    public DateTimeOffset Now => EntityVersion.Truncate(Clock.GetUtcNow());

    /// <summary>Records the success. It is committed or rolled back together with the change.</summary>
    public void Record(Guid businessId, DateTimeOffset now, IReadOnlyDictionary<string, string?>? before, IReadOnlyDictionary<string, string?> after) =>
        Audit.Stage(AdminAuditEntry.Create(Command.Actor, Command.Action, Command.TargetType, Command.TargetId.ToString(), AdminAuditOutcome.Succeeded, now,
            before: before, after: new Dictionary<string, string?>(after, StringComparer.Ordinal) { ["businessId"] = businessId.ToString() }));

    /// <summary>The administrator's account, locked before any outlet. It is recorded with decisions, so it must exist.</summary>
    public Task RequireActiveAdministratorAsync(CancellationToken cancellationToken) => RequireActiveActorAsync(cancellationToken);

    /// <summary>The account of whoever sent the command, also of a partner.</summary>
    public async Task RequireActiveActorAsync(CancellationToken cancellationToken)
    {
        if (await Members.LockAccountAsync(Command.Actor.UserId, cancellationToken) is not true)
            throw new FoodException("actor_inactive", 403, "This account is not active.");
    }
}

/// <summary>
/// Runs a command in one <c>READ COMMITTED</c> transaction with its own database context, together with its audit record. It is not repeated by
/// itself: after a lost race the caller loads the current state and decides again. Refusals and failures are recorded separately, after the rollback.
/// </summary>
internal interface IFoodTransactions
{
    /// <exception cref="FoodException">
    /// Every refusal: also those of the domain (403 or 409), an outdated version (412), a lock that could not be had in time (409 <c>food_busy</c>)
    /// and an unconfirmed commit (503 <c>food_outcome_unknown</c>).
    /// </exception>
    Task<T> RunAsync<T>(FoodCommand command, Func<FoodUnit, CancellationToken, Task<T>> work, CancellationToken cancellationToken);
}
