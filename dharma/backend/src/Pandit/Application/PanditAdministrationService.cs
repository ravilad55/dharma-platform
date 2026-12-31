using System.Globalization;
using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Pandit.Application;

internal sealed class PanditAdministrationService(IPanditTransactions transactions, IPanditStore reads, IPartnerMembers members) : IPanditAdministrationService
{
    /// <summary>A Pandit whose organisation, provider, memberships and row are locked.</summary>
    private sealed record Locked(PanditDetails Details, PartnerOrganization Organization, IReadOnlyList<PartnerMember> Members, bool? LinkedAccountIsActive)
    {
        public bool HasReachableMember => IsReachable(Members);
        public PanditOverview Overview(PanditDetails details) => new(details, Organization.LegalName, PanditReadiness.Missing(details.Provider, details.Verification, HasReachableMember));
    }

    public Task<PanditOverview> CreateAsync(AuditActor administrator, PanditRegistration registration, string? idempotencyKey = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(administrator);
        var key = PanditCreationKey.Of(administrator.UserId, idempotencyKey);
        var input = PanditInput.Clean(registration);
        return CreateOnceAsync(administrator, input, key, cancellationToken);
    }

    private async Task<PanditOverview> CreateOnceAsync(AuditActor administrator, PanditRegistration input, string? key, CancellationToken cancellationToken)
    {
        var fingerprint = PanditCreationKey.Fingerprint(input);
        // Only for the audit, so that a refusal names the Pandit that exists. What counts is read again under the lock.
        var known = key is null ? null : await reads.FindCreationAsync(key, cancellationToken);
        var (panditId, organizationId) = (known?.PanditId ?? Guid.NewGuid(), Guid.NewGuid());
        return await transactions.RunAsync(new PanditCommand(administrator, "pandit.create", PanditCommand.Pandit, panditId), async (unit, ct) =>
        {
            // The creations of one administrator wait here for each other, on every instance. An unconfirmed commit holds this lock until it is settled.
            if (key is not null) await unit.Store.LockAccountExclusivelyAsync(administrator.UserId, ct);
            await unit.RequireActiveAdministratorAsync(ct);
            if (key is not null && await unit.Store.FindCreationAsync(key, ct) is { } earlier)
            {
                return string.Equals(earlier.Fingerprint, fingerprint, StringComparison.Ordinal)
                    ? Created(await unit.Store.GetAsync(earlier.PanditId, ct) ?? throw new InvalidOperationException("A created Pandit is never deleted."), input, administrator.UserId)
                    : throw new PanditException("idempotency_conflict", 409, "This Idempotency-Key was already used for a different request.");
            }
            var now = unit.Now;
            var (verification, step) = PanditVerification.Submit(administrator.UserId, now);
            var created = new PanditDetails(panditId, PanditProvider.Create(organizationId), 1, input.Profile, verification, 1, now);
            unit.Members.StageNewOrganization(new PartnerOrganization(organizationId, input.LegalName, input.Profile.DisplayName, 1), now);
            unit.Store.StageNew(created, administrator.UserId, now);
            unit.Store.StageStep(panditId, step);
            if (key is not null) unit.Store.StageCreation(new PanditCreation(key, fingerprint, panditId), administrator.UserId, now);
            unit.Record(panditId, now, null, new Dictionary<string, string?>
            {
                ["organizationId"] = organizationId.ToString(), ["providerStatus"] = PanditCodes.Of(created.Provider.Status), ["verificationStatus"] = PanditCodes.Of(verification.Status)
            });
            return Created(created, input, administrator.UserId);
        }, cancellationToken);
    }

    /// <summary>The answer to a creation. It is the same later on, whatever happened to the Pandit since: the versions in it are those of that moment.</summary>
    private static PanditOverview Created(PanditDetails pandit, PanditRegistration input, Guid administratorId)
    {
        var (provider, verification) = (PanditProvider.Create(pandit.Provider.OrganizationId), PanditVerification.Submit(administratorId, pandit.CreatedAtUtc).Verification);
        return new PanditOverview(new PanditDetails(pandit.Id, provider, 1, input.Profile, verification, 1, pandit.CreatedAtUtc), input.LegalName, PanditReadiness.Missing(provider, verification, hasReachableMember: false));
    }

