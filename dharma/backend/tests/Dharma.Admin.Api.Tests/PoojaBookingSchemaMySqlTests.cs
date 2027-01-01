using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>The migration <c>AddPoojaBookings</c> on the isolated MySQL test server: what it adds, what it leaves alone and what the database refuses by itself.</summary>
public sealed class PoojaBookingSchemaMySqlTests(ITestOutputHelper output)
{
    private const string PreviousMigration = "20261231135538_AddPanditServicesAndAreas";
    private static readonly string[] NewTables = ["pooja_booking_assignments", "pooja_booking_charges", "pooja_booking_contacts", "pooja_booking_events", "pooja_booking_move_answers", "pooja_booking_moves", "pooja_booking_quarters", "pooja_booking_samagri", "pooja_bookings"];
    private const string Now = BookingSql.Now;

    internal static string Contact(Guid booking) => "INSERT INTO `pooja_booking_contacts` (`BookingId`, `ContactName`, `ContactPhone`, `AddressLine1`, `State`, `RequestFingerprint`, `CreatedAtUtc`) " +
        $"VALUES ('{booking}', 'Invented', '+919900000001', '1 Invented Road', 'Maharashtra', 'f', {Now})";
    internal static string Charge(Guid booking, long amount = 100) => $"INSERT INTO `pooja_booking_charges` (`BookingId`, `Position`, `Name`, `AmountMinor`) VALUES ('{booking}', 1, 'Flowers', {amount})";
    internal static string Samagri(Guid booking, string supplier = "customer") => $"INSERT INTO `pooja_booking_samagri` (`BookingId`, `Position`, `Name`, `Quantity`, `Unit`, `IsMandatory`, `SuppliedBy`) VALUES ('{booking}', 1, 'Rice', 1.5, 'kg', 1, '{supplier}')";
    internal static string Assignment(Guid id, Guid booking, Guid pandit, string state = "Asked", int lead = 1) =>
        "INSERT INTO `pooja_booking_assignments` (`Id`, `BookingId`, `PanditId`, `IsLead`, `State`, `StartsAtUtc`, `EndsAtUtc`, `PauseMinutes`, `AskedAtUtc`, `AcceptedAtUtc`, `EndedAtUtc`) " +
        $"VALUES ('{id}', '{booking}', '{pandit}', {lead}, '{state}', '2027-01-20 10:00:00', '2027-01-20 12:00:00', 60, {Now}, {(state == "Accepted" ? Now : "NULL")}, {(state is "Asked" or "Accepted" ? "NULL" : Now)})";
    internal static string Move(Guid id, Guid booking, int number = 1, string state = "Waiting") =>
        "INSERT INTO `pooja_booking_moves` (`Id`, `BookingId`, `Number`, `FromStartsAtUtc`, `StartsAtUtc`, `EndsAtUtc`, `DeadlineUtc`, `State`, `RequestKey`, `RequestFingerprint`, `RequestedAtUtc`, `EndedAtUtc`) " +
        $"VALUES ('{id}', '{booking}', {number}, '2027-01-20 10:00:00', '2027-01-21 10:00:00', '2027-01-21 12:00:00', '2027-01-05 22:00:00', '{state}', 'key-{number}', 'f', {Now}, {(state == "Waiting" ? "NULL" : Now)})";
    internal static string Answer(Guid move, Guid pandit) => $"INSERT INTO `pooja_booking_move_answers` (`MoveId`, `PanditId`, `PauseMinutes`) VALUES ('{move}', '{pandit}', 60)";
    internal static string Event(Guid id, Guid booking, int version, Guid? user, string kind = "Requested", string actor = "Customer") =>
        "INSERT INTO `pooja_booking_events` (`Id`, `BookingId`, `BookingVersion`, `Kind`, `FromState`, `ToState`, `ActorKind`, `ActorUserId`, `CreatedAtUtc`) " +
        $"VALUES ('{id}', '{booking}', {version}, '{kind}', {(version == 1 ? "NULL" : "'Requested'")}, 'Requested', '{actor}', {(user is null ? "NULL" : $"'{user}'")}, {Now})";

