using System.Collections.Concurrent;
using Dharma.Infrastructure.Auditing;
using Dharma.Infrastructure.Persistence;
using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Admin.Api.Tests;

/// <summary>Ceremonies that the tests place without bookings. With real ones, see <c>PoojaBookingConcurrencyMySqlTests</c>.</summary>
internal sealed class PlacedReservedTimes : IPanditReservedTimes
{
    public ConcurrentDictionary<Guid, List<TimeSpanUtc>> Times { get; } = new();

    /// <summary>Runs while a calculation or a change is under way, before the answer.</summary>
    public Func<Task>? Asked { get; set; }

    public async Task<ILookup<Guid, ReservedTime>> ListAsync(IReadOnlyCollection<Guid> panditIds, DateTimeOffset endingAfter, CancellationToken cancellationToken)
    {
        if (Asked is { } asked) await asked();
        return panditIds.SelectMany(id => Times.GetValueOrDefault(id, []).Where(time => time.EndsAtUtc > endingAfter).Select(time => (id, time))).ToLookup(entry => entry.id, entry => new ReservedTime(entry.time, 0, Guid.Empty));
    }
}

/// <summary>Changes of schedules at the same moment, and the rule for confirmed ceremonies, on real MySQL with the real services.</summary>
public sealed class PanditScheduleConcurrencyMySqlTests(FoodFixture fixture) : IClassFixture<FoodFixture>
{
    private static readonly PanditRegistration Registration = new("Asha Ramesh Joshi", new PanditProfile("Asha Joshi", null, 12, "Pune", "Maharashtra", ["Marathi"]));
    private static readonly WorkingPeriod[] AllDays = [.. Enum.GetValues<DayOfWeek>().Select(day => new WorkingPeriod(day, 540, 1080))];

    /// <summary>Also for <see cref="PanditAvailabilityMySqlTests"/>.</summary>
    internal sealed class ScheduleHost : IAsyncDisposable
    {
        private readonly ServiceProvider provider;

        private ScheduleHost(FoodHost food, string connectionString)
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
            services.AddSingleton<IPanditReservedTimes>(Reserved);
            services.AddScoped<IPanditTransactions, EfPanditTransactions>();
            services.AddScoped<IPanditAdministrationService, PanditAdministrationService>();
            services.AddScoped<IPanditScheduleAdministration, PanditScheduleService>();
            services.AddScoped<IOwnPanditSchedule, PanditScheduleService>();
            services.AddScoped<IPoojaAdministrationService, PoojaAdministrationService>();
            services.AddScoped<IPanditAvailability, PanditAvailabilityService>();
            services.AddScoped<IPanditScheduleCheck, PanditAvailabilityService>();
            provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        }

        public static async Task<ScheduleHost> CreateAsync(FoodFixture fixture) => new(await FoodHost.CreateAsync(fixture), fixture.Database.ConnectionString);

        public FoodHost Food { get; }
        public PlacedReservedTimes Reserved { get; } = new();

        public async Task<T> CallAsync<TService, T>(Func<TService, Task<T>> call) where TService : notnull
        {
            await using var scope = provider.CreateAsyncScope();
            return await call(scope.ServiceProvider.GetRequiredService<TService>());
        }

        public Task<PanditScheduleDetails> AdminAsync(Func<IPanditScheduleAdministration, Task<PanditScheduleDetails>> call) => CallAsync(call);
        public Task<PanditScheduleDetails> OwnAsync(Func<IOwnPanditSchedule, Task<PanditScheduleDetails>> call) => CallAsync(call);