    public async Task<PanditSearchPage> ListAsync(PanditSearch query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (items, total) = await reads.SearchAsync(query, cancellationToken);
        var reachable = (await members.ListReachableOwnersAsync([.. items.Select(item => item.Provider.OrganizationId)], cancellationToken)).Select(member => member.OrganizationId).ToHashSet();
        return new PanditSearchPage([.. items.Select(item => new PanditListItem(item, PanditReadiness.Missing(item.Provider, item.Verification, reachable.Contains(item.Provider.OrganizationId))))], query.Page, query.PageSize, total);
    }

    public Task<PanditOverview> UpdateProfileAsync(AuditActor administrator, Guid panditId, PanditRegistration registration, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var expected = PanditETag.Require(ifMatch, 'd');
        var input = PanditInput.Clean(registration);
        return transactions.RunAsync(new PanditCommand(administrator, "pandit.profile.update", PanditCommand.Pandit, panditId), async (unit, ct) =>
        {
            var locked = await LockAsync(unit, panditId, null, ct);
            PanditETag.RequireCurrent(expected, locked.Details.Version);
            var changed = ChangedFields(new PanditRegistration(locked.Organization.LegalName, locked.Details.Profile), input);
            if (changed.Count == 0) return locked.Overview(locked.Details);
            var now = unit.Now;
            var organization = locked.Organization;
            if (organization.LegalName != input.LegalName || organization.DisplayName != input.Profile.DisplayName)
                organization = unit.Members.StageNames(organization, input.LegalName, input.Profile.DisplayName, now);
            var saved = unit.Store.StageProfile(locked.Details, input.Profile, now);
            // Which fields, never what was in them.
            unit.Record(panditId, now, null, new Dictionary<string, string?> { ["changedFields"] = string.Join(',', changed) });
            return (locked with { Organization = organization }).Overview(saved);
        }, cancellationToken);
    }

    private static List<string> ChangedFields(PanditRegistration before, PanditRegistration after)
    {
        var (old, next) = (before.Profile, after.Profile);
        var fields = new List<string>();
        void Compare(string name, bool same)
        {
            if (!same) fields.Add(name);
        }
        Compare("legalName", before.LegalName == after.LegalName);
        Compare("displayName", old.DisplayName == next.DisplayName);
        Compare("description", old.Description == next.Description);
        Compare("experienceYears", old.ExperienceYears == next.ExperienceYears);
        Compare("city", old.City == next.City);
        Compare("state", old.State == next.State);
        Compare("languages", old.Languages.SequenceEqual(next.Languages, StringComparer.Ordinal));
        return fields;
    }

    public async Task<PanditOverview> GetAsync(Guid panditId, CancellationToken cancellationToken = default)
    {
        var details = await reads.GetAsync(panditId, cancellationToken) ?? throw PanditException.NotFound();
        var organization = await members.GetOrganizationAsync(details.Provider.OrganizationId, cancellationToken) ?? throw PanditException.NotFound();
        var current = await members.ListMembersAsync(details.Provider.OrganizationId, cancellationToken);
        return new PanditOverview(details, organization.LegalName, PanditReadiness.Missing(details.Provider, details.Verification, IsReachable(current)));
    }

    // ---- verification ----

    public Task<PanditOverview> VerifyAsync(AuditActor administrator, Guid panditId, IReadOnlyCollection<VerificationCheckResult> checks, string? note, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var text = PanditInput.Note(note);
        return DecideAsync(administrator, panditId, "pandit.verification.verify", ifMatch, (locked, by, now) => locked.Details.Verification.Verify(by, checks, text, locked.HasReachableMember, now), cancellationToken);
    }

