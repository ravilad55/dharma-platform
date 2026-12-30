using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Restaurant.Application;

/// <summary>Applications and businesses. For administrators only: the API must check its administrator policy before it calls a method.</summary>
public interface IFoodBusinessService
{
    Task<FoodBusinessDetails> CreateAsync(AuditActor administrator, FoodApplication application, CancellationToken cancellationToken = default);
    Task<FoodBusinessDetails> UpdateProfileAsync(AuditActor administrator, Guid businessId, FoodBusinessProfile profile, string? ifMatch, CancellationToken cancellationToken = default);
    Task<PartnerOrganization> RenameAsync(AuditActor administrator, Guid businessId, string legalName, string displayName, string? ifMatch, CancellationToken cancellationToken = default);
    Task<FoodBusinessDetails> ApproveAsync(AuditActor administrator, Guid businessId, string? ifMatch, CancellationToken cancellationToken = default);
    Task<FoodBusinessDetails> RejectAsync(AuditActor administrator, Guid businessId, RejectionReason reason, string? note, string? ifMatch, CancellationToken cancellationToken = default);
    Task<FoodBusinessDetails> SuspendAsync(AuditActor administrator, Guid businessId, string? ifMatch, CancellationToken cancellationToken = default);
    Task<FoodBusinessDetails> ReinstateAsync(AuditActor administrator, Guid businessId, string? ifMatch, CancellationToken cancellationToken = default);
    Task<FoodBusinessDetails> ArchiveAsync(AuditActor administrator, Guid businessId, ArchiveReason reason, string? note, string? ifMatch, CancellationToken cancellationToken = default);
    Task<FoodBusinessDetails?> GetAsync(Guid businessId, CancellationToken cancellationToken = default);
    Task<PartnerOrganization?> GetOrganizationAsync(Guid businessId, CancellationToken cancellationToken = default);
    /// <summary>One page of the applications and businesses, oldest first.</summary>
    Task<FoodBusinessPage> ListAsync(FoodBusinessQuery query, CancellationToken cancellationToken = default);
    /// <summary>All outlets, also archived ones. Null if the business does not exist.</summary>
    Task<IReadOnlyList<FoodOutletSummary>?> ListOutletsAsync(Guid businessId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The durable list behind the owner alert: businesses without an owner who can sign in, for example after an account was deactivated. It is
    /// worked out from the memberships each time.
    /// </summary>
    Task<IReadOnlyList<OwnerAlert>> ListNeedingAnOwnerAsync(CancellationToken cancellationToken = default);
}

internal sealed class FoodBusinessService(IFoodTransactions transactions, IFoodStore reads, IPartnerMembers members) : IFoodBusinessService
{
    public Task<FoodBusinessDetails> CreateAsync(AuditActor administrator, FoodApplication application, CancellationToken cancellationToken = default)
    {
        var input = FoodInput.Clean(application);
        var id = Guid.NewGuid();
        return transactions.RunAsync(new FoodCommand(administrator, "food.business.create", FoodCommand.Business, id), async (unit, ct) =>
        {
            FoodBusiness business;
            if (input.PreviousBusinessId is { } previousId)
            {
                var previous = await unit.Store.LockBusinessAsync(previousId, forChange: false, ct) ?? throw NotFound();
                business = FoodBusiness.ApplyAgain(id, previous.Business);
            }
            else business = FoodBusiness.Apply(id);
            await unit.RequireActiveAdministratorAsync(ct);
            await FoodMemberService.RequireActiveAccountAsync(unit, input.OwnerUserId, ct);

            return StageApplication(unit, business, input).Details;
        }, cancellationToken);
    }

    /// <summary>The business, its organisation and its first owner. The owner's account must be locked.</summary>
    internal static (FoodBusinessDetails Details, PartnerOrganization Organization, PartnerMember Owner) StageApplication(FoodUnit unit, FoodBusiness business, FoodApplication input)
    {
        var now = unit.Now;
        var created = new FoodBusinessDetails(business, input.Profile, 1);
        var organization = new PartnerOrganization(business.Id, input.LegalName, input.DisplayName, 1);
        unit.Members.StageNewOrganization(organization, now);
        unit.Store.StageNewBusiness(created, now);
        // The first owner belongs to the same transaction: no business ever exists without one.
        var owner = new PartnerMember(Guid.NewGuid(), business.Id, input.OwnerUserId, PartnerRole.Owner, null, AccountIsActive: true, 1);
        unit.Members.StageNewMember(owner, now);
        unit.Record(business.Id, now, null, new Dictionary<string, string?>
        {
            ["status"] = business.Status.ToString(), ["ownerUserId"] = input.OwnerUserId.ToString(), ["previousBusinessId"] = business.PreviousApplicationId?.ToString()
        });
        return (created, organization, owner);
    }

