using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Pandit.Application;

/// <summary>The memberships are read on every call, so a revocation has effect with the next request. No account role is asked or given.</summary>
internal sealed class PanditPartnerService(IPanditStore reads, IPartnerMembers members) : IPanditPartnerService
{
    public async Task<IReadOnlyList<PanditOverview>> ListAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        Guid[] ids = [.. (await members.ListActiveMembershipsAsync(userId, cancellationToken)).Select(member => member.OrganizationId)];
        if (ids.Length == 0) return [];
        // Memberships of food businesses are left out here.
        var pandits = await reads.ListByOrganizationsAsync(ids, cancellationToken);
        var organizations = (await members.ListOrganizationsAsync(ids, cancellationToken)).ToDictionary(organization => organization.Id);
        return [.. pandits.Select(details => ToOwn(details, organizations[details.Provider.OrganizationId]))];
    }

    public async Task<PanditOverview?> FindAsync(Guid userId, Guid panditId, CancellationToken cancellationToken = default) =>
        await reads.FindOrganizationAsync(panditId, cancellationToken) is { } organizationId
        && await members.FindActiveMemberAsync(organizationId, userId, cancellationToken) is not null
        && await reads.GetAsync(panditId, cancellationToken) is { } details
        && await members.GetOrganizationAsync(organizationId, cancellationToken) is { } organization
            ? ToOwn(details, organization)
            : null;

    /// <summary>The caller is an active member with an active account.</summary>
    private static PanditOverview ToOwn(PanditDetails details, PartnerOrganization organization) =>
        new(details, organization.LegalName, PanditReadiness.Missing(details.Provider, details.Verification, hasReachableMember: true));
}
