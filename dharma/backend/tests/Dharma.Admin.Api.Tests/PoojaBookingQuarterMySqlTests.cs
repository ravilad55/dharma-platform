using System.Globalization;
using Dharma.Booking.Domain;
using MySqlConnector;

namespace Dharma.Admin.Api.Tests;

/// <summary>Rows of bookings as SQL, so that nothing but the database itself refuses them.</summary>
internal static class BookingSql
{
    public const string Now = "'2027-01-05 10:00:00'";

    public static string Text(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture);

    /// <summary>A request for 20 January 2027, 10:00 to 12:00 UTC.</summary>
    public static string Booking(Guid id, Guid customer, Guid pooja, Guid revision, string key) =>
        "INSERT INTO `pooja_bookings` (`Id`, `CustomerUserId`, `PoojaId`, `RevisionId`, `PoojaName`, `DurationMinutes`, `RequiredPandits`, `BasePriceMinor`, `PriceMinor`, `StartsAtUtc`, `EndsAtUtc`, `TimeZoneId`, `PostalCode`, `City`, `State`, `DeadlineUtc`, `RequestKey`, `Version`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
        $"VALUES ('{id}', '{customer}', '{pooja}', '{revision}', 'Satyanarayan', 120, 1, 210000, 210000, '2027-01-20 10:00:00', '2027-01-20 12:00:00', 'Asia/Kolkata', '411001', 'Pune', 'Requested', '2027-01-05 22:00:00', '{key}', 1, {Now}, {Now})";

    public static string Quarter(Guid pandit, DateTimeOffset start, Guid booking) => $"('{pandit}', '{Text(start)}', '{booking}')";

    public static string Quarters(Guid pandit, DateTimeOffset start, int minutes, Guid booking) =>
        "INSERT INTO `pooja_booking_quarters` (`PanditId`, `StartsAtUtc`, `BookingId`) VALUES " + string.Join(", ", Enumerable.Range(0, minutes / 15).Select(index => Quarter(pandit, start.AddMinutes(15 * index), booking)));
}

/// <summary>
/// The last line of defence on its own: no lock, no service, only the key on Pandit and quarter of an hour. Everything about bookings is built on it.
/// </summary>
public sealed class PoojaBookingQuarterMySqlTests(FoodFixture fixture) : IClassFixture<FoodFixture>
{
    private static readonly DateTimeOffset Start = new(2027, 1, 20, 18, 30, 0, TimeSpan.Zero);

    /// <summary>A customer, a Pooja, a number of Pandits and a number of bookings that hold nothing yet.</summary>
    private static async Task<(Guid[] Pandits, Guid[] Bookings)> SeedAsync(MySqlConnection connection, int pandits, int bookings)
    {
        var (user, category, pooja, revision) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (panditIds, bookingIds) = (Enumerable.Range(0, pandits).Select(_ => Guid.NewGuid()).ToArray(), Enumerable.Range(0, bookings).Select(_ => Guid.NewGuid()).ToArray());
        var phone = "+9173" + Random.Shared.Next(10_000_000, 99_999_999).ToString(CultureInfo.InvariantCulture);
        string[] rows = [PoojaSql.User(user, phone), PoojaSql.Category(category, PoojaSql.Unique("Category"), user), PoojaSql.Pooja(pooja), PoojaSql.Revision(revision, pooja, 1, category, user),
            .. panditIds.Select(PanditProviderSchemaMySqlTests.OldPandit), .. bookingIds.Select((id, index) => BookingSql.Booking(id, user, pooja, revision, $"key-{index:D12}"))];
        foreach (var sql in rows) await TryAsync(connection, sql, refusals: false);
        return (panditIds, bookingIds);
    }

    private static async Task<bool> TryAsync(MySqlConnection connection, string sql, bool refusals = true)
    {
        await using var command = new MySqlCommand(sql, connection);
        try
        {
            await command.ExecuteNonQueryAsync();
            return true;
        }
        catch (MySqlException error) when (refusals && error.Number == MySqlErrors.Duplicate)
        {
            return false;
        }
    }

