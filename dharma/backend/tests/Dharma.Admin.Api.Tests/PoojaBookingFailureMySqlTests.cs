using Dharma.Booking.Application;
using Dharma.Booking.Domain;
using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;
using static Dharma.Admin.Api.Tests.BookingHost;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// 18, 19 and 20. Every step fails once at every table it writes, by a trigger in MySQL itself: real statements that arrive and are refused in the middle
/// of the transaction. Afterwards everything must be as before, and the same step must succeed once the trigger is gone.
/// </summary>
public sealed class PoojaBookingFailureMySqlTests(FoodFixture fixture) : IClassFixture<FoodFixture>
{
    private static readonly string[] Tables = ["pooja_bookings", "pooja_booking_contacts", "pooja_booking_charges", "pooja_booking_samagri", "pooja_booking_assignments", "pooja_booking_quarters", "pooja_booking_moves", "pooja_booking_move_answers", "pooja_booking_events", "outbox_messages"];

    private static async Task<string> StoredAsync(BookingHost host) => string.Join('\n', (await host.Food.RowsAsync($"CHECKSUM TABLE {string.Join(", ", Tables.Select(table => $"`{table}`"))}")).Select(row => string.Join(' ', row)));

    private static async Task<string[]> AuditedAsync(BookingHost host) =>
        [.. (await host.Food.RowsAsync("SELECT `Id`, `Action`, `Outcome`, COALESCE(`Reason`, '') FROM `admin_audit_events` ORDER BY `OccurredAtUtc`, `Id`")).Select(row => string.Join(' ', row))];

    /// <summary>
    /// Lets the step fail at the given row of the given kind of statement, and then lets it succeed. Steps of administrators leave exactly one record of the
    /// failure, written on its own after the rollback, and none at all when the audit trail itself is what fails.
    /// </summary>
    private static async Task<PoojaBooking> FailEverywhereAsync(BookingHost host, string? action, Func<Task<PoojaBooking>> step, params (string Table, string Statement, int Row)[] places)
    {
        foreach (var (table, statement, row) in places)
        {
            var (before, audited) = (await StoredAsync(host), await AuditedAsync(host));
            // MyISAM takes no part in transactions, so the count also survives the rollback.
            await host.Food.ExecuteAsync("CREATE TABLE IF NOT EXISTS `test_fault` (`Id` int NOT NULL AUTO_INCREMENT PRIMARY KEY) ENGINE = MyISAM");
            await host.Food.ExecuteAsync("TRUNCATE TABLE `test_fault`");
            await host.Food.ExecuteAsync($"CREATE TRIGGER `test_fault_trigger` BEFORE {statement} ON `{table}` FOR EACH ROW BEGIN INSERT INTO `test_fault` (`Id`) VALUES (NULL); " +
                $"IF (SELECT COUNT(*) FROM `test_fault`) >= {row} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'planted fault'; END IF; END");
            try
            {
                var error = await Assert.ThrowsAnyAsync<Exception>(step);
                Assert.Contains("planted fault", error.GetBaseException().Message, StringComparison.Ordinal);
            }
            finally
            {
                await host.Food.ExecuteAsync("DROP TRIGGER `test_fault_trigger`");
            }
            var stored = await StoredAsync(host);
            Assert.True(before == stored, $"{statement} {row} on {table} left something behind. Before:\n{before}\nAfterwards:\n{stored}");
            var added = (await AuditedAsync(host)).Except(audited).Select(record => record[(record.IndexOf(' ', StringComparison.Ordinal) + 1)..]);
            Assert.Equal(action is null || table == "admin_audit_events" ? [] : [$"{action} Failed unexpected_error"], added);
        }
        var after = await step();
        await host.AssertConsistentAsync();
        return after;
    }

