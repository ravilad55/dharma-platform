using System.Collections.Immutable;
using System.Data;
using Dharma.Identity.Application;
using Dharma.Infrastructure.Persistence;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The food tables for the database-free admin host. Everything above them is real: the services, the rules and
/// <see cref="EfFoodTransactions"/> with its audit records. Like MySQL it refuses a wrong lock order, a lock outside a transaction and a second
/// membership, and it takes everything back when a command fails.
/// <para>
/// It runs one command at a time, so it shows what each decides after waiting, but not how MySQL locks. That is in the *MySqlTests of food.
/// </para>
/// </summary>
public sealed partial class InMemoryFood : IDisposable
{
    private readonly SemaphoreSlim oneAtATime = new(1, 1);
    private Tables committed = new();
    private long created;

    internal sealed record Tables
    {
        public ImmutableDictionary<Guid, PartnerOrganization> Organizations { get; init; } = ImmutableDictionary<Guid, PartnerOrganization>.Empty;
        public ImmutableList<PartnerMember> Members { get; init; } = [];
        public ImmutableDictionary<Guid, (FoodBusinessDetails Details, DateTimeOffset CreatedAtUtc, long Order)> Businesses { get; init; } =
            ImmutableDictionary<Guid, (FoodBusinessDetails, DateTimeOffset, long)>.Empty;
        public ImmutableDictionary<Guid, FoodOutletDetails> Outlets { get; init; } = ImmutableDictionary<Guid, FoodOutletDetails>.Empty;
        public ImmutableDictionary<Guid, (Guid Outlet, FoodClosure Closure, bool Cancelled)> Closures { get; init; } = ImmutableDictionary<Guid, (Guid, FoodClosure, bool)>.Empty;
        public ImmutableHashSet<(Guid Membership, Guid Outlet)> Staff { get; init; } = [];
        public MenuTables Menus { get; init; } = new();
        public ImmutableDictionary<Guid, StoredFoodOrder> Orders { get; init; } = ImmutableDictionary<Guid, StoredFoodOrder>.Empty;
    }

    internal Tables Stored => committed;

    /// <summary>What no service writes any more: a picture from before step 3C.</summary>
    internal void PlantImageKey(Guid itemId, string key)
    {
        var row = committed.Menus.Items[itemId];
        committed = committed with { Menus = committed.Menus with { Items = committed.Menus.Items.SetItem(itemId, (row.Outlet, row.Item with { Item = row.Item.Item with { ImageKey = key } }, row.Deleted)) } };
    }

    /// <summary>Changes a stored outlet past every rule, for example to let a licence expire.</summary>
    public void Rewrite(Guid outlet, Func<FoodOutletDetails, FoodOutletDetails> change) =>
        committed = committed with { Outlets = committed.Outlets.SetItem(outlet, change(committed.Outlets[outlet])) };

    internal Session Read(IIdentityStore accounts) => new(this, accounts);

