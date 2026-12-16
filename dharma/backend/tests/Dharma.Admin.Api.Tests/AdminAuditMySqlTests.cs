using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Auditing;
using Dharma.Infrastructure.Persistence;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Audit and role management against the isolated MySQL test server: the audit record commits or
/// rolls back with the change, records are append-only, and concurrent demotions can never leave the
/// platform without an active administrator.
/// </summary>
public sealed class AdminAuditMySqlTests(AdminMySqlFactory factory) : IClassFixture<AdminMySqlFactory>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task RoleChangeThroughTheApi_CommitsTheAssignmentAndItsAuditRecordTogether()
    {
        const string adminPhone = "+919700100001";
        var adminId = await SeedUserAsync(adminPhone, RoleCodes.Admin);
        var targetId = await SeedUserAsync("+919700100002", RoleCodes.Customer);
        var client = factory.CreateClient();
        var token = await LoginAsync(client, adminPhone);

        using var get = await SendAsync(client, HttpMethod.Get, $"/api/v1/admin/users/{targetId}", token);
        var version = (await get.Content.ReadFromJsonAsync<AdminUserDto>(JsonOptions))!.Version;
        using var put = await SendAsync(client, HttpMethod.Put, $"/api/v1/admin/users/{targetId}/roles/POOJA_SHOP", token, version, "mysql-assign-1");
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        await ExecuteAsync(async db =>
        {
            Assert.Contains(RoleCodes.PoojaShop, await RoleCodesAsync(db, targetId));
            var audit = await db.AdminAuditEvents.AsNoTracking().SingleAsync(record => record.CorrelationId == "mysql-assign-1");
            Assert.Equal(AdminAuditOutcome.Succeeded, audit.Outcome);
            Assert.Equal(adminId, audit.ActorUserId);
            Assert.NotNull(audit.ActorSessionId);
            Assert.Equal(("identity.role.assign", "user", targetId.ToString()), (audit.Action, audit.TargetType, audit.TargetId));
            using var changes = JsonDocument.Parse(audit.Changes!);
            Assert.Equal("CUSTOMER", changes.RootElement.GetProperty("before").GetProperty("roles").GetString());
            Assert.Equal("CUSTOMER,POOJA_SHOP", changes.RootElement.GetProperty("after").GetProperty("roles").GetString());
            Assert.DoesNotContain("+9197001", audit.Changes, StringComparison.Ordinal);
            Assert.DoesNotContain(token, audit.Changes, StringComparison.Ordinal);
            Assert.True(DateTimeOffset.UtcNow - audit.OccurredAtUtc < TimeSpan.FromMinutes(5));
        });
    }

    [Fact]
    public async Task FailureAfterTheChangeWasStaged_RollsBackTheChangeAndItsSuccessRecord_AndRecordsTheFailure()
    {
        var adminId = await SeedUserAsync("+919700100011", RoleCodes.Admin);
        var targetId = await SeedUserAsync("+919700100012", RoleCodes.Customer);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
            // The store stages the real assignment, then a row that violates a foreign key, so the
            // commit fails after the change and its success record were both staged.
            var service = new RoleManagementService(
                new FailingCommitStore(new EfRoleAdministrationStore(db), db),
                scope.ServiceProvider.GetRequiredService<IShopOwnershipQuery>(),
                new EfAdminAuditTrail(db, scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>()),
                new EfTransactionBoundary(db), TimeProvider.System, NullLogger<RoleManagementService>.Instance);
            await Assert.ThrowsAnyAsync<DbUpdateException>(() => service.AssignRoleAsync(
                new AuditActor(adminId, Guid.NewGuid(), "mysql-rollback-1"), targetId, RoleCodes.PoojaShop, RoleManagementService.VersionOf([RoleCodes.Customer])));
        }

        await ExecuteAsync(async db =>
        {
            Assert.Equal([RoleCodes.Customer], await RoleCodesAsync(db, targetId));
            var records = await db.AdminAuditEvents.AsNoTracking().Where(record => record.CorrelationId == "mysql-rollback-1").ToListAsync();
            var failure = Assert.Single(records);
            Assert.Equal(AdminAuditOutcome.Failed, failure.Outcome);
            Assert.Equal("unexpected_error", failure.Reason);
        });
    }

    [Fact]
    public async Task DeniedChange_LeavesDataUnchanged_AndOnlyADeniedRecord()
    {
        var adminId = await SeedUserAsync("+919700100021", RoleCodes.Admin);
        var targetId = await SeedUserAsync("+919700100022", RoleCodes.Customer);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<IRoleManagementService>();
            var exception = await Assert.ThrowsAsync<RoleManagementException>(() => service.AssignRoleAsync(
                new AuditActor(adminId, Guid.NewGuid(), "mysql-denied-1"), targetId, RoleCodes.PoojaShop, "r1-stale"));
            Assert.Equal(412, exception.Status);
        }

        await ExecuteAsync(async db =>
        {
            Assert.Equal([RoleCodes.Customer], await RoleCodesAsync(db, targetId));
            var record = await db.AdminAuditEvents.AsNoTracking().SingleAsync(audit => audit.CorrelationId == "mysql-denied-1");
            Assert.Equal((AdminAuditOutcome.Denied, "version_mismatch"), (record.Outcome, record.Reason));
        });
    }

    [Fact]
    public async Task AuditRecords_CannotBeModifiedOrDeleted()
    {
        var adminId = await SeedUserAsync("+919700100031", RoleCodes.Admin);
        var targetId = await SeedUserAsync("+919700100032", RoleCodes.Customer);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IRoleManagementService>().AssignRoleAsync(
                new AuditActor(adminId, Guid.NewGuid(), "mysql-immutable-1"), targetId, RoleCodes.PoojaShop, RoleManagementService.VersionOf([RoleCodes.Customer]));
        }

        await ExecuteAsync(async db =>
        {
            var record = await db.AdminAuditEvents.SingleAsync(audit => audit.CorrelationId == "mysql-immutable-1");
            record.Outcome = AdminAuditOutcome.Failed;
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        });
        await ExecuteAsync(async db =>
        {
            db.AdminAuditEvents.Remove(await db.AdminAuditEvents.SingleAsync(audit => audit.CorrelationId == "mysql-immutable-1"));
            Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        });
        await ExecuteAsync(async db =>
            Assert.Equal(AdminAuditOutcome.Succeeded, (await db.AdminAuditEvents.AsNoTracking().SingleAsync(audit => audit.CorrelationId == "mysql-immutable-1")).Outcome));
    }

    /// <summary>
    /// Approved Phase 0 decision 1: scripts/db/runtime-user-grants.sql, applied to a real MySQL user
    /// on the isolated server, leaves that user unable to update or delete audit records while the
    /// application's normal reads, inserts, updates and row locks keep working.
    /// </summary>
    [Fact]
    public async Task RuntimeDatabaseUser_CanAppendAuditRecords_ButNeverUpdateOrDeleteThem()
    {
        string rootConnection;
        await using (var scope = factory.Services.CreateAsyncScope())
            rootConnection = scope.ServiceProvider.GetRequiredService<DharmaDbContext>().Database.GetConnectionString()!;
        var database = new MySqlConnectionStringBuilder(rootConnection).Database;
        var user = $"dharma_rt_{Guid.NewGuid():N}"[..30];
        // Test-only credential for a throwaway user on the isolated server; it is never logged.
        var password = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));

        await using var root = new MySqlConnection(rootConnection);
        await root.OpenAsync();
        try
        {
            foreach (var statement in SqlScript.Statements(await File.ReadAllTextAsync(SqlScript.Locate("scripts/db/runtime-user-grants.sql"))))
                await ExecuteSqlAsync(root, statement);
            await ExecuteSqlAsync(root, $"CREATE USER '{user}'@'%' IDENTIFIED BY '{password}'");
            // An over-broad grant that the procedure must narrow.
            await ExecuteSqlAsync(root, $"GRANT SELECT, INSERT, UPDATE, DELETE ON `{database}`.* TO '{user}'@'%'");
            await ExecuteSqlAsync(root, $"CALL dharma_grant_runtime_privileges('{database}', '{user}', '%')");

            var runtime = new MySqlConnectionStringBuilder(rootConnection) { UserID = user, Password = password, Database = database }.ConnectionString;
            await using var app = new MySqlConnection(runtime);
            await app.OpenAsync();

            var id = Guid.NewGuid().ToString();
            await ExecuteSqlAsync(app, "INSERT INTO admin_audit_events (Id, OccurredAtUtc, ActorUserId, Action, TargetType, TargetId, Outcome, CorrelationId) " +
                $"VALUES ('{id}', UTC_TIMESTAMP(6), '{Guid.NewGuid()}', 'test.grant.check', 'user', 'x', 'Succeeded', 'grants-1')");
            await using (var count = new MySqlCommand($"SELECT COUNT(*) FROM admin_audit_events WHERE Id = '{id}'", app))
                Assert.Equal(1L, Convert.ToInt64(await count.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture));

            var update = await Assert.ThrowsAsync<MySqlException>(() => ExecuteSqlAsync(app, $"UPDATE admin_audit_events SET Outcome = 'Failed' WHERE Id = '{id}'"));
            Assert.Equal(MySqlErrorCode.TableAccessDenied, update.ErrorCode);
            var delete = await Assert.ThrowsAsync<MySqlException>(() => ExecuteSqlAsync(app, $"DELETE FROM admin_audit_events WHERE Id = '{id}'"));
            Assert.Equal(MySqlErrorCode.TableAccessDenied, delete.ErrorCode);

            // Other tables stay fully usable, including the role-change row lock.
            await ExecuteSqlAsync(app, "UPDATE roles SET Description = Description WHERE Code = 'ADMIN'");
            await ExecuteSqlAsync(app, "DELETE FROM user_roles WHERE UserId = 'no-such-user'");
            await using (var transaction = await app.BeginTransactionAsync())
            {
                await using var lockCommand = new MySqlCommand("SELECT Id FROM roles WHERE Code = 'ADMIN' FOR UPDATE", app, transaction);
                await lockCommand.ExecuteScalarAsync();
                await transaction.RollbackAsync();
            }
        }
        finally
        {
            await ExecuteSqlAsync(root, $"DROP USER IF EXISTS '{user}'@'%'");
        }
    }

    private static async Task ExecuteSqlAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConcurrentDemotions_NeverLeaveTheLastActiveAdminRemoved(bool selfDemotion)
    {
        // Each round starts from exactly two active administrators and no others.
        for (var round = 0; round < 3; round++)
        {
            await ExecuteAsync(async db =>
            {
                var adminRoleId = (await db.IdentityRoles.SingleOrDefaultAsync(role => role.Code == RoleCodes.Admin))?.Id;
                if (adminRoleId is not null)
                    await db.IdentityUsers.Where(user => db.IdentityUserRoles.Any(ur => ur.UserId == user.Id && ur.RoleId == adminRoleId))
                        .ExecuteUpdateAsync(set => set.SetProperty(user => user.IsActive, false));
            });
            var a = await SeedUserAsync($"+9197002{(selfDemotion ? 1 : 2)}{round}001", RoleCodes.Admin);
            var b = await SeedUserAsync($"+9197002{(selfDemotion ? 1 : 2)}{round}002", RoleCodes.Admin);
            var adminVersion = RoleManagementService.VersionOf([RoleCodes.Admin]);

            var results = await Task.WhenAll(
                AttemptAsync(new AuditActor(a, Guid.NewGuid(), $"race-{selfDemotion}-{round}-a"), selfDemotion ? a : b, adminVersion),
                AttemptAsync(new AuditActor(b, Guid.NewGuid(), $"race-{selfDemotion}-{round}-b"), selfDemotion ? b : a, adminVersion));

            Assert.Equal(1, results.Count(code => code == "ok"));
            Assert.Contains(results, code => code == (selfDemotion ? "last_admin" : "actor_not_admin"));
            await ExecuteAsync(async db =>
            {
                var remaining = await db.IdentityUserRoles
                    .Join(db.IdentityRoles, ur => ur.RoleId, role => role.Id, (ur, role) => new { ur.UserId, role.Code })
                    .Join(db.IdentityUsers, x => x.UserId, user => user.Id, (x, user) => new { x.Code, user.IsActive, user.Id })
                    .CountAsync(x => x.Code == RoleCodes.Admin && x.IsActive);
                Assert.Equal(1, remaining);
            });
        }
    }

    private async Task<string> AttemptAsync(AuditActor actor, Guid targetId, string version)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        try
        {
            await scope.ServiceProvider.GetRequiredService<IRoleManagementService>().RemoveRoleAsync(actor, targetId, RoleCodes.Admin, version);
            return "ok";
        }
        catch (RoleManagementException exception)
        {
            return exception.Code;
        }
    }

    /// <summary>Stages the real assignment, then a row whose foreign key cannot be satisfied.</summary>
    private sealed class FailingCommitStore(IRoleAdministrationStore inner, DharmaDbContext db) : IRoleAdministrationStore
    {
        public Task<IAsyncDisposable> LockRoleAssignmentsAsync(CancellationToken cancellationToken) => inner.LockRoleAssignmentsAsync(cancellationToken);
        public Task<UserAccessSnapshot?> GetUserAccessAsync(Guid userId, CancellationToken cancellationToken) => inner.GetUserAccessAsync(userId, cancellationToken);
        public Task<bool> RoleAssignmentLockRowExistsAsync(CancellationToken cancellationToken) => inner.RoleAssignmentLockRowExistsAsync(cancellationToken);
        public Task<LockedUserAccess?> GetUserAccessForShareAsync(Guid userId, CancellationToken cancellationToken) => inner.GetUserAccessForShareAsync(userId, cancellationToken);
        public Task<IReadOnlyList<UserSummarySnapshot>> GetUserSummariesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) => inner.GetUserSummariesAsync(userIds, cancellationToken);
        public Task<UserAccessPage> ListUsersAsync(AdminUserQuery query, CancellationToken cancellationToken) => inner.ListUsersAsync(query, cancellationToken);
        public Task<int> CountActiveUsersWithRoleAsync(string roleCode, CancellationToken cancellationToken) => inner.CountActiveUsersWithRoleAsync(roleCode, cancellationToken);
        public Task StageRoleRemovalAsync(Guid userId, Role role, CancellationToken cancellationToken) => inner.StageRoleRemovalAsync(userId, role, cancellationToken);

        public async Task StageRoleAssignmentAsync(Guid userId, Role role, DateTimeOffset assignedAt, CancellationToken cancellationToken)
        {
            await inner.StageRoleAssignmentAsync(userId, role, assignedAt, cancellationToken);
            db.IdentityUserRoles.Add(new IdentityUserRoleRecord { UserId = Guid.NewGuid(), RoleId = Role.Customer.Id, AssignedAt = assignedAt });
        }
    }

    private async Task<Guid> SeedUserAsync(string phone, string roleCode)
    {
        var id = Guid.NewGuid();
        await ExecuteAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            db.IdentityUsers.Add(new IdentityUserRecord { Id = id, PhoneNormalized = phone, PhoneLookupHash = phone, DisplayName = "Seeded", IsActive = true, CreatedAt = now, UpdatedAt = now });
            var role = roleCode == RoleCodes.Admin ? Role.Admin : roleCode == RoleCodes.PoojaShop ? Role.PoojaShop : Role.Customer;
            if (!await db.IdentityRoles.AnyAsync(r => r.Code == roleCode))
                db.IdentityRoles.Add(new IdentityRoleRecord { Id = role.Id, Code = role.Code, Description = role.Description });
            await db.SaveChangesAsync();
            var roleId = (await db.IdentityRoles.SingleAsync(r => r.Code == roleCode)).Id;
            db.IdentityUserRoles.Add(new IdentityUserRoleRecord { UserId = id, RoleId = roleId, AssignedAt = now });
            // The rollback test's failing row references the CUSTOMER role, so make sure it exists.
            if (!await db.IdentityRoles.AnyAsync(r => r.Code == RoleCodes.Customer) && roleCode != RoleCodes.Customer)
                db.IdentityRoles.Add(new IdentityRoleRecord { Id = Role.Customer.Id, Code = Role.Customer.Code, Description = Role.Customer.Description });
            await db.SaveChangesAsync();
        });
        return id;
    }

    private static async Task<string[]> RoleCodesAsync(DharmaDbContext db, Guid userId) =>
        (await db.IdentityUserRoles.AsNoTracking().Where(ur => ur.UserId == userId)
            .Join(db.IdentityRoles.AsNoTracking(), ur => ur.RoleId, role => role.Id, (ur, role) => role.Code).ToListAsync())
        .Order(StringComparer.Ordinal).ToArray();

    private async Task ExecuteAsync(Func<DharmaDbContext, Task> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<DharmaDbContext>());
    }

    private async Task<string> LoginAsync(HttpClient client, string phone)
    {
        var request = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = phone, deviceId = "audit-mysql" });
        var challenge = await request.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.True(factory.Otp.TryGetOtp(phone, out var otp));
        var verify = await client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { challengeId = challenge.GetProperty("challengeId").GetGuid(), phoneNumber = phone, otp, deviceId = "audit-mysql" });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        return (await verify.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("accessToken").GetString()!;
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string url, string token, string? ifMatch = null, string? correlationId = null)
    {
        var message = new HttpRequestMessage(method, url);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (ifMatch is not null) message.Headers.TryAddWithoutValidation("If-Match", $"\"{ifMatch}\"");
        if (correlationId is not null) message.Headers.Add("X-Correlation-ID", correlationId);
        return client.SendAsync(message);
    }
}

/// <summary>Runs repository SQL files written for the mysql client (DELIMITER aware).</summary>
internal static class SqlScript
{
    public static string Locate(string relativePath)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException($"Could not find {relativePath} above {AppContext.BaseDirectory}.");
    }

    public static IEnumerable<string> Statements(string script)
    {
        var delimiter = ";";
        var current = new System.Text.StringBuilder();
        foreach (var rawLine in script.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var trimmed = line.Trim();
            if (current.Length == 0 && (trimmed.Length == 0 || trimmed.StartsWith("--", StringComparison.Ordinal))) continue;
            if (trimmed.StartsWith("DELIMITER ", StringComparison.OrdinalIgnoreCase))
            {
                delimiter = trimmed["DELIMITER ".Length..].Trim();
                continue;
            }
            if (trimmed.EndsWith(delimiter, StringComparison.Ordinal))
            {
                current.AppendLine(line.TrimEnd()[..^delimiter.Length]);
                yield return current.ToString();
                current.Clear();
            }
            else current.AppendLine(line);
        }
        if (current.ToString().Trim().Length > 0) yield return current.ToString();
    }
}
