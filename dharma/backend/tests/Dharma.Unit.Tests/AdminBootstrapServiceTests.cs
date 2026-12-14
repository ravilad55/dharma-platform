using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Auditing;
using Dharma.SharedKernel.Abstractions;
using Dharma.Unit.Tests.TestSupport;

namespace Dharma.Unit.Tests;

public sealed class AdminBootstrapServiceTests
{
    private const string Phone = "+919811111111";
    private const string OtherPhone = "+919822222222";

    private readonly RollbackIdentityDatabase database = new();
    private readonly ControllableLock distributedLock = new();
    private readonly InMemoryAdminAuditTrail adminAudit = new();
    private readonly AdminBootstrapService service;

    public AdminBootstrapServiceTests()
    {
        service = new AdminBootstrapService(database, database, distributedLock, database, adminAudit);
    }

    [Fact]
    public async Task CreatesDedicatedAdminAccount_WithOnlyTheAdminRole()
    {
        var result = await service.BootstrapAsync(Phone, " Ops Admin ");

        Assert.Equal(AdminBootstrapOutcome.Created, result.Outcome);
        Assert.True(result.Succeeded);
        var user = Assert.Single(database.Users);
        Assert.Equal(result.UserId, user.Id);
        Assert.Equal("Ops Admin", user.DisplayName);
        Assert.Equal([RoleCodes.Admin], database.RoleCodesOf(user.Id));
        Assert.Equal(0, database.ProfileCount);
        var audit = Assert.Single(database.Audits);
        Assert.Equal(("AdminBootstrap", "Success", user.Id), (audit.EventType, audit.Outcome, audit.UserId));
        Assert.DoesNotContain(Phone, audit.SafeMetadata);

        // Approved Phase 0 decision 5: the grant is also an administrative audit record.
        var adminRecord = Assert.Single(adminAudit.Entries);
        Assert.Equal((AdminBootstrapService.AuditAction, "user", user.Id.ToString(), AdminAuditOutcome.Succeeded),
            (adminRecord.Action, adminRecord.TargetType, adminRecord.TargetId, adminRecord.Outcome));
        Assert.Equal(AuditActor.SystemOperatorId, adminRecord.Actor.UserId);
        Assert.Equal(RoleCodes.Admin, adminRecord.After!["roles"]);
        Assert.DoesNotContain(adminRecord.After.Values, value => value!.Contains("98111", StringComparison.Ordinal) || value.Contains("Ops", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RepeatWithSamePhone_ChangesNothing_AndSucceeds()
    {
        var first = await service.BootstrapAsync(Phone, null);

        var second = await service.BootstrapAsync(Phone, null);

        Assert.Equal(AdminBootstrapOutcome.AlreadyBootstrapped, second.Outcome);
        Assert.True(second.Succeeded);
        Assert.Equal(first.UserId, second.UserId);
        Assert.Single(database.Users);
        Assert.Single(database.Audits, a => a.Outcome == "Skipped");
        Assert.Single(adminAudit.Entries); // the first run only; a repeat changes nothing
    }

    [Fact]
    public async Task OnceAnAdminExists_AnotherPhoneIsRefused()
    {
        await service.BootstrapAsync(Phone, null);

        var result = await service.BootstrapAsync(OtherPhone, null);

        Assert.Equal(AdminBootstrapOutcome.AdminAlreadyExists, result.Outcome);
        Assert.False(result.Succeeded);
        Assert.Single(database.Users);
        Assert.Single(database.Audits, a => a.Outcome == "Refused" && a.Reason == "AdminAlreadyExists");
        Assert.Single(adminAudit.Entries, e => e.Outcome == AdminAuditOutcome.Denied && e.Reason == "admin_already_exists");
    }

    [Fact]
    public async Task AdminCreatedOutsideBootstrap_AlsoDisablesIt()
    {
        database.SeedUser(OtherPhone, true, RoleCodes.Admin);

        var result = await service.BootstrapAsync(Phone, null);

        Assert.Equal(AdminBootstrapOutcome.AdminAlreadyExists, result.Outcome);
        Assert.Single(database.Users);
    }

    [Theory]
    [InlineData(RoleCodes.Customer)]
    [InlineData(RoleCodes.PoojaShop)]
    [InlineData(null)]
    public async Task ExistingAccount_IsNeverPromoted(string? role)
    {
        var existing = role is null ? database.SeedUser(Phone) : database.SeedUser(Phone, true, role);
        var rolesBefore = database.RoleCodesOf(existing.Id);

        var result = await service.BootstrapAsync(Phone, null);

        Assert.Equal(AdminBootstrapOutcome.ExistingAccountNotEligible, result.Outcome);
        Assert.Equal(rolesBefore, database.RoleCodesOf(existing.Id));
        Assert.DoesNotContain(RoleCodes.Admin, database.RoleCodesOf(existing.Id));
        Assert.Single(database.Audits, a => a.Outcome == "Refused" && a.Reason == "ExistingAccount");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("9876543210")]
    [InlineData("+91abc")]
    public async Task InvalidPhone_IsRejected_WithoutWrites(string? phone)
    {
        var result = await service.BootstrapAsync(phone, null);

        Assert.Equal(AdminBootstrapOutcome.InvalidInput, result.Outcome);
        Assert.Empty(database.Users);
        Assert.Empty(database.Audits);
    }

    [Fact]
    public async Task TooLongDisplayName_IsRejected()
    {
        var result = await service.BootstrapAsync(Phone, new string('a', AdminBootstrapService.MaxDisplayNameLength + 1));

        Assert.Equal(AdminBootstrapOutcome.InvalidInput, result.Outcome);
        Assert.Empty(database.Users);
    }

    [Fact]
    public async Task ConcurrentRun_IsRefused_WhileTheLockIsHeld()
    {
        distributedLock.Unavailable = true;

        var result = await service.BootstrapAsync(Phone, null);

        Assert.Equal(AdminBootstrapOutcome.Busy, result.Outcome);
        Assert.Empty(database.Users);
    }

    [Fact]
    public async Task ReusesAnExistingAdminRoleRow()
    {
        var other = database.SeedUser(OtherPhone, true, RoleCodes.Customer);
        database.GrantRole(other.Id, RoleCodes.PoojaShop);
        // An ADMIN role row that exists but is not assigned to anyone yet.
        database.GrantRole(other.Id, RoleCodes.Admin);
        database.RevokeRole(other.Id, RoleCodes.Admin);

        var result = await service.BootstrapAsync(Phone, null);

        Assert.Equal(AdminBootstrapOutcome.Created, result.Outcome);
        Assert.Equal([RoleCodes.Admin], database.RoleCodesOf(result.UserId!.Value));
    }

    [Fact]
    public async Task AuditFailure_RollsBackTheNewAccount()
    {
        database.FailAuditWrites = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.BootstrapAsync(Phone, null));

        Assert.Empty(database.Users);
    }
}
