using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Identity.Infrastructure;
using Dharma.Infrastructure.Auditing;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dharma.Unit.Tests;

public sealed class AuditRedactionTests
{
    private static readonly AuditActor Actor = new(Guid.NewGuid(), Guid.NewGuid(), "corr-1");

    [Theory]
    [InlineData("password")]
    [InlineData("newPassword")]
    [InlineData("otp")]
    [InlineData("otpCode")]
    [InlineData("refreshToken")]
    [InlineData("access_token")]
    [InlineData("Authorization")]
    [InlineData("clientSecret")]
    [InlineData("apiKey")]
    [InlineData("signingKey")]
    [InlineData("codeHash")]
    public void CredentialKeys_AreRedacted_WhateverTheValue(string key)
    {
        var sanitized = AuditRedaction.Sanitize(new Dictionary<string, string?> { [key] = "123456" })!;
        Assert.Equal(AuditRedaction.Redacted, sanitized[key]);
    }

    [Theory]
    [InlineData("eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.c2lnbmF0dXJl")]
    [InlineData("Bearer abc.def.ghi")]
    [InlineData("adm.q3Jx5o0Fz0t2mXbq3Jx5o0Fz0t2mXbq3Jx5o0Fz0t2mXbq3Jx5o0Fz0t2mXb+/==")]
    [InlineData("9F86D081884C7D659A2FEAA0C55AD015A3BF4F1B2B0B822CD15D6C15B0F00A08")]
    public void CredentialLookingValues_AreRedacted_UnderAnyKey(string value)
    {
        var sanitized = AuditRedaction.Sanitize(new Dictionary<string, string?> { ["note"] = value })!;
        Assert.Equal(AuditRedaction.Redacted, sanitized["note"]);
    }

    [Theory]
    [InlineData("ADMIN,POOJA_SHOP")]
    [InlineData("Pooja Shop Thane")]
    [InlineData("3f2504e0-4f89-11d3-9a0c-0305e82c3301")]
    [InlineData("")]
    public void OrdinaryValues_AndGuids_AreKept(string value)
    {
        var sanitized = AuditRedaction.Sanitize(new Dictionary<string, string?> { ["roles"] = value })!;
        Assert.Equal(value, sanitized["roles"]);
    }

    [Fact]
    public void LongValues_AreTruncated_AndOversizedRecordsRefused()
    {
        var sanitized = AuditRedaction.Sanitize(new Dictionary<string, string?> { ["name"] = string.Concat(Enumerable.Repeat("pooja ", 120)) })!;
        Assert.Equal(AuditRedaction.MaxValueLength, sanitized["name"]!.Length);
        var tooMany = Enumerable.Range(0, AuditRedaction.MaxEntries + 1).ToDictionary(i => $"k{i}", _ => (string?)"v");
        Assert.Throws<ArgumentException>(() => AuditRedaction.Sanitize(tooMany));
    }

    [Fact]
    public void Entry_RequiresAnActor_CodesNotFreeText_AndStoresUtc()
    {
        var local = new DateTimeOffset(2026, 12, 14, 18, 0, 0, TimeSpan.FromHours(5.5));
        var entry = AdminAuditEntry.Create(Actor, "identity.role.assign", "user", Guid.NewGuid().ToString(), AdminAuditOutcome.Succeeded, local);
        Assert.Equal(TimeSpan.Zero, entry.OccurredAtUtc.Offset);
        Assert.Equal(local.UtcDateTime, entry.OccurredAtUtc.UtcDateTime);

        Assert.Throws<ArgumentException>(() => AdminAuditEntry.Create(Actor with { UserId = Guid.Empty }, "identity.role.assign", "user", "x", AdminAuditOutcome.Succeeded, local));
        Assert.Throws<ArgumentException>(() => AdminAuditEntry.Create(Actor, "Assign role to +919876543210", "user", "x", AdminAuditOutcome.Succeeded, local));
        Assert.Throws<ArgumentException>(() => AdminAuditEntry.Create(Actor, "identity.role.assign", "user", "x", AdminAuditOutcome.Denied, local, reason: "otp was 123456"));
        Assert.Throws<ArgumentException>(() => AdminAuditEntry.Create(Actor, "identity.role.assign", "User Table", "x", AdminAuditOutcome.Succeeded, local));
    }

    [Fact]
    public void Mapping_WritesRedactedJson_AndNullsAnEmptySession()
    {
        var entry = AdminAuditEntry.Create(Actor with { SessionId = Guid.Empty }, "identity.role.assign", "user", "u1", AdminAuditOutcome.Succeeded, DateTimeOffset.UtcNow,
            before: new Dictionary<string, string?> { ["roles"] = "CUSTOMER", ["otp"] = "123456" });
        var record = AdminAuditMapping.ToRecord(entry);
        Assert.Null(record.ActorSessionId);
        Assert.Contains("\"roles\":\"CUSTOMER\"", record.Changes, StringComparison.Ordinal);
        Assert.DoesNotContain("123456", record.Changes, StringComparison.Ordinal);
    }
}

public sealed class RoleManagementServiceTests
{
    [Fact]
    public void Version_DependsOnlyOnTheRoleSet_AndPhonesAreMasked()
    {
        Assert.Equal(RoleManagementService.VersionOf(["ADMIN", "CUSTOMER"]), RoleManagementService.VersionOf(["CUSTOMER", "ADMIN"]));
        Assert.NotEqual(RoleManagementService.VersionOf(["CUSTOMER"]), RoleManagementService.VersionOf(["CUSTOMER", "POOJA_SHOP"]));
        Assert.Equal("+91******3210", RoleManagementService.MaskPhone("+919876543210"));
        Assert.Equal("****", RoleManagementService.MaskPhone("+123"));
    }