    /// <summary>The real transactions, with a scope of their own for each command as in production.</summary>
    internal IFoodTransactions Transactions(IServiceProvider host)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => Read(host.GetRequiredService<IIdentityStore>()));
        services.AddScoped<IFoodStore>(scope => scope.GetRequiredService<Session>());
        services.AddScoped<IFoodMenuStore>(scope => scope.GetRequiredService<Session>());
        services.AddScoped<IPartnerMembers>(scope => scope.GetRequiredService<Session>());
        services.AddScoped<IFoodPartnerOrderStore>(scope => scope.GetRequiredService<Session>());
        services.AddScoped<ITransactionBoundary>(scope => new Boundary(this, scope.GetRequiredService<Session>()));
        services.AddSingleton(host.GetRequiredService<IAdminAuditTrail>());
        return new EfFoodTransactions(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), host.GetRequiredService<TimeProvider>(), NullLogger<EfFoodTransactions>.Instance);
    }

    public void Dispose() => oneAtATime.Dispose();

    private sealed class Boundary(InMemoryFood food, Session session) : ITransactionBoundary
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async Task ExecuteAsync(Func<CancellationToken, Task> action, TransactionSettings settings, CancellationToken cancellationToken = default)
        {
            Assert.Equal(IsolationLevel.ReadCommitted, settings.IsolationLevel);
            await food.oneAtATime.WaitAsync(cancellationToken);
            try
            {
                session.Working = food.committed;
                await action(cancellationToken);
                food.committed = session.Working;
            }
            finally
            {
                food.oneAtATime.Release();
            }
        }
    }

    /// <summary>One database context: outside a transaction it reads what is committed.</summary>
    internal sealed partial class Session(InMemoryFood food, IIdentityStore accounts) : IFoodStore, IPartnerMembers
    {
        private PartnerLock last;

        public Tables? Working { get; set; }

        private Tables Now => Working ?? food.committed;

        private Tables Change { set => Working = Working is null ? throw new InvalidOperationException("Staged outside a transaction.") : value; }

        private void Before(PartnerLock level)
        {
            if (Working is null) throw new InvalidOperationException("Locked outside a transaction.");
            if (level < last) throw new InvalidOperationException($"Wrong lock order: {level} after {last}.");
            last = level;
        }

        private async Task<bool?> IsActiveAsync(Guid user) => (await accounts.GetUserAsync(user, default))?.IsActive;

        private async Task<PartnerMember> WithAccountAsync(PartnerMember member) => member with { AccountIsActive = await IsActiveAsync(member.UserId) is true };

        private async Task<IReadOnlyList<PartnerMember>> WithAccountsAsync(IEnumerable<PartnerMember> members)
        {
            var result = new List<PartnerMember>();
            foreach (var member in members) result.Add(await WithAccountAsync(member));
            return result;
        }

        // ---- organisations and members ----

        public Task<PartnerOrganization?> LockOrganizationAsync(Guid organizationId, CancellationToken cancellationToken)
        {
            Before(PartnerLock.Organization);
            return GetOrganizationAsync(organizationId, cancellationToken);
        }

        public async Task<IReadOnlyList<PartnerMember>> LockMembersAsync(Guid organizationId, bool forChange, CancellationToken cancellationToken)
        {
            Before(PartnerLock.Membership);
            Before(PartnerLock.User);
            return await ListMembersAsync(organizationId, cancellationToken);
        }

        public Task<PartnerMember?> LockActiveMemberAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken)
        {
            Before(PartnerLock.Membership);
            Before(PartnerLock.User);
            return FindActiveMemberAsync(organizationId, userId, cancellationToken);
        }

        public Task<bool?> LockAccountAsync(Guid userId, CancellationToken cancellationToken)
        {
            Before(PartnerLock.User);
            return IsActiveAsync(userId);
        }

        public void StageNewOrganization(PartnerOrganization organization, DateTimeOffset now) => Change = Now with { Organizations = Now.Organizations.Add(organization.Id, organization) };

        public PartnerOrganization StageNames(PartnerOrganization organization, string legalName, string displayName, DateTimeOffset now)
        {
            var changed = organization with { LegalName = legalName, DisplayName = displayName, Version = organization.Version + 1 };
            Change = Now with { Organizations = Now.Organizations.SetItem(changed.Id, changed) };
            return changed;
        }

        public void StageNewMember(PartnerMember member, DateTimeOffset now)
        {
            Assert.DoesNotContain(Now.Members, other => (other.OrganizationId, other.UserId) == (member.OrganizationId, member.UserId)); // the unique index
            Change = Now with { Members = Now.Members.Add(member) };
        }

        public PartnerMember StageMember(PartnerMember member, PartnerRole role, DateTimeOffset? revokedAtUtc, DateTimeOffset now)
        {
            var changed = member with { Role = role, RevokedAtUtc = revokedAtUtc, Version = member.Version + 1 };
            Change = Now with { Members = Now.Members.SetItem(Now.Members.FindIndex(other => other.Id == member.Id), changed) };
            return changed;
        }

        public Task<PartnerOrganization?> GetOrganizationAsync(Guid organizationId, CancellationToken cancellationToken) => Task.FromResult(Now.Organizations.GetValueOrDefault(organizationId));

        public async Task<PartnerMember?> FindActiveMemberAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken) =>
            (await WithAccountsAsync(Now.Members.Where(member => member.OrganizationId == organizationId && member.UserId == userId && member.IsActive))).SingleOrDefault(member => member.AccountIsActive);

        public async Task<IReadOnlyList<PartnerMember>> ListActiveMembershipsAsync(Guid userId, CancellationToken cancellationToken) =>
            [.. (await WithAccountsAsync(Now.Members.Where(member => member.UserId == userId && member.IsActive))).Where(member => member.AccountIsActive)];

        public Task<IReadOnlyList<PartnerOrganization>> ListOrganizationsAsync(IReadOnlyCollection<Guid> organizationIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PartnerOrganization>>([.. Now.Organizations.Values.Where(organization => organizationIds.Contains(organization.Id))]);

        public Task<IReadOnlyList<PartnerMember>> ListMembersAsync(Guid organizationId, CancellationToken cancellationToken) =>
            WithAccountsAsync(Now.Members.Where(member => member.OrganizationId == organizationId));

        public async Task<IReadOnlyList<PartnerMember>> ListReachableOwnersAsync(IReadOnlyCollection<Guid> organizationIds, CancellationToken cancellationToken) =>
            [.. (await WithAccountsAsync(Now.Members.Where(member => organizationIds.Contains(member.OrganizationId) && member is { IsActive: true, Role: PartnerRole.Owner }))).Where(member => member.AccountIsActive)];

        // ---- businesses ----

        public Task<Guid?> FindBusinessOfOutletAsync(Guid outletId, CancellationToken cancellationToken) => Task.FromResult(Now.Outlets.GetValueOrDefault(outletId)?.BusinessId);

        public Task<FoodBusinessDetails?> LockBusinessAsync(Guid businessId, bool forChange, CancellationToken cancellationToken)
        {
            Before(PartnerLock.Business);
            return GetBusinessAsync(businessId, cancellationToken);
        }

        public Task<int> CountOutletsNotArchivedAsync(Guid businessId, CancellationToken cancellationToken) =>
            Task.FromResult(Now.Outlets.Values.Count(outlet => outlet.BusinessId == businessId && outlet.Operation.Archived is null));

        public void StageNewBusiness(FoodBusinessDetails business, DateTimeOffset now) =>
            Change = Now with { Businesses = Now.Businesses.Add(business.Business.Id, (business, now, Interlocked.Increment(ref food.created))) };

        public void StageBusiness(FoodBusinessDetails business, DateTimeOffset now) =>
            Change = Now with { Businesses = Now.Businesses.SetItem(business.Business.Id, Now.Businesses[business.Business.Id] with { Details = business }) };

        public Task<FoodBusinessDetails?> GetBusinessAsync(Guid businessId, CancellationToken cancellationToken) =>
            Task.FromResult(Now.Businesses.TryGetValue(businessId, out var stored) ? stored.Details : null);

        public Task<IReadOnlyList<FoodBusinessDetails>> GetBusinessesAsync(IReadOnlyCollection<Guid> businessIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<FoodBusinessDetails>>([.. Now.Businesses.Where(pair => businessIds.Contains(pair.Key)).Select(pair => pair.Value.Details)]);

        public Task<IReadOnlyList<FoodBusiness>> ListOpenBusinessesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<FoodBusiness>>([.. Now.Businesses.Values.OrderBy(stored => stored.Order).Select(stored => stored.Details.Business)
                .Where(business => business.Archived is null && business.Status != BusinessStatus.Rejected)]);

        public Task<(IReadOnlyList<(FoodBusinessDetails Details, DateTimeOffset CreatedAtUtc)> Items, int TotalCount)> ListBusinessesAsync(FoodBusinessQuery query, CancellationToken cancellationToken)
        {
            var matches = Now.Businesses.Values.OrderBy(stored => stored.Order)
                .Where(stored => stored.Details.Business.Archived is not null == query.Archived && (query.Status is null || stored.Details.Business.Status == query.Status)).ToArray();
            return Task.FromResult<(IReadOnlyList<(FoodBusinessDetails, DateTimeOffset)>, int)>(
                ([.. matches.Skip(query.Skip).Take(query.PageSize).Select(stored => (stored.Details, stored.CreatedAtUtc))], matches.Length));
        }

        // ---- outlets ----

        public Task<FoodOutletDetails?> LockOutletAsync(Guid outletId, FoodBusiness business, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Before(PartnerLock.Outlet);
            return Task.FromResult(Load(outletId, now) is { } outlet && outlet.BusinessId == business.Id ? outlet : null);
        }

        public Task<IReadOnlyCollection<Guid>> LockOutletsForAssignmentAsync(Guid businessId, IReadOnlyCollection<Guid> outletIds, CancellationToken cancellationToken)
        {
            Before(PartnerLock.Outlet);
            return Task.FromResult<IReadOnlyCollection<Guid>>([.. outletIds.Where(id => Now.Outlets.TryGetValue(id, out var outlet) && outlet.BusinessId == businessId && outlet.Operation.Archived is null)]);
        }

        public Task<IReadOnlyList<Guid>> GetAssignedOutletsAsync(Guid membershipId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>([.. Now.Staff.Where(staff => staff.Membership == membershipId).Select(staff => staff.Outlet).Order()]);

        public Task<(FoodClosure Closure, bool IsCancelled)?> FindClosureAsync(Guid outletId, Guid closureId, CancellationToken cancellationToken) =>
            Task.FromResult<(FoodClosure, bool)?>(Now.Closures.TryGetValue(closureId, out var stored) && stored.Outlet == outletId ? (stored.Closure, stored.Cancelled) : null);

        public void StageNewOutlet(FoodOutletDetails outlet, DateTimeOffset now) => Change = Now with { Outlets = Now.Outlets.Add(outlet.Id, outlet) };

        /// <summary>Like the real store: neither the hours, the delivery area nor the pause. Each is written by its own method.</summary>
        public void StageOutlet(FoodOutletDetails outlet, DateTimeOffset now)
        {
            var stored = Now.Outlets[outlet.Id];
            Change = Now with { Outlets = Now.Outlets.SetItem(outlet.Id, outlet with { Pause = stored.Pause, DeliveryArea = stored.DeliveryArea, Operation = outlet.Operation with { Hours = stored.Operation.Hours, Pause = stored.Operation.Pause } }) };
        }

        public void StagePause(Guid outletId, FoodPauseDetails pause, DateTimeOffset now)
        {
            var stored = Now.Outlets[outletId];
            OutletPause? domain = pause.PausedAtUtc is null ? null : pause.PausedUntilUtc is { } until ? OutletPause.Until(until) : OutletPause.UntilResumed;
            Change = Now with { Outlets = Now.Outlets.SetItem(outletId, stored with { Pause = pause, Operation = stored.Operation with { Pause = domain } }) };
        }

        public Task StageHoursAsync(Guid outletId, OpeningHours hours, CancellationToken cancellationToken)
        {
            var stored = Now.Outlets[outletId];
            Change = Now with { Outlets = Now.Outlets.SetItem(outletId, stored with { Operation = stored.Operation with { Hours = hours.Periods.Count == 0 ? null : hours } }) };
            return Task.CompletedTask;
        }

        public Task StageDeliveryAreaAsync(Guid outletId, DeliveryArea area, Guid addedByUserId, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Change = Now with { Outlets = Now.Outlets.SetItem(outletId, Now.Outlets[outletId] with { DeliveryArea = area }) };
            return Task.CompletedTask;
        }

        public void StageNewClosure(Guid outletId, FoodClosure closure, DateTimeOffset now) => Change = Now with { Closures = Now.Closures.Add(closure.Id, (outletId, closure, false)) };

        public Task StageClosureCancellationAsync(Guid closureId, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Change = Now with { Closures = Now.Closures.SetItem(closureId, Now.Closures[closureId] with { Cancelled = true }) };
            return Task.CompletedTask;
        }

        public Task StageAssignmentsAsync(Guid membershipId, Guid businessId, IReadOnlyCollection<Guid> outletIds, DateTimeOffset now, CancellationToken cancellationToken)
        {
            // The two foreign keys: member and outlet belong to the same business.
            Assert.Equal(businessId, Now.Members.Single(member => member.Id == membershipId).OrganizationId);
            Assert.All(outletIds, outlet => Assert.Equal(businessId, Now.Outlets[outlet].BusinessId));
            Change = Now with { Staff = Now.Staff.Except(Now.Staff.Where(staff => staff.Membership == membershipId)).Union(outletIds.Select(outlet => (membershipId, outlet))) };
            return Task.CompletedTask;
        }

        public Task<FoodOutletDetails?> GetOutletAsync(Guid outletId, DateTimeOffset now, CancellationToken cancellationToken) => Task.FromResult(Load(outletId, now));

        public Task<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>> GetAssignmentsAsync(Guid businessId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>>(Now.Staff.Where(staff => Now.Outlets[staff.Outlet].BusinessId == businessId)
                .GroupBy(staff => staff.Membership).ToDictionary(group => group.Key, group => (IReadOnlyList<Guid>)[.. group.Select(staff => staff.Outlet).Order()]));

        public Task<IReadOnlyList<FoodOutletSummary>> ListOutletsAsync(Guid businessId, IReadOnlyCollection<Guid>? only, bool includeArchived, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<FoodOutletSummary>>([.. Now.Outlets.Values
                .Where(outlet => outlet.BusinessId == businessId && (only is null || only.Contains(outlet.Id)) && (includeArchived || outlet.Operation.Archived is null))
                .OrderBy(outlet => outlet.Profile.Name, StringComparer.OrdinalIgnoreCase).ThenBy(outlet => outlet.Id)
                .Select(outlet => new FoodOutletSummary(outlet.Id, outlet.BusinessId, outlet.Kind, outlet.Profile.Name, outlet.Profile.City, outlet.Operation.Outlet, outlet.Operation.Archived is not null,
                    outlet.Operation.Licence.Verified?.Licence.ExpiresOn, outlet.Operation.Licence.Submitted is not null, outlet.Pause.PausedAtUtc, outlet.Pause.PausedUntilUtc, outlet.Version))]);

        /// <summary>With the present status of the business and the closures that are neither over nor cancelled.</summary>
        private FoodOutletDetails? Load(Guid outletId, DateTimeOffset now)
        {
            if (!Now.Outlets.TryGetValue(outletId, out var outlet)) return null;
            FoodClosure[] closures = [.. Now.Closures.Values.Where(stored => stored.Outlet == outletId && !stored.Cancelled && stored.Closure.EndsAtUtc > now).Select(stored => stored.Closure).OrderBy(closure => closure.StartsAtUtc)];
            var hours = outlet.Operation.Hours is { } stored ? OpeningHours.Create(outlet.Operation.TimeZone.Id, stored.Periods) : null;
            return outlet with
            {
                Closures = closures,
                Operation = outlet.Operation with
                {
                    Business = Now.Businesses[outlet.BusinessId].Details.Business.Status, Hours = hours,
                    Closures = [.. closures.Select(closure => new TemporaryClosure(closure.StartsAtUtc, closure.EndsAtUtc))]
                }
            };
        }
    }
}
