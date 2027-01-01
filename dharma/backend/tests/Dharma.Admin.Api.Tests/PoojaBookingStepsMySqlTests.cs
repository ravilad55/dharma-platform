using Dharma.Booking.Application;
using Dharma.Booking.Domain;
using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;
using static Dharma.Admin.Api.Tests.BookingHost;

namespace Dharma.Admin.Api.Tests;

/// <summary>The steps of bookings on real MySQL: repeated, late and at the same moment. The other half of <see cref="PoojaBookingConcurrencyMySqlTests"/>.</summary>
public sealed class PoojaBookingStepsMySqlTests(FoodFixture fixture) : IClassFixture<FoodFixture>
{
    private const string NotFree = BookingException.TimeNotAvailable;
    private const string Reserved = "schedule_time_reserved";

    private static CalendarEntryInput DayOff(DateOnly day) => new(CalendarEntryKind.DayOff, day, day, null, null);
    private static string[] Sorted(IEnumerable<string> outcomes) => [.. outcomes.Order(StringComparer.Ordinal)];
    /// <summary>Requests of the other tests in this database would be overdue as well.</summary>
    private static Task ForgetOthersAsync(BookingHost host) => host.Food.ExecuteAsync("UPDATE `pooja_bookings` SET `DeadlineUtc` = `StartsAtUtc` WHERE `State` = 'Requested'");
    private static async Task<string> CountAsync(BookingHost host, string from) => (await host.Food.RowsAsync("SELECT COUNT(*) FROM " + from))[0][0];

    /// <summary>8, 9 and 10. Pooja, PIN code and pause change after the confirmation, and the catalogue too. The booking stays as it was agreed.</summary>
    [Fact]
    public async Task ChangesOfServicesAreaPauseAndCatalogue_LeaveAConfirmedBookingAlone()
    {
        await using var host = await CreateAsync(fixture);
        var (pooja, code) = (await host.PoojaAsync(), NewCode());
        var (shortOne, elsewhere) = (await host.PoojaAsync(minutes: 30), NewCode());
        var pandit = await host.ReadyAsync(code, pooja.Id, shortOne.Id);
        var booking = await host.ConfirmedAsync(pooja, code, At(12), pandit);
        var waiting = await host.RequestAsync(await host.Food.AddUserAsync(), pooja, code, At(12, days: 1));
        async Task<string[]> StoredAsync() => [.. (await host.Food.RowsAsync($"SELECT CONCAT_WS('|', `b`.`State`, `b`.`Version`, `b`.`StartsAtUtc`, `b`.`PriceMinor`, `b`.`PoojaName`, `a`.`State`, `a`.`PauseMinutes`, `a`.`EndsAtUtc`) FROM `pooja_bookings` `b` JOIN `pooja_booking_assignments` `a` ON `a`.`BookingId` = `b`.`Id` WHERE `b`.`Id` = '{booking.Id}'")).Select(row => row[0])];
        var before = await StoredAsync();

        var schedule = await host.ScheduleAsync(service => service.SetPoojasAsync(host.Admin, pandit.Id, [shortOne.Id], pandit.Schedule.ETag));
        schedule = await host.ScheduleAsync(service => service.SetServiceAreaAsync(host.Admin, pandit.Id, [elsewhere], schedule.ETag));
        schedule = await host.ScheduleAsync(service => service.SetSettingsAsync(host.Admin, pandit.Id, "Asia/Kolkata", 0, schedule.ETag));
        await host.CallAsync<IPoojaAdministrationService, PoojaDetails>(service => service.UnpublishAsync(host.Admin, pooja.Id, "Invented reason", PoojaETag.Pooja(pooja.Version)));
        Assert.Equal(before, await StoredAsync());

        // The hour that was agreed still lies around the ceremony, although the schedule now has no pause.
        await RefusedAsync(NotFree, 409, async () => await host.RequestAsync(await host.Food.AddUserAsync(), shortOne, elsewhere, At(14, 30)));
        await RefusedAsync(NotFree, 409, async () => await host.RequestAsync(await host.Food.AddUserAsync(), shortOne, elsewhere, At(11)));
        await host.RequestAsync(await host.Food.AddUserAsync(), shortOne, elsewhere, At(15));
        await host.RequestAsync(await host.Food.AddUserAsync(), shortOne, elsewhere, At(10, 30));
        // A longer pause does not disturb ceremonies that exist already, and counts for new ones.
        schedule = await host.ScheduleAsync(service => service.SetSettingsAsync(host.Admin, pandit.Id, "Asia/Kolkata", 240, schedule.ETag));
        Assert.Equal(before, await StoredAsync());
        await RefusedAsync(NotFree, 409, async () => await host.RequestAsync(await host.Food.AddUserAsync(), shortOne, elsewhere, At(17)));

        // A request that only waits is not confirmed any more once its Pooja is withdrawn.
        var ended = await host.AcceptAsync(pandit, waiting);
        Assert.Equal((BookingState.Declined, 0), (ended.State, ended.Held().Count));
        // And the confirmed one can still be completed.
        host.Food.Clock.Now = booking.EndsAtUtc;
        Assert.Equal(BookingState.Completed, (await host.PanditAsync(service => service.FinishAsync(pandit.Self.UserId, pandit.Id, booking.Id, new BookingEnd(null), BookingETag.Of(booking)))).State);
        await host.AssertConsistentAsync();
    }

