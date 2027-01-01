using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using Dharma.Booking.Application;
using Dharma.Booking.Domain;
using Dharma.Infrastructure.Auditing;
using Dharma.Infrastructure.Persistence;
using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Admin.Api.Tests;

/// <summary>A Pandit whom customers can book, with the account that answers.</summary>
internal sealed record Bookable(Guid Id, PanditMember Member, AuditActor Self, PanditScheduleDetails Schedule, PanditOverview Overview);

/// <summary>
/// Bookings, schedules, Pandits and the catalogue together on real MySQL, as the APIs compose them. Nothing is simulated: reserved time comes from the
/// tables of the bookings.
/// </summary>
internal sealed class BookingHost : IAsyncDisposable
{
    private static readonly VerificationCheckResult[] AllPassed = [.. Enum.GetValues<VerificationCheck>().Select(check => new VerificationCheckResult(check, true))];
    private static readonly WorkingPeriod[] AllDays = [.. Enum.GetValues<DayOfWeek>().Select(day => new WorkingPeriod(day, 540, 1080))];
    private static int nextCode = 600000;
    private readonly ServiceProvider provider;

    private BookingHost(FoodHost food, string connectionString)
    {
        Food = food;
        var version = ServerVersion.AutoDetect(connectionString);
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(food.Clock);
        services.AddLogging();
        services.AddDbContext<DharmaDbContext>(options => options.UseMySql(connectionString, version).AddInterceptors(new Statements(this), new Commits(this)));
        services.AddScoped<ITransactionBoundary, EfTransactionBoundary>();
        services.AddScoped<IAdminAuditTrail, EfAdminAuditTrail>();
        services.AddScoped<PartnerLockOrder>();
        services.AddScoped<IPartnerMembers, EfPartnerMembers>();
        services.AddScoped<IPanditStore, EfPanditStore>();
        services.AddScoped<IPoojaStore, EfPoojaStore>();
        services.AddScoped<IPoojaCatalogue, EfPoojaCatalogue>();
        services.AddScoped<IRetailProductReferences, EfRetailProductReferences>();
        services.AddScoped<IPanditScheduleStore, EfPanditScheduleStore>();
        services.AddScoped<IPanditReservedTimes, EfPanditReservedTimes>();
        services.AddScoped<IPanditTransactions, EfPanditTransactions>();
        services.AddScoped<IPanditAdministrationService, PanditAdministrationService>();
        services.AddScoped<IPanditScheduleAdministration, PanditScheduleService>();
        services.AddScoped<IOwnPanditSchedule, PanditScheduleService>();
        services.AddScoped<IPoojaAdministrationService, PoojaAdministrationService>();
        services.AddScoped<IPanditAvailability, PanditAvailabilityService>();
        services.AddScoped<IPanditTimeCheck, PanditAvailabilityService>();
        services.AddScoped<ICeremonyPlanner, CeremonyPlanner>();
        services.AddScoped<IBookingStore, EfBookingStore>();
        services.AddScoped<IBookingTransactions, EfBookingTransactions>();
        services.AddScoped<ICustomerBookings, BookingService>();
        services.AddScoped<IPanditBookings, BookingService>();
        services.AddScoped<IBookingAdministration, BookingService>();
        services.AddScoped<IBookingExpiry, BookingService>();
        provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    public static async Task<BookingHost> CreateAsync(FoodFixture fixture) => new(await FoodHost.CreateAsync(fixture), fixture.Database.ConnectionString);

    /// <summary>Ten days from now at the place of the ceremony, so that nothing is too early or too late.</summary>
    public static DateOnly Day { get; } = PanditTimeZone.Find("Asia/Kolkata").DateAt(DateTimeOffset.UtcNow).AddDays(10);

    public FoodHost Food { get; }
    public AuditActor Admin => Food.Admin;
    public ConcurrentQueue<string> Sql { get; } = new();
    /// <summary>The MySQL errors of all statements, also of those that the services repeat.</summary>
    public ConcurrentQueue<int> Errors { get; } = new();
    /// <summary>Called before every statement; may wait or throw.</summary>
    public Func<string, Task>? Executing { get; set; }

    /// <summary>Called after MySQL has committed a step of a booking, and before the application learns it.</summary>
    public Action? Committed { get; set; }

    /// <summary>The time of day in India.</summary>
    public static DateTimeOffset At(int hour, int minute = 0, int days = 0) => PanditScheduleConcurrencyMySqlTests.Ceremony(Day.AddDays(days), hour * 60 + minute, hour * 60 + minute + 15).StartsAtUtc;
    public static string NewCode() => Interlocked.Increment(ref nextCode).ToString(CultureInfo.InvariantCulture);
    public static string NewKey() => Guid.NewGuid().ToString("N");

    public async Task<T> CallAsync<TService, T>(Func<TService, Task<T>> call) where TService : notnull
    {
        await using var scope = provider.CreateAsyncScope();
        return await call(scope.ServiceProvider.GetRequiredService<TService>());
    }

    public Task<PoojaBooking> CustomerAsync(Func<ICustomerBookings, Task<PoojaBooking>> call) => CallAsync(call);
    public Task<PoojaBooking> PanditAsync(Func<IPanditBookings, Task<PoojaBooking>> call) => CallAsync(call);
    public Task<PoojaBooking> AdminAsync(Func<IBookingAdministration, Task<PoojaBooking>> call) => CallAsync(call);
    public Task<PanditScheduleDetails> ScheduleAsync(Func<IPanditScheduleAdministration, Task<PanditScheduleDetails>> call) => CallAsync(call);
    public Task<PanditScheduleDetails> OwnScheduleAsync(Func<IOwnPanditSchedule, Task<PanditScheduleDetails>> call) => CallAsync(call);
    public Task<BookingExpiryRun> ExpireAsync() => CallAsync<IBookingExpiry, BookingExpiryRun>(service => service.RunAsync(1000));

    public async Task<PoojaDetails> PoojaAsync(int minutes = 120, int pandits = 1, PoojaCharge[]? charges = null, PoojaSamagriItem[]? samagri = null)
    {
        Task<T> Call<T>(Func<IPoojaAdministrationService, Task<T>> call) => CallAsync(call);
        var category = await Call(service => service.CreateCategoryAsync(Admin, new PoojaCategoryInput(PoojaSql.Unique("Category"), null, 1)));
        await Call(service => service.SetCategoryActiveAsync(Admin, category.Id, active: true, PoojaETag.Category(category.Version)));
        var pooja = await Call(service => service.CreateAsync(Admin, new PoojaContent(category.Id, "Satyanarayan", "Short", "Long", null, null, minutes, pandits, ["Marathi"], 210_000, charges ?? [], SamagriSupplier.Customer, samagri ?? [], 1)));
        pooja = await Call(service => service.SubmitAsync(Admin, pooja.Id, PoojaETag.Pooja(pooja.Version)));
        pooja = await Call(service => service.ApproveAsync(Admin, pooja.Id, PoojaETag.Pooja(pooja.Version)));
        return await Call(service => service.PublishAsync(Admin, pooja.Id, 1, PoojaETag.Pooja(pooja.Version)));
    }

    /// <summary>Verified and active, works every day from 9 to 18 with an hour for travel, comes to the PIN code and performs the Poojas.</summary>
    public async Task<Bookable> ReadyAsync(string code, params Guid[] poojas)
    {
        Task<PanditOverview> Administer(Func<IPanditAdministrationService, Task<PanditOverview>> call) => CallAsync(call);
        var id = (await Administer(service => service.CreateAsync(Admin, new("Asha Ramesh Joshi", new PanditProfile("Asha Joshi", null, 12, "Pune", "Maharashtra", ["Marathi"]))))).Details.Id;
        var user = await Food.AddUserAsync();
        var member = await CallAsync<IPanditAdministrationService, PanditMember>(service => service.LinkAccountAsync(Admin, id, user));
        var self = FoodHost.ActorOf(user);
        var schedule = await OwnScheduleAsync(service => service.SetHoursAsync(self, id, AllDays, "\"s1-1\""));
        var current = (await Administer(service => service.GetAsync(id))).Details;
        var verified = await Administer(service => service.VerifyAsync(Admin, id, AllPassed, null, PanditETag.Pandit(current.Version)));
        var active = await Administer(service => service.ActivateAsync(Admin, id, PanditETag.Provider(verified.Details.ProviderVersion)));
        schedule = await ScheduleAsync(service => service.SetServiceAreaAsync(Admin, id, [code], schedule.ETag));
        schedule = await ScheduleAsync(service => service.SetPoojasAsync(Admin, id, poojas, schedule.ETag));
        return new Bookable(id, member, self, schedule, active);
    }

    /// <summary>A Pooja, a PIN code and as many Pandits as asked for, whom nobody else uses.</summary>
    public async Task<(PoojaDetails Pooja, string Code, Bookable[] Pandits)> WorldAsync(int pandits = 1, int required = 1, int minutes = 120)
    {
        var (pooja, code) = (await PoojaAsync(minutes, required), NewCode());
        var ready = new List<Bookable>();
        for (var index = 0; index < pandits; index++) ready.Add(await ReadyAsync(code, pooja.Id));
        return (pooja, code, [.. ready]);
    }

    public static BookingContact Contact { get; } = new("Invented Customer", "+919900000001", "1 Invented Road", null, "Maharashtra", "Ring twice");

    /// <summary>With all additional charges.</summary>
    public static BookingRequest RequestFor(PoojaDetails pooja, string code, DateTimeOffset start) => new(pooja.Id, pooja.Live!.Id, [.. pooja.Live.Content.Charges.Select(charge => charge.Id)], start, code, "Pune", Contact);

    public Task<PoojaBooking> RequestAsync(Guid customer, PoojaDetails pooja, string code, DateTimeOffset start, string? key = null) =>
        CustomerAsync(service => service.RequestAsync(customer, RequestFor(pooja, code, start), key ?? NewKey()));

    public Task<PoojaBooking> AcceptAsync(Bookable pandit, PoojaBooking seen) => PanditAsync(service => service.AcceptAsync(pandit.Self.UserId, pandit.Id, seen.Id, BookingETag.Of(seen)));

    /// <summary>Requested by a new customer and accepted by everybody.</summary>
    public async Task<PoojaBooking> ConfirmedAsync(PoojaDetails pooja, string code, DateTimeOffset start, params Bookable[] pandits)
    {
        var booking = await RequestAsync(await Food.AddUserAsync(), pooja, code, start);
        foreach (var assignment in booking.Active.ToArray()) booking = await AcceptAsync(pandits.Single(pandit => pandit.Id == assignment.PanditId), booking);
        Assert.Equal(BookingState.Confirmed, booking.State);
        return booking;
    }

    public async Task<PoojaBooking> ReadAsync(Guid id) => (await CallAsync<IBookingStore, PoojaBooking?>(store => store.GetAsync(id, CancellationToken.None)))!;

    public static async Task<string> OutcomeAsync(Func<Task> call)
    {
        try
        {
            await call();
            return "ok";
        }
        catch (BookingException refusal) { return refusal.Code; }
        catch (PanditException refusal) { return refusal.Code; }
    }

    public static async Task<BookingException> RefusedAsync(string code, int status, Func<Task> call)
    {
        var refusal = await Assert.ThrowsAsync<BookingException>(call);
        Assert.Equal((code, status), (refusal.Code, refusal.Status));
        return refusal;
    }

    /// <summary>Another session holds the row until all calls wait for a lock, so that they really meet.</summary>
    public async Task<string[]> RaceAsync(string heldRow, params Func<Task>[] calls)
    {
        await using var holder = await Food.ConnectAsync();
        await using var transaction = await holder.BeginTransactionAsync();
        await ShopMigrationKit.ExecuteAsync(holder, transaction, heldRow + " FOR UPDATE");
        var running = calls.Select(call => Task.Run(() => OutcomeAsync(call))).ToArray();
        await Food.WaitForWaitersAsync(calls.Length);
        await transaction.RollbackAsync();
        return await Task.WhenAll(running);
    }

    public static string PanditRow(Guid id) => $"SELECT `Id` FROM `pandits` WHERE `Id` = '{id}'";
    public static string BookingRow(Guid id) => $"SELECT `Id` FROM `pooja_bookings` WHERE `Id` = '{id}'";

    /// <summary>
    /// What must be true after everything, for all bookings of the database: the held quarters are exactly those that the assignments and an open move
    /// need, and every version has exactly one row in the history and one event.
    /// </summary>
    public async Task AssertConsistentAsync()
    {
        foreach (var row in await Food.RowsAsync("SELECT `Id`, `Version`, `StartsAtUtc` FROM `pooja_bookings`"))
        {
            var booking = await ReadAsync(Guid.Parse(row[0]));
            var held = (await Food.RowsAsync($"SELECT CONCAT(`PanditId`, ' ', DATE_FORMAT(`StartsAtUtc`, '%Y-%m-%d %H:%i')) FROM `pooja_booking_quarters` WHERE `BookingId` = '{booking.Id}'")).Select(quarter => quarter[0]);
            Assert.Equal(booking.Held().Select(quarter => $"{quarter.PanditId} {quarter.StartsAtUtc:yyyy-MM-dd HH:mm}").Order(StringComparer.Ordinal), held.Order(StringComparer.Ordinal));
            var versions = Enumerable.Range(1, (int)booking.Version).Select(version => version.ToString(CultureInfo.InvariantCulture)).ToArray();
            Assert.Equal(versions, (await Food.RowsAsync($"SELECT `BookingVersion` FROM `pooja_booking_events` WHERE `BookingId` = '{booking.Id}' ORDER BY `BookingVersion`")).Select(step => step[0]));
            Assert.Equal(versions, (await Food.RowsAsync($"SELECT JSON_EXTRACT(`Payload`, '$.version') AS `v` FROM `outbox_messages` WHERE `IdempotencyKey` LIKE 'pooja_booking:{booking.Id}:%' ORDER BY CAST(`v` AS UNSIGNED)")).Select(step => step[0]));
            Assert.Equal(booking.State is BookingState.Requested or BookingState.Confirmed or BookingState.Completed or BookingState.NotHeld ? booking.Terms.RequiredPandits : 0, booking.Active.Count());
        }
        // Across all bookings, with the tables that say who takes part instead of the key.
        Assert.Empty(await Food.RowsAsync("SELECT `a`.`BookingId`, `b`.`BookingId` FROM `pooja_booking_assignments` `a` JOIN `pooja_booking_assignments` `b` ON `a`.`PanditId` = `b`.`PanditId` AND `a`.`Id` < `b`.`Id` " +
            "AND `a`.`StartsAtUtc` < `b`.`EndsAtUtc` AND `b`.`StartsAtUtc` < `a`.`EndsAtUtc` WHERE `a`.`State` IN ('Asked', 'Accepted') AND `b`.`State` IN ('Asked', 'Accepted')"));
    }

    public async ValueTask DisposeAsync()
    {
        await provider.DisposeAsync();
        await Food.DisposeAsync();
    }

    private sealed class Commits(BookingHost host) : DbTransactionInterceptor
    {
        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            host.Committed?.Invoke();
            return Task.CompletedTask;
        }
    }

    private sealed class Statements(BookingHost host) : DbCommandInterceptor
    {
        private async ValueTask<T> BeforeAsync<T>(DbCommand command, T result)
        {
            host.Sql.Enqueue(command.CommandText);
            if (host.Executing is { } executing) await executing(command.CommandText);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) => BeforeAsync(command, result);
        public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            if (eventData.Exception is MySqlConnector.MySqlException error) host.Errors.Enqueue(error.Number);
            return Task.CompletedTask;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) => BeforeAsync(command, result);
    }
}
