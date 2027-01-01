using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;
using Xunit.Abstractions;
using ScheduleHost = Dharma.Admin.Api.Tests.PanditScheduleConcurrencyMySqlTests.ScheduleHost;

namespace Dharma.Admin.Api.Tests;

/// <summary>Free times on real MySQL with the real services: who counts, what is read together, the limits, and how long it takes.</summary>
public sealed class PanditAvailabilityMySqlTests(FoodFixture fixture, ITestOutputHelper output) : IClassFixture<FoodFixture>
{
    private static readonly VerificationCheckResult[] AllPassed = [.. Enum.GetValues<VerificationCheck>().Select(check => new VerificationCheckResult(check, true))];
    private static readonly DateOnly Day = PanditTimeZone.Find("Asia/Kolkata").DateAt(DateTimeOffset.UtcNow).AddDays(10);
    private static int nextCode = 500000;

    /// <summary>One that no other test uses.</summary>
    private static string NewCode() => Interlocked.Increment(ref nextCode).ToString(CultureInfo.InvariantCulture);
    private static string Tag(PanditScheduleDetails schedule) => schedule.ETag;

    private static async Task<PoojaDetails> PoojaAsync(ScheduleHost host, int minutes = 120, int pandits = 1, bool publish = true)
    {
        Task<T> Call<T>(Func<IPoojaAdministrationService, Task<T>> call) => host.CallAsync(call);
        var category = await Call(service => service.CreateCategoryAsync(host.Food.Admin, new PoojaCategoryInput(PoojaSql.Unique("Category"), null, 1)));
        await Call(service => service.SetCategoryActiveAsync(host.Food.Admin, category.Id, active: true, PoojaETag.Category(category.Version)));
        var pooja = await Call(service => service.CreateAsync(host.Food.Admin, new PoojaContent(category.Id, "Satyanarayan", "Short", "Long", null, null, minutes, pandits, ["Marathi"], 210_000, [], SamagriSupplier.Customer, [], 1)));
        if (!publish) return pooja;
        pooja = await Call(service => service.SubmitAsync(host.Food.Admin, pooja.Id, PoojaETag.Pooja(pooja.Version)));
        pooja = await Call(service => service.ApproveAsync(host.Food.Admin, pooja.Id, PoojaETag.Pooja(pooja.Version)));
        return await Call(service => service.PublishAsync(host.Food.Admin, pooja.Id, 1, PoojaETag.Pooja(pooja.Version)));
    }

    private sealed record Ready(Guid Id, PanditMember Member, AuditActor Self, PanditScheduleDetails Schedule, PanditOverview Overview);

    /// <summary>Verified and active, works every day from 9 to 18, comes to the PIN code and performs the Pooja.</summary>
    private static async Task<Ready> ReadyAsync(ScheduleHost host, string code, params Guid[] poojas)
    {
        var (pandit, member, self, schedule) = await host.WorkingAsync();
        var admin = host.Food.Admin;
        var current = (await host.CallAsync<IPanditAdministrationService, PanditOverview>(service => service.GetAsync(pandit.Id))).Details;
        var verified = await host.CallAsync<IPanditAdministrationService, PanditOverview>(service => service.VerifyAsync(admin, pandit.Id, AllPassed, null, PanditETag.Pandit(current.Version)));
        var active = await host.CallAsync<IPanditAdministrationService, PanditOverview>(service => service.ActivateAsync(admin, pandit.Id, PanditETag.Provider(verified.Details.ProviderVersion)));
        schedule = await host.AdminAsync(service => service.SetServiceAreaAsync(admin, pandit.Id, [code], Tag(schedule)));
        schedule = await host.AdminAsync(service => service.SetPoojasAsync(admin, pandit.Id, poojas, Tag(schedule)));
        return new Ready(pandit.Id, member, self, schedule, active);
    }

    private static Task<PoojaAvailability?> FindAsync(ScheduleHost host, Guid pooja, string code, DateOnly? first = null, DateOnly? last = null) =>
        host.CallAsync<IPanditAvailability, PoojaAvailability?>(service => service.FindAsync(new FreeTimesQuery(pooja, code, first ?? Day, last ?? first ?? Day)));

    private static string[] Times(PoojaAvailability? answer) => [.. answer!.Times.Select(time => time.StartsAt.ToString("HH:mm", CultureInfo.InvariantCulture))];