    private sealed record Seeded(Guid User, Guid Pandit, Guid OtherPandit, Guid Pooja, Guid Revision);

    private static async Task ExecuteAsync(MySqlConnection connection, params string[] statements)
    {
        foreach (var sql in statements)
        {
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }

    private static async Task<Seeded> SeedAsync(MySqlConnection connection)
    {
        var (seeded, category) = (new Seeded(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), Guid.NewGuid());
        await ExecuteAsync(connection, PoojaSql.User(seeded.User, "+917222300004"), PanditProviderSchemaMySqlTests.OldPandit(seeded.Pandit), PanditProviderSchemaMySqlTests.OldPandit(seeded.OtherPandit),
            PoojaSql.Category(category, PoojaSql.Unique("Category"), seeded.User), PoojaSql.Pooja(seeded.Pooja), PoojaSql.Revision(seeded.Revision, seeded.Pooja, 1, category, seeded.User), ScheduleSql.Schedule(seeded.Pandit));
        return seeded;
    }

    private static string NewMigration(MigrationDatabase database)
    {
        using var db = database.CreateContext();
        return db.Database.GetMigrations().Last();
    }

    [Fact]
    public async Task UpDownUp_AddsNineTablesAndNothingElse_AndTheModelAgrees()
    {
        await using var database = MigrationDatabase.CreateNew("bookingmig");
        await ReservationWorld.CreateAsync(database, PreviousMigration);
        await using var connection = await database.OpenAsync();
        await new SqlProof("Bookings", output).DatabaseAsync(connection);
        await SeedAsync(connection);
        var before = await DatabaseState.CaptureAsync(connection);
        Assert.NotEqual(0, before.Tables["products"].Rows);
        var migration = NewMigration(database);
        Assert.EndsWith("_AddPoojaBookings", migration, StringComparison.Ordinal);

        await database.MigrateToAsync(migration);
        var up = await DatabaseState.CaptureAsync(connection);
        Assert.Equal(NewTables.Order(StringComparer.Ordinal), up.Tables.Keys.Except(before.Tables.Keys).Order(StringComparer.Ordinal));
        Assert.All(NewTables, table => Assert.Equal(0, up.Tables[table].Rows));
        var others = new SortedDictionary<string, TableState>(up.Tables.Where(table => !NewTables.Contains(table.Key)).ToDictionary(), StringComparer.Ordinal);
        DatabaseState.AssertSame(before, up with { Tables = others }, "after Up", ["__EFMigrationsHistory"]);
        Assert.Empty(await ShopMigrationKit.OrphansAsync(connection));
        await using (var db = database.CreateContext()) Assert.False(db.Database.HasPendingModelChanges());

        await database.MigrateToAsync(PreviousMigration);
        ReservationMigrationMySqlTests.AssertSameState(before, await DatabaseState.CaptureAsync(connection), "after Down");
        await database.MigrateToAsync(migration);
        ReservationMigrationMySqlTests.AssertSameState(up, await DatabaseState.CaptureAsync(connection), "after Up again");
    }

    [Fact]
    public async Task Down_IsRefusedAsSoonAsThereIsABooking_AndChangesNothing()
    {
        await using var database = MigrationDatabase.CreateNew("bookingmig");
        await database.MigrateToAsync(NewMigration(database));
        await using var connection = await database.OpenAsync();
        var seeded = await SeedAsync(connection);
        await ExecuteAsync(connection, BookingSql.Booking(Guid.NewGuid(), seeded.User, seeded.Pooja, seeded.Revision, "key"));
        var before = await DatabaseState.CaptureAsync(connection);
        var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => database.MigrateToAsync(PreviousMigration)));
        new SqlProof("Bookings", output).Refused("Down with a booking", error, MySqlErrors.Check, "Refused_pooja_bookings_exist");
        DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after the refused Down");
    }

    [Fact]
    public async Task TheDatabaseItself_RefusesWhatContradictsTheRules()
    {
        await using var database = MigrationDatabase.CreateNew("bookingmig");
        await database.MigrateToAsync(NewMigration(database));
        await using var connection = await database.OpenAsync();
        var proof = new SqlProof("Bookings", output);
        var (seeded, booking, other, none) = (await SeedAsync(connection), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (user, pandit) = (seeded.User, seeded.Pandit);
        string Booking(Guid id, string key) => BookingSql.Booking(id, user, seeded.Pooja, seeded.Revision, key);
        await proof.AcceptedAsync(connection, Booking(booking, "key-1"));
        await proof.AcceptedAsync(connection, Booking(other, "key-2"));
        // The same key twice, and references to nothing.
        await proof.RefusedAsync(connection, Booking(none, "key-1"), MySqlErrors.Duplicate, "IX_pooja_bookings_CustomerUserId_RequestKey");
        await proof.RefusedAsync(connection, BookingSql.Booking(none, none, seeded.Pooja, seeded.Revision, "k"), MySqlErrors.NoReferencedRow, "FK_pooja_bookings_users_CustomerUserId");
        await proof.RefusedAsync(connection, BookingSql.Booking(none, user, none, seeded.Revision, "k"), MySqlErrors.NoReferencedRow, "FK_pooja_bookings_poojas_PoojaId");

        // States, in the exact spelling, and what belongs to them.
        async Task AcceptAsync(string table, params string[] changes)
        {
            foreach (var change in changes)
            {
                await ExecuteAsync(connection, "START TRANSACTION");
                await proof.AcceptedAsync(connection, $"UPDATE `{table}` SET {change} LIMIT 1");
                await ExecuteAsync(connection, "ROLLBACK");
            }
        }
        async Task RefuseAsync(string table, string constraint, params string[] changes)
        {
            foreach (var change in changes) await proof.RefusedAsync(connection, $"UPDATE `{table}` SET {change}", MySqlErrors.Check, constraint);
        }
        await AcceptAsync("pooja_bookings", "`State` = 'Confirmed'", $"`State` = 'Cancelled', `EndedAtUtc` = {Now}, `EndReason` = 'x'", $"`State` = 'NotHeld', `EndedAtUtc` = {Now}, `Absence` = 'Customer'", $"`State` = 'Completed', `EndedAtUtc` = {Now}", $"`State` = 'Expired', `EndedAtUtc` = {Now}");
        await RefuseAsync("pooja_bookings", "CK_pooja_bookings_state", $"`State` = 'confirmed', `EndedAtUtc` = {Now}", $"`State` = 'Pending', `EndedAtUtc` = {Now}");
        await RefuseAsync("pooja_bookings", "CK_pooja_bookings_ended", "`State` = 'Expired'", $"`EndedAtUtc` = {Now}");
        await RefuseAsync("pooja_bookings", "CK_pooja_bookings_cancelled", $"`State` = 'Cancelled', `EndedAtUtc` = {Now}", "`EndReason` = 'x'");
        await RefuseAsync("pooja_bookings", "CK_pooja_bookings_absence", $"`State` = 'NotHeld', `EndedAtUtc` = {Now}", "`Absence` = 'Customer'", $"`State` = 'NotHeld', `EndedAtUtc` = {Now}, `Absence` = 'Nobody'");
        await RefuseAsync("pooja_bookings", "CK_pooja_bookings_time", "`StartsAtUtc` = '2027-01-20 10:10:00', `EndsAtUtc` = '2027-01-20 12:10:00'", "`EndsAtUtc` = '2027-01-20 12:15:00'", "`DurationMinutes` = 135", "`DurationMinutes` = 0, `EndsAtUtc` = `StartsAtUtc`");
        await RefuseAsync("pooja_bookings", "CK_pooja_bookings_deadline", "`DeadlineUtc` = '2027-01-20 10:00:01'", "`DeadlineUtc` = `CreatedAtUtc`");
        await RefuseAsync("pooja_bookings", "CK_pooja_bookings_amounts", "`RequiredPandits` = 0", "`BasePriceMinor` = -1, `PriceMinor` = 0", "`PriceMinor` = `BasePriceMinor` - 1");
        await RefuseAsync("pooja_bookings", "CK_pooja_bookings_postal_code", "`PostalCode` = '011001'", "`PostalCode` = '41100'");
        await RefuseAsync("pooja_bookings", "CK_pooja_bookings_version", "`Version` = 0");

        // Assignments: one active row for a Pandit and one active lead in each booking.
        await proof.AcceptedAsync(connection, Assignment(Guid.NewGuid(), booking, pandit, "Declined"));
        await proof.AcceptedAsync(connection, Assignment(Guid.NewGuid(), booking, pandit, "Declined"));
        var assignment = Guid.NewGuid();
        await proof.AcceptedAsync(connection, Assignment(assignment, booking, pandit));
        await proof.RefusedAsync(connection, Assignment(Guid.NewGuid(), booking, pandit, lead: 0), MySqlErrors.Duplicate, "IX_pooja_booking_assignments_ActiveBookingId_PanditId");
        await proof.RefusedAsync(connection, Assignment(Guid.NewGuid(), booking, seeded.OtherPandit, "Accepted"), MySqlErrors.Duplicate, "IX_pooja_booking_assignments_LedBookingId");
        await proof.AcceptedAsync(connection, Assignment(Guid.NewGuid(), booking, seeded.OtherPandit, "Accepted", lead: 0));
        await proof.RefusedAsync(connection, Assignment(Guid.NewGuid(), none, pandit), MySqlErrors.NoReferencedRow, "FK_pooja_booking_assignments_pooja_bookings_BookingId");
        await proof.RefusedAsync(connection, Assignment(Guid.NewGuid(), other, none), MySqlErrors.NoReferencedRow, "FK_pooja_booking_assignments_pandits_PanditId");
        var (table, which) = ("pooja_booking_assignments", $" WHERE `Id` = '{assignment}'");
        async Task RefuseAssignmentAsync(string constraint, params string[] changes) { foreach (var change in changes) await proof.RefusedAsync(connection, $"UPDATE `{table}` SET {change}{which}", MySqlErrors.Check, constraint); }
        await RefuseAssignmentAsync("CK_pooja_booking_assignments_state", $"`State` = 'asked', `EndedAtUtc` = {Now}");
        await RefuseAssignmentAsync("CK_pooja_booking_assignments_time", "`StartsAtUtc` = '2027-01-20 10:05:00'", "`EndsAtUtc` = '2027-01-20 11:59:00'", "`EndsAtUtc` = `StartsAtUtc`", "`EndsAtUtc` = '2027-01-21 10:15:00'");
        await RefuseAssignmentAsync("CK_pooja_booking_assignments_pause", "`PauseMinutes` = -15", "`PauseMinutes` = 255", "`PauseMinutes` = 20");
        await RefuseAssignmentAsync("CK_pooja_booking_assignments_ended", "`State` = 'Released'", $"`EndedAtUtc` = {Now}");
        await RefuseAssignmentAsync("CK_pooja_booking_assignments_accepted", "`State` = 'Accepted'");
        await RefuseAssignmentAsync("CK_pooja_booking_assignments_agreement", $"`AgreementConfirmedByUserId` = '{user}'", $"`AgreedAtUtc` = {Now}");

        // Quarters: one booking only. Everything about them is in PoojaBookingQuarterMySqlTests.
        var start = new DateTimeOffset(2027, 1, 20, 10, 0, 0, TimeSpan.Zero);
        await proof.AcceptedAsync(connection, BookingSql.Quarters(pandit, start, 120, booking), 8);
        await proof.RefusedAsync(connection, BookingSql.Quarters(pandit, start.AddMinutes(105), 60, other), MySqlErrors.Duplicate);

        // Moves: one that waits, at most two in all.
        var move = Guid.NewGuid();
        await proof.AcceptedAsync(connection, Move(move, booking));
        await proof.RefusedAsync(connection, Move(Guid.NewGuid(), booking, 2), MySqlErrors.Duplicate, "IX_pooja_booking_moves_OpenBookingId");
        await proof.AcceptedAsync(connection, Move(Guid.NewGuid(), booking, 2, "Declined"));
        await proof.RefusedAsync(connection, Move(Guid.NewGuid(), booking, 3, "Declined"), MySqlErrors.Check, "CK_pooja_booking_moves_number");
        await proof.AcceptedAsync(connection, Answer(move, pandit));
        await proof.RefusedAsync(connection, Answer(move, pandit), MySqlErrors.Duplicate);
        async Task RefuseMoveAsync(string constraint, params string[] changes) { foreach (var change in changes) await proof.RefusedAsync(connection, $"UPDATE `pooja_booking_moves` SET {change} WHERE `Id` = '{move}'", MySqlErrors.Check, constraint); }
        await RefuseMoveAsync("CK_pooja_booking_moves_state", $"`State` = 'Open', `EndedAtUtc` = {Now}");
        await RefuseMoveAsync("CK_pooja_booking_moves_time", "`StartsAtUtc` = `FromStartsAtUtc`, `EndsAtUtc` = '2027-01-20 12:00:00'", "`StartsAtUtc` = '2027-01-21 10:01:00'");
        await RefuseMoveAsync("CK_pooja_booking_moves_deadline", "`DeadlineUtc` = '2027-01-20 10:00:01'");
        await RefuseMoveAsync("CK_pooja_booking_moves_ended", $"`EndedAtUtc` = {Now}", "`State` = 'Accepted'");

        // The history: one row for each version, and only the system has no account.
        await proof.AcceptedAsync(connection, Event(Guid.NewGuid(), booking, 1, user));
        await proof.AcceptedAsync(connection, Event(Guid.NewGuid(), booking, 2, null, "Expired", "System"));
        await proof.RefusedAsync(connection, Event(Guid.NewGuid(), booking, 2, user), MySqlErrors.Duplicate, "IX_pooja_booking_events_BookingId_BookingVersion");
        await proof.RefusedAsync(connection, Event(Guid.NewGuid(), booking, 3, null), MySqlErrors.Check, "CK_pooja_booking_events_actor");
        await proof.RefusedAsync(connection, Event(Guid.NewGuid(), booking, 3, user, actor: "System"), MySqlErrors.Check, "CK_pooja_booking_events_actor");
        await proof.RefusedAsync(connection, Event(Guid.NewGuid(), booking, 3, user, "requested"), MySqlErrors.Check, "CK_pooja_booking_events_kind");
        await proof.RefusedAsync(connection, Event(Guid.NewGuid(), booking, 0, user), MySqlErrors.Check);

        // The copies, and the contact data, which alone can go.
        await proof.AcceptedAsync(connection, Charge(booking));
        await proof.RefusedAsync(connection, Charge(other, -1), MySqlErrors.Check, "CK_pooja_booking_charges_amount");
        await proof.AcceptedAsync(connection, Samagri(booking));
        await proof.RefusedAsync(connection, Samagri(other, "shop"), MySqlErrors.Check, "CK_pooja_booking_samagri_supplier");
        await proof.AcceptedAsync(connection, Contact(booking));
        await proof.RefusedAsync(connection, Contact(booking), MySqlErrors.Duplicate);
        await proof.AcceptedAsync(connection, $"DELETE FROM `pooja_booking_contacts` WHERE `BookingId` = '{booking}'");
        foreach (var (parent, id) in new[] { ("pooja_bookings", booking), ("pandits", pandit), ("poojas", seeded.Pooja), ("users", user) }) await proof.RefusedAsync(connection, $"DELETE FROM `{parent}` WHERE `Id` = '{id}'", MySqlErrors.RowIsReferenced);
    }

    [Fact]
    public void TheMigrationOnlyCreates()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "src", "Dharma.Infrastructure"))) folder = folder.Parent;
        var code = File.ReadAllText(Directory.GetFiles(Path.Combine(folder!.FullName, "src", "Dharma.Infrastructure", "Persistence", "Migrations"), "*_AddPoojaBookings.cs").Single());
        var up = code[code.IndexOf("void Up(", StringComparison.Ordinal)..code.IndexOf("void Down(", StringComparison.Ordinal)];
        Assert.Equal(["CreateIndex", "CreateTable"], Regex.Matches(up, @"migrationBuilder\.(\w+)").Select(match => match.Groups[1].Value).Distinct().Order(StringComparer.Ordinal));
        Assert.All(Regex.Matches(up, @"CreateIndex\(\s*name: ""\w+"",\s*table: ""(\w+)"""), match => Assert.Contains(match.Groups[1].Value, NewTables));
        Assert.DoesNotContain("Cascade", up, StringComparison.Ordinal);
    }
}

