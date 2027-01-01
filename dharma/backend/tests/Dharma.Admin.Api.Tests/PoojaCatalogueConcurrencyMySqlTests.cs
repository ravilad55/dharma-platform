using Dharma.Infrastructure.Auditing;
using Dharma.Infrastructure.Persistence;
using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Admin.Api.Tests;

/// <summary>Commands about the same Pooja or category at the same moment, on real MySQL. They meet at a lock that the test holds.</summary>
public sealed class PoojaCatalogueConcurrencyMySqlTests(FoodFixture fixture) : IClassFixture<FoodFixture>
{
    private static readonly PoojaCharge Flowers = new("Flowers", "Fresh", 100);
    private static readonly PoojaSamagriItem Rice = new("Rice", null, 1m, "kg", true, SamagriSupplier.Customer, null);
    private static PoojaContent Content(Guid category, long price = 210_000) => new(category, "Satyanarayan", "Short", "Long", null, null, 150, 1, ["संस्कृत"], price, [Flowers], SamagriSupplier.Customer, [Rice], 1);

    private sealed class PoojaHost : IAsyncDisposable
    {
        private readonly ServiceProvider provider;

        private PoojaHost(FoodHost food, string connectionString)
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
            services.AddScoped<IPoojaAdministrationService, PoojaAdministrationService>();
            provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        }

        public static async Task<PoojaHost> CreateAsync(FoodFixture fixture) => new(await FoodHost.CreateAsync(fixture), fixture.Database.ConnectionString);

        public FoodHost Food { get; }

        public async Task<T> CallAsync<T>(Func<IPoojaAdministrationService, AuditActor, Task<T>> call)
        {
            await using var scope = provider.CreateAsyncScope();
            return await call(scope.ServiceProvider.GetRequiredService<IPoojaAdministrationService>(), Food.Admin);
        }

        public async Task<PoojaCategory> CategoryAsync()
        {
            var category = await CallAsync((service, admin) => service.CreateCategoryAsync(admin, new PoojaCategoryInput(PoojaSql.Unique("Category"), null, 1)));
            return await CallAsync((service, admin) => service.SetCategoryActiveAsync(admin, category.Id, active: true, PoojaETag.Category(category.Version)));
        }

        /// <summary>A Pooja whose first revision went through these steps.</summary>
        public async Task<PoojaDetails> PoojaAsync(Guid category, params string[] steps)
        {
            var pooja = await CallAsync((service, admin) => service.CreateAsync(admin, Content(category)));
            foreach (var step in steps)
                pooja = await CallAsync((service, admin) => step switch
                {
                    "submit" => service.SubmitAsync(admin, pooja.Id, PoojaETag.Pooja(pooja.Version)),
                    "approve" => service.ApproveAsync(admin, pooja.Id, PoojaETag.Pooja(pooja.Version)),
                    _ => service.PublishAsync(admin, pooja.Id, 1, PoojaETag.Pooja(pooja.Version))
                });
            return pooja;
        }

        /// <summary>Holds the row until all calls wait, and returns "ok" or the code of the refusal for each.</summary>
        public async Task<string[]> RaceAsync(string table, Guid id, params Func<IPoojaAdministrationService, AuditActor, Task>[] calls)
        {
            await using var holder = await Food.ConnectAsync();
            await using var transaction = await holder.BeginTransactionAsync();
            await ShopMigrationKit.ExecuteAsync(holder, transaction, $"SELECT `Id` FROM `{table}` WHERE `Id` = '{id}' FOR UPDATE");
            var running = calls.Select(call => Task.Run(() => OutcomeAsync(call))).ToArray();
            await Food.WaitForWaitersAsync(calls.Length);
            await transaction.RollbackAsync();
            return await Task.WhenAll(running);
        }

        public async Task<string> OutcomeAsync(Func<IPoojaAdministrationService, AuditActor, Task> call)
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

    [Fact]
    public async Task ApprovingWhileSomebodyWithdrawsAndEdits_NeverApprovesOtherContentThanWasSeen()
    {
        await using var host = await PoojaHost.CreateAsync(fixture);
        var category = await host.CategoryAsync();
        for (var round = 0; round < 3; round++)
        {
            var pooja = await host.PoojaAsync(category.Id, "submit");
            var tag = PoojaETag.Pooja(pooja.Version);
            var outcomes = await host.RaceAsync("poojas", pooja.Id, (service, admin) => service.ApproveAsync(admin, pooja.Id, tag), (service, admin) => service.WithdrawAsync(admin, pooja.Id, tag));
            Assert.Equal(["ok", "version_mismatch"], outcomes.Order(StringComparer.Ordinal));
            var stored = await host.CallAsync((service, _) => service.GetAsync(pooja.Id));
            Assert.Equal(outcomes[0] == "ok" ? PoojaRevisionStatus.Approved : PoojaRevisionStatus.Draft, stored.Life.LastStatus);
            Assert.Equal(3, (await host.CallAsync((service, _) => service.ListEventsAsync(pooja.Id))).Count);
        }
    }