        /// <summary>A Pandit with an account, who works every day from 9 to 18.</summary>
        public async Task<(PanditDetails Pandit, PanditMember Member, AuditActor Self, PanditScheduleDetails Schedule)> WorkingAsync()
        {
            var pandit = (await CallAsync<IPanditAdministrationService, PanditOverview>(service => service.CreateAsync(Food.Admin, Registration))).Details;
            var member = await CallAsync<IPanditAdministrationService, PanditMember>(async service => await service.LinkAccountAsync(Food.Admin, pandit.Id, await Food.AddUserAsync()));
            var self = FoodHost.ActorOf(member.UserId);
            return (pandit, member, self, await OwnAsync(service => service.SetHoursAsync(self, pandit.Id, AllDays, "\"s1-1\"")));
        }

        public static async Task<string> OutcomeAsync(Func<Task> call)
        {
            try
            {
                await call();
                return "ok";
            }
            catch (PanditException refusal)
            {
                return refusal.Code;
            }
        }

        /// <summary>Holds the row of the Pandit until all calls wait, does something else and lets them go.</summary>
        public async Task<string[]> RaceAsync(Guid pandit, Action? meanwhile, params Func<Task>[] calls)
        {
            await using var holder = await Food.ConnectAsync();
            await using var transaction = await holder.BeginTransactionAsync();
            await ShopMigrationKit.ExecuteAsync(holder, transaction, $"SELECT `Id` FROM `pandits` WHERE `Id` = '{pandit}' FOR UPDATE");
            var running = calls.Select(call => Task.Run(() => OutcomeAsync(call))).ToArray();
            await Food.WaitForWaitersAsync(calls.Length);
            meanwhile?.Invoke();
            await transaction.RollbackAsync();
            return await Task.WhenAll(running);
        }

