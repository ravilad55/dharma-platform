using Dharma.Booking.Application;
using Dharma.Booking.Domain;
using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;
using static Dharma.Admin.Api.Tests.BookingHost;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The mandatory concurrency tests of the booking engine on real MySQL, with the real services and nothing simulated. Another session holds a row until
/// all calls wait for it, so the calls really meet. Each test ends with <see cref="BookingHost.AssertConsistentAsync"/>.
/// </summary>
public sealed class PoojaBookingConcurrencyMySqlTests(FoodFixture fixture) : IClassFixture<FoodFixture>
{
    private const string NotFree = BookingException.TimeNotAvailable;
    private const string Reserved = "schedule_time_reserved";

    private static CalendarEntryInput DayOff(DateOnly day) => new(CalendarEntryKind.DayOff, day, day, null, null);
    private static string[] Sorted(IEnumerable<string> outcomes) => [.. outcomes.Order(StringComparer.Ordinal)];
    private static async Task<string> CountAsync(BookingHost host, string from) => (await host.Food.RowsAsync("SELECT COUNT(*) FROM " + from))[0][0];

    /// <summary>1. Two customers, one Pandit, the same time.</summary>
    [Fact]
    public async Task TwoCustomersForTheSamePandit_ExactlyOneGetsTheTime()
    {
        await using var host = await CreateAsync(fixture);
        var (pooja, code, pandits) = await host.WorldAsync();
        for (var round = 0; round < 4; round++)
        {
            var (first, second, start) = (await host.Food.AddUserAsync(), await host.Food.AddUserAsync(), At(10, days: round));
            var outcomes = await host.RaceAsync(PanditRow(pandits[0].Id), () => host.RequestAsync(first, pooja, code, start), () => host.RequestAsync(second, pooja, code, start));
            Assert.Equal(["ok", NotFree], Sorted(outcomes));
            Assert.Equal("1", await CountAsync(host, $"`pooja_bookings` WHERE `CustomerUserId` IN ('{first}', '{second}')"));
        }
        await host.AssertConsistentAsync();
    }

    /// <summary>2. Ceremonies of different lengths that overlap only partly, or only in the pause between them.</summary>
    [Theory]
    [InlineData(10, 0, 12, 0, 1), InlineData(10, 0, 11, 30, 1), InlineData(12, 0, 10, 30, 1), InlineData(12, 0, 10, 0, 2), InlineData(10, 0, 14, 0, 2), InlineData(10, 0, 13, 30, 1)]
    public async Task OverlappingCeremoniesOfDifferentLength_CannotBothBeHeld(int longHour, int longMinute, int shortHour, int shortMinute, int possible)
    {
        await using var host = await CreateAsync(fixture);
        var (code, longer, shorter) = (NewCode(), await host.PoojaAsync(minutes: 180), await host.PoojaAsync(minutes: 45));
        var pandit = await host.ReadyAsync(code, longer.Id, shorter.Id);
        var (first, second) = (await host.Food.AddUserAsync(), await host.Food.AddUserAsync());
        var outcomes = await host.RaceAsync(PanditRow(pandit.Id), () => host.RequestAsync(first, longer, code, At(longHour, longMinute)), () => host.RequestAsync(second, shorter, code, At(shortHour, shortMinute)));
        Assert.Equal(possible, outcomes.Count(outcome => outcome == "ok"));
        Assert.Equal(2 - possible, outcomes.Count(outcome => outcome == NotFree));
        await host.AssertConsistentAsync();
    }

    /// <summary>3. Two bookings of two Pandits each, in different PIN codes, that share one Pandit.</summary>
    [Fact]
    public async Task TwoBookingsThatShareOnePandit_OnlyOneIsPossible_AndTheOtherHoldsNobody()
    {
        await using var host = await CreateAsync(fixture);
        for (var round = 0; round < 3; round++)
        {
            var (pooja, west, east) = (await host.PoojaAsync(pandits: 2), NewCode(), NewCode());
            var (shared, left, right) = (await host.ReadyAsync(west, pooja.Id), await host.ReadyAsync(west, pooja.Id), await host.ReadyAsync(east, pooja.Id));
            await host.ScheduleAsync(service => service.SetServiceAreaAsync(host.Admin, shared.Id, [west, east], shared.Schedule.ETag));
            var (first, second) = (await host.Food.AddUserAsync(), await host.Food.AddUserAsync());
            var outcomes = await host.RaceAsync(PanditRow(shared.Id), () => host.RequestAsync(first, pooja, west, At(10)), () => host.RequestAsync(second, pooja, east, At(11)));
            Assert.Equal(["ok", NotFree], Sorted(outcomes));
            var loser = outcomes[0] == "ok" ? right : left;
            Assert.Equal("0", await CountAsync(host, $"`pooja_booking_quarters` WHERE `PanditId` = '{loser.Id}'"));
            Assert.Equal("0", await CountAsync(host, $"`pooja_booking_assignments` WHERE `PanditId` = '{loser.Id}'"));
            Assert.Equal("8", await CountAsync(host, $"`pooja_booking_quarters` WHERE `PanditId` = '{shared.Id}'"));
        }
        await host.AssertConsistentAsync();
    }