    [Fact]
    public async Task TimesAreThoseOfTheReleasedRevision_WithThePauseAroundOtherCeremonies()
    {
        await using var host = await ScheduleHost.CreateAsync(fixture);
        var (pooja, code) = (await PoojaAsync(host, minutes: 180), NewCode());
        var pandit = await ReadyAsync(host, code, pooja.Id);
        var answer = await FindAsync(host, pooja.Id, code);
        Assert.Equal((pooja.Live!.Id, 180, 1, true), (answer!.Terms.RevisionId, answer.Terms.DurationMinutes, answer.Terms.RequiredPandits, answer.IsAreaServed));
        Assert.Equal(["09:00", "09:30", "10:00", "10:30", "11:00", "11:30", "12:00", "12:30", "13:00", "13:30", "14:00", "14:30", "15:00"], Times(answer));
        Assert.Equal((TimeSpan.FromMinutes(330), TimeSpan.FromMinutes(180)), (answer.Times[0].StartsAt.Offset, answer.Times[0].EndsAt - answer.Times[0].StartsAt));

        host.Reserved.Times[pandit.Id] = [PanditScheduleConcurrencyMySqlTests.Ceremony(Day, 540, 600)];
        Assert.Equal("11:00", Times(await FindAsync(host, pooja.Id, code))[0]);
        await host.AdminAsync(service => service.SetSettingsAsync(host.Food.Admin, pandit.Id, "Asia/Kolkata", 120, Tag(pandit.Schedule)));
        Assert.Equal("12:00", Times(await FindAsync(host, pooja.Id, code))[0]);
        // Somebody else's ceremony changes nothing.
        host.Reserved.Times.Clear();
        host.Reserved.Times[Guid.NewGuid()] = [PanditScheduleConcurrencyMySqlTests.Ceremony(Day, 0, 1440)];
        Assert.Equal(13, Times(await FindAsync(host, pooja.Id, code)).Length);

        // A day has times, or not, whatever the length of the request; and never more than 31 days.
        var month = await FindAsync(host, pooja.Id, code, Day, Day.AddDays(30));
        Assert.Equal(31, month!.Times.Select(time => time.StartsAt.Date).Distinct().Count());
        foreach (var (first, last) in new[] { (Day, Day.AddDays(31)), (Day, Day.AddDays(-1)) }) Assert.Equal(400, (await Assert.ThrowsAsync<PanditException>(() => FindAsync(host, pooja.Id, code, first, last))).Status);
        Assert.Equal("pin_code_invalid", (await Assert.ThrowsAsync<PanditException>(() => FindAsync(host, pooja.Id, "41100"))).Code);
        // Outside the window the area is still served.
        Assert.Equal((true, 0), ((await FindAsync(host, pooja.Id, code, Day.AddDays(200)))!.IsAreaServed, (await FindAsync(host, pooja.Id, code, Day.AddDays(200)))!.Times.Count));
    }

    /// <summary>What is read must reach beyond the day that was asked for, in both directions.</summary>
    [Fact]
    public async Task TheDaysAroundTheOneAskedFor_Count()
    {
        await using var host = await ScheduleHost.CreateAsync(fixture);
        var (pooja, code) = (await PoojaAsync(host, minutes: 180), NewCode());
        var pandit = await ReadyAsync(host, code, pooja.Id);
        var schedule = await host.OwnAsync(service => service.SetHoursAsync(pandit.Self, pandit.Id, [.. Enum.GetValues<DayOfWeek>().Select(day => new WorkingPeriod(day, 0, 1440))], Tag(pandit.Schedule)));
        schedule = await host.AdminAsync(service => service.SetSettingsAsync(host.Food.Admin, pandit.Id, "Asia/Kolkata", 240, Tag(schedule)));
        Assert.Equal(48, Times(await FindAsync(host, pooja.Id, code)).Length);
        // Until 23:00 the evening before, and then four hours on the way.
        host.Reserved.Times[pandit.Id] = [PanditScheduleConcurrencyMySqlTests.Ceremony(Day.AddDays(-1), 1200, 1380)];
        Assert.Equal("03:00", Times(await FindAsync(host, pooja.Id, code))[0]);
        schedule = await host.OwnAsync(service => service.AddEntryAsync(pandit.Self, pandit.Id, new(CalendarEntryKind.DayOff, Day.AddDays(1), Day.AddDays(1), null, null), Tag(schedule)));
        Assert.Equal("21:00", Times(await FindAsync(host, pooja.Id, code))[^1]);
        // Once it is cancelled, it no longer counts.
        await host.OwnAsync(service => service.CancelEntryAsync(pandit.Self, pandit.Id, schedule.Schedule.Entries[0].Id, Tag(schedule)));
        Assert.Equal("23:30", Times(await FindAsync(host, pooja.Id, code))[^1]);
    }