    public Task<FoodBusinessDetails> UpdateProfileAsync(AuditActor administrator, Guid businessId, FoodBusinessProfile profile, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var input = FoodInput.Clean(profile);
        return ChangeAsync(administrator, businessId, "food.business.update", ifMatch, (_, current, _, _) =>
        {
            if (current.Business.Archived is not null) throw new FoodRuleException(FoodBusiness.AlreadyArchived, "An archived business cannot be changed.");
            return Task.FromResult(current with { Profile = input });
        }, cancellationToken);
    }

    public Task<PartnerOrganization> RenameAsync(AuditActor administrator, Guid businessId, string legalName, string displayName, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var (legal, display) = (FoodInput.Text(legalName, "legalName", 200), FoodInput.Text(displayName, "displayName", 200));
        var expected = FoodETag.Require(ifMatch, 'g');
        return transactions.RunAsync(new FoodCommand(administrator, "food.business.rename", FoodCommand.Business, businessId), async (unit, ct) =>
        {
            var organization = await unit.Members.LockOrganizationAsync(businessId, ct) ?? throw NotFound();
            var business = await unit.Store.LockBusinessAsync(businessId, forChange: false, ct) ?? throw NotFound();
            await unit.RequireActiveAdministratorAsync(ct);
            FoodETag.RequireCurrent(expected, organization.Version);
            if (business.Business.Archived is not null) throw new FoodRuleException(FoodBusiness.AlreadyArchived, "An archived business cannot be changed.");
            var now = unit.Now;
            var renamed = unit.Members.StageNames(organization, legal, display, now);
            unit.Record(businessId, now, Names(organization), Names(renamed));
            return renamed;
        }, cancellationToken);
    }

    public Task<FoodBusinessDetails> ApproveAsync(AuditActor administrator, Guid businessId, string? ifMatch, CancellationToken cancellationToken = default) =>
        DecideAsync(administrator, businessId, "food.business.approve", ifMatch, async (unit, business, by, _, ct) =>
        {
            // The lock on the business keeps changes of members out: they lock it too (shared).
            var current = await unit.Members.LockMembersAsync(businessId, forChange: false, ct);
            return business.Approve(by, FoodOwnership.HasReachableOwner(businessId, current.Select(member => FoodMemberService.ToDomain(member))));
        }, cancellationToken);

    public Task<FoodBusinessDetails> RejectAsync(AuditActor administrator, Guid businessId, RejectionReason reason, string? note, string? ifMatch, CancellationToken cancellationToken = default) =>
        DecideAsync(administrator, businessId, "food.business.reject", ifMatch, (_, business, by, now, _) => Task.FromResult(business.Reject(by, reason, note, now)), cancellationToken);

    public Task<FoodBusinessDetails> SuspendAsync(AuditActor administrator, Guid businessId, string? ifMatch, CancellationToken cancellationToken = default) =>
        DecideAsync(administrator, businessId, "food.business.suspend", ifMatch, (_, business, by, _, _) => Task.FromResult(business.Suspend(by)), cancellationToken);

    public Task<FoodBusinessDetails> ReinstateAsync(AuditActor administrator, Guid businessId, string? ifMatch, CancellationToken cancellationToken = default) =>
        DecideAsync(administrator, businessId, "food.business.reinstate", ifMatch, (_, business, by, _, _) => Task.FromResult(business.Reinstate(by)), cancellationToken);

    public Task<FoodBusinessDetails> ArchiveAsync(AuditActor administrator, Guid businessId, ArchiveReason reason, string? note, string? ifMatch, CancellationToken cancellationToken = default) =>
        DecideAsync(administrator, businessId, "food.business.archive", ifMatch, async (unit, business, by, now, ct) =>
            // Nobody can add or archive an outlet or place an order meanwhile: all of them lock the business (shared).
            business.Archive(by, reason, note, now, await unit.Store.CountOutletsNotArchivedAsync(businessId, ct), await unit.Received.CountNotOverAsync(businessId, null, ct)), cancellationToken);

