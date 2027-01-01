using Dharma.Infrastructure.Auditing;
using Dharma.Infrastructure.Persistence;
using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Admin.Api.Tests;

/// <summary>Commands about the same Pandit or the same account at the same moment, on real MySQL. They meet at a lock that the test holds.</summary>
public sealed class PanditProviderConcurrencyMySqlTests(FoodFixture fixture) : IClassFixture<FoodFixture>
{
    private static readonly VerificationCheckResult[] AllPassed = [.. Enum.GetValues<VerificationCheck>().Select(check => new VerificationCheckResult(check, true))];
    private static readonly PanditRegistration Registration = new("Asha Ramesh Joshi", new PanditProfile("Asha Joshi", null, 12, "Pune", "Maharashtra", ["Marathi", "संस्कृत"]));

    /// <summary>The real Pandit services on the database of the food host, which lends users, connections and the look at waiting locks.</summary>
    private sealed class PanditHost : IAsyncDisposable
    {
        private readonly ServiceProvider provider;

        private PanditHost(FoodHost food, string connectionString)
        {
            Food = food;
            var version = ServerVersion.AutoDetect(connectionString);
            var services = new ServiceCollection();
            services.AddSingleton(TimeProvider.System);
            services.AddLogging();
            services.AddDbContext<DharmaDbContext>(options => options.UseMySql(connectionString, version));
            services.AddScoped<ITransactionBoundary, EfTransactionBoundary>();
            services.AddScoped<IAdminAuditTrail, EfAdminAuditTrail>();
            services.AddScoped<PartnerLockOrder>();
            services.AddScoped<IPartnerMembers, EfPartnerMembers>();
            services.AddScoped<IPanditStore, EfPanditStore>();
            services.AddScoped<IPoojaStore, EfPoojaStore>();
            services.AddScoped<IPoojaCatalogue, EfPoojaCatalogue>();
            services.AddScoped<IRetailProductReferences, EfRetailProductReferences>();
            services.AddScoped<IPanditScheduleStore, EfPanditScheduleStore>();
            services.AddScoped<IPanditReservedTimes, NoPanditReservedTimes>();
            services.AddScoped<IPanditTransactions, EfPanditTransactions>();
            services.AddScoped<IPanditAdministrationService, PanditAdministrationService>();
            provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        }

        public static async Task<PanditHost> CreateAsync(FoodFixture fixture) => new(await FoodHost.CreateAsync(fixture), fixture.Database.ConnectionString);

        public FoodHost Food { get; }

        public async Task<T> CallAsync<T>(Func<IPanditAdministrationService, AuditActor, Task<T>> call)
        {
            await using var scope = provider.CreateAsyncScope();
            return await call(scope.ServiceProvider.GetRequiredService<IPanditAdministrationService>(), Food.Admin);
        }

        public async Task<PanditDetails> CreatePanditAsync() => (await CallAsync((service, admin) => service.CreateAsync(admin, Registration))).Details;

        public async Task<(PanditDetails Details, PanditMember Member)> LinkedAsync()
        {
            var pandit = await CreatePanditAsync();
            var user = await Food.AddUserAsync();
            return (pandit, await CallAsync((service, admin) => service.LinkAccountAsync(admin, pandit.Id, user)));
        }

        /// <summary>Holds the row until all calls wait, and returns "ok" or the code of the refusal for each.</summary>
        public async Task<string[]> RaceAsync(string heldRow, params Func<IPanditAdministrationService, AuditActor, Task>[] calls)
        {
            await using var holder = await Food.ConnectAsync();
            await using var transaction = await holder.BeginTransactionAsync();
            await ShopMigrationKit.ExecuteAsync(holder, transaction, heldRow + " FOR UPDATE");
            var running = calls.Select(call => Task.Run(() => OutcomeAsync(call))).ToArray();
            await Food.WaitForWaitersAsync(calls.Length);
            await transaction.RollbackAsync();
            return await Task.WhenAll(running);
        }

        public async Task<string> OutcomeAsync(Func<IPanditAdministrationService, AuditActor, Task> call)
        {
            try
            {
                return await CallAsync(async (service, admin) =>
                {
                    await call(service, admin);
                    return "ok";
                });
            }
            catch (PanditException refusal)
            {
                return refusal.Code;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await provider.DisposeAsync();
            await Food.DisposeAsync();
        }
    }

    private static string Row(PanditDetails pandit) => $"SELECT `Id` FROM `partner_organizations` WHERE `Id` = '{pandit.Provider.OrganizationId}'";