    /// <summary>One Pandit for each, who is ready until exactly one thing is taken away.</summary>
    [Fact]
    public async Task APanditCountsOnly_WhileNothingIsMissing()
    {
        await using var host = await ScheduleHost.CreateAsync(fixture);
        var (pooja, other, admin) = (await PoojaAsync(host), await PoojaAsync(host), host.Food.Admin);
        Task Administer(Func<IPanditAdministrationService, Task> call) => host.CallAsync<IPanditAdministrationService, int>(async service => { await call(service); return 0; });
        (string Name, string Code, Func<Ready, Task> Take)[] cases =
        [
            ("provider", "provider_inactive", pandit => Administer(service => service.DeactivateAsync(admin, pandit.Id, DeactivationReason.RequestedByPandit, null, PanditETag.Provider(pandit.Overview.Details.ProviderVersion)))),
            // The provider stays active, so the verification alone must be enough.
            ("verification", "not_verified", pandit => Administer(service => service.RevokeVerificationAsync(admin, pandit.Id, VerificationRevocationReason.QualityConcern, null, PanditETag.Pandit(pandit.Overview.Details.Version)))),
            ("account", "provider_inactive no_active_member", pandit => Administer(async service =>
            {
                // An active provider keeps its only account.
                await service.DeactivateAsync(admin, pandit.Id, DeactivationReason.RequestedByPandit, null, PanditETag.Provider(pandit.Overview.Details.ProviderVersion));
                await service.RevokeMemberAsync(admin, pandit.Id, pandit.Member.Id, PanditETag.Member(pandit.Member.Version));
            })),
            ("user", "no_active_member", pandit => host.Food.RowsAsync($"UPDATE `users` SET `IsActive` = 0 WHERE `Id` = '{pandit.Member.UserId}'")),
            ("area", "pin_code_not_served", pandit => host.AdminAsync(service => service.SetServiceAreaAsync(admin, pandit.Id, [NewCode()], Tag(pandit.Schedule)))),
            ("pooja", "pooja_not_performed", pandit => host.AdminAsync(service => service.SetPoojasAsync(admin, pandit.Id, [other.Id], Tag(pandit.Schedule)))),
            ("hours", "no_working_time", pandit => host.OwnAsync(service => service.SetHoursAsync(pandit.Self, pandit.Id, [], Tag(pandit.Schedule)))),
            ("day", "no_working_time", pandit => host.OwnAsync(service => service.AddEntryAsync(pandit.Self, pandit.Id, new(CalendarEntryKind.Holiday, Day.AddDays(-2), Day, null, null), Tag(pandit.Schedule)))),
            ("part", "working_time_too_short", pandit => host.OwnAsync(service => service.SetHoursAsync(pandit.Self, pandit.Id, [new(Day.DayOfWeek, 540, 645)], Tag(pandit.Schedule)))),
            ("ceremony", "time_reserved", pandit => { host.Reserved.Times[pandit.Id] = [PanditScheduleConcurrencyMySqlTests.Ceremony(Day, 660, 960)]; return Task.CompletedTask; })
        ];
        foreach (var (name, missing, take) in cases)
        {
            var code = NewCode();
            var pandit = await ReadyAsync(host, code, pooja.Id);
            Task<ScheduleCheck> CheckAsync() => host.CallAsync<IPanditScheduleCheck, ScheduleCheck>(service => service.CheckAsync(pandit.Id, pooja.Id, code, Day));
            var times = Times(await FindAsync(host, pooja.Id, code));
            Assert.Equal((name, 15), (name, times.Length));
            Assert.Equal(times, (await CheckAsync()).Times.Select(time => time.StartsAt.ToString("HH:mm", CultureInfo.InvariantCulture)));
            Assert.Empty((await CheckAsync()).Missing);
            await take(pandit);
            Assert.Equal((name, 0), (name, Times(await FindAsync(host, pooja.Id, code)).Length));
            Assert.Equal((name, missing), (name, string.Join(' ', (await CheckAsync()).Missing)));
            Assert.Empty((await CheckAsync()).Times);
        }
    }