    [Theory]
    [InlineData("+919876543210", "+919876543210", null)]
    [InlineData("Ravi", null, "Ravi")]
    [InlineData("  ", null, null)]
    public void Query_SplitsPhoneAndNameSearches(string search, string? phone, string? name)
    {
        var query = AdminUserQuery.Create(search: search);
        Assert.Equal((phone, name), (query.PhoneSearch, query.NameSearch));
    }

    [Theory]
    [InlineData(0, 20, null, null)]
    [InlineData(1, 101, null, null)]
    [InlineData(1, 20, "ROOT", null)]
    [InlineData(1, 20, null, "phone")]
    public void Query_RejectsInvalidInput(int page, int pageSize, string? role, string? sort)
    {
        var exception = Assert.Throws<RoleManagementException>(() => AdminUserQuery.Create(page, pageSize, role: role, sort: sort));
        Assert.Equal(400, exception.Status);
    }

    [Fact]
    public async Task AFailedAuditWrite_NeverHidesTheOriginalRefusal()
    {
        using var store = new InMemoryIdentityStore();
        var admin = await SeedAsync(store, "+919800000001", Role.Admin);
        var service = new RoleManagementService(store, new NoShops(), new ThrowingAuditTrail(), new NoOpTransactionBoundary(), TimeProvider.System, NullLogger<RoleManagementService>.Instance);

        var exception = await Assert.ThrowsAsync<RoleManagementException>(() =>
            service.AssignRoleAsync(new AuditActor(admin, Guid.NewGuid(), "c"), admin, RoleCodes.PoojaShop, "r1-x"));
        Assert.Equal("self_grant_forbidden", exception.Code);
    }

    [Fact]
    public async Task AnUnexpectedFailure_IsAuditedAsFailed_AndRethrown()
    {
        using var inner = new InMemoryIdentityStore();
        var admin = await SeedAsync(inner, "+919800000011", Role.Admin);
        var target = await SeedAsync(inner, "+919800000012", Role.Customer);
        var trail = new InMemoryAdminAuditTrail();
        var service = new RoleManagementService(new ExplodingStore(inner), new NoShops(), trail, new NoOpTransactionBoundary(), TimeProvider.System, NullLogger<RoleManagementService>.Instance);

        await Assert.ThrowsAsync<TimeoutException>(() =>
            service.AssignRoleAsync(new AuditActor(admin, Guid.NewGuid(), "c"), target, RoleCodes.PoojaShop, RoleManagementService.VersionOf([RoleCodes.Customer])));
        var record = Assert.Single(trail.Entries);
        Assert.Equal((AdminAuditOutcome.Failed, "unexpected_error"), (record.Outcome, record.Reason));
    }

    private static async Task<Guid> SeedAsync(InMemoryIdentityStore store, string phone, Role role)
    {
        var user = new User { Phone = new PhoneNumber(phone) };
        await store.SaveUserAsync(user, default);
        await store.SaveRoleAsync(role, default);
        await store.SaveUserRoleAsync(new UserRole { UserId = user.Id, RoleId = role.Id }, default);
        return user.Id;
    }

    private sealed class ThrowingAuditTrail : IAdminAuditTrail
    {
        public void Stage(AdminAuditEntry entry) => throw new InvalidOperationException("audit store down");
        public Task WriteIndependentlyAsync(AdminAuditEntry entry, CancellationToken cancellationToken = default) => throw new InvalidOperationException("audit store down");
    }

    private sealed class ExplodingStore(IRoleAdministrationStore inner) : IRoleAdministrationStore
    {
        public Task<IAsyncDisposable> LockRoleAssignmentsAsync(CancellationToken cancellationToken) => inner.LockRoleAssignmentsAsync(cancellationToken);
        public Task<UserAccessSnapshot?> GetUserAccessAsync(Guid userId, CancellationToken cancellationToken) => inner.GetUserAccessAsync(userId, cancellationToken);
        public Task<bool> RoleAssignmentLockRowExistsAsync(CancellationToken cancellationToken) => inner.RoleAssignmentLockRowExistsAsync(cancellationToken);
        public Task<LockedUserAccess?> GetUserAccessForShareAsync(Guid userId, CancellationToken cancellationToken) => inner.GetUserAccessForShareAsync(userId, cancellationToken);
        public Task<IReadOnlyList<UserSummarySnapshot>> GetUserSummariesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) => inner.GetUserSummariesAsync(userIds, cancellationToken);
        public Task<UserAccessPage> ListUsersAsync(AdminUserQuery query, CancellationToken cancellationToken) => inner.ListUsersAsync(query, cancellationToken);
        public Task<int> CountActiveUsersWithRoleAsync(string roleCode, CancellationToken cancellationToken) => inner.CountActiveUsersWithRoleAsync(roleCode, cancellationToken);
        public Task StageRoleAssignmentAsync(Guid userId, Role role, DateTimeOffset assignedAt, CancellationToken cancellationToken) => throw new TimeoutException("database timeout");
        public Task StageRoleRemovalAsync(Guid userId, Role role, CancellationToken cancellationToken) => throw new TimeoutException("database timeout");
    }
}

internal sealed class NoShops : IShopOwnershipQuery
{
    public Task<int> CountShopsOwnedByAsync(Guid userId, CancellationToken cancellationToken = default) => Task.FromResult(0);
}
