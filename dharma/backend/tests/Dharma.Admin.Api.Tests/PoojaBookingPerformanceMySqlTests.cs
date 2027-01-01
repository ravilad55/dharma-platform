using System.Diagnostics;
using System.Globalization;
using Dharma.Pandit.Application;
using Xunit.Abstractions;
using static Dharma.Admin.Api.Tests.BookingHost;

namespace Dharma.Admin.Api.Tests;

/// <summary>How long free times and requests take with many stored bookings. A database of its own, because the bulk rows have no history.</summary>
public sealed class PoojaBookingPerformanceMySqlTests(FoodFixture fixture, ITestOutputHelper output) : IClassFixture<FoodFixture>
{
    /// <summary>
    /// 50 Pandits in one PIN code among 450, each with a stored ceremony on all 90 days of the window: 40,500 bookings with 324,000 held quarters. The
    /// goals are those of phase 4B, 0.5 s for a day and 1 s for 31 days; the test fails only at several times that, because it shares its computer.
    /// </summary>
    [Fact]
    public async Task WithNinetyDaysOfStoredBookings_FreeTimesAndRequestsStayFast()
    {
        await using var host = await CreateAsync(fixture);
        var (pooja, code) = (await host.PoojaAsync(pandits: 2), NewCode());
        var ready = new List<Bookable>();
        for (var index = 0; index < 50; index++) ready.Add(await host.ReadyAsync(code, pooja.Id));
        var (customer, first) = (await host.Food.AddUserAsync(), At(16, days: -9).UtcDateTime);
        await using (var connection = await host.Food.ConnectAsync())
        {
            var others = Enumerable.Range(0, 400).Select(_ => Guid.NewGuid()).ToArray();
            foreach (var sql in others.Select(PanditProviderSchemaMySqlTests.OldPandit)) await RunAsync(sql);
            await RunAsync("CREATE TEMPORARY TABLE `b` (`Id` char(36) CHARACTER SET ascii NOT NULL PRIMARY KEY, `Pandit` char(36) CHARACTER SET ascii NOT NULL, `Start` datetime(6) NOT NULL)");
            await RunAsync($"INSERT INTO `b` WITH RECURSIVE n AS (SELECT 0 AS i UNION ALL SELECT i + 1 FROM n WHERE i < 89) SELECT UUID(), p.`Id`, '{first:yyyy-MM-dd HH:mm:ss}' + INTERVAL n.i DAY FROM `pandits` p JOIN n WHERE p.`Id` IN ('{string.Join("', '", others.Concat(ready.Select(pandit => pandit.Id)))}')");
            await RunAsync("INSERT INTO `pooja_bookings` (`Id`, `CustomerUserId`, `PoojaId`, `RevisionId`, `PoojaName`, `DurationMinutes`, `RequiredPandits`, `BasePriceMinor`, `PriceMinor`, `StartsAtUtc`, `EndsAtUtc`, `TimeZoneId`, `PostalCode`, `City`, `State`, `DeadlineUtc`, `RequestKey`, `Version`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
                $"SELECT `Id`, '{customer}', '{pooja.Id}', '{pooja.Live!.Id}', 'Satyanarayan', 120, 1, 0, 0, `Start`, `Start` + INTERVAL 2 HOUR, 'Asia/Kolkata', '{code}', 'Pune', 'Confirmed', `Start` - INTERVAL 1 HOUR, `Id`, 1, `Start` - INTERVAL 2 DAY, `Start` FROM `b`");
            await RunAsync("INSERT INTO `pooja_booking_assignments` (`Id`, `BookingId`, `PanditId`, `IsLead`, `State`, `StartsAtUtc`, `EndsAtUtc`, `PauseMinutes`, `AskedAtUtc`, `AcceptedAtUtc`) SELECT UUID(), `Id`, `Pandit`, 1, 'Accepted', `Start`, `Start` + INTERVAL 2 HOUR, 60, `Start` - INTERVAL 2 DAY, `Start` - INTERVAL 1 DAY FROM `b`");
            await RunAsync("INSERT INTO `pooja_booking_quarters` (`PanditId`, `StartsAtUtc`, `BookingId`) WITH RECURSIVE n AS (SELECT 0 AS i UNION ALL SELECT i + 1 FROM n WHERE i < 7) SELECT `Pandit`, `Start` + INTERVAL 15 * n.i MINUTE, `Id` FROM `b` JOIN n");
            foreach (var (table, column, count) in new[] { ("pooja_bookings", "Id", "40500"), ("pooja_booking_assignments", "BookingId", "40500"), ("pooja_booking_quarters", "BookingId", "324000") })
                Assert.Equal(count, await ShopMigrationKit.ScalarAsync(connection, $"SELECT COUNT(*) FROM `{table}` WHERE `{column}` IN (SELECT `Id` FROM `b`)"));
            await ShopMigrationKit.RowsAsync(connection, "ANALYZE TABLE `pooja_bookings`, `pooja_booking_assignments`, `pooja_booking_quarters`");

            async Task RunAsync(string sql)
            {
                await using var command = new MySqlConnector.MySqlCommand(sql, connection) { CommandTimeout = 120 };
                await command.ExecuteNonQueryAsync();
            }
        }

        async Task<PoojaAvailability> FindAsync(DateOnly from, DateOnly until) => (await host.CallAsync<IPanditAvailability, PoojaAvailability?>(service => service.FindAsync(new FreeTimesQuery(pooja.Id, code, from, until))))!;
        async Task<TimeSpan> MedianAsync(string name, Func<int, Task> call, double limitSeconds)
        {
            await call(0);
            var times = new List<TimeSpan>();
            for (var index = 1; index <= 7; index++)
            {
                var watch = Stopwatch.StartNew();
                await call(index);
                times.Add(watch.Elapsed);
            }
            times.Sort();
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{name}: median {times[3].TotalMilliseconds:0} ms, slowest {times[^1].TotalMilliseconds:0} ms"));
            Assert.True(times[3] < TimeSpan.FromSeconds(limitSeconds), $"{name}: {times[3]}");
            return times[3];
        }

        // Two hours, and one on the way before the ceremony at 16:00.
        var day = await FindAsync(Day, Day);
        Assert.Equal((new TimeSpan(9, 0, 0), new TimeSpan(13, 0, 0), 9), (day.Times[0].StartsAt.TimeOfDay, day.Times[^1].StartsAt.TimeOfDay, day.Times.Count));
        var today = Day.AddDays(-10);
        await MedianAsync("one day", _ => FindAsync(Day, Day), 2);
        await MedianAsync("31 days", _ => FindAsync(today, today.AddDays(30)), 4);
        // The whole window takes three requests, because one covers 31 days at most.
        await MedianAsync("90 days", async _ => { for (var part = 0; part < 90; part += 30) await FindAsync(today.AddDays(part), today.AddDays(part + 29)); }, 10);
        var customers = new List<Guid>();
        for (var index = 0; index < 8; index++) customers.Add(await host.Food.AddUserAsync());
        await MedianAsync("request for two Pandits", async index => await host.RequestAsync(customers[index], pooja, code, At(10, days: index)), 3);
        Assert.Empty(host.Errors);
    }
}