    [Fact]
    public async Task TwoDecisionsAboutTheSameVerification_OnlyOneCounts_AndTheHistoryHasNoGap()
    {
        await using var host = await PanditHost.CreateAsync(fixture);
        for (var round = 0; round < 3; round++)
        {
            var (pandit, _) = await host.LinkedAsync();
            var tag = PanditETag.Pandit(pandit.Version);
            var outcomes = await host.RaceAsync(Row(pandit),
                (service, admin) => service.VerifyAsync(admin, pandit.Id, AllPassed, null, tag),
                (service, admin) => service.RejectAsync(admin, pandit.Id, VerificationRejectionReason.PhoneNotConfirmed, [], null, tag));
            Assert.Equal(["ok", "version_mismatch"], outcomes.Order(StringComparer.Ordinal));
            var stored = await host.CallAsync((service, _) => service.GetAsync(pandit.Id));
            var steps = await host.CallAsync((service, _) => service.ListVerificationStepsAsync(pandit.Id));
            Assert.Equal([1, 2], steps.Select(step => step.Number));
            Assert.Equal((steps[^1].To, outcomes[0] == "ok" ? VerificationStatus.Verified : VerificationStatus.Rejected), (stored.Details.Verification.Status, stored.Details.Verification.Status));
            Assert.Equal(["Marathi", "संस्कृत"], stored.Details.Profile.Languages);
        }
    }

    [Fact]
    public async Task TwoAccountsForTheSamePandit_OnlyOneIsLinked()
    {
        await using var host = await PanditHost.CreateAsync(fixture);
        var pandit = await host.CreatePanditAsync();
        var (a, b) = (await host.Food.AddUserAsync(), await host.Food.AddUserAsync());
        var outcomes = await host.RaceAsync(Row(pandit), (service, admin) => service.LinkAccountAsync(admin, pandit.Id, a), (service, admin) => service.LinkAccountAsync(admin, pandit.Id, b));
        Assert.Equal(["member_limit_reached", "ok"], outcomes.Order(StringComparer.Ordinal));
        Assert.Single(await host.CallAsync((service, _) => service.ListMembersAsync(pandit.Id)));
    }

    /// <summary>Different Pandits have different organisations, so only the lock on the account keeps them apart.</summary>
    [Fact]
    public async Task TheSameAccountForTwoPandits_IsLinkedOnce()
    {
        await using var host = await PanditHost.CreateAsync(fixture);
        for (var round = 0; round < 3; round++)
        {
            var (first, second) = (await host.CreatePanditAsync(), await host.CreatePanditAsync());
            var user = await host.Food.AddUserAsync();
            var outcomes = await host.RaceAsync($"SELECT `Id` FROM `users` WHERE `Id` = '{user}'",
                (service, admin) => service.LinkAccountAsync(admin, first.Id, user), (service, admin) => service.LinkAccountAsync(admin, second.Id, user));
            Assert.Equal(["account_has_pandit", "ok"], outcomes.Order(StringComparer.Ordinal));
            Assert.Equal("1", (await host.Food.RowsAsync($"SELECT COUNT(*) FROM `partner_memberships` WHERE `UserId` = '{user}' AND `Status` = 'Active'"))[0][0]);
        }
    }

    [Fact]
    public async Task ActivatingAndTakingTheAccountAway_NeverLeavesAnActiveProviderWithoutAnAccount()
    {
        await using var host = await PanditHost.CreateAsync(fixture);
        for (var round = 0; round < 3; round++)
        {
            var (pandit, member) = await host.LinkedAsync();
            var verified = (await host.CallAsync((service, admin) => service.VerifyAsync(admin, pandit.Id, AllPassed, null, PanditETag.Pandit(pandit.Version)))).Details;
            var outcomes = await host.RaceAsync(Row(pandit),
                (service, admin) => service.ActivateAsync(admin, pandit.Id, PanditETag.Provider(verified.ProviderVersion)),
                (service, admin) => service.RevokeMemberAsync(admin, pandit.Id, member.Id, PanditETag.Member(member.Version)));
            var stored = await host.CallAsync((service, _) => service.GetAsync(pandit.Id));
            if (outcomes[0] == "ok")
            {
                Assert.Equal("provider_is_active", outcomes[1]);
                Assert.Empty(stored.Missing);
            }
            else
            {
                Assert.Equal(["account_required", "ok"], outcomes);
                Assert.Equal(["provider_inactive", "no_active_member"], stored.Missing);
            }
        }
    }

