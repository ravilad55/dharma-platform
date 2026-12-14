using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dharma.Admin.Api.Operations;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Identity.Infrastructure;
using Dharma.Infrastructure.Persistence;
using Dharma.Tests.Isolation;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Admin API host against the isolated test MySQL and Redis (docker-compose.test.yml, ports
/// 3307/6380). It creates and migrates its own uniquely named database; it can never reach the
/// development containers.
/// </summary>
public sealed class AdminMySqlFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string databaseName = $"dharma_it_admin_{Guid.NewGuid():N}";

    public CapturingOtpProvider Otp { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var (mySql, redis) = IsolatedTestInfrastructure.Resolve(databaseName);
        builder.UseEnvironment("Test");
        builder.UseSetting("ConnectionStrings:Default", mySql);
        builder.UseSetting("Redis:ConnectionString", redis);
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IOtpProvider>(Otp);
            services.AddSingleton<IAuthRateLimiter, NoOpAuthRateLimiter>();
        });
    }

    public async Task InitializeAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        if (dbContext.Database.GetDbConnection().Database != databaseName)
            throw new InvalidOperationException("Refusing to touch a database that this test run did not name.");
        await dbContext.Database.EnsureDeletedAsync();
        await dbContext.Database.MigrateAsync();
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        if (dbContext.Database.GetDbConnection().Database == databaseName)
            await dbContext.Database.EnsureDeletedAsync();
    }
}