    /// <summary>What happens to the Pooja decides as well, although nobody touches the Pandit.</summary>
    [Fact]
    public async Task APoojaThatCustomersCannotSee_HasNoTimes_AndANewRevisionCountsAtOnce()
    {
        await using var host = await ScheduleHost.CreateAsync(fixture);
        var (pooja, draft, code) = (await PoojaAsync(host), await PoojaAsync(host, publish: false), NewCode());
        var pandit = await ReadyAsync(host, code, pooja.Id, draft.Id);
        Assert.Equal([(draft.Id, false), (pooja.Id, true)], pandit.Schedule.Poojas.Select(performed => (performed.PoojaId, performed.IsPublished)).OrderBy(performed => performed.IsPublished));
        Assert.Null(await FindAsync(host, draft.Id, code));
        Assert.Null(await FindAsync(host, Guid.NewGuid(), code));
        Assert.Equal(15, Times(await FindAsync(host, pooja.Id, code)).Length);

        Task<PoojaDetails> Step(Func<IPoojaAdministrationService, Task<PoojaDetails>> step) => host.CallAsync(step);
        var admin = host.Food.Admin;
        pooja = await Step(service => service.UnpublishAsync(admin, pooja.Id, null, PoojaETag.Pooja(pooja.Version)));
        Assert.Null(await FindAsync(host, pooja.Id, code));
        Assert.Equal(["pooja_not_published"], (await host.CallAsync<IPanditScheduleCheck, ScheduleCheck>(service => service.CheckAsync(pandit.Id, pooja.Id, code, Day))).Missing);
        pooja = await Step(service => service.PublishAsync(admin, pooja.Id, 1, PoojaETag.Pooja(pooja.Version)));
        Assert.Equal(15, Times(await FindAsync(host, pooja.Id, code)).Length);

        // Once archived it cannot be added, but it does not block the rest of the list.
        draft = await Step(service => service.ArchiveAsync(admin, draft.Id, null, PoojaETag.Pooja(draft.Version)));
        var schedule = await host.AdminAsync(service => service.SetPoojasAsync(admin, pandit.Id, [draft.Id], Tag(pandit.Schedule)));
        schedule = await host.AdminAsync(service => service.SetPoojasAsync(admin, pandit.Id, [pooja.Id], Tag(schedule)));
        Assert.Equal("pooja_archived", (await Assert.ThrowsAsync<PanditException>(() => host.AdminAsync(service => service.SetPoojasAsync(admin, pandit.Id, [pooja.Id, draft.Id], Tag(schedule))))).Code);
        Assert.Equal("pooja_not_found", (await Assert.ThrowsAsync<PanditException>(() => host.AdminAsync(service => service.SetPoojasAsync(admin, pandit.Id, [pooja.Id, Guid.NewGuid()], Tag(schedule))))).Code);
        // The row of a Pooja that is no longer performed stays, and the same one is used again.
        Assert.Equal(["0", "1"], (await host.Food.RowsAsync($"SELECT `IsActive` FROM `pandit_poojas` WHERE `PanditId` = '{pandit.Id}' ORDER BY `IsActive`")).Select(row => row[0]));
    }

    [Fact]
    public async Task APoojaForTwo_IsOfferedWhenTwoAreFreeTogether()
    {
        await using var host = await ScheduleHost.CreateAsync(fixture);
        var (pooja, code) = (await PoojaAsync(host, minutes: 60, pandits: 2), NewCode());
        var first = await ReadyAsync(host, code, pooja.Id);
        Assert.Equal((false, 0), ((await FindAsync(host, pooja.Id, code))!.IsAreaServed, (await FindAsync(host, pooja.Id, code))!.Times.Count));
        // The check is about one Pandit and says how many are needed.
        var check = await host.CallAsync<IPanditScheduleCheck, ScheduleCheck>(service => service.CheckAsync(first.Id, pooja.Id, code, Day));
        Assert.Equal((2, 17), (check.Terms!.RequiredPandits, check.Times.Count));
        var second = await ReadyAsync(host, code, pooja.Id);
        await host.OwnAsync(service => service.SetHoursAsync(second.Self, second.Id, [new(Day.DayOfWeek, 840, 1200)], Tag(second.Schedule)));
        Assert.Equal(["14:00", "14:30", "15:00", "15:30", "16:00", "16:30", "17:00"], Times(await FindAsync(host, pooja.Id, code)));
        host.Reserved.Times[first.Id] = [PanditScheduleConcurrencyMySqlTests.Ceremony(Day, 540, 870)];
        Assert.Equal(["15:30", "16:00", "16:30", "17:00"], Times(await FindAsync(host, pooja.Id, code)));
        // A third one fills the gap.
        await ReadyAsync(host, code, pooja.Id);
        Assert.Equal("14:00", Times(await FindAsync(host, pooja.Id, code))[0]);
    }

    /// <summary>Decision of 2026-12-31: a ceremony stays when its PIN code or Pooja is taken away, and it still occupies its time.</summary>
    [Fact]
    public async Task TakingAreaOrPoojaAway_IsPossibleDespiteAConfirmedCeremony_WhichStays()
    {
        await using var host = await ScheduleHost.CreateAsync(fixture);
        var (pooja, second, code) = (await PoojaAsync(host, 60), await PoojaAsync(host, 60), NewCode());
        var pandit = await ReadyAsync(host, code, pooja.Id, second.Id);
        host.Reserved.Times[pandit.Id] = [PanditScheduleConcurrencyMySqlTests.Ceremony(Day, 600, 720)];
        var schedule = await host.AdminAsync(service => service.SetPoojasAsync(host.Food.Admin, pandit.Id, [second.Id], Tag(pandit.Schedule)));
        Assert.Empty(Times(await FindAsync(host, pooja.Id, code)));
        Assert.Equal("13:00", Times(await FindAsync(host, second.Id, code))[0]);
        schedule = await host.AdminAsync(service => service.SetServiceAreaAsync(host.Food.Admin, pandit.Id, [], Tag(schedule)));
        Assert.Empty(Times(await FindAsync(host, second.Id, code)));
        Assert.Equal("schedule_time_reserved", await ScheduleHost.OutcomeAsync(() => host.OwnAsync(service => service.AddEntryAsync(pandit.Self, pandit.Id, new(CalendarEntryKind.DayOff, Day, Day, null, null), Tag(schedule)))));
    }