/// <summary>What a runtime account can do with bookings after scripts/db/runtime-user-grants.sql, and what it cannot.</summary>
[Collection(RuntimeGrantsTestGroup.Name)]
public sealed class PoojaBookingGrantsMySqlTests(RuntimeGrantsFixture fixture, ITestOutputHelper output) : IClassFixture<RuntimeGrantsFixture>, IAsyncLifetime
{
    public async Task InitializeAsync() => fixture.Root = await fixture.OpenRootAsync();

    public async Task DisposeAsync() => await fixture.Root.DisposeAsync();

    [Fact]
    public async Task TheRuntimeAccount_WritesBookings_AndCopiesAndHistoryStayProtected()
    {
        await using var account = await fixture.CreateAccountAsync();
        await fixture.CallAsync(account);
        await using var app = await account.OpenAsync();
        var proof = new SqlProof("Booking grants", output);
        var (pandit, pooja, category, revision, booking, move, user) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), fixture.Seeded.PartnerOwnerId);
        await proof.AcceptedAsync(app, "START TRANSACTION", 0);
        foreach (var sql in new[]
                 {
                     PanditProviderSchemaMySqlTests.OldPandit(pandit), PoojaSql.Category(category, PoojaSql.Unique("Category"), user), PoojaSql.Pooja(pooja), PoojaSql.Revision(revision, pooja, 1, category, user),
                     BookingSql.Booking(booking, user, pooja, revision, "key"), PoojaBookingSchemaMySqlTests.Contact(booking), PoojaBookingSchemaMySqlTests.Charge(booking), PoojaBookingSchemaMySqlTests.Samagri(booking),
                     PoojaBookingSchemaMySqlTests.Assignment(Guid.NewGuid(), booking, pandit), BookingSql.Quarters(pandit, new DateTimeOffset(2027, 1, 20, 10, 0, 0, TimeSpan.Zero), 15, booking),
                     PoojaBookingSchemaMySqlTests.Move(move, booking), PoojaBookingSchemaMySqlTests.Answer(move, pandit), PoojaBookingSchemaMySqlTests.Event(Guid.NewGuid(), booking, 1, user),
                     $"UPDATE `pooja_bookings` SET `State` = 'Confirmed' WHERE `Id` = '{booking}'", $"DELETE FROM `pooja_booking_quarters` WHERE `BookingId` = '{booking}'", $"DELETE FROM `pooja_booking_contacts` WHERE `BookingId` = '{booking}'"
                 }) await proof.AcceptedAsync(app, sql);
        foreach (var (table, column) in new[] { ("pooja_booking_events", "`PanditId` = NULL"), ("pooja_booking_charges", "`AmountMinor` = 0"), ("pooja_booking_samagri", "`Name` = 'x'") })
            foreach (var sql in new[] { $"UPDATE `{table}` SET {column}", $"DELETE FROM `{table}`", $"TRUNCATE TABLE `{table}`" }) await proof.RefusedAsync(app, sql, MySqlErrors.NoPrivilege);
        await proof.RefusedAsync(app, "DROP TABLE `pooja_bookings`", MySqlErrors.NoPrivilege);
        await proof.AcceptedAsync(app, "ROLLBACK", 0);
    }
}