    public Task<PanditOverview> RejectAsync(AuditActor administrator, Guid panditId, VerificationRejectionReason reason, IReadOnlyCollection<VerificationCheckResult> checks, string? note, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var text = PanditInput.Note(note);
        return DecideAsync(administrator, panditId, "pandit.verification.reject", ifMatch, (locked, by, now) => locked.Details.Verification.Reject(by, reason, checks, text, now), cancellationToken);
    }

    public Task<PanditOverview> RevokeVerificationAsync(AuditActor administrator, Guid panditId, VerificationRevocationReason reason, string? note, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var text = PanditInput.Note(note);
        return DecideAsync(administrator, panditId, "pandit.verification.revoke", ifMatch, (locked, by, now) => locked.Details.Verification.Revoke(by, reason, text, now), cancellationToken);
    }

    public Task<PanditOverview> ReopenVerificationAsync(AuditActor administrator, Guid panditId, string? note, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var text = PanditInput.Note(note);
        return DecideAsync(administrator, panditId, "pandit.verification.reopen", ifMatch, (locked, by, now) => locked.Details.Verification.Reopen(by, text, now), cancellationToken);
    }

    public async Task<IReadOnlyList<VerificationStep>> ListVerificationStepsAsync(Guid panditId, CancellationToken cancellationToken = default) =>
        await reads.GetAsync(panditId, cancellationToken) is null ? throw PanditException.NotFound() : await reads.ListStepsAsync(panditId, cancellationToken);

    private Task<PanditOverview> DecideAsync(AuditActor administrator, Guid panditId, string action, string? ifMatch,
        Func<Locked, VerificationDecider, DateTimeOffset, (PanditVerification Verification, VerificationStep Step)> decide, CancellationToken cancellationToken)
    {
        var expected = PanditETag.Require(ifMatch, 'd');
        return transactions.RunAsync(new PanditCommand(administrator, action, PanditCommand.Pandit, panditId), async (unit, ct) =>
        {
            var locked = await LockAsync(unit, panditId, null, ct);
            PanditETag.RequireCurrent(expected, locked.Details.Version);
            var now = unit.Now;
            // Also a revoked membership counts: the account was linked to this Pandit once.
            var by = new VerificationDecider(administrator.UserId, locked.Members.Any(member => member.UserId == administrator.UserId));
            var (verification, step) = decide(locked, by, now);
            var saved = unit.Store.StageVerification(locked.Details, verification, now);
            unit.Store.StageStep(panditId, step);
            // Codes only, never the note: that is stored only in the history.
            unit.Record(panditId, now, Values(locked.Details.Verification, null), Values(verification, step));
            return locked.Overview(saved);
        }, cancellationToken);
    }

    // ---- active or inactive ----