    /// <summary>4. All Pandits or none, also when two complete teams are wanted at once.</summary>
    [Fact]
    public async Task ATeamIsHeldCompletelyOrNotAtAll()
    {
        await using var host = await CreateAsync(fixture);
        var (pooja, code, pandits) = await host.WorldAsync(pandits: 3, required: 3);
        await host.OwnScheduleAsync(service => service.AddEntryAsync(pandits[1].Self, pandits[1].Id, DayOff(Day.AddDays(1)), pandits[1].Schedule.ETag));
        // Two of three are free.
        await RefusedAsync(NotFree, 409, async () => await host.RequestAsync(await host.Food.AddUserAsync(), pooja, code, At(10, days: 1)));
        var team = $"`PanditId` IN ('{string.Join("', '", pandits.Select(pandit => pandit.Id))}')";
        Assert.Equal("0", await CountAsync(host, "`pooja_booking_quarters` WHERE " + team));
        var (first, second) = (await host.Food.AddUserAsync(), await host.Food.AddUserAsync());
        var outcomes = await host.RaceAsync(PanditRow(pandits.Select(pandit => pandit.Id).MinBy(id => id.ToString(), StringComparer.Ordinal)), () => host.RequestAsync(first, pooja, code, At(10)), () => host.RequestAsync(second, pooja, code, At(11)));
        Assert.Equal(["ok", NotFree], Sorted(outcomes));
        Assert.Equal(("3", "24"), (await CountAsync(host, "`pooja_booking_assignments` WHERE " + team), await CountAsync(host, "`pooja_booking_quarters` WHERE " + team)));
        // While the team is waiting nobody is confirmed; the last acceptance confirms.
        var booking = await host.ReadAsync(Guid.Parse((await host.Food.RowsAsync($"SELECT `Id` FROM `pooja_bookings` WHERE `PoojaId` = '{pooja.Id}'"))[0][0]));
        foreach (var (pandit, index) in pandits.Select((pandit, index) => (pandit, index)))
        {
            Assert.Equal(BookingState.Requested, booking.State);
            booking = await host.AcceptAsync(pandit, booking);
            Assert.Equal(index == 2 ? BookingState.Confirmed : BookingState.Requested, booking.State);
        }
        await host.AssertConsistentAsync();
    }

    /// <summary>5. A day off and a request for this day.</summary>
    [Fact]
    public async Task ADayOffAndARequestAtOnce_OnlyOneOfThemCounts()
    {
        await using var host = await CreateAsync(fixture);
        var (pooja, code) = (await host.PoojaAsync(), NewCode());
        var seen = new HashSet<string>();
        for (var round = 0; round < 6; round++)
        {
            var pandit = await host.ReadyAsync(code, pooja.Id);
            var (customer, day) = (await host.Food.AddUserAsync(), Day.AddDays(round));
            Func<Task> request = () => host.RequestAsync(customer, pooja, code, At(10, days: round));
            Func<Task> dayOff = () => host.OwnScheduleAsync(service => service.AddEntryAsync(pandit.Self, pandit.Id, DayOff(day), pandit.Schedule.ETag));
            var outcomes = round % 2 == 0 ? await host.RaceAsync(PanditRow(pandit.Id), request, dayOff) : [.. (await host.RaceAsync(PanditRow(pandit.Id), dayOff, request)).Reverse()];
            Assert.Contains(string.Join(' ', outcomes), new[] { $"ok {Reserved}", $"{NotFree} ok" });
            seen.Add(outcomes[0]);
            // Nobody else is asked in the next round.
            await host.CallAsync<IPanditAdministrationService, PanditOverview>(service => service.DeactivateAsync(host.Admin, pandit.Id, DeactivationReason.RequestedByPandit, null, PanditETag.Provider(pandit.Overview.Details.ProviderVersion)));
        }
        Assert.NotEmpty(seen);
        await host.AssertConsistentAsync();
    }