    [Fact]
    public async Task ActivatingAndRevokingTheVerification_LeaveNeitherChangeLost()
    {
        await using var host = await PanditHost.CreateAsync(fixture);
        var (pandit, _) = await host.LinkedAsync();
        var verified = (await host.CallAsync((service, admin) => service.VerifyAsync(admin, pandit.Id, AllPassed, null, PanditETag.Pandit(pandit.Version)))).Details;
        var outcomes = await host.RaceAsync(Row(pandit),
            (service, admin) => service.ActivateAsync(admin, pandit.Id, PanditETag.Provider(verified.ProviderVersion)),
            (service, admin) => service.RevokeVerificationAsync(admin, pandit.Id, VerificationRevocationReason.QualityConcern, null, PanditETag.Pandit(verified.Version)));
        Assert.Equal("ok", outcomes[1]);
        Assert.True(outcomes[0] is "ok" or "verification_required", outcomes[0]);
        var stored = await host.CallAsync((service, _) => service.GetAsync(pandit.Id));
        Assert.Equal((outcomes[0] == "ok" ? ProviderStatus.Active : ProviderStatus.Inactive, VerificationStatus.Revoked), (stored.Details.Provider.Status, stored.Details.Verification.Status));
        Assert.Contains("not_verified", stored.Missing);
    }

    /// <summary>A lock that does not come in time saves nothing, and says so in the answer and in the audit.</summary>
    [Fact]
    public async Task ALockThatIsHeldTooLong_ChangesNothing_AndIsRecordedAsFailed()
    {
        await using var host = await PanditHost.CreateAsync(fixture);
        var (pandit, _) = await host.LinkedAsync();
        await using (var holder = await host.Food.ConnectAsync())
        {
            await using var transaction = await holder.BeginTransactionAsync();
            await ShopMigrationKit.ExecuteAsync(holder, transaction, Row(pandit) + " FOR UPDATE");
            Assert.Equal("pandit_busy", await host.OutcomeAsync((service, admin) => service.VerifyAsync(admin, pandit.Id, AllPassed, null, PanditETag.Pandit(pandit.Version))));
            await transaction.RollbackAsync();
        }
        Assert.Equal(["pandit.create Succeeded", "pandit.verification.verify Failed pandit_busy"], await host.Food.AuditAsync(pandit.Id));
        Assert.Equal(VerificationStatus.Pending, (await host.CallAsync((service, _) => service.GetAsync(pandit.Id))).Details.Verification.Status);
    }

    private const string Counts = "SELECT (SELECT COUNT(*) FROM `partner_organizations`), (SELECT COUNT(*) FROM `service_providers`), (SELECT COUNT(*) FROM `pandits`), (SELECT COUNT(*) FROM `pandit_verifications`), (SELECT COUNT(*) FROM `pandit_creation_requests`)";

    private static async Task<int[]> CountAsync(PanditHost host) => [.. (await host.Food.RowsAsync(Counts))[0].Select(count => int.Parse(count, System.Globalization.CultureInfo.InvariantCulture))];

    /// <summary>The same request twice at the same moment. The calls share nothing but the database, as on two instances.</summary>
    [Fact]
    public async Task TwoCreationsWithTheSameKey_CreateOnePandit_AndBothGetTheSameAnswer()
    {
        await using var host = await PanditHost.CreateAsync(fixture);
        for (var round = 0; round < 3; round++)
        {
            var before = await CountAsync(host);
            var key = Guid.NewGuid().ToString();
            var answers = new PanditOverview?[2];
            Func<IPanditAdministrationService, AuditActor, Task> Create(int index) => async (service, admin) => answers[index] = await service.CreateAsync(admin, Registration, key);
            Assert.Equal(["ok", "ok"], await host.RaceAsync($"SELECT `Id` FROM `users` WHERE `Id` = '{host.Food.Admin.UserId}'", Create(0), Create(1)));
            Assert.Equal((answers[0]!.Details.Id, answers[0]!.Details.Version, answers[0]!.Details.CreatedAtUtc), (answers[1]!.Details.Id, answers[1]!.Details.Version, answers[1]!.Details.CreatedAtUtc));
            Assert.Equal(before.Select(count => count + 1), await CountAsync(host));
            Assert.Equal(["pandit.create Succeeded"], await host.Food.AuditAsync(answers[0]!.Details.Id));
        }
    }