    /// <summary>
    /// One ceremony of two hours over midnight in UTC, and every other one that begins up to six hours before or after it, for all durations that a
    /// Pooja can have: refused exactly if the two periods overlap. Ceremonies that touch each other are possible.
    /// </summary>
    [Fact]
    public async Task EveryOverlapIsRefused_AndNothingElse()
    {
        await using var connection = await fixture.Database.OpenAsync();
        var ((pandits, bookings), start) = (await SeedAsync(connection, 2, 2), new DateTimeOffset(2027, 1, 20, 23, 0, 0, TimeSpan.Zero));
        var end = start.AddMinutes(120);
        Assert.True(await TryAsync(connection, BookingSql.Quarters(pandits[0], start, 120, bookings[0])));
        var (refused, accepted) = (0, 0);
        int[] durations = [15, 30, 45, 60, 75, 90, 105, 120, 135, 150, 180, 240, 360, 720, BookingRules.MaxDurationMinutes];
        await using var transaction = await connection.BeginTransactionAsync();
        foreach (var duration in durations)
        {
            for (var offset = -360; offset <= 360; offset += 15)
            {
                var (otherStart, otherEnd) = (start.AddMinutes(offset), start.AddMinutes(offset + duration));
                var overlaps = otherStart < end && start < otherEnd;
                await ExecuteAsync("SAVEPOINT `before`");
                var possible = true;
                await using (var command = new MySqlCommand(BookingSql.Quarters(pandits[0], otherStart, duration, bookings[1]), connection, transaction))
                {
                    try { await command.ExecuteNonQueryAsync(); }
                    catch (MySqlException error) when (error.Number == MySqlErrors.Duplicate) { possible = false; }
                }
                await ExecuteAsync("ROLLBACK TO SAVEPOINT `before`");
                Assert.True(possible == !overlaps, $"{offset} minutes later for {duration} minutes");
                if (possible) accepted++; else refused++;
            }
        }
        await transaction.RollbackAsync();
        Assert.Equal(durations.Length * 49, refused + accepted);
        Assert.True(refused > 200 && accepted > 200, $"{refused} refused, {accepted} accepted");
        // Somebody else is free at the same time.
        Assert.True(await TryAsync(connection, BookingSql.Quarters(pandits[1], start, 120, bookings[1])));

        async Task ExecuteAsync(string sql)
        {
            await using var command = new MySqlCommand(sql, connection, transaction);
            await command.ExecuteNonQueryAsync();
        }
    }

    /// <summary>Many sessions insert overlapping ceremonies of different lengths at the same moment, without any lock. Whatever is saved does not overlap.</summary>
    [Fact]
    public async Task WithoutAnyLock_ManySessionsAtOnce_NeverOverlap()
    {
        await using var connection = await fixture.Database.OpenAsync();
        const int Rounds = 12, Sessions = 12;
        var (pandits, bookings) = await SeedAsync(connection, Rounds, Sessions);
        var random = new Random(20270101);
        for (var round = 0; round < Rounds; round++)
        {
            var plans = Enumerable.Range(0, Sessions).Select(index => (Booking: bookings[index], Start: Start.AddMinutes(15 * random.Next(0, 16)), Minutes: 15 * random.Next(1, 13))).ToArray();
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = plans.Select(plan => Task.Run(async () =>
            {
                await using var session = await fixture.Database.OpenAsync();
                await gate.Task;
                try { return await TryAsync(session, BookingSql.Quarters(pandits[round], plan.Start, plan.Minutes, plan.Booking)); }
                // MySQL may end one of them as a deadlock. Nothing of it is saved either.
                catch (MySqlException error) when (error.ErrorCode == MySqlErrorCode.LockDeadlock) { return false; }
            })).ToArray();
            gate.SetResult();
            var won = plans.Zip(await Task.WhenAll(calls)).Where(pair => pair.Second).Select(pair => pair.First).OrderBy(plan => plan.Start).ToArray();
            Assert.NotEmpty(won);
            for (var index = 1; index < won.Length; index++) Assert.True(won[index - 1].Start.AddMinutes(won[index - 1].Minutes) <= won[index].Start);
            // All quarters of a ceremony or none.
            Assert.Equal((won.Sum(plan => plan.Minutes) / 15).ToString(CultureInfo.InvariantCulture), (await ShopMigrationKit.RowsAsync(connection, $"SELECT COUNT(*) FROM `pooja_booking_quarters` WHERE `PanditId` = '{pandits[round]}'"))[0][0]);
            foreach (var plan in plans) Assert.Equal((won.Contains(plan) ? plan.Minutes / 15 : 0).ToString(CultureInfo.InvariantCulture),
                (await ShopMigrationKit.RowsAsync(connection, $"SELECT COUNT(*) FROM `pooja_booking_quarters` WHERE `PanditId` = '{pandits[round]}' AND `BookingId` = '{plan.Booking}'"))[0][0]);
        }
    }

    /// <summary>A time between two quarters would get past the key, so the table does not take it.</summary>
    [Fact]
    public async Task OnlyWholeQuartersCanBeHeld()
    {
        await using var connection = await fixture.Database.OpenAsync();
        var (pandits, bookings) = await SeedAsync(connection, 1, 1);
        foreach (var start in new[] { Start.AddMinutes(1), Start.AddMinutes(14), Start.AddSeconds(1), Start.AddTicks(10) })
        {
            await using var command = new MySqlCommand(BookingSql.Quarters(pandits[0], start, 15, bookings[0]), connection);
            Assert.Equal(MySqlErrors.Check, (await Assert.ThrowsAsync<MySqlException>(() => command.ExecuteNonQueryAsync())).Number);
        }
        foreach (var minute in new[] { 0, 15, 30, 45 }) Assert.True(await TryAsync(connection, BookingSql.Quarters(pandits[0], Start.AddHours(1).AddMinutes(minute), 15, bookings[0])));
    }
}