public sealed class AdminAuthorizationMySqlTests(AdminMySqlFactory factory) : IClassFixture<AdminMySqlFactory>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const string Device = "admin-mysql-device";
    private readonly HttpClient client = factory.CreateClient();

    [Fact]
    public async Task Bootstrap_Login_Ownership_Revocation_AndFailurePersistence()
    {
        const string adminPhone = "+919600000001";
        const string ownerPhone = "+919600000002";
        const string customerPhone = "+919600000004";
        const string unknownPhone = "+919600000099";

        // First-admin bootstrap through the real command, then repeats.
        Assert.Equal(0, await new AdminBootstrapCommand(adminPhone, "Ops").RunAsync(factory.Services, TextWriter.Null));
        Assert.Equal(0, await new AdminBootstrapCommand(adminPhone, "Ops").RunAsync(factory.Services, TextWriter.Null));
        Assert.Equal(2, await new AdminBootstrapCommand(ownerPhone, null).RunAsync(factory.Services, TextWriter.Null));

        var (ownerId, ownShopId, otherShopId) = await SeedShopsAsync(ownerPhone);
        var customerId = await SeedUserAsync(customerPhone, RoleCodes.Customer);
        Assert.Equal(2, await new AdminBootstrapCommand(customerPhone, null).RunAsync(factory.Services, TextWriter.Null));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
            var customerRoles = await db.IdentityUserRoles.Where(ur => ur.UserId == customerId)
                .Join(db.IdentityRoles, ur => ur.RoleId, r => r.Id, (ur, r) => r.Code).ToListAsync();
            Assert.Equal([RoleCodes.Customer], customerRoles);

            // Approved Phase 0 decision 5: one success record for the grant, one denial per refused
            // run, none for the repeat. Actor is the system operator; no phone is stored.
            var bootstrapAudit = await db.AdminAuditEvents.AsNoTracking()
                .Where(audit => audit.Action == AdminBootstrapService.AuditAction).ToListAsync();
            Assert.Single(bootstrapAudit, audit => audit.Outcome == Dharma.SharedKernel.Abstractions.AdminAuditOutcome.Succeeded);
            Assert.Equal(2, bootstrapAudit.Count(audit => audit.Outcome == Dharma.SharedKernel.Abstractions.AdminAuditOutcome.Denied && audit.Reason == "admin_already_exists"));
            Assert.All(bootstrapAudit, audit => Assert.Equal(Dharma.SharedKernel.Abstractions.AuditActor.SystemOperatorId, audit.ActorUserId));
            Assert.All(bootstrapAudit, audit => Assert.DoesNotContain("96000000", audit.Changes ?? string.Empty, StringComparison.Ordinal));
        }

        var admin = await LoginAsync(adminPhone);
        Assert.Equal(HttpStatusCode.OK, (await Get("/api/v1/admin/shops", admin.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Get("/api/v1/product-categories", admin.AccessToken)).StatusCode);

        var owner = await LoginAsync(ownerPhone);
        Assert.Equal(HttpStatusCode.OK, (await Get($"/api/v1/partner/shops/{ownShopId}", owner.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Get($"/api/v1/partner/shops/{otherShopId}", owner.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get("/api/v1/admin/shops", owner.AccessToken)).StatusCode);

        // Removing the role in the database ends privileged access on the very next request.
        await ExecuteAsync(db => db.IdentityUserRoles.Where(ur => ur.UserId == ownerId).ExecuteDeleteAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await Get($"/api/v1/partner/shops/{ownShopId}", owner.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = owner.RefreshToken, deviceId = Device })).StatusCode);

        // Deactivation likewise.
        var adminUser = (await FindUserAsync(adminPhone))!;
        await ExecuteAsync(db => db.IdentityUsers.Where(u => u.Id == adminUser.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.IsActive, false)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Get("/api/v1/admin/shops", admin.AccessToken)).StatusCode);

        // A customer-format refresh token stored in the shared tables is refused and left untouched.
        var customerToken = await PlantCustomerRefreshTokenAsync(customerId);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = customerToken.Token, deviceId = Device })).StatusCode);
        await ExecuteAsync(async db => Assert.Null((await db.IdentityRefreshTokens.AsNoTracking().SingleAsync(t => t.TokenHash == customerToken.Hash)).ConsumedAt));

        // Unknown phone: failed attempts, lockout and audit records persist; no user is created.
        var request = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = unknownPhone, deviceId = Device });
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
        var challenge = (await request.Content.ReadFromJsonAsync<Challenge>(JsonOptions))!;
        for (var attempt = 0; attempt < 5; attempt++)
            await client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { challengeId = challenge.ChallengeId, phoneNumber = unknownPhone, otp = "123456", deviceId = Device });

        await ExecuteAsync(async db =>
        {
            var stored = await db.IdentityOtpChallenges.AsNoTracking().SingleAsync(c => c.Id == challenge.ChallengeId);
            Assert.Equal(OtpChallengeState.Locked, stored.State);
            Assert.Equal(5, stored.AttemptCount);
            Assert.Equal(5, await db.AuthAuditEvents.CountAsync(e => e.ChallengeId == challenge.ChallengeId && e.EventType == "OtpVerificationFailed"));
            Assert.False(await db.IdentityUsers.AnyAsync(u => u.PhoneNormalized == unknownPhone));
        });
    }

    private async Task<(string Token, string Hash)> PlantCustomerRefreshTokenAsync(Guid userId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IIdentityStore>();
        var tokens = scope.ServiceProvider.GetRequiredService<ITokenService>();
        var session = new Session { UserId = userId, ExpiresAt = DateTimeOffset.UtcNow.AddDays(1) };
        await store.SaveSessionAsync(session, default);
        var token = tokens.CreateRefreshToken();
        var hash = tokens.HashRefreshToken(token);
        await store.SaveRefreshTokenAsync(new RefreshTokenNode { SessionId = session.Id, FamilyId = session.FamilyId, TokenHash = hash, ExpiresAt = session.ExpiresAt }, default);
        return (token, hash);
    }

    private async Task<Guid> SeedUserAsync(string phone, string roleCode)
    {
        Guid id = Guid.NewGuid();
        await ExecuteAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            db.IdentityUsers.Add(new IdentityUserRecord { Id = id, PhoneNormalized = phone, PhoneLookupHash = phone, IsActive = true, CreatedAt = now, UpdatedAt = now });
            var role = Role.Customer.Code == roleCode ? Role.Customer : roleCode == RoleCodes.PoojaShop ? Role.PoojaShop : Role.Admin;
            if (!await db.IdentityRoles.AnyAsync(r => r.Code == roleCode))
                db.IdentityRoles.Add(new IdentityRoleRecord { Id = role.Id, Code = roleCode });
            await db.SaveChangesAsync();
            var roleId = (await db.IdentityRoles.SingleAsync(r => r.Code == roleCode)).Id;
            db.IdentityUserRoles.Add(new IdentityUserRoleRecord { UserId = id, RoleId = roleId, AssignedAt = now });
            await db.SaveChangesAsync();
        });
        return id;
    }

    private async Task<(Guid OwnerId, Guid OwnShopId, Guid OtherShopId)> SeedShopsAsync(string ownerPhone)
    {
        var ownerId = await SeedUserAsync(ownerPhone, RoleCodes.PoojaShop);
        var otherOwnerId = await SeedUserAsync("+919600000003", RoleCodes.PoojaShop);
        var ownShopId = Guid.NewGuid();
        var otherShopId = Guid.NewGuid();
        await ExecuteAsync(db =>
        {
            var now = DateTimeOffset.UtcNow;
            db.PoojaShops.AddRange(
                new PoojaShopRecord { Id = ownShopId, OwnerUserId = ownerId, Name = "Own Shop", IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now },
                new PoojaShopRecord { Id = otherShopId, OwnerUserId = otherOwnerId, Name = "Other Shop", IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now });
            return db.SaveChangesAsync();
        });
        return (ownerId, ownShopId, otherShopId);
    }

    private async Task<IdentityUserRecord?> FindUserAsync(string phone)
    {
        IdentityUserRecord? user = null;
        await ExecuteAsync(async db => user = await db.IdentityUsers.AsNoTracking().SingleOrDefaultAsync(u => u.PhoneNormalized == phone));
        return user;
    }

    private async Task ExecuteAsync(Func<DharmaDbContext, Task> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<DharmaDbContext>());
    }

    private async Task<LoginSession> LoginAsync(string phone)
    {
        var request = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = phone, deviceId = Device });
        var challenge = (await request.Content.ReadFromJsonAsync<Challenge>(JsonOptions))!;
        Assert.True(factory.Otp.TryGetOtp(phone, out var otp));
        var verify = await client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { challengeId = challenge.ChallengeId, phoneNumber = phone, otp, deviceId = Device });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        return (await verify.Content.ReadFromJsonAsync<LoginSession>(JsonOptions))!;
    }

    private Task<HttpResponseMessage> Get(string url, string accessToken)
    {
        var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return client.SendAsync(message);
    }

    private sealed record Challenge(Guid ChallengeId);
    private sealed record LoginSession(string AccessToken, string RefreshToken);
}