    [Fact]
    public async Task TwoDifferentCreationsWithTheSameKey_OneIsAConflict()
    {
        await using var host = await PanditHost.CreateAsync(fixture);
        var key = Guid.NewGuid().ToString();
        var outcomes = await host.RaceAsync($"SELECT `Id` FROM `users` WHERE `Id` = '{host.Food.Admin.UserId}'",
            (service, admin) => service.CreateAsync(admin, Registration, key), (service, admin) => service.CreateAsync(admin, Registration with { LegalName = "Somebody Else" }, key));
        Assert.Equal(["idempotency_conflict", "ok"], outcomes.Order(StringComparer.Ordinal));
        Assert.Equal("1", (await host.Food.RowsAsync($"SELECT COUNT(*) FROM `pandit_creation_requests` WHERE `RequestKey` = '{PanditCreationKey.Of(host.Food.Admin.UserId, key)}'"))[0][0]);
    }

    /// <summary>The key is written last. When it cannot be written in time, everything before it is undone, and the same request works afterwards.</summary>
    [Fact]
    public async Task ACreationThatFailsAtItsKey_LeavesNothing_AndTheRepetitionCreatesOnePandit()
    {
        await using var host = await PanditHost.CreateAsync(fixture);
        var (other, stranger) = (await host.CreatePanditAsync(), await host.Food.AddUserAsync());
        var key = Guid.NewGuid().ToString();
        var before = await CountAsync(host);
        await using (var holder = await host.Food.ConnectAsync())
        {
            await using var transaction = await holder.BeginTransactionAsync();
            await ShopMigrationKit.ExecuteAsync(holder, transaction, "INSERT INTO `pandit_creation_requests` (`RequestKey`, `RequestFingerprint`, `PanditId`, `CreatedByUserId`, `CreatedAtUtc`) " +
                $"VALUES ('{PanditCreationKey.Of(host.Food.Admin.UserId, key)}', 'f', '{other.Id}', '{stranger}', UTC_TIMESTAMP(6))");
            Assert.Equal("pandit_busy", await host.OutcomeAsync((service, admin) => service.CreateAsync(admin, Registration, key)));
            await transaction.RollbackAsync();
        }
        Assert.Equal(before, await CountAsync(host));
        var created = await host.CallAsync((service, admin) => service.CreateAsync(admin, Registration, key));
        Assert.Equal(created.Details.Id, (await host.CallAsync((service, admin) => service.CreateAsync(admin, Registration, key))).Details.Id);
        Assert.Equal(before.Select(count => count + 1), await CountAsync(host));
    }

    // ---- replacing the account ----

    private static Task<string[]> ActiveAccountsAsync(PanditHost host, PanditDetails pandit) => ReadAsync(host, $"SELECT `UserId` FROM `partner_memberships` WHERE `OrganizationId` = '{pandit.Provider.OrganizationId}' AND `Status` = 'Active'");

    private static async Task<string[]> ReadAsync(PanditHost host, string sql) => [.. (await host.Food.RowsAsync(sql)).Select(row => row[0])];

    [Fact]
    public async Task TwoReplacementsAtOnce_LeaveExactlyOneActiveAccount()
    {
        await using var host = await PanditHost.CreateAsync(fixture);
        for (var round = 0; round < 3; round++)
        {
            var (pandit, member) = await host.LinkedAsync();
            var (a, b) = (await host.Food.AddUserAsync(), await host.Food.AddUserAsync());
            var tag = PanditETag.Member(member.Version);
            var outcomes = await host.RaceAsync(Row(pandit), (service, admin) => service.ReplaceAccountAsync(admin, pandit.Id, member.Id, a, tag), (service, admin) => service.ReplaceAccountAsync(admin, pandit.Id, member.Id, b, tag));
            Assert.Equal(["ok", "version_mismatch"], outcomes.Order(StringComparer.Ordinal));
            Assert.Equal([(outcomes[0] == "ok" ? a : b).ToString()], await ActiveAccountsAsync(host, pandit));
        }
    }

    [Fact]
    public async Task ReplacingAndRevokingAtOnce_OnlyOneCounts()
    {
        await using var host = await PanditHost.CreateAsync(fixture);
        for (var round = 0; round < 3; round++)
        {
            var (pandit, member) = await host.LinkedAsync();
            var next = await host.Food.AddUserAsync();
            var tag = PanditETag.Member(member.Version);
            var outcomes = await host.RaceAsync(Row(pandit), (service, admin) => service.ReplaceAccountAsync(admin, pandit.Id, member.Id, next, tag), (service, admin) => service.RevokeMemberAsync(admin, pandit.Id, member.Id, tag));
            Assert.Equal(["ok", "version_mismatch"], outcomes.Order(StringComparer.Ordinal));
            Assert.Equal(outcomes[0] == "ok" ? [next.ToString()] : [], await ActiveAccountsAsync(host, pandit));
        }
    }