    [Fact]
    public async Task AFailureAnywhere_LeavesNothingBehind()
    {
        await using var host = await CreateAsync(fixture);
        var flowers = new PoojaCharge("Flowers", "For the altar", 5_000);
        var rice = new PoojaSamagriItem("Rice", null, 1m, "kg", true, SamagriSupplier.Customer, null);
        var (pooja, code) = (await host.PoojaAsync(pandits: 3, charges: [flowers], samagri: [rice, rice with { Name = "Ghee" }]), NewCode());
        var pandits = new List<Bookable>();
        for (var index = 0; index < 5; index++) pandits.Add(await host.ReadyAsync(code, pooja.Id));
        Bookable Who(Guid id) => pandits.Single(pandit => pandit.Id == id);
        (string, string, int) Insert(string table, int row = 1) => (table, "INSERT", row);
        (string, string, int) Update(string table, int row = 1) => (table, "UPDATE", row);
        (string, string, int) Delete(string table, int row = 1) => (table, "DELETE", row);
        (string, string, int)[] always = [Update("pooja_bookings"), Insert("pooja_booking_events"), Insert("outbox_messages")];

        // The request, at the first and at every later Pandit, and at the very last quarter.
        var (customer, key) = (await host.Food.AddUserAsync(), NewKey());
        var booking = await FailEverywhereAsync(host, null, () => host.RequestAsync(customer, pooja, code, At(10), key), Insert("pooja_bookings"), Insert("pooja_booking_contacts"), Insert("pooja_booking_charges"), Insert("pooja_booking_samagri", 2),
            Insert("pooja_booking_assignments", 1), Insert("pooja_booking_assignments", 2), Insert("pooja_booking_assignments", 3), Insert("pooja_booking_quarters", 1), Insert("pooja_booking_quarters", 24), Insert("pooja_booking_events"), Insert("outbox_messages"));

        Assert.Equal(215_000, booking.Terms.PriceMinor);

        // Somebody declines: the old assignment ends, the next Pandit is asked, and the quarters change hands.
        var first = booking.Active.First().PanditId;
        booking = await FailEverywhereAsync(host, null, () => host.PanditAsync(service => service.DeclineAsync(Who(first).Self.UserId, first, booking.Id, "Invented", BookingETag.Of(booking))),
            [.. always, Update("pooja_booking_assignments"), Insert("pooja_booking_assignments"), Insert("pooja_booking_quarters", 8), Delete("pooja_booking_quarters", 8)]);

        // All accept, the last one confirms.
        foreach (var id in booking.Active.Select(assignment => assignment.PanditId).ToArray()) booking = await FailEverywhereAsync(host, null, () => host.AcceptAsync(Who(id), booking), [.. always, Update("pooja_booking_assignments")]);
        Assert.Equal(BookingState.Confirmed, booking.State);

        // An administrator exchanges the lead.
        var lead = booking.Active.Single(assignment => assignment.IsLead).PanditId;
        var free = pandits.Select(pandit => pandit.Id).Except(booking.Assignments.Select(assignment => assignment.PanditId)).First();
        booking = await FailEverywhereAsync(host, "pooja_booking.exchange", () => host.AdminAsync(service => service.ExchangeAsync(host.Admin, booking.Id, new PanditExchange(lead, free, "Invented", DateTimeOffset.UtcNow), BookingETag.Of(booking))),
            [.. always, Update("pooja_booking_assignments"), Insert("pooja_booking_assignments"), Insert("pooja_booking_quarters"), Delete("pooja_booking_quarters"), Insert("admin_audit_events")]);
        Assert.Equal(free, booking.Active.Single(assignment => assignment.IsLead).PanditId);

        // A new time, and everybody accepts it.
        var moveKey = NewKey();
        booking = await FailEverywhereAsync(host, null, () => host.CustomerAsync(service => service.RequestMoveAsync(customer, booking.Id, At(14), moveKey, BookingETag.Of(booking))),
            [.. always, Insert("pooja_booking_moves"), Insert("pooja_booking_move_answers", 3), Insert("pooja_booking_quarters", 24)]);
        foreach (var (id, index) in booking.Active.Select((assignment, index) => (assignment.PanditId, index)).ToArray())
            booking = await FailEverywhereAsync(host, null, () => host.PanditAsync(service => service.AnswerMoveAsync(Who(id).Self.UserId, id, booking.Id, true, BookingETag.Of(booking))),
                index < 2 ? [.. always, Update("pooja_booking_move_answers")] : [.. always, Update("pooja_booking_move_answers"), Update("pooja_booking_moves"), Update("pooja_booking_assignments", 3), Delete("pooja_booking_quarters", 24)]);
        Assert.Equal(At(14), booking.StartsAtUtc);

        // And the end.
        booking = await FailEverywhereAsync(host, null, () => host.CustomerAsync(service => service.CancelAsync(customer, booking.Id, "Invented", BookingETag.Of(booking))), [.. always, Update("pooja_booking_assignments", 2), Delete("pooja_booking_quarters", 24)]);
        Assert.Equal((BookingState.Cancelled, 0), (booking.State, booking.Held().Count));
    }

    /// <summary>The connection breaks while the commit runs: nobody knows the result, so nobody claims one.</summary>
    [Fact]
    public async Task ALostAnswerToTheCommit_IsReportedAsUnknown_AndTheKeyFindsTheBooking()
    {
        await using var host = await CreateAsync(fixture);
        var (pooja, code, _) = await host.WorldAsync();
        var (customer, key) = (await host.Food.AddUserAsync(), NewKey());
        host.Committed = () => throw new TimeoutException("planted: the answer got lost");
        await RefusedAsync("booking_outcome_unknown", 503, () => host.RequestAsync(customer, pooja, code, At(10), key));
        host.Committed = null;
        // The customer sends the same again and gets the booking that was saved.
        var booking = await host.RequestAsync(customer, pooja, code, At(10), key);
        Assert.Equal((booking.Id.ToString(), "1"), ((await host.Food.RowsAsync($"SELECT `Id` FROM `pooja_bookings` WHERE `CustomerUserId` = '{customer}'")).Single()[0], booking.Version.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        await host.AssertConsistentAsync();
    }
}
