using System.Globalization;
using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Restaurant.Application;

/// <summary>
/// Outlets. Methods with an administrator need the administrator policy of the API. Methods with a <see cref="FoodCaller"/> are also for members;
/// what a member reaches and may do is decided here, with the memberships as they are at that moment.
/// </summary>
public interface IFoodOutletService
{
    Task<FoodOutletDetails> CreateAsync(AuditActor administrator, Guid businessId, OutletKind kind, FoodOutletProfile profile, string timeZoneId, CancellationToken cancellationToken = default);
    /// <summary>For administrators, and for owners in their own business.</summary>
    Task<FoodOutletDetails> CreateAsync(FoodCaller caller, Guid businessId, OutletKind kind, FoodOutletProfile profile, string timeZoneId, CancellationToken cancellationToken = default);
    /// <summary>With another time zone, the weekly hours keep their clock times and the closures their instants.</summary>
    Task<FoodOutletDetails> UpdateAsync(AuditActor administrator, Guid outletId, FoodOutletProfile profile, string timeZoneId, string? ifMatch, CancellationToken cancellationToken = default);
    Task<FoodOutletDetails> SetServicesAsync(AuditActor administrator, Guid outletId, bool dineIn, bool takeaway, bool delivery, string? ifMatch, CancellationToken cancellationToken = default);
    Task<FoodOutletDetails> SetServicesAsync(FoodCaller caller, Guid outletId, bool dineIn, bool takeaway, bool delivery, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>What a member may change of the profile. Name, address and time zone belong to administrators, who compare them with the licence.</summary>
    Task<FoodOutletDetails> UpdateContactAsync(FoodCaller caller, Guid outletId, string contactPhone, string? description, string? ifMatch, CancellationToken cancellationToken = default);
    Task<FoodOutletDetails> ActivateAsync(AuditActor administrator, Guid outletId, string? ifMatch, CancellationToken cancellationToken = default);
    Task<FoodOutletDetails> DeactivateAsync(AuditActor administrator, Guid outletId, string? ifMatch, CancellationToken cancellationToken = default);
    Task<FoodOutletDetails> ArchiveAsync(AuditActor administrator, Guid outletId, ArchiveReason reason, string? note, string? ifMatch, CancellationToken cancellationToken = default);
    Task<FoodOutletDetails> SubmitLicenceAsync(AuditActor administrator, Guid outletId, string number, DateOnly expiresOn, string? ifMatch, CancellationToken cancellationToken = default);
    Task<FoodOutletDetails> AcceptLicenceAsync(AuditActor administrator, Guid outletId, string? ifMatch, CancellationToken cancellationToken = default);
    Task<FoodOutletDetails> RefuseLicenceAsync(AuditActor administrator, Guid outletId, LicenceRefusalReason reason, string? ifMatch, CancellationToken cancellationToken = default);

    /// <summary>Always the whole week.</summary>
    Task<FoodOutletDetails> SetHoursAsync(FoodCaller caller, Guid outletId, IReadOnlyCollection<OpeningPeriod> periods, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>Closures may overlap; the outlet is closed while at least one applies.</summary>
    Task<FoodOutletDetails> AddClosureAsync(FoodCaller caller, Guid outletId, DateTimeOffset from, DateTimeOffset until, string? reason, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>The closure is kept as cancelled.</summary>
    Task<FoodOutletDetails> CancelClosureAsync(FoodCaller caller, Guid outletId, Guid closureId, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>Always the whole list, for owners and assigned managers. There is no way for an administrator: they only see it (decision 1b of phase 3).</summary>
    Task<FoodOutletDetails> SetDeliveryAreaAsync(AuditActor member, Guid outletId, IReadOnlyCollection<string?> postalCodes, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>All three together, in paise. For owners and assigned managers, like the delivery area.</summary>
    Task<FoodOutletDetails> SetOrderTermsAsync(AuditActor member, Guid outletId, long minimumOrderMinor, long deliveryFeeMinor, string? collectionInstructions, string? ifMatch,
        CancellationToken cancellationToken = default);
    /// <summary>Whether customers may pay in cash, and up to which total in paise (null: any). For owners and assigned managers, like the order terms.</summary>
    Task<FoodOutletDetails> SetCashTermsAsync(AuditActor member, Guid outletId, bool isEnabled, long? maximumMinor, string? ifMatch, CancellationToken cancellationToken = default);
    /// <param name="caller">Administrator or member.</param>
    /// <param name="outletId">The outlet.</param>
    /// <param name="until">Null: until somebody resumes.</param>
    /// <param name="ifMatch">The ETag of the pause, not of the outlet.</param>
    /// <param name="cancellationToken">Cancels until the commit starts.</param>
    Task<FoodPauseDetails> PauseAsync(FoodCaller caller, Guid outletId, DateTimeOffset? until, string? ifMatch, CancellationToken cancellationToken = default);
    Task<FoodPauseDetails> ResumeAsync(FoodCaller caller, Guid outletId, string? ifMatch, CancellationToken cancellationToken = default);

    /// <summary>Null if it does not exist or the caller cannot reach it: an API answers both alike.</summary>
    Task<FoodOutletDetails?> GetAsync(FoodCaller caller, Guid outletId, CancellationToken cancellationToken = default);
}

internal sealed class FoodOutletService(IFoodTransactions transactions, IFoodStore reads, IPartnerMembers members, TimeProvider clock) : IFoodOutletService
{
    public const int ClosureReasonMaxLength = 200;

    public Task<FoodOutletDetails> CreateAsync(AuditActor administrator, Guid businessId, OutletKind kind, FoodOutletProfile profile, string timeZoneId, CancellationToken cancellationToken = default) =>
        CreateAsync(new FoodCaller(administrator, IsAdministrator: true), businessId, kind, profile, timeZoneId, cancellationToken);

    public Task<FoodOutletDetails> CreateAsync(FoodCaller caller, Guid businessId, OutletKind kind, FoodOutletProfile profile, string timeZoneId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var input = FoodInput.Clean(profile);
        if (!Enum.IsDefined(kind)) throw new FoodException("food_request_invalid", 400, "Unknown outlet kind.", audited: false);
        var zone = Zone(timeZoneId);
        var id = Guid.NewGuid();
        return transactions.RunAsync(new FoodCommand(caller.Actor, "food.outlet.create", FoodCommand.Outlet, id), async (unit, ct) =>
        {
            var business = (await unit.Store.LockBusinessAsync(businessId, forChange: false, ct) ?? throw FoodBusinessService.NotFound()).Business;
            // Before anything about the business is said: for somebody outside it does not exist.
            if (!caller.IsAdministrator) await RequireOwnerAsync(unit, caller, business, ct);
            if (business.Archived is not null) throw new FoodRuleException(FoodBusiness.AlreadyArchived, "An archived business gets no new outlets.");
            if (business.Status is not (BusinessStatus.PendingApproval or BusinessStatus.Approved))
                throw new FoodRuleException(FoodBusiness.InvalidTransition, $"A business that is {business.Status} gets no new outlets.");
            await unit.RequireActiveActorAsync(ct);
            var now = unit.Now;
            var created = new FoodOutletDetails(id, businessId, kind, input,
                new OutletOperatingState(business.Status, OutletStatus.Draft, zone, OutletLicence.None, null, null, [], null), [], DeliveryArea.None, new FoodPauseDetails(null, null, 1), 1);
            unit.Store.StageNewOutlet(created, now);
            unit.Record(businessId, now, null, Values(created));
            return created;
        }, cancellationToken);
    }

    public Task<FoodOutletDetails> UpdateAsync(AuditActor administrator, Guid outletId, FoodOutletProfile profile, string timeZoneId, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var input = FoodInput.Clean(profile);
        var zone = Zone(timeZoneId);
        return ChangeAsync(administrator, outletId, "food.outlet.update", ifMatch, (outlet, _) => outlet with
        {
            Profile = input,
            Operation = outlet.Operation with { TimeZone = zone, Hours = outlet.Operation.Hours is { } hours ? OpeningHours.Create(zone.Id, hours.Periods) : null }
        }, cancellationToken);
    }

    public Task<FoodOutletDetails> SetServicesAsync(AuditActor administrator, Guid outletId, bool dineIn, bool takeaway, bool delivery, string? ifMatch, CancellationToken cancellationToken = default) =>
        SetServicesAsync(new FoodCaller(administrator, IsAdministrator: true), outletId, dineIn, takeaway, delivery, ifMatch, cancellationToken);

    public Task<FoodOutletDetails> SetServicesAsync(FoodCaller caller, Guid outletId, bool dineIn, bool takeaway, bool delivery, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangeSettingsAsync(caller, outletId, "food.outlet.services", ifMatch, (_, outlet, _, _) =>
            Task.FromResult(outlet with { Operation = outlet.Operation with { Services = OutletServices.Create(outlet.Kind, dineIn, takeaway, delivery) } }), cancellationToken);

    public Task<FoodOutletDetails> UpdateContactAsync(FoodCaller caller, Guid outletId, string contactPhone, string? description, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var (phone, text) = (FoodInput.Phone(contactPhone), FoodInput.OptionalText(description, "description", 500));
        return ChangeSettingsAsync(caller, outletId, "food.outlet.update", ifMatch, (_, outlet, _, _) =>
            Task.FromResult(outlet with { Profile = outlet.Profile with { ContactPhone = phone, Description = text } }), cancellationToken);
    }

    public Task<FoodOutletDetails> ActivateAsync(AuditActor administrator, Guid outletId, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangeAsync(administrator, outletId, "food.outlet.activate", ifMatch, (outlet, now) =>
            outlet with { Operation = OutletLifecycle.Activate(outlet.Operation, By(administrator), now) }, cancellationToken);

    public Task<FoodOutletDetails> DeactivateAsync(AuditActor administrator, Guid outletId, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangeAsync(administrator, outletId, "food.outlet.deactivate", ifMatch, (outlet, _) =>
            outlet with { Operation = OutletLifecycle.Deactivate(outlet.Operation, By(administrator)) }, cancellationToken);

    public Task<FoodOutletDetails> ArchiveAsync(AuditActor administrator, Guid outletId, ArchiveReason reason, string? note, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangeSettingsAsync(new FoodCaller(administrator, IsAdministrator: true), outletId, "food.outlet.archive", ifMatch, async (unit, outlet, now, ct) =>
        {
            // Counted under the lock on the outlet: a new order needs it as well, so none can slip in between.
            var open = await unit.Received.CountNotOverAsync(outlet.BusinessId, outletId, ct);
            return outlet with { Operation = OutletLifecycle.Archive(outlet.Operation, By(administrator), reason, note, now, open) };
        }, cancellationToken);

    public Task<FoodOutletDetails> SubmitLicenceAsync(AuditActor administrator, Guid outletId, string number, DateOnly expiresOn, string? ifMatch, CancellationToken cancellationToken = default) =>
        LicenceAsync(administrator, outletId, "food.licence.submit", ifMatch, (outlet, now) => outlet.Licence.Submit(By(administrator), new FssaiLicence(number, expiresOn), now), cancellationToken);

    public Task<FoodOutletDetails> AcceptLicenceAsync(AuditActor administrator, Guid outletId, string? ifMatch, CancellationToken cancellationToken = default) =>
        LicenceAsync(administrator, outletId, "food.licence.accept", ifMatch, (outlet, now) => outlet.Licence.Accept(By(administrator), now, outlet.TimeZone), cancellationToken);

    public Task<FoodOutletDetails> RefuseLicenceAsync(AuditActor administrator, Guid outletId, LicenceRefusalReason reason, string? ifMatch, CancellationToken cancellationToken = default) =>
        LicenceAsync(administrator, outletId, "food.licence.refuse", ifMatch, (outlet, now) => outlet.Licence.Refuse(By(administrator), reason, now), cancellationToken);

    public Task<FoodOutletDetails> SetHoursAsync(FoodCaller caller, Guid outletId, IReadOnlyCollection<OpeningPeriod> periods, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangeSettingsAsync(caller, outletId, "food.outlet.hours", ifMatch, async (unit, outlet, _, ct) =>
        {
            var hours = OpeningHours.Create(outlet.Operation.TimeZone.Id, periods);
            // An outlet in operation always has hours, as at its activation.
            if (outlet.Operation.Outlet == OutletStatus.Active && hours.Periods.Count == 0)
                throw new FoodRuleException(OrderAcceptanceCodes.Of(OrderAcceptanceReason.OutletNotConfigured), "An active outlet needs opening hours. Use a closure or a pause to close it.");
            await unit.Store.StageHoursAsync(outletId, hours, ct);
            return outlet with { Operation = outlet.Operation with { Hours = hours } };
        }, cancellationToken);

    public Task<FoodOutletDetails> AddClosureAsync(FoodCaller caller, Guid outletId, DateTimeOffset from, DateTimeOffset until, string? reason, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var text = FoodInput.OptionalText(reason, "reason", ClosureReasonMaxLength);
        return ChangeSettingsAsync(caller, outletId, "food.outlet.closure_add", ifMatch, (unit, outlet, now, _) =>
        {
            var period = new TemporaryClosure(EntityVersion.Truncate(from), EntityVersion.Truncate(until));
            if (period.UntilUtc <= now) throw ClosureEnded();
            var closure = new FoodClosure(Guid.NewGuid(), period.FromUtc, period.UntilUtc, text);
            unit.Store.StageNewClosure(outletId, closure, now);
            return Task.FromResult(WithClosures(outlet, [.. outlet.Closures, closure]));
        }, cancellationToken);
    }

    public Task<FoodOutletDetails> CancelClosureAsync(FoodCaller caller, Guid outletId, Guid closureId, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangeSettingsAsync(caller, outletId, "food.outlet.closure_cancel", ifMatch, async (unit, outlet, now, ct) =>
        {
            var (closure, isCancelled) = await unit.Store.FindClosureAsync(outletId, closureId, ct) ?? throw new FoodException("closure_not_found", 404, "The closure was not found.", audited: false);
            if (isCancelled) throw new FoodException("closure_cancelled", 409, "The closure was cancelled already.");
            if (closure.EndsAtUtc <= now) throw ClosureEnded();
            await unit.Store.StageClosureCancellationAsync(closureId, now, ct);
            return WithClosures(outlet, [.. outlet.Closures.Where(other => other.Id != closureId)]);
        }, cancellationToken);

    public Task<FoodOutletDetails> SetDeliveryAreaAsync(AuditActor member, Guid outletId, IReadOnlyCollection<string?> postalCodes, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangeSettingsAsync(new FoodCaller(member, IsAdministrator: false), outletId, "food.outlet.delivery_area", ifMatch, async (unit, outlet, now, ct) =>
        {
            var area = DeliveryArea.Create(postalCodes);
            await unit.Store.StageDeliveryAreaAsync(outletId, area, member.UserId, now, ct);
            return outlet with { DeliveryArea = area };
        }, cancellationToken, AreaValues);

    public Task<FoodOutletDetails> SetOrderTermsAsync(AuditActor member, Guid outletId, long minimumOrderMinor, long deliveryFeeMinor, string? collectionInstructions, string? ifMatch,
        CancellationToken cancellationToken = default)
    {
        var instructions = FoodInput.OptionalText(collectionInstructions, "collectionInstructions", FoodOrderTerms.CollectionInstructionsMaxLength);
        return ChangeSettingsAsync(new FoodCaller(member, IsAdministrator: false), outletId, "food.outlet.order_terms", ifMatch, (_, outlet, _, _) =>
            Task.FromResult(outlet with { Terms = FoodOrderTerms.Create(minimumOrderMinor, deliveryFeeMinor, instructions) with { Cash = outlet.Terms.Cash } }), cancellationToken, TermValues);
    }

    public Task<FoodOutletDetails> SetCashTermsAsync(AuditActor member, Guid outletId, bool isEnabled, long? maximumMinor, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangeSettingsAsync(new FoodCaller(member, IsAdministrator: false), outletId, "food.outlet.cash_terms", ifMatch, (_, outlet, _, _) =>
            Task.FromResult(outlet with { Terms = outlet.Terms with { Cash = FoodCashTerms.Create(isEnabled, maximumMinor) } }), cancellationToken, CashValues);

    public Task<FoodPauseDetails> PauseAsync(FoodCaller caller, Guid outletId, DateTimeOffset? until, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangePauseAsync(caller, outletId, "food.outlet.pause", ifMatch, (_, now) =>
        {
            var end = until is { } instant ? EntityVersion.Truncate(instant) : (DateTimeOffset?)null;
            if (end <= now) throw new FoodException("pause_end_invalid", 409, "A pause must end in the future.");
            return (now, end);
        }, cancellationToken);

    /// <remarks>A pause whose time is over is still stored. Resuming then only clears it.</remarks>
    public Task<FoodPauseDetails> ResumeAsync(FoodCaller caller, Guid outletId, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangePauseAsync(caller, outletId, "food.outlet.resume", ifMatch, (pause, _) =>
            pause.PausedAtUtc is null ? throw new FoodException("outlet_not_paused", 409, "The outlet is not paused.") : (null, null), cancellationToken);

    public Task<FoodOutletDetails?> GetAsync(FoodCaller caller, Guid outletId, CancellationToken cancellationToken = default) =>
        FindAsync(reads, members, clock, caller, outletId, FoodCapability.ViewOutlet, cancellationToken);

    /// <summary>For reads: null if the outlet does not exist, or if the caller does not reach it or may not see this.</summary>
    internal static async Task<FoodOutletDetails?> FindAsync(IFoodStore reads, IPartnerMembers members, TimeProvider clock, FoodCaller caller, Guid outletId, FoodCapability capability,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var outlet = await reads.GetOutletAsync(outletId, clock.GetUtcNow(), cancellationToken);
        if (outlet is null || caller.IsAdministrator) return outlet;
        if (outlet.Operation.Archived is not null || (await reads.GetBusinessAsync(outlet.BusinessId, cancellationToken))?.Business.Archived is not null) return null;
        if (await members.FindActiveMemberAsync(outlet.BusinessId, caller.Actor.UserId, cancellationToken) is not { } member) return null;
        var assigned = await reads.GetAssignedOutletsAsync(member.Id, cancellationToken);
        return Check(caller, member, assigned, outlet.BusinessId, outletId, capability) == FoodAccessResult.Granted ? outlet : null;
    }

    private Task<FoodOutletDetails> LicenceAsync(AuditActor administrator, Guid outletId, string action, string? ifMatch,
        Func<OutletOperatingState, DateTimeOffset, OutletLicence> change, CancellationToken cancellationToken) =>
        ChangeAsync(administrator, outletId, action, ifMatch, (outlet, now) => outlet with { Operation = outlet.Operation with { Licence = change(outlet.Operation, now) } }, cancellationToken);

    private Task<FoodOutletDetails> ChangeAsync(AuditActor administrator, Guid outletId, string action, string? ifMatch,
        Func<FoodOutletDetails, DateTimeOffset, FoodOutletDetails> change, CancellationToken cancellationToken) =>
        ChangeSettingsAsync(new FoodCaller(administrator, IsAdministrator: true), outletId, action, ifMatch, (_, outlet, now, _) => Task.FromResult(change(outlet, now)), cancellationToken);

    private Task<FoodOutletDetails> ChangeSettingsAsync(FoodCaller caller, Guid outletId, string action, string? ifMatch,
        Func<FoodUnit, FoodOutletDetails, DateTimeOffset, CancellationToken, Task<FoodOutletDetails>> change, CancellationToken cancellationToken,
        Func<FoodOutletDetails, Dictionary<string, string?>>? audited = null)
    {
        ArgumentNullException.ThrowIfNull(caller);
        audited ??= Values;
        var expected = FoodETag.Require(ifMatch, 'o');
        return transactions.RunAsync(new FoodCommand(caller.Actor, action, FoodCommand.Outlet, outletId), async (unit, ct) =>
        {
            var (current, now) = await LockAsync(unit, caller, outletId, FoodCapability.ManageOutletSettings, ct);
            FoodETag.RequireCurrent(expected, current.Version);
            var changed = await change(unit, current, now, ct) with { Version = current.Version + 1 };
            unit.Store.StageOutlet(changed, now);
            unit.Record(current.BusinessId, now, audited(current), audited(changed));
            return changed;
        }, cancellationToken);
    }

    private Task<FoodPauseDetails> ChangePauseAsync(FoodCaller caller, Guid outletId, string action, string? ifMatch,
        Func<FoodPauseDetails, DateTimeOffset, (DateTimeOffset? At, DateTimeOffset? Until)> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var expected = FoodETag.Require(ifMatch, 'p');
        return transactions.RunAsync(new FoodCommand(caller.Actor, action, FoodCommand.Outlet, outletId), async (unit, ct) =>
        {
            var (outlet, now) = await LockAsync(unit, caller, outletId, FoodCapability.PauseOutlet, ct);
            var current = outlet.Pause;
            if (expected != current.Version)
                throw new FoodException("version_mismatch", 412, "The pause was changed since you loaded it. Look at the current one and decide again.", currentPause: current);
            var (at, until) = change(current, now);
            var changed = new FoodPauseDetails(at, until, current.Version + 1);
            unit.Store.StagePause(outletId, changed, now);
            unit.Record(outlet.BusinessId, now, Values(current), Values(changed));
            return changed;
        }, cancellationToken);
    }

    private static async Task<(FoodOutletDetails Outlet, DateTimeOffset Now)> LockAsync(FoodUnit unit, FoodCaller caller, Guid outletId, FoodCapability capability, CancellationToken cancellationToken)
    {
        var (outlets, now) = await LockAsync(unit, caller, [outletId], capability, cancellationToken);
        return (outlets[0], now);
    }

    /// <summary>
    /// Business (shared), then for a member the own membership and account (shared), then the outlets. Somebody without access learns nothing
    /// about an outlet, not even its version. Several outlets must belong to one business: for this command, one of another business does not exist.
    /// </summary>
    /// <returns>The outlets in the order in which they were asked for.</returns>
    internal static async Task<(IReadOnlyList<FoodOutletDetails> Outlets, DateTimeOffset Now)> LockAsync(
        FoodUnit unit, FoodCaller caller, IReadOnlyList<Guid> outletIds, FoodCapability capability, CancellationToken cancellationToken)
    {
        var businessId = await unit.Store.FindBusinessOfOutletAsync(outletIds[0], cancellationToken) ?? throw NotFound(audited: false);
        var business = (await unit.Store.LockBusinessAsync(businessId, forChange: false, cancellationToken) ?? throw NotFound(audited: false)).Business;
        if (caller.IsAdministrator) await unit.RequireActiveAdministratorAsync(cancellationToken);
        else
        {
            var member = await unit.Members.LockActiveMemberAsync(businessId, caller.Actor.UserId, cancellationToken);
            if (member is null || business.Archived is not null) throw NotFound(audited: true);
            var assigned = await unit.Store.GetAssignedOutletsAsync(member.Id, cancellationToken);
            foreach (var outletId in outletIds)
            {
                switch (Check(caller, member, assigned, businessId, outletId, capability))
                {
                    case FoodAccessResult.OutletNotReachable: throw NotFound(audited: true);
                    case FoodAccessResult.PermissionDenied: throw new FoodException("permission_denied", 403, "Your role does not allow this.");
                }
            }
            // Members of a rejected business may only read.
            if (business.Status == BusinessStatus.Rejected) throw new FoodRuleException(FoodBusiness.InvalidTransition, "The application was rejected. Nothing can be changed any more.");
        }

        var now = unit.Now;
        var outlets = new Dictionary<Guid, FoodOutletDetails>();
        // One at a time in ascending order, like every other lock on several rows.
        foreach (var outletId in outletIds.Order())
        {
            // An outlet of another business is not found here either, also by an owner, who reaches every outlet of the own one.
            var outlet = await unit.Store.LockOutletAsync(outletId, business, now, cancellationToken) ?? throw NotFound(audited: false);
            if (outlet.Operation.Archived is not null)
                throw caller.IsAdministrator ? new FoodRuleException(OutletLifecycle.AlreadyArchived, "An archived outlet cannot be changed.") : NotFound(audited: true);
            outlets[outletId] = outlet;
        }
        // Again, because the lock may have been waited for.
        return ([.. outletIds.Select(outletId => outlets[outletId])], unit.Now);
    }

    /// <summary>The caller's own membership and account (shared), after the lock on the business.</summary>
    private static async Task RequireOwnerAsync(FoodUnit unit, FoodCaller caller, FoodBusiness business, CancellationToken cancellationToken)
    {
        var member = await unit.Members.LockActiveMemberAsync(business.Id, caller.Actor.UserId, cancellationToken);
        if (member is null || business.Archived is not null) throw FoodBusinessService.NotFound(audited: true);
        if (!FoodRolePermissions.MayCreateOutlets(FoodMemberService.ToFood(member.Role))) throw new FoodException("permission_denied", 403, "Your role does not allow this.");
    }

    private static FoodAccessResult Check(FoodCaller caller, PartnerMember member, IReadOnlyList<Guid> assigned, Guid businessId, Guid outletId, FoodCapability capability) =>
        FoodAccess.Check(caller.Actor.UserId,
            [FoodMembership.Create(member.UserId, member.OrganizationId, FoodMemberService.ToFood(member.Role), member.IsActive, member.Role == PartnerRole.Owner ? null : assigned)],
            new OutletRef(businessId, outletId), capability);

    private static FoodException NotFound(bool audited) => new("outlet_not_found", 404, "The outlet was not found.", audited);

    private static FoodException ClosureEnded() => new("closure_ended", 409, "The closure is over already.");

    private static ActingUser By(AuditActor administrator) => new(FoodActor.Administrator, administrator.UserId);

    private static OutletTimeZone Zone(string? timeZoneId)
    {
        try { return OutletTimeZone.Find(FoodInput.Text(timeZoneId, "timeZoneId", 64)); }
        catch (FoodRuleException refusal) { throw FoodException.From(refusal); }
    }

    private static FoodOutletDetails WithClosures(FoodOutletDetails outlet, IReadOnlyList<FoodClosure> closures) => outlet with
    {
        Closures = closures, Operation = outlet.Operation with { Closures = [.. closures.Select(closure => new TemporaryClosure(closure.StartsAtUtc, closure.EndsAtUtc))] }
    };

    private static Dictionary<string, string?> Values(FoodOutletDetails outlet)
    {
        var (state, licence) = (outlet.Operation, outlet.Operation.Licence);
        return new Dictionary<string, string?>
        {
            ["name"] = outlet.Profile.Name, ["kind"] = outlet.Kind.ToString(), ["status"] = state.Outlet.ToString(), ["timeZone"] = state.TimeZone.Id,
            ["contactPhone"] = FoodBusinessService.Mask(outlet.Profile.ContactPhone),
            ["services"] = state.Services is { } services ? string.Join(',', new[] { services.DineIn ? "dine_in" : null, services.Takeaway ? "takeaway" : null, services.Delivery ? "delivery" : null }.OfType<string>()) : null,
            ["hours"] = state.Hours is { } hours ? string.Join(' ', hours.Periods.Select(period => string.Create(CultureInfo.InvariantCulture, $"{(int)period.Day}:{period.OpensAt:HH\\:mm}-{period.ClosesAt:HH\\:mm}"))) : null,
            ["closures"] = outlet.Closures.Count.ToString(CultureInfo.InvariantCulture),
            ["lastClosure"] = outlet.Closures.Count == 0 ? null : $"{Text(outlet.Closures[^1].StartsAtUtc)} to {Text(outlet.Closures[^1].EndsAtUtc)}",
            ["licence"] = Text(licence.Verified?.Licence), ["licenceSubmitted"] = Text(licence.Submitted?.Licence), ["licenceRefusal"] = licence.LastRefusal?.Code,
            ["archiveReason"] = state.Archived?.Code
        };
    }

    /// <summary>Every PIN code. One value of an audit record holds 500 characters, so the list is written in parts.</summary>
    private static Dictionary<string, string?> AreaValues(FoodOutletDetails outlet)
    {
        const int codesInOneValue = 70;
        var codes = outlet.DeliveryArea.PostalCodes;
        var values = new Dictionary<string, string?> { ["deliveryPostalCodes"] = codes.Count.ToString(CultureInfo.InvariantCulture) };
        foreach (var part in codes.Chunk(codesInOneValue))
            values[string.Create(CultureInfo.InvariantCulture, $"deliveryPostalCodes{values.Count}")] = string.Join(' ', part);
        return values;
    }

    private static Dictionary<string, string?> TermValues(FoodOutletDetails outlet) => new()
    {
        ["minimumOrderMinor"] = outlet.Terms.MinimumOrder.MinorUnits.ToString(CultureInfo.InvariantCulture),
        ["deliveryFeeMinor"] = outlet.Terms.DeliveryFee.MinorUnits.ToString(CultureInfo.InvariantCulture), ["collectionInstructions"] = outlet.Terms.CollectionInstructions
    };

    private static Dictionary<string, string?> CashValues(FoodOutletDetails outlet) => new()
    {
        ["cashOnDelivery"] = outlet.Terms.Cash.IsEnabled ? "true" : "false", ["cashMaximumMinor"] = outlet.Terms.Cash.Maximum?.MinorUnits.ToString(CultureInfo.InvariantCulture)
    };

    private static Dictionary<string, string?> Values(FoodPauseDetails pause) => new()
    {
        ["paused"] = pause.PausedAtUtc is null ? "false" : "true", ["pausedUntil"] = pause.PausedUntilUtc is { } until ? Text(until) : null
    };

    private static string Text(DateTimeOffset instant) => instant.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string? Text(FssaiLicence? licence) => licence is null ? null : string.Create(CultureInfo.InvariantCulture, $"{licence.Number} until {licence.ExpiresOn:yyyy-MM-dd}");
}