    public Task<FoodBusinessDetails?> GetAsync(Guid businessId, CancellationToken cancellationToken = default) => reads.GetBusinessAsync(businessId, cancellationToken);

    public Task<PartnerOrganization?> GetOrganizationAsync(Guid businessId, CancellationToken cancellationToken = default) => members.GetOrganizationAsync(businessId, cancellationToken);

    public async Task<FoodBusinessPage> ListAsync(FoodBusinessQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (items, total) = await reads.ListBusinessesAsync(query, cancellationToken);
        var names = (await members.ListOrganizationsAsync([.. items.Select(item => item.Details.Business.Id)], cancellationToken)).ToDictionary(organization => organization.Id);
        return new FoodBusinessPage([.. items.Select(item => new FoodBusinessListItem(item.Details, names[item.Details.Business.Id], item.CreatedAtUtc))], query.Page, query.PageSize, total);
    }

    public async Task<IReadOnlyList<FoodOutletSummary>?> ListOutletsAsync(Guid businessId, CancellationToken cancellationToken = default) =>
        await reads.GetBusinessAsync(businessId, cancellationToken) is null ? null : await reads.ListOutletsAsync(businessId, null, includeArchived: true, cancellationToken);

    public async Task<IReadOnlyList<OwnerAlert>> ListNeedingAnOwnerAsync(CancellationToken cancellationToken = default)
    {
        var businesses = await reads.ListOpenBusinessesAsync(cancellationToken);
        var owners = await members.ListReachableOwnersAsync(businesses.Select(business => business.Id).ToArray(), cancellationToken);
        return FoodOwnership.NeedingAnOwner(businesses, owners.Select(member => FoodMemberService.ToDomain(member)));
    }

    internal static FoodException NotFound(bool audited = false) => new("business_not_found", 404, "The business was not found.", audited);

    private Task<FoodBusinessDetails> DecideAsync(AuditActor administrator, Guid businessId, string action, string? ifMatch,
        Func<FoodUnit, FoodBusiness, ActingUser, DateTimeOffset, CancellationToken, Task<FoodBusiness>> decide, CancellationToken cancellationToken) =>
        ChangeAsync(administrator, businessId, action, ifMatch, async (unit, current, now, ct) =>
            current with { Business = await decide(unit, current.Business, new ActingUser(FoodActor.Administrator, administrator.UserId), now, ct) }, cancellationToken);

    private Task<FoodBusinessDetails> ChangeAsync(AuditActor administrator, Guid businessId, string action, string? ifMatch,
        Func<FoodUnit, FoodBusinessDetails, DateTimeOffset, CancellationToken, Task<FoodBusinessDetails>> change, CancellationToken cancellationToken)
    {
        var expected = FoodETag.Require(ifMatch, 'b');
        return transactions.RunAsync(new FoodCommand(administrator, action, FoodCommand.Business, businessId), async (unit, ct) =>
        {
            var current = await unit.Store.LockBusinessAsync(businessId, forChange: true, ct) ?? throw NotFound();
            FoodETag.RequireCurrent(expected, current.Version);
            var now = unit.Now;
            var changed = await change(unit, current, now, ct) with { Version = current.Version + 1 };
            // After the memberships that the change may have locked.
            await unit.RequireActiveAdministratorAsync(ct);
            unit.Store.StageBusiness(changed, now);
            unit.Record(businessId, now, Values(current), Values(changed));
            return changed;
        }, cancellationToken);
    }

    /// <summary>Reason codes, never the notes: those are stored only with the business.</summary>
    private static Dictionary<string, string?> Values(FoodBusinessDetails details) => new()
    {
        ["status"] = details.Business.Status.ToString(), ["rejectionReason"] = details.Business.Rejection?.Code, ["archiveReason"] = details.Business.Archived?.Code,
        ["contactPhone"] = Mask(details.Profile.ContactPhone), ["gstin"] = details.Profile.Gstin
    };

    private static Dictionary<string, string?> Names(PartnerOrganization organization) => new() { ["legalName"] = organization.LegalName, ["displayName"] = organization.DisplayName };

    internal static string Mask(string phone) => phone.Length <= 7 ? new string('*', phone.Length) : phone[..3] + new string('*', phone.Length - 7) + phone[^4..];
}