    /// <summary>The same free account as the new one of two Pandits, and as the first one of a third.</summary>
    [Fact]
    public async Task OneAccountForSeveralPanditsAtOnce_IsTakenOnce_AndTheOthersKeepTheirs()
    {
        await using var host = await PanditHost.CreateAsync(fixture);
        for (var round = 0; round < 3; round++)
        {
            var ((first, firstMember), (second, secondMember), third) = (await host.LinkedAsync(), await host.LinkedAsync(), await host.CreatePanditAsync());
            var wanted = await host.Food.AddUserAsync();
            var outcomes = await host.RaceAsync($"SELECT `Id` FROM `users` WHERE `Id` = '{wanted}'",
                (service, admin) => service.ReplaceAccountAsync(admin, first.Id, firstMember.Id, wanted, PanditETag.Member(firstMember.Version)),
                (service, admin) => service.ReplaceAccountAsync(admin, second.Id, secondMember.Id, wanted, PanditETag.Member(secondMember.Version)),
                (service, admin) => service.LinkAccountAsync(admin, third.Id, wanted));
            Assert.Equal(["account_has_pandit", "account_has_pandit", "ok"], outcomes.Order(StringComparer.Ordinal));
            Assert.Equal([(outcomes[0] == "ok" ? wanted : firstMember.UserId).ToString()], await ActiveAccountsAsync(host, first));
            Assert.Equal([(outcomes[1] == "ok" ? wanted : secondMember.UserId).ToString()], await ActiveAccountsAsync(host, second));
            Assert.Equal(outcomes[2] == "ok" ? [wanted.ToString()] : [], await ActiveAccountsAsync(host, third));
        }
    }

    /// <summary>The new membership cannot be written, after the old one was revoked in the same transaction.</summary>
    [Fact]
    public async Task AReplacementThatFailsHalfway_KeepsTheOldAccount()
    {
        await using var host = await PanditHost.CreateAsync(fixture);
        var (pandit, member) = await host.LinkedAsync();
        var next = await host.Food.AddUserAsync();
        await using (var holder = await host.Food.ConnectAsync())
        {
            await using var transaction = await holder.BeginTransactionAsync();
            // The unique pair of organisation and account is taken by a row that nobody else sees yet.
            await ShopMigrationKit.ExecuteAsync(holder, transaction, "INSERT INTO `partner_memberships` (`Id`, `OrganizationId`, `UserId`, `Role`, `Status`, `RevokedAtUtc`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
                $"VALUES (UUID(), '{pandit.Provider.OrganizationId}', '{next}', 'Owner', 'Revoked', UTC_TIMESTAMP(6), UTC_TIMESTAMP(6), UTC_TIMESTAMP(6))");
            Assert.Equal("pandit_busy", await host.OutcomeAsync((service, admin) => service.ReplaceAccountAsync(admin, pandit.Id, member.Id, next, PanditETag.Member(member.Version))));
            await transaction.RollbackAsync();
        }
        Assert.Equal([member.UserId.ToString()], await ActiveAccountsAsync(host, pandit));
        Assert.Equal(["pandit.member.link Succeeded", "pandit.member.replace Failed pandit_busy"], await host.Food.AuditAsync(member.Id));
        await host.CallAsync((service, admin) => service.ReplaceAccountAsync(admin, pandit.Id, member.Id, next, PanditETag.Member(member.Version)));
        Assert.Equal([next.ToString()], await ActiveAccountsAsync(host, pandit));
    }

    /// <summary>A failure after the change was staged: neither the change nor its audit record nor the step remains.</summary>
    [Fact]
    public async Task ARefusedCreation_LeavesNothingBehind()
    {
        await using var host = await PanditHost.CreateAsync(fixture);
        const string counts = "SELECT (SELECT COUNT(*) FROM `partner_organizations`), (SELECT COUNT(*) FROM `service_providers`), (SELECT COUNT(*) FROM `pandits`), (SELECT COUNT(*) FROM `pandit_verifications`)";
        var before = (await host.Food.RowsAsync(counts))[0];
        var inactive = FoodHost.ActorOf(await host.Food.AddUserAsync(active: false));
        Assert.Equal("actor_inactive", await host.OutcomeAsync((service, _) => service.CreateAsync(inactive, Registration)));
        Assert.Equal(before, (await host.Food.RowsAsync(counts))[0]);
    }
}