        public async ValueTask DisposeAsync()
        {
            await provider.DisposeAsync();
            await Food.DisposeAsync();
        }
    }

    private static readonly DateOnly Day = PanditTimeZone.Find("Asia/Kolkata").DateAt(DateTimeOffset.UtcNow).AddDays(10);
    internal static TimeSpanUtc Ceremony(DateOnly day, int from, int until)
    {
        var midnight = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.FromMinutes(330));
        return new TimeSpanUtc(midnight.AddMinutes(from).ToUniversalTime(), midnight.AddMinutes(until).ToUniversalTime());
    }
    private static CalendarEntryInput DayOff(DateOnly day) => new(CalendarEntryKind.DayOff, day, day, null, null);
    private static CalendarEntryInput Part(CalendarEntryKind kind, DateOnly day, int from, int until) => new(kind, day, day, from, until);

    internal static async Task<string> StoredAsync(ScheduleHost host, Guid pandit) => string.Join('\n', (await host.Food.RowsAsync(
        $"SELECT CONCAT_WS('|', `Version`, `TimeZoneId`, `TravelBufferMinutes`, `UpdatedAtUtc`) FROM `pandit_schedules` WHERE `PanditId` = '{pandit}' " +
        $"UNION ALL SELECT * FROM (SELECT CONCAT_WS('|', `Weekday`, `StartMinute`, `EndMinute`) AS `x` FROM `pandit_weekly_hours` WHERE `PanditId` = '{pandit}' ORDER BY `x`) `h` " +
        $"UNION ALL SELECT * FROM (SELECT CONCAT_WS('|', `Id`, `Kind`, `FirstDate`, `LastDate`, `CancelledAtUtc`) AS `x` FROM `pandit_calendar_entries` WHERE `PanditId` = '{pandit}' ORDER BY `x`) `e` " +
        $"UNION ALL SELECT COUNT(*) FROM `pandit_schedule_events` WHERE `PanditId` = '{pandit}'")).Select(row => row[0]));

    [Fact]
    public async Task TheFirstTwoChangesAtOnce_OnlyOneCounts()
    {
        await using var host = await ScheduleHost.CreateAsync(fixture);
        for (var round = 0; round < 3; round++)
        {
            var pandit = (await host.CallAsync<IPanditAdministrationService, PanditOverview>(service => service.CreateAsync(host.Food.Admin, Registration))).Details;
            var user = await host.Food.AddUserAsync();
            await host.CallAsync<IPanditAdministrationService, PanditMember>(service => service.LinkAccountAsync(host.Food.Admin, pandit.Id, user));
            var outcomes = await host.RaceAsync(pandit.Id, null,
                () => host.AdminAsync(service => service.SetHoursAsync(host.Food.Admin, pandit.Id, AllDays, "\"s1-1\"")),
                () => host.OwnAsync(service => service.AddEntryAsync(FoodHost.ActorOf(user), pandit.Id, DayOff(Day), "\"s1-1\"")));
            Assert.Equal(["ok", "version_mismatch"], outcomes.Order(StringComparer.Ordinal));
            var changes = await host.CallAsync<IPanditScheduleAdministration, IReadOnlyList<ScheduleChange>>(service => service.ListChangesAsync(pandit.Id));
            Assert.Equal((2L, outcomes[0] == "ok" ? ScheduleActorKind.Administrator : ScheduleActorKind.Pandit), (Assert.Single(changes).Version, changes[0].ActorKind));
        }
    }

    [Fact]
    public async Task ManyChangesWithTheSameVersion_LeaveExactlyOne_AndDifferentPanditsDoNotDisturbEachOther()
    {
        await using var host = await ScheduleHost.CreateAsync(fixture);
        var (first, second) = (await host.WorkingAsync(), await host.WorkingAsync());
        var tasks = Enumerable.Range(0, 16).Select(index => Task.Run(() => ScheduleHost.OutcomeAsync(() =>
        {
            var target = index % 2 == 0 ? first : second;
            return host.OwnAsync(service => service.AddEntryAsync(target.Self, target.Pandit.Id, DayOff(Day.AddDays(index)), target.Schedule.ETag));
        }))).ToArray();
        var outcomes = await Task.WhenAll(tasks);
        foreach (var side in new[] { 0, 1 }) Assert.Equal(["ok", .. Enumerable.Repeat("version_mismatch", 7)], outcomes.Where((_, index) => index % 2 == side).Order(StringComparer.Ordinal));
        foreach (var target in new[] { first, second })
        {
            var stored = await host.AdminAsync(service => service.GetAsync(target.Pandit.Id));
            Assert.Equal((3L, 1), (stored.Version, stored.Schedule.Entries.Count));
        }
    }

    /// <summary>The account is taken away while its last change waits.</summary>
    [Fact]
    public async Task AfterTheAccountWasTakenAway_AWaitingChangeIsRefused()
    {
        await using var host = await ScheduleHost.CreateAsync(fixture);
        var (pandit, member, self, schedule) = await host.WorkingAsync();
        await using var holder = await host.Food.ConnectAsync();
        await using var transaction = await holder.BeginTransactionAsync();
        await ShopMigrationKit.ExecuteAsync(holder, transaction, $"SELECT `Id` FROM `partner_organizations` WHERE `Id` = '{pandit.Provider.OrganizationId}' FOR UPDATE");
        await ShopMigrationKit.ExecuteAsync(holder, transaction, $"UPDATE `partner_memberships` SET `Status` = 'Revoked', `RevokedAtUtc` = UTC_TIMESTAMP(6) WHERE `Id` = '{member.Id}'");
        var before = await StoredAsync(host, pandit.Id);
        var waiting = Task.Run(() => ScheduleHost.OutcomeAsync(() => host.OwnAsync(service => service.AddEntryAsync(self, pandit.Id, DayOff(Day), schedule.ETag))));
        await host.Food.WaitForWaitersAsync(1);
        await transaction.CommitAsync();
        Assert.Equal("pandit_not_found", await waiting);
        Assert.Equal(before, await StoredAsync(host, pandit.Id));
    }

    /// <summary>Every kind of change, by both sides, that would leave a confirmed ceremony outside the working time.</summary>
    [Fact]
    public async Task NoChange_CanTakeTheTimeOfAConfirmedCeremonyAway()
    {
        await using var host = await ScheduleHost.CreateAsync(fixture);
        var (pandit, _, self, schedule) = await host.WorkingAsync();
        var id = pandit.Id;
        // One ceremony at 10:00 on a normal day, and one in special hours in the evening of the next.
        schedule = await host.OwnAsync(service => service.AddEntryAsync(self, id, Part(CalendarEntryKind.SpecialHours, Day.AddDays(1), 1200, 1320), schedule.ETag));
        var special = Assert.Single(schedule.Schedule.Entries).Id;
        host.Reserved.Times[id] = [Ceremony(Day, 600, 720), Ceremony(Day.AddDays(1), 1200, 1320)];
        var before = await StoredAsync(host, id);
        var tag = schedule.ETag;
        WorkingPeriod[] WithoutTheDay = [.. AllDays.Where(period => period.Day != Day.DayOfWeek)];
        WorkingPeriod[] WithABreak = [.. AllDays.SelectMany(period => new WorkingPeriod[] { new(period.Day, 540, 660), new(period.Day, 675, 1080) })];
        (string Named, Func<IOwnPanditSchedule, Task<PanditScheduleDetails>>? Own, Func<IPanditScheduleAdministration, Task<PanditScheduleDetails>> Admin)[] changes =
        [
            ($"{Day:yyyy-MM-dd} 10:00–12:00", service => service.AddEntryAsync(self, id, DayOff(Day), tag), service => service.AddEntryAsync(host.Food.Admin, id, DayOff(Day), tag)),
            ($"{Day:yyyy-MM-dd} 10:00–12:00", service => service.AddEntryAsync(self, id, new(CalendarEntryKind.Holiday, Day.AddDays(-3), Day, null, null), tag), service => service.AddEntryAsync(host.Food.Admin, id, new(CalendarEntryKind.Holiday, Day.AddDays(-3), Day, null, null), tag)),
            ($"{Day:yyyy-MM-dd} 10:00–12:00", service => service.AddEntryAsync(self, id, Part(CalendarEntryKind.Unavailable, Day, 705, 780), tag), service => service.AddEntryAsync(host.Food.Admin, id, Part(CalendarEntryKind.Unavailable, Day, 540, 615), tag)),
            ($"{Day:yyyy-MM-dd} 10:00–12:00", service => service.SetHoursAsync(self, id, WithoutTheDay, tag), service => service.SetHoursAsync(host.Food.Admin, id, [], tag)),
            ($"{Day:yyyy-MM-dd} 10:00–12:00", service => service.SetHoursAsync(self, id, WithABreak, tag), service => service.SetHoursAsync(host.Food.Admin, id, WithABreak, tag)),
            ($"{Day.AddDays(1):yyyy-MM-dd} 20:00–22:00", service => service.CancelEntryAsync(self, id, special, tag), service => service.CancelEntryAsync(host.Food.Admin, id, special, tag)),
            // 10:00 in India is 05:30 in Berlin in winter and 06:30 in summer.
            ($"{Day:yyyy-MM-dd} 0", null, service => service.SetSettingsAsync(host.Food.Admin, id, "Europe/Berlin", 60, tag))
        ];
        foreach (var (named, own, admin) in changes)
        {
            foreach (var call in new Func<Task>?[] { own is null ? null : () => host.OwnAsync(own), () => host.AdminAsync(admin) })
            {
                if (call is null) continue;
                var refusal = await Assert.ThrowsAsync<PanditException>(call);
                Assert.Equal(("schedule_time_reserved", 409), (refusal.Code, refusal.Status));
                Assert.Contains(named, refusal.Message, StringComparison.Ordinal);
                Assert.Equal(before, await StoredAsync(host, id));
            }
        }
        Assert.Equal(13, (await host.Food.AuditAsync(id)).Count(record => record.EndsWith("Denied schedule_time_reserved", StringComparison.Ordinal)));

        // Everything else is still possible, also right next to a ceremony, and the pause is not working time.
        schedule = await host.OwnAsync(service => service.AddEntryAsync(self, id, Part(CalendarEntryKind.Unavailable, Day, 720, 780), tag));
        schedule = await host.OwnAsync(service => service.AddEntryAsync(self, id, DayOff(Day.AddDays(2)), schedule.ETag));
        schedule = await host.AdminAsync(service => service.SetSettingsAsync(host.Food.Admin, id, "Asia/Kolkata", 240, schedule.ETag));
        // Once the ceremonies are gone, the day can be taken off.
        host.Reserved.Times.Clear();
        schedule = await host.OwnAsync(service => service.AddEntryAsync(self, id, DayOff(Day), schedule.ETag));
        Assert.Equal(4, schedule.Schedule.Entries.Count);
    }

    /// <summary>The ceremony is confirmed by somebody who holds the lock while the day off already waits: the day off must see it.</summary>
    [Fact]
    public async Task ACeremonyThatIsConfirmedAtTheSameMoment_IsSeen()
    {
        await using var host = await ScheduleHost.CreateAsync(fixture);
        for (var round = 0; round < 3; round++)
        {
            var (pandit, _, self, schedule) = await host.WorkingAsync();
            Assert.Equal(["schedule_time_reserved"], await host.RaceAsync(pandit.Id, () => host.Reserved.Times[pandit.Id] = [Ceremony(Day, 600, 720)],
                () => host.OwnAsync(service => service.AddEntryAsync(self, pandit.Id, DayOff(Day), schedule.ETag))));
            Assert.Equal(schedule.Version, (await host.AdminAsync(service => service.GetAsync(pandit.Id))).Version);
        }
    }

    [Fact]
    public async Task OnlyTheFirstFiveTimesAreNamed_AndCeremoniesOfOthersDoNotCount()
    {
        await using var host = await ScheduleHost.CreateAsync(fixture);
        var (first, second) = (await host.WorkingAsync(), await host.WorkingAsync());
        host.Reserved.Times[first.Pandit.Id] = [.. Enumerable.Range(0, 7).Reverse().Select(index => Ceremony(Day.AddDays(index), 600, 660))];
        var refusal = await Assert.ThrowsAsync<PanditException>(() => host.OwnAsync(service => service.SetHoursAsync(first.Self, first.Pandit.Id, [], first.Schedule.ETag)));
        Assert.Contains($"working time: {Day:yyyy-MM-dd} 10:00–11:00, ", refusal.Message, StringComparison.Ordinal);
        Assert.EndsWith($"{Day.AddDays(4):yyyy-MM-dd} 10:00–11:00 and 2 more.", refusal.Message, StringComparison.Ordinal);
        Assert.Empty((await host.OwnAsync(service => service.SetHoursAsync(second.Self, second.Pandit.Id, [], second.Schedule.ETag))).Schedule.Hours.Periods);
    }

    [Fact]
    public async Task ALockThatIsHeldTooLong_ChangesNothing()
    {
        await using var host = await ScheduleHost.CreateAsync(fixture);
        var (pandit, _, self, schedule) = await host.WorkingAsync();
        var before = await StoredAsync(host, pandit.Id);
        await using (var holder = await host.Food.ConnectAsync())
        {
            await using var transaction = await holder.BeginTransactionAsync();
            await ShopMigrationKit.ExecuteAsync(holder, transaction, $"SELECT `Id` FROM `pandits` WHERE `Id` = '{pandit.Id}' FOR UPDATE");
            Assert.Equal("pandit_busy", await ScheduleHost.OutcomeAsync(() => host.OwnAsync(service => service.AddEntryAsync(self, pandit.Id, DayOff(Day), schedule.ETag))));
            await transaction.RollbackAsync();
        }
        Assert.Equal(before, await StoredAsync(host, pandit.Id));
    }
}