    /// <summary>
    /// The Pandit comes to the PIN code but has no hours; while somebody asks, the area is taken away and the hours are entered. Neither before nor after
    /// was there a free time, so none may be found, although each part was true at some moment.
    /// </summary>
    [Fact]
    public async Task ChangesDuringTheCalculation_AreNotMixedIntoTheAnswer()
    {
        await using var host = await ScheduleHost.CreateAsync(fixture);
        var (pooja, code) = (await PoojaAsync(host), NewCode());
        var pandit = await ReadyAsync(host, code, pooja.Id);
        var schedule = await host.OwnAsync(service => service.SetHoursAsync(pandit.Self, pandit.Id, [], Tag(pandit.Schedule)));
        var asked = 0;
        host.Reserved.Asked = async () =>
        {
            // The changes ask as well.
            if (Interlocked.Increment(ref asked) > 1) return;
            schedule = await host.AdminAsync(service => service.SetServiceAreaAsync(host.Food.Admin, pandit.Id, [], Tag(schedule)));
            schedule = await host.OwnAsync(service => service.SetHoursAsync(pandit.Self, pandit.Id, [new(Day.DayOfWeek, 540, 1080)], Tag(schedule)));
        };
        var answer = await FindAsync(host, pooja.Id, code);
        Assert.Equal(3, asked);
        Assert.Equal((true, 0), (answer!.IsAreaServed, answer.Times.Count));
        host.Reserved.Asked = null;
        Assert.False((await FindAsync(host, pooja.Id, code))!.IsAreaServed);
    }