    /// <summary>6. The last acceptance and a day off of another Pandit of the team.</summary>
    [Fact]
    public async Task ADayOffDuringTheLastAcceptance_IsRefused_AndTheBookingIsConfirmed()
    {
        await using var host = await CreateAsync(fixture);
        var (pooja, code, pandits) = await host.WorldAsync(pandits: 2, required: 2);
        for (var round = 0; round < 4; round++)
        {
            var booking = await host.RequestAsync(await host.Food.AddUserAsync(), pooja, code, At(10, days: round));
            booking = await host.AcceptAsync(pandits[0], booking);
            var outcomes = await host.RaceAsync(PanditRow(pandits[0].Id), () => host.AcceptAsync(pandits[1], booking),
                () => host.OwnScheduleAsync(service => service.AddEntryAsync(pandits[0].Self, pandits[0].Id, DayOff(Day.AddDays(round)), pandits[0].Schedule.ETag)));
            Assert.Equal(["ok", Reserved], outcomes);
            Assert.Equal(BookingState.Confirmed, (await host.ReadAsync(booking.Id)).State);
        }
        await host.AssertConsistentAsync();
    }

    /// <summary>7. The verification ends while the last Pandit accepts: either the booking was confirmed before, or nobody without a verification takes part.</summary>
    [Fact]
    public async Task ARevokedVerificationDuringTheConfirmation_IsSeen()
    {
        await using var host = await CreateAsync(fixture);
        var (pooja, code) = (await host.PoojaAsync(), NewCode());
        Task RevokeAsync(Bookable pandit) => host.CallAsync<IPanditAdministrationService, PanditOverview>(service => service.RevokeVerificationAsync(host.Admin, pandit.Id, VerificationRevocationReason.QualityConcern, null, PanditETag.Pandit(pandit.Overview.Details.Version)));
        for (var round = 0; round < 4; round++)
        {
            var pandit = await host.ReadyAsync(code, pooja.Id);
            var booking = await host.RequestAsync(await host.Food.AddUserAsync(), pooja, code, At(10));
            var outcomes = await host.RaceAsync(PanditRow(pandit.Id), () => host.AcceptAsync(pandit, booking), () => RevokeAsync(pandit));
            Assert.Equal(["ok", "ok"], outcomes);
            var steps = (await host.Food.RowsAsync($"SELECT `CreatedAtUtc` FROM `pooja_booking_events` WHERE `BookingId` = '{booking.Id}' AND `BookingVersion` = 2")).Single();
            Assert.NotEmpty(steps);
            Assert.Contains((await host.ReadAsync(booking.Id)).State, new[] { BookingState.Confirmed, BookingState.Declined });
        }
        // In a fixed order: the verification is gone first, so the Pandit cannot confirm, and the place goes to somebody else or to nobody.
        foreach (var withAnother in new[] { false, true })
        {
            var pandit = await host.ReadyAsync(code, pooja.Id);
            var booking = await host.RequestAsync(await host.Food.AddUserAsync(), pooja, code, At(10, days: 3));
            var another = withAnother ? await host.ReadyAsync(code, pooja.Id) : null;
            await RevokeAsync(pandit);
            var after = await host.AcceptAsync(pandit, booking);
            Assert.Equal(withAnother ? BookingState.Requested : BookingState.Declined, after.State);
            Assert.Equal(AssignmentState.Replaced, after.Assignments.Single(assignment => assignment.PanditId == pandit.Id).State);
            if (another is not null) Assert.Equal((another.Id, AssignmentState.Asked, true), (after.Active.Single().PanditId, after.Active.Single().State, after.Active.Single().IsLead));
        }
        await host.AssertConsistentAsync();
    }