    [Fact]
    public async Task TwoAdministratorsWhoChangeTheSameDraft_NeverMixTheirLists()
    {
        await using var host = await PoojaHost.CreateAsync(fixture);
        var category = await host.CategoryAsync();
        for (var round = 0; round < 3; round++)
        {
            var pooja = await host.PoojaAsync(category.Id);
            var tag = PoojaETag.Pooja(pooja.Version);
            PoojaContent Of(long price, int length) => Content(category.Id, price) with { Charges = [.. Enumerable.Repeat(Flowers with { AmountMinor = price }, length)], Samagri = [.. Enumerable.Repeat(Rice with { Quantity = price }, length)] };
            var outcomes = await host.RaceAsync("poojas", pooja.Id, (service, admin) => service.UpdateDraftAsync(admin, pooja.Id, Of(300, 5), tag), (service, admin) => service.UpdateDraftAsync(admin, pooja.Id, Of(400, 2), tag));
            Assert.Equal(["ok", "version_mismatch"], outcomes.Order(StringComparer.Ordinal));
            var content = (await host.CallAsync((service, _) => service.GetAsync(pooja.Id))).Working!.Content;
            var (price, length) = outcomes[0] == "ok" ? (300L, 5) : (400L, 2);
            Assert.Equal((price, length, length), (content.BasePriceMinor, content.Charges.Count, content.Samagri.Count));
            Assert.All(content.Charges, charge => Assert.Equal(price, charge.AmountMinor));
            Assert.All(content.Samagri, item => Assert.Equal(price, item.Quantity));
        }
    }

    [Fact]
    public async Task TwoNewRevisionsAtOnce_BecomeOne()
    {
        await using var host = await PoojaHost.CreateAsync(fixture);
        var pooja = await host.PoojaAsync((await host.CategoryAsync()).Id, "submit", "approve", "publish");
        var tag = PoojaETag.Pooja(pooja.Version);
        var outcomes = await host.RaceAsync("poojas", pooja.Id, (service, admin) => service.StartRevisionAsync(admin, pooja.Id, tag), (service, admin) => service.StartRevisionAsync(admin, pooja.Id, tag));
        Assert.Equal(["ok", "version_mismatch"], outcomes.Order(StringComparer.Ordinal));
        Assert.Equal([1, 2], (await host.CallAsync((service, _) => service.ListRevisionsAsync(pooja.Id))).Select(revision => revision.Number));
        // The copy has rows of its own, so a change of it never reaches the released one.
        var stored = await host.CallAsync((service, _) => service.GetAsync(pooja.Id));
        Assert.Equal(stored.Live!.Content.Charges.Select(charge => charge with { Id = default }), stored.Working!.Content.Charges.Select(charge => charge with { Id = default }));
        Assert.NotEqual(stored.Live.Content.Charges[0].Id, stored.Working.Content.Charges[0].Id);
    }

    /// <summary>Both orders are right: publishing before the category goes, or not at all. Never a publication that saw an old category.</summary>
    [Fact]
    public async Task PublishingWhileTheCategoryIsDeactivated_SeesTheCategoryAsItIs()
    {
        await using var host = await PoojaHost.CreateAsync(fixture);
        for (var round = 0; round < 3; round++)
        {
            var category = await host.CategoryAsync();
            var pooja = await host.PoojaAsync(category.Id, "submit", "approve");
            var outcomes = await host.RaceAsync("pooja_categories", category.Id,
                (service, admin) => service.PublishAsync(admin, pooja.Id, 1, PoojaETag.Pooja(pooja.Version)), (service, admin) => service.SetCategoryActiveAsync(admin, category.Id, active: false, PoojaETag.Category(category.Version)));
            Assert.Equal("ok", outcomes[1]);
            Assert.True(outcomes[0] is "ok" or "pooja_category_inactive", outcomes[0]);
            var stored = await host.CallAsync((service, _) => service.GetAsync(pooja.Id));
            Assert.Equal(outcomes[0] == "ok" ? PoojaPublication.Published : PoojaPublication.NeverPublished, stored.Life.Publication);
        }
    }

    [Fact]
    public async Task TwoCategoriesWithTheSameName_BecomeOne()
    {
        await using var host = await PoojaHost.CreateAsync(fixture);
        var name = PoojaSql.Unique("Same");
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => host.OutcomeAsync((service, admin) => service.CreateCategoryAsync(admin, new PoojaCategoryInput(name, null, 1))))));
        Assert.Single(outcomes, "ok");
        // Waiting inserts of the same value can also end in a deadlock, which MySQL resolves. Then nothing was saved either.
        Assert.All(outcomes.Where(outcome => outcome != "ok"), outcome => Assert.True(outcome is "pooja_category_name_taken" or "pooja_busy", outcome));
        Assert.Equal("1", (await host.Food.RowsAsync($"SELECT COUNT(*) FROM `pooja_categories` WHERE `Name` = '{name}'"))[0][0]);
    }

    /// <summary>A lock that does not come in time saves nothing, and says so in the answer and in the audit, with the codes of the catalogue.</summary>
    [Fact]
    public async Task ALockThatIsHeldTooLong_ChangesNothing_AndIsRecordedAsFailed()
    {
        await using var host = await PoojaHost.CreateAsync(fixture);
        var pooja = await host.PoojaAsync((await host.CategoryAsync()).Id);
        await using (var holder = await host.Food.ConnectAsync())
        await using (var transaction = await holder.BeginTransactionAsync())
        {
            await ShopMigrationKit.ExecuteAsync(holder, transaction, $"SELECT `Id` FROM `poojas` WHERE `Id` = '{pooja.Id}' FOR UPDATE");
            Assert.Equal("pooja_busy", await host.OutcomeAsync((service, admin) => service.SubmitAsync(admin, pooja.Id, PoojaETag.Pooja(pooja.Version))));
        }
        Assert.Equal((pooja.Version, PoojaRevisionStatus.Draft), ((await host.CallAsync((service, _) => service.GetAsync(pooja.Id))) is var stored ? stored.Version : 0, stored.Life.LastStatus));
        Assert.Equal(["Failed pooja_busy"], (await host.Food.RowsAsync($"SELECT `Outcome`, `Reason` FROM `admin_audit_events` WHERE `TargetId` = '{pooja.Id}' AND `Action` = 'pooja.submit'")).Select(row => string.Join(' ', row)));
    }
}