    /// <summary>Many readers while hours and area change all the time. Every answer must be one of the states that existed, and nobody waits or fails.</summary>
    [Fact]
    public async Task ReadersAndChangesAtTheSameTime_DoNotDisturbEachOther()
    {
        await using var host = await ScheduleHost.CreateAsync(fixture);
        var (pooja, code) = (await PoojaAsync(host), NewCode());
        var pandit = await ReadyAsync(host, code, pooja.Id);
        var schedule = pandit.Schedule;
        var answers = new ConcurrentBag<(bool Served, string Times)>();
        using var stop = new CancellationTokenSource();
        var readers = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var answer = await FindAsync(host, pooja.Id, code);
                answers.Add((answer!.IsAreaServed, string.Join(' ', Times(answer))));
            }
        })).ToArray();
        WorkingPeriod[] morning = [new(Day.DayOfWeek, 540, 720)], evening = [new(Day.DayOfWeek, 1080, 1200)];
        for (var round = 0; round < 15; round++)
        {
            // The hours for the evening are only ever entered while the area is not served.
            schedule = await host.OwnAsync(service => service.SetHoursAsync(pandit.Self, pandit.Id, morning, Tag(schedule)));
            schedule = await host.AdminAsync(service => service.SetServiceAreaAsync(host.Food.Admin, pandit.Id, [], Tag(schedule)));
            schedule = await host.OwnAsync(service => service.SetHoursAsync(pandit.Self, pandit.Id, evening, Tag(schedule)));
            schedule = await host.OwnAsync(service => service.SetHoursAsync(pandit.Self, pandit.Id, morning, Tag(schedule)));
            schedule = await host.AdminAsync(service => service.SetServiceAreaAsync(host.Food.Admin, pandit.Id, [code], Tag(schedule)));
        }
        await stop.CancelAsync();
        await Task.WhenAll(readers);
        output.WriteLine($"{answers.Count} answers during 75 changes");
        Assert.True(answers.Count > 50);
        var full = string.Join(' ', Enumerable.Range(18, 15).Select(half => $"{half / 2:00}:{half % 2 * 30:00}"));
        Assert.Empty(answers.Distinct().Except([(true, full), (true, "09:00 09:30 10:00"), (false, "")]));
    }

    [Fact]
    public async Task TwoChangesOfAreaAndPoojas_WithTheSameVersion_LeaveOne()
    {
        await using var host = await ScheduleHost.CreateAsync(fixture);
        var pooja = await PoojaAsync(host);
        for (var round = 0; round < 3; round++)
        {
            var (pandit, _, self, schedule) = await host.WorkingAsync();
            var outcomes = await host.RaceAsync(pandit.Id, null,
                () => host.AdminAsync(service => service.SetServiceAreaAsync(host.Food.Admin, pandit.Id, ["411001"], Tag(schedule))),
                () => host.AdminAsync(service => service.SetPoojasAsync(host.Food.Admin, pandit.Id, [pooja.Id], Tag(schedule))),
                () => host.OwnAsync(service => service.SetHoursAsync(self, pandit.Id, [], Tag(schedule))));
            Assert.Equal(["ok", "version_mismatch", "version_mismatch"], outcomes.Order(StringComparer.Ordinal));
            var stored = await host.AdminAsync(service => service.GetAsync(pandit.Id));
            Assert.Equal((3L, 1), (stored.Version, stored.Schedule.Area.PostalCodes.Count + stored.Schedule.Poojas.Ids.Count + (stored.Schedule.Hours.Periods.Count == 0 ? 1 : 0)));
        }
    }

    /// <summary>Changes that were made earlier, as rows of the history, so that the test does not have to make them one by one.</summary>
    private static async Task<PanditScheduleDetails> WithHistoryAsync(ScheduleHost host, Guid pandit, Guid user, int count, string side, DateTimeOffset at)
    {
        var version = (await host.AdminAsync(service => service.GetAsync(pandit))).Version;
        await host.Food.RowsAsync("INSERT INTO `pandit_schedule_events` (`Id`, `PanditId`, `ScheduleVersion`, `Action`, `ActorKind`, `ActorUserId`, `Summary`, `CreatedAtUtc`) " +
            $"WITH RECURSIVE n AS (SELECT 1 AS i UNION ALL SELECT i + 1 FROM n WHERE i < {count}) SELECT UUID(), '{pandit}', {version} + i, 'HoursChanged', '{side}', '{user}', 'none', '{at.UtcDateTime:yyyy-MM-dd HH:mm:ss.ffffff}' FROM n");
        await host.Food.RowsAsync($"UPDATE `pandit_schedules` SET `Version` = {version + count} WHERE `PanditId` = '{pandit}'");
        return await host.AdminAsync(service => service.GetAsync(pandit));
    }

    [Fact]
    public async Task AfterTwoHundredOwnChangesInOneDay_OnlyAnAdministratorCanChangeSomething()
    {
        await using var host = await ScheduleHost.CreateAsync(fixture);
        var zone = PanditTimeZone.Find("Asia/Kolkata");
        // Midnight in India must not fall into the test.
        var (now, midnight) = (DateTimeOffset.UtcNow, zone.StartOf(zone.DateAt(DateTimeOffset.UtcNow)));
        if (zone.StartOf(zone.DateAt(now).AddDays(1)) - now < TimeSpan.FromMinutes(2)) await Task.Delay(TimeSpan.FromMinutes(2));
        else if (now - midnight < TimeSpan.FromSeconds(5)) await Task.Delay(TimeSpan.FromSeconds(5));
        midnight = zone.StartOf(zone.DateAt(DateTimeOffset.UtcNow));
        var (pandit, _, self, _) = await host.WorkingAsync();
        CalendarEntryInput Off(int days) => new(CalendarEntryKind.Unavailable, Day.AddDays(days), Day.AddDays(days), 540, 600);
        // Neither those of yesterday count nor those of administrators. WorkingAsync has made one today.
        await WithHistoryAsync(host, pandit.Id, self.UserId, 300, "Pandit", midnight.AddMilliseconds(-1));
        await WithHistoryAsync(host, pandit.Id, host.Food.Admin.UserId, 300, "Administrator", midnight);
        var schedule = await WithHistoryAsync(host, pandit.Id, self.UserId, 199, "Pandit", midnight);
        // The first one today came before the rows above, so exactly 199 of today are certain for the newest 199; one more is possible only if fewer than 200 are of today.
        await host.Food.RowsAsync($"UPDATE `pandit_schedule_events` SET `CreatedAtUtc` = '{midnight.UtcDateTime.AddDays(-1):yyyy-MM-dd HH:mm:ss}' WHERE `PanditId` = '{pandit.Id}' AND `ScheduleVersion` = 2");
        schedule = await host.OwnAsync(service => service.AddEntryAsync(self, pandit.Id, Off(0), Tag(schedule)));
        var before = await PanditScheduleConcurrencyMySqlTests.StoredAsync(host, pandit.Id);
        foreach (var call in new Func<IOwnPanditSchedule, Task<PanditScheduleDetails>>[]
                 {
                     service => service.AddEntryAsync(self, pandit.Id, Off(1), Tag(schedule)), service => service.SetHoursAsync(self, pandit.Id, [], Tag(schedule)),
                     service => service.CancelEntryAsync(self, pandit.Id, schedule.Schedule.Entries[0].Id, Tag(schedule))
                 })
        {
            var refusal = await Assert.ThrowsAsync<PanditException>(() => host.OwnAsync(call));
            Assert.Equal(("schedule_change_limit", 429), (refusal.Code, refusal.Status));
        }
        Assert.Equal(before, await PanditScheduleConcurrencyMySqlTests.StoredAsync(host, pandit.Id));
        Assert.DoesNotContain(await host.Food.AuditAsync(pandit.Id), record => record.Contains("schedule_change_limit", StringComparison.Ordinal));
        // Sending the same again is no change, and reading is always possible.
        Assert.Equal(schedule.Version, (await host.OwnAsync(service => service.SetHoursAsync(self, pandit.Id, schedule.Schedule.Hours.Periods.ToArray(), Tag(schedule)))).Version);
        schedule = await host.AdminAsync(service => service.AddEntryAsync(host.Food.Admin, pandit.Id, Off(1), Tag(schedule)));
        // The next day everything is possible again.
        await host.Food.RowsAsync($"UPDATE `pandit_schedule_events` SET `CreatedAtUtc` = `CreatedAtUtc` - INTERVAL 1 DAY WHERE `PanditId` = '{pandit.Id}'");
        Assert.Equal(3, (await host.OwnAsync(service => service.AddEntryAsync(self, pandit.Id, Off(2), Tag(schedule)))).Schedule.Entries.Count);
    }

    [Fact]
    public async Task ALimitOfExceptions_HoldsForBothSides_AndLetsGoWhenOneIsCancelled()
    {
        await using var host = await ScheduleHost.CreateAsync(fixture);
        var (pandit, _, self, schedule) = await host.WorkingAsync();
        // One that is over and one that was cancelled do not count.
        string Row(string first, string cancelled) => $"('{Guid.NewGuid()}', '{pandit.Id}', 'DayOff', {first}, {first}, '{self.UserId}', UTC_TIMESTAMP(6), {cancelled})";
        var rows = Enumerable.Range(0, 59).Select(index => Row($"'{Day.AddDays(index):yyyy-MM-dd}'", "NULL, NULL")).Append(Row($"'{Day.AddDays(-20):yyyy-MM-dd}'", "NULL, NULL")).Append(Row($"'{Day:yyyy-MM-dd}'", $"UTC_TIMESTAMP(6), '{self.UserId}'"));
        await host.Food.RowsAsync("INSERT INTO `pandit_calendar_entries` (`Id`, `PanditId`, `Kind`, `FirstDate`, `LastDate`, `CreatedByUserId`, `CreatedAtUtc`, `CancelledAtUtc`, `CancelledByUserId`) VALUES " + string.Join(", ", rows));
        CalendarEntryInput Holiday(int days) => new(CalendarEntryKind.Holiday, Day.AddDays(days), Day.AddDays(days), null, null);
        schedule = await host.OwnAsync(service => service.AddEntryAsync(self, pandit.Id, Holiday(100), Tag(schedule)));
        Assert.Equal(60, schedule.Schedule.Entries.Count);
        foreach (var call in new Func<Task>[] { () => host.OwnAsync(service => service.AddEntryAsync(self, pandit.Id, Holiday(101), Tag(schedule))), () => host.AdminAsync(service => service.AddEntryAsync(host.Food.Admin, pandit.Id, Holiday(101), Tag(schedule))) })
        {
            var refusal = await Assert.ThrowsAsync<PanditException>(call);
            Assert.Equal(("schedule_entry_limit", 409), (refusal.Code, refusal.Status));
        }
        schedule = await host.OwnAsync(service => service.AddEntryAsync(self, pandit.Id, new(CalendarEntryKind.Unavailable, Day.AddDays(120), Day.AddDays(120), 540, 600), Tag(schedule)));
        schedule = await host.OwnAsync(service => service.CancelEntryAsync(self, pandit.Id, schedule.Schedule.Entries[0].Id, Tag(schedule)));
        Assert.Equal(61, (await host.OwnAsync(service => service.AddEntryAsync(self, pandit.Id, Holiday(101), Tag(schedule)))).Schedule.Entries.Count);
    }

    /// <summary>
    /// 50 Pandits in one PIN code, each with two periods a day, 40 exceptions and 60 ceremonies, among 400 others. The goals are 0.5 s for a day and 1 s for
    /// 31 days (criterion 11); the test only fails at several times that, because it shares its computer with other tests.
    /// </summary>
    [Fact]
    public async Task FiftyPanditsInOnePinCode_AreAnsweredQuickly()
    {
        await using var host = await ScheduleHost.CreateAsync(fixture);
        var (pooja, code, elsewhere) = (await PoojaAsync(host, pandits: 2), NewCode(), NewCode());
        var template = await ReadyAsync(host, code, pooja.Id);
        await host.OwnAsync(service => service.SetHoursAsync(template.Self, template.Id, [.. Enum.GetValues<DayOfWeek>().SelectMany(day => new WorkingPeriod[] { new(day, 480, 780), new(day, 900, 1260) })], Tag(template.Schedule)));
        // Copies of the ready Pandit, table by table.
        await using (var connection = await host.Food.ConnectAsync())
        {
            await CopyAsync("CREATE TEMPORARY TABLE `copies` (`i` int PRIMARY KEY, `Org` char(36) CHARACTER SET ascii NOT NULL, `Pandit` char(36) CHARACTER SET ascii NOT NULL, `Usr` char(36) CHARACTER SET ascii NOT NULL)");
            await CopyAsync("INSERT INTO `copies` VALUES " + string.Join(", ", Enumerable.Range(1, 449).Select(index => $"({index}, '{Guid.NewGuid()}', '{Guid.NewGuid()}', '{Guid.NewGuid()}')")));
            var organization = template.Overview.Details.Provider.OrganizationId;
            await CopyRowsAsync("users", $"`Id` = '{template.Member.UserId}'", ("Id", "c.`Usr`"), ("PhoneNormalized", "CONCAT('+9155', LPAD(c.`i`, 8, '0'))"), ("PhoneLookupHash", "SHA2(c.`Usr`, 256)"));
            await CopyRowsAsync("partner_organizations", $"`Id` = '{organization}'", ("Id", "c.`Org`"));
            await CopyRowsAsync("partner_memberships", $"`OrganizationId` = '{organization}'", ("Id", "UUID()"), ("OrganizationId", "c.`Org`"), ("UserId", "c.`Usr`"));
            await CopyRowsAsync("service_providers", $"`OrganizationId` = '{organization}'", ("OrganizationId", "c.`Org`"));
            await CopyRowsAsync("pandits", $"`Id` = '{template.Id}'", ("Id", "c.`Pandit`"), ("OrganizationId", "c.`Org`"));
            foreach (var table in new[] { "pandit_schedules", "pandit_weekly_hours", "pandit_poojas" }) await CopyRowsAsync(table, $"`PanditId` = '{template.Id}'", ("PanditId", "c.`Pandit`"));
            await CopyRowsAsync("pandit_service_areas", $"`PanditId` = '{template.Id}'", ("PanditId", "c.`Pandit`"), ("PostalCode", $"IF(c.`i` < 50, '{code}', '{elsewhere}')"));
            await CopyAsync("INSERT INTO `pandit_calendar_entries` (`Id`, `PanditId`, `Kind`, `FirstDate`, `LastDate`, `StartMinute`, `EndMinute`, `CreatedByUserId`, `CreatedAtUtc`) " +
                $"SELECT UUID(), c.`Pandit`, 'Unavailable', DATE_ADD('{Day:yyyy-MM-dd}', INTERVAL n.`i` DAY), DATE_ADD('{Day:yyyy-MM-dd}', INTERVAL n.`i` DAY), 600, 660, '{template.Member.UserId}', UTC_TIMESTAMP(6) " +
                "FROM `copies` c JOIN (WITH RECURSIVE x AS (SELECT 1 AS i UNION ALL SELECT i + 1 FROM x WHERE i < 40) SELECT i FROM x) n");
            foreach (var row in await ShopMigrationKit.RowsAsync(connection, "SELECT `Pandit` FROM `copies`"))
                host.Reserved.Times[Guid.Parse(row[0])] = [.. Enumerable.Range(0, 60).Select(index => PanditScheduleConcurrencyMySqlTests.Ceremony(Day.AddDays(index), 960, 1080))];

            async Task CopyAsync(string sql)
            {
                await using var command = new MySqlConnector.MySqlCommand(sql, connection);
                await command.ExecuteNonQueryAsync();
            }
            async Task CopyRowsAsync(string table, string where, params (string Column, string Value)[] changed)
            {
                var columns = (await ShopMigrationKit.RowsAsync(connection, $"SELECT `COLUMN_NAME` FROM information_schema.COLUMNS WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = '{table}' AND `EXTRA` NOT LIKE '%GENERATED%' ORDER BY `ORDINAL_POSITION`")).Select(row => row[0]).ToArray();
                var values = columns.Select(column => changed.Where(change => change.Column == column).Select(change => change.Value).SingleOrDefault() ?? $"t.`{column}`");
                await CopyAsync($"INSERT INTO `{table}` ({string.Join(", ", columns.Select(column => $"`{column}`"))}) SELECT {string.Join(", ", values)} FROM `{table}` t JOIN `copies` c WHERE t.{where}");
            }
        }
        foreach (var (days, goal) in new[] { (1, 500), (31, 1000) })
        {
            var times = new List<double>();
            for (var run = 0; run < 7; run++)
            {
                var clock = Stopwatch.StartNew();
                var answer = await FindAsync(host, pooja.Id, code, Day, Day.AddDays(days - 1));
                times.Add(clock.Elapsed.TotalMilliseconds);
                Assert.Equal((true, days), (answer!.IsAreaServed, answer.Times.Select(time => time.StartsAt.Date).Distinct().Count()));
            }
            var median = times.Order().ElementAt(3);
            output.WriteLine($"{days} day(s), 50 of 450 Pandits: median {median:0} ms, slowest {times.Max():0} ms, goal {goal} ms");
            Assert.True(median < goal * 4, $"{days} day(s) took {median:0} ms");
        }
        // The search begins with one of the two indexes for it, not with the whole table.
        var plan = await host.Food.RowsAsync($"EXPLAIN SELECT p.`PanditId` FROM `pandit_poojas` p JOIN `pandit_service_areas` a ON a.`PanditId` = p.`PanditId` WHERE p.`PoojaId` = '{pooja.Id}' AND p.`IsActive` AND a.`PostalCode` = '{code}'");
        output.WriteLine(string.Join('\n', plan.Select(row => string.Join(" | ", row))));
        Assert.DoesNotContain(plan, row => row.Contains("ALL"));
    }
}