    /// <summary>11. The same request many times at once, and the same key for something else.</summary>
    [Fact]
    public async Task TheSameKeyManyTimesAtOnce_IsOneBooking()
    {
        await using var host = await CreateAsync(fixture);
        var (pooja, code, _) = await host.WorldAsync(pandits: 3);
        var (customer, key, ids) = (await host.Food.AddUserAsync(), NewKey(), new System.Collections.Concurrent.ConcurrentBag<Guid>());
        var outcomes = await host.RaceAsync($"SELECT `Id` FROM `users` WHERE `Id` = '{customer}'", [.. Enumerable.Range(0, 8).Select(_ => (Func<Task>)(async () => ids.Add((await host.RequestAsync(customer, pooja, code, At(10), key)).Id)))]);
        Assert.All(outcomes, outcome => Assert.Equal("ok", outcome));
        Assert.Single(ids.Distinct());
        Assert.Equal(("1", "1", "1"), (await CountAsync(host, $"`pooja_bookings` WHERE `CustomerUserId` = '{customer}'"), await CountAsync(host, $"`pooja_booking_events` WHERE `BookingId` = '{ids.First()}'"), await CountAsync(host, $"`outbox_messages` WHERE `Payload` LIKE '%{ids.First()}%'")));
        await RefusedAsync("idempotency_key_reused", 409, () => host.RequestAsync(customer, pooja, code, At(11), key));
        // Somebody else may use the same key.
        Assert.DoesNotContain((await host.RequestAsync(await host.Food.AddUserAsync(), pooja, code, At(10), key)).Id, ids);

        // Likewise for a new time.
        var (one, place, pandits) = await host.WorldAsync();
        var booking = await host.ConfirmedAsync(one, place, At(10), pandits);
        var (moveKey, tag) = (NewKey(), BookingETag.Of(booking));
        Task<PoojaBooking> MoveAsync(DateTimeOffset start) => host.CustomerAsync(service => service.RequestMoveAsync(booking.CustomerUserId, booking.Id, start, moveKey, tag));
        Assert.All(await host.RaceAsync(BookingRow(booking.Id), [.. Enumerable.Range(0, 1).Select(_ => (Func<Task>)(() => MoveAsync(At(15))))]), outcome => Assert.Equal("ok", outcome));
        Assert.All(await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => OutcomeAsync(() => MoveAsync(At(15))))), outcome => Assert.Equal("ok", outcome));
        Assert.Equal("1", await CountAsync(host, $"`pooja_booking_moves` WHERE `BookingId` = '{booking.Id}'"));
        await RefusedAsync("idempotency_key_reused", 409, () => MoveAsync(At(16)));
        await host.AssertConsistentAsync();
    }

    /// <summary>21. Teams from a common pool, all at once and in every order. The locks are always taken in the same order, so MySQL never has to end a transaction.</summary>
    [Fact]
    public async Task ManyTeamsFromTheSamePandits_NeverDeadlock()
    {
        await using var host = await CreateAsync(fixture);
        var (pair, trio, code) = (await host.PoojaAsync(pandits: 2), await host.PoojaAsync(pandits: 3, minutes: 60), NewCode());
        for (var index = 0; index < 5; index++) await host.ReadyAsync(code, pair.Id, trio.Id);
        var customers = new List<Guid>();
        for (var index = 0; index < 16; index++) customers.Add(await host.Food.AddUserAsync());
        var random = new Random(5);
        for (var round = 0; round < 3; round++)
        {
            var plans = customers.Select(customer => (customer, pooja: random.Next(2) == 0 ? pair : trio, start: At(9 + random.Next(0, 6), days: round))).ToArray();
            var outcomes = await Task.WhenAll(plans.Select(plan => Task.Run(() => OutcomeAsync(() => host.RequestAsync(plan.customer, plan.pooja, code, plan.start)))));
            Assert.Contains("ok", outcomes);
            Assert.All(outcomes, outcome => Assert.Contains(outcome, new[] { "ok", NotFree }));
        }
        // Neither a deadlock nor a refused key, not even one that a repetition would have hidden.
        Assert.Empty(host.Errors);
        await host.AssertConsistentAsync();
    }

    /// <summary>24. Three waiting requests and ten future bookings, also if the customer asks for more at the same moment.</summary>
    [Fact]
    public async Task TheLimitsOfACustomer_HoldForSimultaneousRequests()
    {
        await using var host = await CreateAsync(fixture);
        var (pooja, code, pandits) = await host.WorldAsync(pandits: 2);
        var customer = await host.Food.AddUserAsync();
        var outcomes = await host.RaceAsync($"SELECT `Id` FROM `users` WHERE `Id` = '{customer}'", [.. Enumerable.Range(0, 7).Select(index => (Func<Task>)(() => host.RequestAsync(customer, pooja, code, At(10, days: index))))]);
        Assert.Equal((BookingRules.MaxWaiting, 4), (outcomes.Count(outcome => outcome == "ok"), outcomes.Count(outcome => outcome == "booking_limit")));
        // Confirmed ones make room for waiting ones, until there are ten in all.
        async Task AcceptAllAsync()
        {
            foreach (var row in await host.Food.RowsAsync($"SELECT `Id` FROM `pooja_bookings` WHERE `CustomerUserId` = '{customer}' AND `State` = 'Requested'"))
            {
                var booking = await host.ReadAsync(Guid.Parse(row[0]));
                await host.AcceptAsync(pandits.Single(pandit => pandit.Id == booking.Active.Single().PanditId), booking);
            }
        }
        for (var index = 0; index < 6; index++)
        {
            if (index % 3 == 0) await AcceptAllAsync();
            await host.RequestAsync(customer, pooja, code, At(10, days: 20 + index));
        }
        await AcceptAllAsync();
        outcomes = await host.RaceAsync($"SELECT `Id` FROM `users` WHERE `Id` = '{customer}'", [.. Enumerable.Range(0, 3).Select(index => (Func<Task>)(() => host.RequestAsync(customer, pooja, code, At(10, days: 30 + index))))]);
        Assert.Equal(["booking_limit", "booking_limit", "ok"], Sorted(outcomes));
        Assert.Equal("10", await CountAsync(host, $"`pooja_bookings` WHERE `CustomerUserId` = '{customer}'"));
        await host.AssertConsistentAsync();
    }
}
