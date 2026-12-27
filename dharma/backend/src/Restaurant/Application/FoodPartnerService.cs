using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Restaurant.Application;

/// <summary>An application that an owner submits for another business. The signed-in user becomes its first owner.</summary>
/// <param name="LegalName">The company.</param>
/// <param name="DisplayName">As customers know it.</param>
/// <param name="Profile">Contact and tax number.</param>
/// <param name="PreviousBusinessId">The own rejected application that this one follows, if any.</param>
public sealed record FoodOwnApplication(string LegalName, string DisplayName, FoodBusinessProfile Profile, Guid? PreviousBusinessId = null);

/// <summary>A business together with what the caller is in it.</summary>
public sealed record FoodOwnBusiness(FoodBusinessDetails Details, PartnerOrganization Organization, FoodMemberRole Role);

/// <summary>
/// Businesses as their members see them. Everything is decided by the caller's active memberships at that moment; a business without one does not
/// exist for the caller, and neither does an archived one.
/// </summary>
public interface IFoodPartnerService
{
    /// <summary>
    /// Only for an active owner of a business that is not archived; anybody else is 403 <c>permission_denied</c>. The first application of a person
    /// is entered by an administrator (<see cref="IFoodBusinessService.CreateAsync"/>).
    /// </summary>
    Task<FoodOwnBusiness> ApplyAsync(AuditActor applicant, FoodOwnApplication application, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<FoodOwnBusiness>> ListBusinessesAsync(Guid userId, CancellationToken cancellationToken = default);
    /// <summary>Null if it does not exist for the caller.</summary>
    Task<FoodOwnBusiness?> GetBusinessAsync(Guid userId, Guid businessId, CancellationToken cancellationToken = default);
    /// <summary>All outlets for an owner, otherwise the assigned ones. Null if the business does not exist for the caller.</summary>
    Task<IReadOnlyList<FoodOutletSummary>?> ListOutletsAsync(Guid userId, Guid businessId, CancellationToken cancellationToken = default);
}

internal sealed class FoodPartnerService(IFoodTransactions transactions, IFoodStore reads, IPartnerMembers members) : IFoodPartnerService
{
    public Task<FoodOwnBusiness> ApplyAsync(AuditActor applicant, FoodOwnApplication application, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(applicant);
        ArgumentNullException.ThrowIfNull(application);
        // The owner is never taken from the request.
        var input = FoodInput.Clean(new FoodApplication(application.LegalName, application.DisplayName, application.Profile, applicant.UserId, application.PreviousBusinessId));
        var id = Guid.NewGuid();
        return transactions.RunAsync(new FoodCommand(applicant, "food.business.apply", FoodCommand.Business, id), async (unit, ct) =>
        {
            FoodBusiness business;
            if (input.PreviousBusinessId is { } previousId) business = FoodBusiness.ApplyAgain(id, await LockPreviousAsync(unit, applicant.UserId, previousId, ct));
            else
            {
                await RequireOwnerSomewhereAsync(unit, applicant.UserId, ct);
                business = FoodBusiness.Apply(id);
            }
            await unit.RequireActiveActorAsync(ct);
            var (details, organization, owner) = FoodBusinessService.StageApplication(unit, business, input);
            return new FoodOwnBusiness(details, organization, FoodMemberService.ToFood(owner.Role));
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<FoodOwnBusiness>> ListBusinessesAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var memberships = await members.ListActiveMembershipsAsync(userId, cancellationToken);
        if (memberships.Count == 0) return [];
        Guid[] ids = [.. memberships.Select(member => member.OrganizationId)];
        var businesses = (await reads.GetBusinessesAsync(ids, cancellationToken)).Where(details => details.Business.Archived is null).ToDictionary(details => details.Business.Id);
        var organizations = (await members.ListOrganizationsAsync(ids, cancellationToken)).ToDictionary(organization => organization.Id);
        return
        [
            .. memberships.Where(member => businesses.ContainsKey(member.OrganizationId))
                .Select(member => new FoodOwnBusiness(businesses[member.OrganizationId], organizations[member.OrganizationId], FoodMemberService.ToFood(member.Role)))
        ];
    }

    public async Task<FoodOwnBusiness?> GetBusinessAsync(Guid userId, Guid businessId, CancellationToken cancellationToken = default) =>
        await FindAsync(userId, businessId, cancellationToken) is var (member, details) && await members.GetOrganizationAsync(businessId, cancellationToken) is { } organization
            ? new FoodOwnBusiness(details, organization, FoodMemberService.ToFood(member.Role))
            : null;

    public async Task<IReadOnlyList<FoodOutletSummary>?> ListOutletsAsync(Guid userId, Guid businessId, CancellationToken cancellationToken = default)
    {
        if (await FindAsync(userId, businessId, cancellationToken) is not var (member, _)) return null;
        var only = member.Role == PartnerRole.Owner ? null : await reads.GetAssignedOutletsAsync(member.Id, cancellationToken);
        return only is { Count: 0 } ? [] : await reads.ListOutletsAsync(businessId, only, includeArchived: false, cancellationToken);
    }

    private async Task<(PartnerMember Member, FoodBusinessDetails Details)?> FindAsync(Guid userId, Guid businessId, CancellationToken cancellationToken) =>
        await members.FindActiveMemberAsync(businessId, userId, cancellationToken) is { } member
        && await reads.GetBusinessAsync(businessId, cancellationToken) is { Business.Archived: null } details
            ? (member, details)
            : null;

    /// <summary>
    /// One owned business is chosen, then locked and checked again, so a revocation or demotion at the same time either comes later or has effect. If
    /// exactly the chosen ownership is lost in between, the answer is a refusal, also for somebody who owns more businesses; repeating it succeeds.
    /// </summary>
    private static async Task RequireOwnerSomewhereAsync(FoodUnit unit, Guid userId, CancellationToken cancellationToken)
    {
        Guid[] owned = [.. (await unit.Members.ListActiveMembershipsAsync(userId, cancellationToken)).Where(member => member.Role == PartnerRole.Owner).Select(member => member.OrganizationId)];
        var chosen = owned.Length == 0 ? null : (await unit.Store.GetBusinessesAsync(owned, cancellationToken)).FirstOrDefault(details => details.Business.Archived is null);
        if (chosen is null
            || await unit.Store.LockBusinessAsync(chosen.Business.Id, forChange: false, cancellationToken) is not { Business.Archived: null }
            || await unit.Members.LockActiveMemberAsync(chosen.Business.Id, userId, cancellationToken) is not { Role: PartnerRole.Owner })
            throw OwnersOnly();
    }

    private static FoodException OwnersOnly() => new("permission_denied", 403, "Your role does not allow this.");

    /// <summary>Only an owner applies again for the own business. For anybody outside, the rejected application does not exist.</summary>
    private static async Task<FoodBusiness> LockPreviousAsync(FoodUnit unit, Guid userId, Guid previousId, CancellationToken cancellationToken)
    {
        var previous = (await unit.Store.LockBusinessAsync(previousId, forChange: false, cancellationToken) ?? throw FoodBusinessService.NotFound()).Business;
        var member = await unit.Members.LockActiveMemberAsync(previousId, userId, cancellationToken);
        if (member is null || previous.Archived is not null) throw FoodBusinessService.NotFound(audited: true);
        return member.Role == PartnerRole.Owner ? previous : throw OwnersOnly();
    }
}