    public Task<PanditOverview> ActivateAsync(AuditActor administrator, Guid panditId, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangeProviderAsync(administrator, panditId, "pandit.provider.activate", ifMatch, (locked, _) => locked.Details.Provider.Activate(locked.Details.Verification, locked.HasReachableMember), cancellationToken);

    public Task<PanditOverview> DeactivateAsync(AuditActor administrator, Guid panditId, DeactivationReason reason, string? note, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var text = PanditInput.Note(note);
        return ChangeProviderAsync(administrator, panditId, "pandit.provider.deactivate", ifMatch, (locked, now) => locked.Details.Provider.Deactivate(reason, text, administrator.UserId, now), cancellationToken);
    }

    private Task<PanditOverview> ChangeProviderAsync(AuditActor administrator, Guid panditId, string action, string? ifMatch, Func<Locked, DateTimeOffset, PanditProvider> change, CancellationToken cancellationToken)
    {
        var expected = PanditETag.Require(ifMatch, 'v');
        return transactions.RunAsync(new PanditCommand(administrator, action, PanditCommand.Pandit, panditId), async (unit, ct) =>
        {
            var locked = await LockAsync(unit, panditId, null, ct);
            PanditETag.RequireCurrent(expected, locked.Details.ProviderVersion);
            var now = unit.Now;
            var saved = unit.Store.StageProvider(locked.Details, change(locked, now), now);
            unit.Record(panditId, now, Values(locked.Details.Provider), Values(saved.Provider));
            return locked.Overview(saved);
        }, cancellationToken);
    }

    // ---- the account of a Pandit ----

    public async Task<IReadOnlyList<PanditMember>> ListMembersAsync(Guid panditId, CancellationToken cancellationToken = default)
    {
        var organizationId = await reads.FindOrganizationAsync(panditId, cancellationToken) ?? throw PanditException.NotFound();
        return [.. (await members.ListMembersAsync(organizationId, cancellationToken)).Select(member => ToDetails(panditId, member))];
    }

    public Task<PanditMember> LinkAccountAsync(AuditActor administrator, Guid panditId, Guid userId, CancellationToken cancellationToken = default)
    {
        var id = Guid.NewGuid();
        return transactions.RunAsync(new PanditCommand(administrator, "pandit.member.link", PanditCommand.Member, id), async (unit, ct) =>
        {
            var locked = await LockAsync(unit, panditId, _ => userId, ct);
            if (locked.Members.Any(member => member.UserId == userId)) throw new PanditException("member_exists", 409, "This account is or was linked already. Restore that membership instead.");
            RequireNoOtherAccount(locked);
            RequireNotVerified(locked);
            await RequireLinkableAsync(unit, locked, userId, ct);
            var now = unit.Now;
            var added = new PartnerMember(id, locked.Organization.Id, userId, PartnerRole.Owner, null, AccountIsActive: true, 1);
            unit.Members.StageNewMember(added, now);
            unit.Record(panditId, now, null, Values(added));
            return ToDetails(panditId, added);
        }, cancellationToken);
    }

    public Task<PanditMember> RevokeMemberAsync(AuditActor administrator, Guid panditId, Guid membershipId, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangeMemberAsync(administrator, panditId, membershipId, "pandit.member.revoke", ifMatch, forLink: false, (_, locked, member, now, _) =>
        {
            if (!member.IsActive) throw new PanditException("member_revoked", 409, "The membership was revoked already.");
            if (locked.Details.Provider.Status == ProviderStatus.Active) throw new PanditException("provider_is_active", 409, "Deactivate the provider before its only account is taken away.");
            return Task.FromResult<DateTimeOffset?>(now);
        }, cancellationToken);

    public Task<PanditMember> RestoreMemberAsync(AuditActor administrator, Guid panditId, Guid membershipId, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangeMemberAsync(administrator, panditId, membershipId, "pandit.member.restore", ifMatch, forLink: true, async (unit, locked, member, _, ct) =>
        {
            if (member.IsActive) throw new PanditException("member_active", 409, "The membership is active already.");
            RequireNoOtherAccount(locked);
            RequireNotVerified(locked);
            await RequireLinkableAsync(unit, locked, member.UserId, ct);
            return null;
        }, cancellationToken);

    public Task<PanditAccountReplacement> ReplaceAccountAsync(AuditActor administrator, Guid panditId, Guid membershipId, Guid userId, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var expected = PanditETag.Require(ifMatch, 'm');
        return transactions.RunAsync(new PanditCommand(administrator, "pandit.member.replace", PanditCommand.Member, membershipId), async (unit, ct) =>
        {
            var locked = await LockAsync(unit, panditId, _ => userId, ct);
            var previous = FindMember(locked.Members, membershipId);
            PanditETag.RequireCurrent(expected, previous.Version);
            if (!previous.IsActive) throw new PanditException("member_revoked", 409, "The membership was revoked already.");
            if (previous.UserId == userId) throw new PanditException("member_active", 409, "This account is linked to the Pandit already.");
            // Otherwise somebody would have verified the profile that becomes their own.
            if (locked.Details.Verification.VerifiedByUserId == userId)
                throw new PanditException("account_is_verifier", 409, "This account belongs to the administrator who verified the Pandit. Choose another account.");
            // Nor may an administrator take a verified profile over without anybody else deciding.
            if (locked.Details.Verification.Status == VerificationStatus.Verified && administrator.UserId == userId)
                throw new PanditException("replacement_own_account", 403, "An administrator cannot move a verified Pandit to the own account. Another administrator has to do it.");
            await RequireLinkableAsync(unit, locked, userId, ct);
            var now = unit.Now;
            var ended = unit.Members.StageMember(previous, previous.Role, now, now);
            // An organisation has one membership for each account. An account that was linked before gets its own one back.
            PartnerMember current;
            if (locked.Members.SingleOrDefault(member => member.UserId == userId) is { } earlier) current = unit.Members.StageMember(earlier, PartnerRole.Owner, null, now);
            else unit.Members.StageNewMember(current = new PartnerMember(Guid.NewGuid(), locked.Organization.Id, userId, PartnerRole.Owner, null, AccountIsActive: true, 1), now);
            var verification = PanditCodes.Of(locked.Details.Verification.Status);
            unit.Record(panditId, now,
                new Dictionary<string, string?> { ["userId"] = previous.UserId.ToString(), ["membershipId"] = previous.Id.ToString(), ["verificationStatus"] = verification },
                new Dictionary<string, string?> { ["userId"] = userId.ToString(), ["membershipId"] = current.Id.ToString(), ["verificationStatus"] = verification });
            return new PanditAccountReplacement(ToDetails(panditId, ended), ToDetails(panditId, current with { AccountIsActive = true }));
        }, cancellationToken);
    }

    /// <param name="administrator">Who decides.</param>
    /// <param name="panditId">The Pandit.</param>
    /// <param name="membershipId">One of its memberships.</param>
    /// <param name="action">For the audit.</param>
    /// <param name="ifMatch">The version of the membership.</param>
    /// <param name="forLink">Whether the account is locked exclusively.</param>
    /// <param name="decide">Checks the rules and returns when the membership ended, or null for an active one.</param>
    /// <param name="cancellationToken">Cancels until the commit starts.</param>
    private Task<PanditMember> ChangeMemberAsync(AuditActor administrator, Guid panditId, Guid membershipId, string action, string? ifMatch, bool forLink,
        Func<PanditUnit, Locked, PartnerMember, DateTimeOffset, CancellationToken, Task<DateTimeOffset?>> decide, CancellationToken cancellationToken)
    {
        var expected = PanditETag.Require(ifMatch, 'm');
        return transactions.RunAsync(new PanditCommand(administrator, action, PanditCommand.Member, membershipId), async (unit, ct) =>
        {
            var locked = await LockAsync(unit, panditId, current => forLink ? FindMember(current, membershipId).UserId : null, ct);
            var member = FindMember(locked.Members, membershipId);
            PanditETag.RequireCurrent(expected, member.Version);
            var now = unit.Now;
            var saved = unit.Members.StageMember(member, member.Role, await decide(unit, locked, member, now, ct), now);
            unit.Record(panditId, now, Values(member), Values(saved));
            return ToDetails(panditId, saved);
        }, cancellationToken);
    }

    private static PartnerMember FindMember(IReadOnlyList<PartnerMember> current, Guid membershipId) =>
        current.SingleOrDefault(member => member.Id == membershipId) ?? throw new PanditException("member_not_found", 404, "The membership was not found for this Pandit.");

    private static void RequireNoOtherAccount(Locked locked)
    {
        if (locked.Members.Any(member => member.IsActive)) throw new PanditException("member_limit_reached", 409, "This Pandit has an account already. Revoke that membership first.");
    }

    /// <summary>A verified Pandit without an account needs a new verification. Only an explicit replacement of the active account keeps the old one.</summary>
    private static void RequireNotVerified(Locked locked)
    {
        if (locked.Details.Verification.Status == VerificationStatus.Verified)
            throw new PanditException("pandit_is_verified", 409, "This Pandit is verified. Replace the active account, or revoke the verification before an account is linked.");
    }

    /// <summary>The account was locked exclusively by <see cref="LockAsync"/>.</summary>
    private static async Task RequireLinkableAsync(PanditUnit unit, Locked locked, Guid userId, CancellationToken cancellationToken)
    {
        switch (locked.LinkedAccountIsActive)
        {
            case null: throw new PanditException("user_not_found", 404, "The user was not found.");
            case false: throw new PanditException("user_inactive", 409, "This account is not active.");
        }
        Guid[] organizations = [.. (await unit.Members.ListActiveMembershipsAsync(userId, cancellationToken)).Select(member => member.OrganizationId)];
        // Only Pandits count: the same person may also work for a food business.
        if ((await unit.Store.ListByOrganizationsAsync(organizations, cancellationToken)).Count > 0)
            throw new PanditException("account_has_pandit", 409, "This account is linked to another Pandit.");
    }

    /// <summary>Organisation, provider, memberships, accounts, Pandit. Every command starts here, so the changes of one Pandit wait for each other.</summary>
    /// <param name="unit">The transaction.</param>
    /// <param name="panditId">The Pandit.</param>
    /// <param name="accountToLink">The account to lock exclusively, if any.</param>
    /// <param name="cancellationToken">Cancels the waiting.</param>
    private static async Task<Locked> LockAsync(PanditUnit unit, Guid panditId, Func<IReadOnlyList<PartnerMember>, Guid?>? accountToLink, CancellationToken cancellationToken)
    {
        var organizationId = await unit.Store.FindOrganizationAsync(panditId, cancellationToken) ?? throw PanditException.NotFound();
        var organization = await unit.Members.LockOrganizationAsync(organizationId, cancellationToken) ?? throw PanditException.NotFound();
        var (provider, version) = await unit.Store.LockProviderAsync(organizationId, cancellationToken) ?? throw PanditException.NotFound();
        var current = await unit.Members.LockMembersAsync(organizationId, forChange: true, cancellationToken);
        await unit.RequireActiveAdministratorAsync(cancellationToken);
        bool? linkedAccountIsActive = null;
        if (accountToLink?.Invoke(current) is { } userId)
        {
            await unit.Store.LockAccountExclusivelyAsync(userId, cancellationToken);
            linkedAccountIsActive = await unit.Members.LockAccountAsync(userId, cancellationToken);
        }
        var details = await unit.Store.LockPanditAsync(provider, version, cancellationToken) ?? throw PanditException.NotFound();
        return new Locked(details, organization, current, linkedAccountIsActive);
    }

    internal static bool IsReachable(IEnumerable<PartnerMember> current) => current.Any(member => member is { IsActive: true, AccountIsActive: true });

    private static PanditMember ToDetails(Guid panditId, PartnerMember member) => new(member.Id, panditId, member.UserId, member.IsActive, member.AccountIsActive, member.Version);

    private static Dictionary<string, string?> Values(PartnerMember member) => new() { ["userId"] = member.UserId.ToString(), ["active"] = member.IsActive ? "true" : "false" };

    private static Dictionary<string, string?> Values(PanditProvider provider) => new() { ["providerStatus"] = PanditCodes.Of(provider.Status), ["reason"] = provider.Deactivation?.Code };

    private static Dictionary<string, string?> Values(PanditVerification verification, VerificationStep? step)
    {
        var values = new Dictionary<string, string?> { ["verificationStatus"] = PanditCodes.Of(verification.Status), ["step"] = verification.Number.ToString(CultureInfo.InvariantCulture) };
        if (step?.ReasonCode is { } reason) values["reason"] = reason;
        foreach (var result in step?.Checks ?? []) values["check." + PanditCodes.Of(result.Check)] = result.Passed ? "passed" : "failed";
        return values;
    }
}