    /// <summary>12. Repeated answers, one after the other and at once.</summary>
    [Fact]
    public async Task ARepeatedAnswer_ChangesNothingMore()
    {
        await using var host = await CreateAsync(fixture);
        var (pooja, code, pandits) = await host.WorldAsync(pandits: 2, required: 2);
        var requested = await host.RequestAsync(await host.Food.AddUserAsync(), pooja, code, At(10));
        var accepted = await host.RaceAsync(BookingRow(requested.Id), [.. Enumerable.Range(0, 1).Select(_ => (Func<Task>)(() => host.AcceptAsync(pandits[0], requested)))]);
        Assert.Equal(["ok"], accepted);
        Assert.All(await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => OutcomeAsync(() => host.AcceptAsync(pandits[0], requested)))), outcome => Assert.Equal("ok", outcome));
        var booking = await host.ReadAsync(requested.Id);
        Assert.Equal(2, booking.Version);
        // The other one saw an older version: that is a conflict and no confirmation.
        await RefusedAsync("version_mismatch", 412, () => host.AcceptAsync(pandits[1], requested));
        // Both at once with the same version: one counts, the other one looks again.
        Task<PoojaBooking> DeclineAsync(Bookable pandit, PoojaBooking seen) => host.PanditAsync(service => service.DeclineAsync(pandit.Self.UserId, pandit.Id, seen.Id, "Invented reason", BookingETag.Of(seen)));
        Assert.Equal(["ok"], await host.RaceAsync(BookingRow(booking.Id), () => DeclineAsync(pandits[1], booking)));
        Assert.All(await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => OutcomeAsync(() => DeclineAsync(pandits[1], booking)))), outcome => Assert.Equal("ok", outcome));
        booking = await host.ReadAsync(booking.Id);
        Assert.Equal((BookingState.Declined, 3L), (booking.State, booking.Version));
        // What is over stays over.
        await RefusedAsync(PoojaBooking.StepNotPossible, 409, () => host.AcceptAsync(pandits[0], booking));
        await RefusedAsync(PoojaBooking.StepNotPossible, 409, () => host.CustomerAsync(service => service.CancelAsync(booking.CustomerUserId, booking.Id, "Invented", BookingETag.Of(booking))));
        await host.AssertConsistentAsync();
    }

    /// <summary>
    /// A step that is refused writes nothing, so it can only wait if it locks the booking before it decides. The version in the table alone would still
    /// keep two steps apart, but only after both had done all their work.
    /// </summary>
    [Fact]
    public async Task EveryStepLocksTheBookingBeforeItDecides()
    {
        await using var host = await CreateAsync(fixture);
        var (pooja, code, pandits) = await host.WorldAsync();
        var booking = await host.RequestAsync(await host.Food.AddUserAsync(), pooja, code, At(10));
        const string Old = "\"b1-9\"";
        Assert.Equal(["version_mismatch"], await host.RaceAsync(BookingRow(booking.Id), () => host.PanditAsync(service => service.AcceptAsync(pandits[0].Self.UserId, pandits[0].Id, booking.Id, Old))));
        Assert.Equal(["version_mismatch"], await host.RaceAsync(BookingRow(booking.Id), () => host.CustomerAsync(service => service.CancelAsync(booking.CustomerUserId, booking.Id, "Invented", Old))));
        Assert.Equal(["version_mismatch"], await host.RaceAsync(BookingRow(booking.Id), () => host.AdminAsync(service => service.CancelAsync(host.Admin, booking.Id, "Invented", Old))));
    }

    /// <summary>Two different Pandits answer the same version at the same moment.</summary>
    [Fact]
    public async Task TwoPanditsWhoAnswerAtOnce_AreNeverMixedUp()
    {
        await using var host = await CreateAsync(fixture);
        var (pooja, code, pandits) = await host.WorldAsync(pandits: 2, required: 2);
        var booking = await host.RequestAsync(await host.Food.AddUserAsync(), pooja, code, At(10));
        Assert.Equal(["ok", "version_mismatch"], Sorted(await host.RaceAsync(BookingRow(booking.Id), () => host.AcceptAsync(pandits[0], booking), () => host.AcceptAsync(pandits[1], booking))));
        var now = await host.ReadAsync(booking.Id);
        Assert.Equal((BookingState.Requested, 2L, 1), (now.State, now.Version, now.Active.Count(assignment => assignment.State == AssignmentState.Accepted)));
        await host.AssertConsistentAsync();
    }

    /// <summary>13. The worker runs several times at once, and while somebody accepts at the last moment.</summary>
    [Fact]
    public async Task TheExpiryRunsManyTimesAtOnce_AndEndsEveryRequestOnce()
    {
        await using var host = await CreateAsync(fixture);
        var (pooja, code, pandits) = await host.WorldAsync(pandits: 2);
        await ForgetOthersAsync(host);
        var bookings = new List<PoojaBooking>();
        for (var index = 0; index < 4; index++) bookings.Add(await host.RequestAsync(await host.Food.AddUserAsync(), pooja, code, At(10, days: index)));
        var kept = await host.ConfirmedAsync(pooja, code, At(15, days: 5), pandits);
        host.Food.Clock.Now = bookings[^1].DeadlineUtc.AddMilliseconds(-1);
        // The first ones are over, the last one is not.
        Assert.Equal(new BookingExpiryRun(3, 0), await host.ExpireAsync());
        host.Food.Clock.Now = bookings[^1].DeadlineUtc;
        // Nobody can accept or cancel any more, also before the worker came.
        var last = bookings[^1];
        await RefusedAsync(PoojaBooking.DeadlinePassed, 409, () => host.AcceptAsync(pandits.Single(pandit => pandit.Id == last.Active.Single().PanditId), last));
        await RefusedAsync(PoojaBooking.DeadlinePassed, 409, () => host.CustomerAsync(service => service.CancelAsync(last.CustomerUserId, last.Id, "Invented", BookingETag.Of(last))));
        var runs = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(host.ExpireAsync)));
        Assert.Equal((1, 0), (runs.Sum(run => run.Ended), runs.Sum(run => run.Failed)));
        foreach (var booking in bookings)
        {
            var after = await host.ReadAsync(booking.Id);
            Assert.Equal((BookingState.Expired, 2L, AssignmentState.Released), (after.State, after.Version, after.Assignments.Single().State));
        }
        Assert.Equal(BookingState.Confirmed, (await host.ReadAsync(kept.Id)).State);
        Assert.Equal("8", await CountAsync(host, $"`pooja_booking_quarters` WHERE `BookingId` IN ('{string.Join("', '", bookings.Append(kept).Select(booking => booking.Id))}')"));
        await host.AssertConsistentAsync();
    }

    /// <summary>14, 15 and 16. A new time is held in addition, and each way out releases exactly the right one.</summary>
    [Theory]
    [InlineData("accept"), InlineData("decline"), InlineData("expire"), InlineData("cancel")]
    public async Task ANewTimeIsHeldInAddition_AndOnlyTheRightOneIsReleased(string end)
    {
        await using var host = await CreateAsync(fixture);
        var (pooja, code, pandits) = await host.WorldAsync(pandits: 2, required: 2);
        var booking = await host.ConfirmedAsync(pooja, code, At(10), pandits);
        var bystander = await host.ConfirmedAsync(pooja, code, At(10, days: 2), pandits);
        // It overlaps the old time by an hour: what both need is held once.
        booking = await host.CustomerAsync(service => service.RequestMoveAsync(booking.CustomerUserId, booking.Id, At(11), NewKey(), BookingETag.Of(booking)));
        Assert.Equal((BookingState.Confirmed, At(10), 24), (booking.State, booking.StartsAtUtc, booking.Held().Count));
        await host.AssertConsistentAsync();
        foreach (var hour in new[] { 10, 12 }) await RefusedAsync(NotFree, 409, async () => await host.RequestAsync(await host.Food.AddUserAsync(), pooja, code, At(hour)));
        // The new time is protected against schedule changes as well.
        Assert.Equal(Reserved, await OutcomeAsync(() => host.OwnScheduleAsync(service => service.AddEntryAsync(pandits[0].Self, pandits[0].Id, new(CalendarEntryKind.Unavailable, Day, Day, 750, 780), pandits[0].Schedule.ETag))));

        PoojaBooking after;
        Task<PoojaBooking> AnswerAsync(Bookable pandit, PoojaBooking seen, bool accept) => host.PanditAsync(service => service.AnswerMoveAsync(pandit.Self.UserId, pandit.Id, seen.Id, accept, BookingETag.Of(seen)));
        switch (end)
        {
            case "accept":
                after = await AnswerAsync(pandits[0], booking, accept: true);
                Assert.Equal((At(10), 24), (after.StartsAtUtc, after.Held().Count));
                after = await AnswerAsync(pandits[1], after, accept: true);
                break;
            case "decline":
                after = await AnswerAsync(pandits[1], booking, accept: false);
                break;
            case "expire":
                await ForgetOthersAsync(host);
                host.Food.Clock.Now = booking.Move!.DeadlineUtc;
                Assert.Equal(new BookingExpiryRun(1, 0), await host.ExpireAsync());
                Assert.Equal(new BookingExpiryRun(0, 0), await host.ExpireAsync());
                after = await host.ReadAsync(booking.Id);
                break;
            default:
                after = await host.CustomerAsync(service => service.CancelAsync(booking.CustomerUserId, booking.Id, "Invented reason", BookingETag.Of(booking)));
                break;
        }
        Assert.Equal(end == "cancel" ? BookingState.Cancelled : BookingState.Confirmed, after.State);
        Assert.Equal(end == "accept" ? At(11) : At(10), after.StartsAtUtc);
        Assert.Equal(end switch { "accept" => MoveState.Accepted, "decline" => MoveState.Declined, "expire" => MoveState.Expired, _ => MoveState.Ended }, after.Move!.State);
        Assert.Equal(end == "cancel" ? "0" : "16", await CountAsync(host, $"`pooja_booking_quarters` WHERE `BookingId` = '{booking.Id}'"));
        Assert.Equal("16", await CountAsync(host, $"`pooja_booking_quarters` WHERE `BookingId` = '{bystander.Id}'"));
        await host.AssertConsistentAsync();
        host.Food.Clock.Now = null;
        // What was released can be booked again.
        if (end is "cancel") await host.RequestAsync(await host.Food.AddUserAsync(), pooja, code, At(10));
        await host.AssertConsistentAsync();
    }

    /// <summary>17. The exchange, alone and against a request for the same replacement.</summary>
    [Fact]
    public async Task AnExchangeIsCompleteOrDoesNotHappen()
    {
        await using var host = await CreateAsync(fixture);
        var (pooja, code) = (await host.PoojaAsync(), NewCode());
        var pandit = await host.ReadyAsync(code, pooja.Id);
        for (var round = 0; round < 4; round++)
        {
            var start = At(10, days: round);
            var booking = await host.ConfirmedAsync(pooja, code, start, pandit);
            var replacement = await host.ReadyAsync(code, pooja.Id);
            var customer = await host.Food.AddUserAsync();
            var exchange = new PanditExchange(pandit.Id, replacement.Id, "Invented reason", DateTimeOffset.UtcNow);
            var outcomes = await host.RaceAsync(PanditRow(replacement.Id), () => host.AdminAsync(service => service.ExchangeAsync(host.Admin, booking.Id, exchange, BookingETag.Of(booking))), () => host.RequestAsync(customer, pooja, code, start));
            var after = await host.ReadAsync(booking.Id);
            Assert.Equal((BookingState.Confirmed, start), (after.State, after.StartsAtUtc));
            if (outcomes[0] == "ok")
            {
                Assert.Equal((replacement.Id, AssignmentState.Accepted, true, host.Admin.UserId), (after.Active.Single().PanditId, after.Active.Single().State, after.Active.Single().IsLead, after.Active.Single().Agreement!.ConfirmedByUserId));
                // The first Pandit is free again, so the customer may have got that time.
                Assert.Contains(outcomes[1], new[] { "ok", NotFree });
            }
            else
            {
                Assert.Equal(("replacement_not_available", "ok", pandit.Id), (outcomes[0], outcomes[1], after.Active.Single().PanditId));
            }
            await host.CallAsync<IPanditAdministrationService, PanditOverview>(service => service.DeactivateAsync(host.Admin, replacement.Id, DeactivationReason.RequestedByPandit, null, PanditETag.Provider(replacement.Overview.Details.ProviderVersion)));
            await host.AssertConsistentAsync();
        }
    }

    /// <summary>22 and 23. Neither a confirmed nor a waiting ceremony can lose its working time, whoever changes the schedule.</summary>
    [Theory]
    [InlineData(true), InlineData(false)]
    public async Task NoScheduleChange_TakesTheTimeOfABookingAway(bool confirmed)
    {
        await using var host = await CreateAsync(fixture);
        var (pooja, code, pandits) = await host.WorldAsync();
        var (pandit, id, tag) = (pandits[0], pandits[0].Id, pandits[0].Schedule.ETag);
        var booking = confirmed ? await host.ConfirmedAsync(pooja, code, At(10), pandit) : await host.RequestAsync(await host.Food.AddUserAsync(), pooja, code, At(10));
        WorkingPeriod[] late = [.. Enum.GetValues<DayOfWeek>().Select(day => new WorkingPeriod(day, 660, 1080))];
        Func<Task>[] changes =
        [
            () => host.OwnScheduleAsync(service => service.AddEntryAsync(pandit.Self, id, DayOff(Day), tag)),
            () => host.OwnScheduleAsync(service => service.AddEntryAsync(pandit.Self, id, new(CalendarEntryKind.Holiday, Day.AddDays(-2), Day.AddDays(2), null, null), tag)),
            () => host.OwnScheduleAsync(service => service.AddEntryAsync(pandit.Self, id, new(CalendarEntryKind.Unavailable, Day, Day, 705, 720), tag)),
            () => host.OwnScheduleAsync(service => service.SetHoursAsync(pandit.Self, id, late, tag)),
            () => host.ScheduleAsync(service => service.AddEntryAsync(host.Admin, id, DayOff(Day), tag)),
            () => host.ScheduleAsync(service => service.SetHoursAsync(host.Admin, id, [], tag)),
            () => host.ScheduleAsync(service => service.SetSettingsAsync(host.Admin, id, "Europe/Berlin", 60, tag))
        ];
        foreach (var change in changes) Assert.Equal(Reserved, await OutcomeAsync(change));
        Assert.Equal(pandit.Schedule.Version, (await host.ScheduleAsync(service => service.GetAsync(id))).Version);
        Assert.Equal(booking.Version, (await host.ReadAsync(booking.Id)).Version);
        // Once it is cancelled, the day is free.
        await host.CustomerAsync(service => service.CancelAsync(booking.CustomerUserId, booking.Id, "Invented reason", BookingETag.Of(booking)));
        Assert.Equal("ok", await OutcomeAsync(changes[0]));
        await host.AssertConsistentAsync();
    }
}
