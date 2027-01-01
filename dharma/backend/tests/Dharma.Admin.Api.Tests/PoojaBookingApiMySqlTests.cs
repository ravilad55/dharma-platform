using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Dharma.Admin.Api.Authorization;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Pandit.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using CustomerHost = Dharma.Admin.Api.Tests.TwoHosts.CustomerHost;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The bookings over HTTP on both hosts, with the real sign-in, policies, services and tables. What happens when several act at once is tested in
/// <see cref="PoojaBookingConcurrencyMySqlTests"/>; here it is about who reaches what, what each side reads, and what is written down.
/// </summary>
public sealed class PoojaBookingApiMySqlTests(TwoHosts hosts) : IClassFixture<TwoHosts>
{
    private const string Mine = "/api/v1/pooja-bookings";
    private const string Admin = "/api/v1/admin/pooja-bookings";
    private const string Pandits = "/api/v1/admin/pandits";
    private const string Poojas = "/api/v1/admin/poojas";
    private const string Partner = "/api/v1/partner/pandits";
    private static readonly string[] Languages = ["Marathi"];
    private static readonly DateOnly Day = PanditAvailability.Place.DateAt(DateTimeOffset.UtcNow).AddDays(10);
    private static readonly string[] CustomerEndpoints = ["GET", "POST", "GET /{bookingId:guid}", "POST /{bookingId:guid}/cancel", "POST /{bookingId:guid}/moves"];
    private static readonly string[] Elsewhere = ["411001"];
    private static readonly string[] ContactFields = ["name", "phone", "addressLine1", "addressLine2", "state", "instructions"];
    private static readonly string[] RefusedTwice = ["pooja_booking.contact.read Denied booking_contact_forbidden", "pooja_booking.contact.read Denied booking_contact_forbidden"];
    /// <summary>Words that appear nowhere else, so that they can be looked for.</summary>
    private static readonly string[] Personal = ["Xylophia", "+919812345678", "77 Quixotic", "Behindthetemple", "Zanzistate", "Ringthebrassbell"];
    private static int nextCode = 700000;

    private static readonly (string Method, string Route, object? Body)[] AdminEndpoints =
    [
        ("GET", "", null), ("GET", "/{bookingId:guid}", null), ("GET", "/{bookingId:guid}/contact", null), ("GET", "/{bookingId:guid}/replacements", null), ("POST", "/{bookingId:guid}/cancel", new { reason = "Invented" }),
        ("POST", "/{bookingId:guid}/outcome", new { outcome = "completed" }), ("POST", "/{bookingId:guid}/exchange", new { panditId = Guid.NewGuid(), replacementId = Guid.NewGuid(), reason = "Invented", agreedByPhone = true, agreedAt = "2027-01-01T10:00:00+05:30" })
    ];

    private static readonly (string Method, string Route, object? Body)[] PanditEndpoints =
    [
        ("GET", "", null), ("GET", "/{bookingId:guid}", null), ("POST", "/{bookingId:guid}/accept", null), ("POST", "/{bookingId:guid}/decline", new { reason = "Invented" }), ("POST", "/{bookingId:guid}/report-unavailable", new { reason = "Invented" }),
        ("POST", "/{bookingId:guid}/move/accept", null), ("POST", "/{bookingId:guid}/move/decline", null), ("POST", "/{bookingId:guid}/outcome", new { outcome = "completed" })
    ];

    /// <summary>For the list of all endpoints about Pandits in <see cref="PanditProviderApiMySqlTests"/>.</summary>
    internal static IEnumerable<string> KnownPanditEndpoints => PanditEndpoints.Select(known => $"{known.Method} api/v1/partner/pandits/{{panditId:guid}}/bookings{known.Route} {AdminAuthorization.PanditPartner}");

    // ---------------------------------------------------------------- what administrators enter

    private static string Text(JsonElement item, string property) => item.GetProperty(property).GetString()!;
    private static string At(string time, int days = 0) => $"{Day.AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}T{time}:00+05:30";

    private async Task<JsonElement> StaffAsync(string method, string url, string token, object? body = null, string? version = null)
    {
        var reply = await hosts.Staff.SendAsync(new HttpMethod(method), url, token, body, version is null ? null : $"\"{version}\"");
        Assert.True(reply.Status is HttpStatusCode.OK or HttpStatusCode.Created, $"{method} {url}: {reply}");
        return reply.Body;
    }

    private async Task RefusedAsync(HttpStatusCode status, string code, string method, string url, string token, object? body = null, string? version = null) =>
        ShopApiDriver.AssertProblem(await hosts.Staff.SendAsync(new HttpMethod(method), url, token, body, version is null ? null : $"\"{version}\""), status, code);

    private async Task<(string Id, string Revision, string Charge)> PoojaAsync(string admin, int pandits = 1)
    {
        var category = await StaffAsync("POST", "/api/v1/admin/pooja-categories", admin, new { name = PoojaSql.Unique("Category"), description = "For the home", displayOrder = 1 });
        await StaffAsync("POST", $"/api/v1/admin/pooja-categories/{Text(category, "id")}/activate", admin, null, Text(category, "version"));
        var pooja = await StaffAsync("POST", Poojas, admin, new
        {
            categoryId = Text(category, "id"), name = PoojaSql.Unique("Pooja"), shortDescription = "For the family", description = "The whole description", durationMinutes = 90, requiredPandits = pandits, languages = Languages,
            basePriceMinor = 210000, charges = new[] { new { name = "Flowers", description = "Fresh ones", amountMinor = 15000 } }, samagriArrangement = "customer", samagri = new[] { new { name = "Ghee", quantity = 1.5, unit = "kg", isMandatory = true, suppliedBy = "customer" } }, displayOrder = 1
        });
        var id = Text(pooja, "id");
        foreach (var step in new[] { "submit", "approve", "publish" })
            await StaffAsync("POST", $"{Poojas}/{id}/{step}", admin, step == "publish" ? new { revisionNumber = 1 } : null, Text(await StaffAsync("GET", $"{Poojas}/{id}", admin), "version"));
        var live = JsonDocument.Parse(await hosts.Customers.GetStringAsync($"/api/v1/poojas/{id}")).RootElement;
        return (id, Text(live, "revisionId"), Text(live.GetProperty("optionalCharges")[0], "id"));
    }

    private sealed record Someone(string Id, Guid User, string Token)
    {
        public string Url(string booking, string step = "") => $"{Partner}/{Id}/bookings/{booking}{step}";
        public string List(string filter) => $"{Partner}/{Id}/bookings?filter={filter}";
    }

    private async Task<Someone> PanditAsync(string admin, string code, string pooja)
    {
        var id = Text(await StaffAsync("POST", Pandits, admin, new { legalName = "Secretname Ramesh Joshi", displayName = PoojaSql.Unique("Secretname"), experienceYears = 12, city = "Pune", state = "Maharashtra", languages = Languages }), "id");
        var (user, _) = await hosts.Staff.SeedUserAsync(true);
        await StaffAsync("POST", $"{Pandits}/{id}/members", admin, new { userId = user });
        var schedule = await StaffAsync("PUT", $"{Pandits}/{id}/schedule/service-area", admin, new { postalCodes = new[] { code } }, "s1-1");
        schedule = await StaffAsync("PUT", $"{Pandits}/{id}/schedule/poojas", admin, new { poojaIds = new[] { pooja } }, Text(schedule, "version"));
        await StaffAsync("PUT", $"{Pandits}/{id}/schedule/weekly-hours", admin, new { periods = Enum.GetValues<DayOfWeek>().Select(day => new { day = ScheduleCodes.Of(day), from = "09:00", until = "18:00" }) }, Text(schedule, "version"));
        await StaffAsync("POST", $"{Pandits}/{id}/verification/verify", admin, new { checks = Enum.GetValues<VerificationCheck>().Select(check => new { check = PanditCodes.Of(check), passed = true }) }, Text(await StaffAsync("GET", $"{Pandits}/{id}", admin), "version"));
        await StaffAsync("POST", $"{Pandits}/{id}/activate", admin, null, Text((await StaffAsync("GET", $"{Pandits}/{id}", admin)).GetProperty("provider"), "version"));
        // The token claims to be an administrator: the server must not believe it.
        return new Someone(id, user, (await hosts.Staff.MintAsync(user, [RoleCodes.Admin, RoleCodes.BookingContact])).Token);
    }

    private sealed record World(string Admin, string Pooja, string Revision, string Charge, string Code, Someone[] Pandits)
    {
        public object Request(string start, string? revision = null) => new
        {
            poojaId = Pooja, revisionId = revision ?? Revision, chargeIds = new[] { Charge }, startsAt = start, postalCode = Code, city = "Pune",
            contact = new { name = Personal[0], phone = Personal[1], addressLine1 = Personal[2], addressLine2 = Personal[3], state = Personal[4], instructions = Personal[5] }
        };

        public Someone Other(string id) => Pandits.Single(pandit => pandit.Id != id);
    }

    private async Task<World> WorldAsync(int pandits = 1, int required = 1)
    {
        var admin = (await hosts.Staff.SignInAsync(RoleCodes.Admin, RoleCodes.ContentApprover)).Token;
        var (pooja, revision, charge) = await PoojaAsync(admin, required);
        var code = Interlocked.Increment(ref nextCode).ToString(CultureInfo.InvariantCulture);
        var ready = new List<Someone>();
        for (var index = 0; index < pandits; index++) ready.Add(await PanditAsync(admin, code, pooja));
        return new World(admin, pooja, revision, charge, code, [.. ready]);
    }

    // ---------------------------------------------------------------- customers

    private CustomerHost Host(ILoggerProvider? log = null, params (string Key, string? Value)[] settings)
    {
        var all = new Dictionary<string, string?> { ["PoojaBooking:Enabled"] = "true" };
        foreach (var (key, value) in settings) all[key] = value;
        return new CustomerHost(hosts.Database.Name) { Settings = all, Log = log };
    }

    private sealed class Customer(HttpClient client, string token)
    {
        public string Token => token;

        public Task<ApiReply> SendAsync(string method, string url, object? body = null, string? key = null, string? version = null) =>
            TwoHosts.RequestAsync(client, new HttpMethod(method), url, token, body, key, version is null ? null : $"\"{version}\"");

        public async Task<JsonElement> OkAsync(string method, string url, object? body = null, string? key = null, string? version = null)
        {
            var reply = await SendAsync(method, url, body, key, version);
            Assert.True(reply.Status is HttpStatusCode.OK or HttpStatusCode.Created, $"{method} {url}: {reply}");
            return reply.Body;
        }

        public Task<JsonElement> RequestAsync(World world, string start) => OkAsync("POST", Mine, world.Request(start), TwoHosts.NewKey());

        public async Task RefusedAsync(HttpStatusCode status, string code, string method, string url, object? body = null, string? key = null, string? version = null, string? field = null)
        {
            var reply = await SendAsync(method, url, body, key, version);
            ShopApiDriver.AssertProblem(reply, status, code);
            if (field is not null) Assert.True(reply.Body.GetProperty("errors").TryGetProperty(field, out _), reply.ToString());
        }
    }

    private static async Task<Customer> SignUpAsync(CustomerHost host, HttpClient client) => new(client, (await TwoHosts.NewCustomerAsync(host, client)).Token);

    private async Task<List<string[]>> RowsAsync(string sql)
    {
        await using var connection = await hosts.Database.OpenAsync();
        return await ShopMigrationKit.RowsAsync(connection, sql);
    }

    private async Task ExecuteAsync(params string[] statements)
    {
        await using var connection = await hosts.Database.OpenAsync();
        foreach (var sql in statements) await ShopMigrationKit.ExecuteAsync(connection, null!, sql);
    }

    /// <summary>As if the booking had been made eleven days earlier, because the hosts use the real clock.</summary>
    /// <summary>Moves the ceremony back by whole hours, so that it ended one to two hours ago at any time of the day.</summary>
    private async Task LetPassAsync(string booking)
    {
        var hours = (await RowsAsync($"SELECT TIMESTAMPDIFF(HOUR, UTC_TIMESTAMP(), `EndsAtUtc`) + 2 FROM `pooja_bookings` WHERE `Id` = '{booking}'")).Single()[0];
        string Back(params string[] columns) => string.Join(", ", columns.Select(column => $"`{column}` = `{column}` - INTERVAL {hours} HOUR"));
        await ExecuteAsync(
            $"UPDATE `pooja_bookings` SET {Back("StartsAtUtc", "EndsAtUtc", "DeadlineUtc", "CreatedAtUtc")} WHERE `Id` = '{booking}'",
            $"UPDATE `pooja_booking_assignments` SET {Back("StartsAtUtc", "EndsAtUtc")} WHERE `BookingId` = '{booking}'",
            $"UPDATE `pooja_booking_quarters` SET {Back("StartsAtUtc")} WHERE `BookingId` = '{booking}'");
    }

    private async Task<string[]> AuditAsync(string booking) =>
        [.. (await RowsAsync($"SELECT `Action`, `Outcome`, COALESCE(`Reason`, '') FROM `admin_audit_events` WHERE `TargetId` = '{booking}' ORDER BY `OccurredAtUtc`, `Id`")).Select(row => string.Join(' ', row).TrimEnd())];

    private static string[] Ids(JsonElement page) => [.. page.GetProperty("items").EnumerateArray().Select(item => Text(item, "id"))];

    private static void AssertNothingPersonal(JsonElement answer)
    {
        foreach (var word in Personal) Assert.DoesNotContain(word, answer.ToString(), StringComparison.Ordinal);
    }

    private static void AssertNobodyNamed(JsonElement answer)
    {
        Assert.DoesNotContain("Secretname", answer.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("panditId", answer.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- the whole way

    [Fact]
    public async Task ABooking_FromTheRequestToItsEnd_AsEachSideReadsIt()
    {
        var world = await WorldAsync(pandits: 2);
        await using var host = Host();
        using var client = host.CreateClient();
        var customer = await SignUpAsync(host, client);

        var key = TwoHosts.NewKey();
        var created = await customer.SendAsync("POST", Mine, world.Request(At("10:00")), key);
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var (booking, id) = (created.Body, Text(created.Body, "id"));
        Assert.Equal(("requested", At("10:00"), At("11:30"), "Asia/Kolkata", "\"b1-1\""), (Text(booking, "status"), Text(booking, "startsAt"), Text(booking, "endsAt"), Text(booking, "timeZone"), created.ETag));
        Assert.Equal((210000, 225000, "INR", 2), (booking.GetProperty("basePriceMinor").GetInt64(), booking.GetProperty("totalPriceMinor").GetInt64(), Text(booking, "currency"), booking.GetProperty("movesLeft").GetInt32()));
        Assert.Equal((Personal[1], "Ghee", "Flowers"), (Text(booking.GetProperty("contact"), "phone"), Text(booking.GetProperty("samagri")[0], "name"), Text(booking.GetProperty("charges")[0], "name")));
        Assert.Equal(TimeSpan.FromHours(12), booking.GetProperty("answerBy").GetDateTimeOffset() - booking.GetProperty("createdAt").GetDateTimeOffset());
        // The same key again finds the same booking; another content does not.
        Assert.Equal(booking.ToString(), (await customer.OkAsync("POST", Mine, world.Request(At("10:00")), key)).ToString());
        await customer.RefusedAsync(HttpStatusCode.Conflict, "idempotency_key_reused", "POST", Mine, world.Request(At("12:00")), key);
        var list = await customer.OkAsync("GET", Mine);
        Assert.Equal([id], Ids(list));
        AssertNothingPersonal(list);

        // The Pandit who was asked sees where, but not who and not for how much.
        var asked = world.Pandits.Single(pandit => pandit.Id == RowsAsync($"SELECT `PanditId` FROM `pooja_booking_assignments` WHERE `BookingId` = '{id}'").Result.Single()[0]);
        var other = world.Other(asked.Id);
        var waiting = await StaffAsync("GET", asked.List("waiting"), asked.Token);
        Assert.Equal([id], Ids(waiting));
        Assert.True(waiting.GetProperty("items")[0].GetProperty("needsAnswer").GetBoolean());
        var seen = await StaffAsync("GET", asked.Url(id), asked.Token);
        Assert.Equal(("requested", "asked", true, world.Code, JsonValueKind.Null), (Text(seen, "status"), Text(seen, "assignment"), seen.GetProperty("isLead").GetBoolean(), Text(seen, "postalCode"), seen.GetProperty("contact").ValueKind));
        foreach (var answer in new[] { waiting, seen })
        {
            AssertNothingPersonal(answer);
            Assert.DoesNotMatch("(?i)price|customer[A-Z]|panditId|reason", answer.ToString());
        }
        Assert.Empty(Ids(await StaffAsync("GET", other.List("open"), other.Token)));

        var confirmed = await StaffAsync("POST", asked.Url(id, "/accept"), asked.Token, null, Text(seen, "version"));
        Assert.Equal(("confirmed", "accepted", Personal[2], "b1-2"), (Text(confirmed, "status"), Text(confirmed, "assignment"), Text(confirmed.GetProperty("contact"), "addressLine1"), Text(confirmed, "version")));
        Assert.Equal(TimeSpan.FromHours(24), confirmed.GetProperty("contactUntil").GetDateTimeOffset() - confirmed.GetProperty("endsAt").GetDateTimeOffset());
        // Again, also with the old version: nothing happens twice.
        Assert.Equal(confirmed.ToString(), (await StaffAsync("POST", asked.Url(id, "/accept"), asked.Token, null, Text(seen, "version"))).ToString());
        Assert.Empty(Ids(await StaffAsync("GET", asked.List("waiting"), asked.Token)));
        booking = await customer.OkAsync("GET", $"{Mine}/{id}");
        Assert.Equal(("confirmed", JsonValueKind.Null), (Text(booking, "status"), booking.GetProperty("answerBy").ValueKind));
        AssertNobodyNamed(booking);

        // Another time: held in addition, and valid once the Pandit has accepted.
        key = TwoHosts.NewKey();
        booking = await customer.OkAsync("POST", $"{Mine}/{id}/moves", new { startsAt = At("14:00") }, key, "b1-2");
        Assert.Equal((At("10:00"), At("14:00"), "waiting", 1), (Text(booking, "startsAt"), Text(booking.GetProperty("move"), "startsAt"), Text(booking.GetProperty("move"), "status"), booking.GetProperty("movesLeft").GetInt32()));
        Assert.Equal(booking.ToString(), (await customer.OkAsync("POST", $"{Mine}/{id}/moves", new { startsAt = At("14:00") }, key, "b1-2")).ToString());
        await customer.RefusedAsync(HttpStatusCode.Conflict, "booking_move_open", "POST", $"{Mine}/{id}/moves", new { startsAt = At("15:00") }, TwoHosts.NewKey(), "b1-3");
        waiting = (await StaffAsync("GET", asked.List("waiting"), asked.Token)).GetProperty("items")[0];
        Assert.Equal((id, "confirmed", true), (Text(waiting, "id"), Text(waiting, "status"), waiting.GetProperty("needsAnswer").GetBoolean()));
        seen = await StaffAsync("GET", asked.Url(id), asked.Token);
        Assert.Equal((At("14:00"), false), (Text(seen.GetProperty("move"), "startsAt"), seen.GetProperty("hasAcceptedMove").GetBoolean()));
        seen = await StaffAsync("POST", asked.Url(id, "/move/accept"), asked.Token, null, "b1-3");
        Assert.Equal((At("14:00"), JsonValueKind.Null), (Text(seen, "startsAt"), seen.GetProperty("move").ValueKind));

        // The Pandit cannot come. Only administrators learn it, and one of them finds somebody else.
        seen = await StaffAsync("POST", asked.Url(id, "/report-unavailable"), asked.Token, new { reason = "Invented illness" }, "b1-4");
        Assert.Equal(("confirmed", JsonValueKind.String), (Text(seen, "status"), seen.GetProperty("unavailableSince").ValueKind));
        booking = await customer.OkAsync("GET", $"{Mine}/{id}");
        Assert.Equal("confirmed", Text(booking, "status"));
        Assert.DoesNotMatch("(?i)unavailable|illness", booking.ToString());
        var found = await StaffAsync("GET", $"{Admin}?attention=pandit_unavailable&postalCode={world.Code}", world.Admin);
        Assert.Equal([id], Ids(found));
        var record = await StaffAsync("GET", $"{Admin}/{id}", world.Admin);
        Assert.Equal("Invented illness", Text(record.GetProperty("pandits")[0], "reason"));
        AssertNothingPersonal(found);
        AssertNothingPersonal(record);
        var replacement = Assert.Single((await StaffAsync("GET", $"{Admin}/{id}/replacements", world.Admin)).EnumerateArray());
        Assert.Equal(other.Id, Text(replacement, "panditId"));
        object Exchange(bool agreed) => new { panditId = asked.Id, replacementId = other.Id, reason = "Invented exchange", agreedByPhone = agreed, agreedAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture) };
        await RefusedAsync(HttpStatusCode.BadRequest, "booking_request_invalid", "POST", $"{Admin}/{id}/exchange", world.Admin, Exchange(false), "b1-5");
        record = await StaffAsync("POST", $"{Admin}/{id}/exchange", world.Admin, Exchange(true), "b1-5");
        Assert.Equal([("replaced", true), ("accepted", true)], record.GetProperty("pandits").EnumerateArray().Select(pandit => (Text(pandit, "assignment"), pandit.GetProperty("isLead").GetBoolean())));
        Assert.Equal(JsonValueKind.String, record.GetProperty("pandits")[1].GetProperty("agreedAt").ValueKind);
        // Whoever was replaced no longer reads anything about the customer or the further course.
        seen = await StaffAsync("GET", asked.Url(id), asked.Token);
        Assert.Equal(("closed", "replaced"), (Text(seen, "status"), Text(seen, "assignment")));
        AssertNothingPersonal(seen);
        foreach (var filter in new[] { "open", "waiting", "past" }) Assert.Empty(Ids(await StaffAsync("GET", asked.List(filter), asked.Token)));
        await RefusedAsync(HttpStatusCode.Conflict, "booking_step_not_possible", "POST", asked.Url(id, "/report-unavailable"), asked.Token, new { reason = "Invented" }, "b1-6");

        // The end is recorded by the one who leads now, and only afterwards.
        await RefusedAsync(HttpStatusCode.Conflict, "booking_not_over", "POST", other.Url(id, "/outcome"), other.Token, new { outcome = "completed" }, "b1-6");
        await LetPassAsync(id);
        Assert.Equal([id], Ids(await StaffAsync("GET", $"{Admin}?attention=end_not_recorded&postalCode={world.Code}", world.Admin)));
        seen = await StaffAsync("GET", other.Url(id), other.Token);
        Assert.Equal(Personal[1], Text(seen.GetProperty("contact"), "phone"));
        seen = await StaffAsync("POST", other.Url(id, "/outcome"), other.Token, new { outcome = "not_held", absent = "customer" }, "b1-6");
        Assert.Equal("not_held", Text(seen, "status"));
        Assert.Equal([id], Ids(await StaffAsync("GET", other.List("past"), other.Token)));
        booking = await customer.OkAsync("GET", $"{Mine}/{id}");
        Assert.Equal("not_held", Text(booking, "status"));
        record = await StaffAsync("GET", $"{Admin}/{id}", world.Admin);
        Assert.Equal("customer", Text(record, "absent"));
        Assert.Equal(["requested customer", "confirmed pandit", "move_requested customer", "moved pandit", "unavailability_reported pandit", "pandit_replaced administrator", "not_held pandit"],
            record.GetProperty("history").EnumerateArray().Select(step => $"{Text(step, "step")} {Text(step, "by")}"));
        Assert.Equal(["pooja_booking.exchange Succeeded"], await AuditAsync(id));
    }

    /// <summary>A Pandit who declines, a customer who cancels, and a later change of area: what each side reads then.</summary>
    [Fact]
    public async Task Declining_Cancelling_AndPanditsWhoNoLongerMatch()
    {
        var world = await WorldAsync(pandits: 2);
        await using var host = Host();
        using var client = host.CreateClient();
        var customer = await SignUpAsync(host, client);
        async Task<Someone> AskedAsync(string id) => world.Pandits.Single(pandit => pandit.Id == RowsAsync($"SELECT `PanditId` FROM `pooja_booking_assignments` WHERE `BookingId` = '{id}' AND `State` IN ('Asked', 'Accepted')").Result.Single()[0]);

        var id = Text(await customer.RequestAsync(world, At("09:00")), "id");
        var first = await AskedAsync(id);
        var second = world.Other(first.Id);
        var seen = await StaffAsync("POST", first.Url(id, "/decline"), first.Token, new { reason = "Invented refusal" }, "b1-1");
        Assert.Equal(("closed", "declined", JsonValueKind.Null), (Text(seen, "status"), Text(seen, "assignment"), seen.GetProperty("answerBy").ValueKind));
        Assert.Equal([id], Ids(await StaffAsync("GET", second.List("waiting"), second.Token)));
        var booking = await customer.OkAsync("GET", $"{Mine}/{id}");
        Assert.Equal("requested", Text(booking, "status"));
        Assert.DoesNotContain("refusal", booking.ToString(), StringComparison.Ordinal);
        seen = await StaffAsync("POST", second.Url(id, "/decline"), second.Token, null, "b1-2");
        Assert.Equal("declined", Text(await customer.OkAsync("GET", $"{Mine}/{id}"), "status"));

        id = Text(await customer.RequestAsync(world, At("09:00")), "id");
        first = await AskedAsync(id);
        second = world.Other(first.Id);
        await StaffAsync("POST", first.Url(id, "/accept"), first.Token, null, "b1-1");
        // Neither the area nor the Pooja of a Pandit changes what is confirmed; administrators find it.
        Assert.Empty(Ids(await StaffAsync("GET", $"{Admin}?attention=pandit_no_longer_matches&postalCode={world.Code}", world.Admin)));
        var schedule = await StaffAsync("GET", $"{Pandits}/{first.Id}/schedule", world.Admin);
        schedule = await StaffAsync("PUT", $"{Pandits}/{first.Id}/schedule/service-area", world.Admin, new { postalCodes = Elsewhere }, Text(schedule, "version"));
        Assert.Equal([id], Ids(await StaffAsync("GET", $"{Admin}?attention=pandit_no_longer_matches&postalCode={world.Code}", world.Admin)));
        var record = await StaffAsync("GET", $"{Admin}/{id}", world.Admin);
        Assert.Equal(("confirmed", true, false), (Text(record, "status"), record.GetProperty("pandits")[0].GetProperty("performsPooja").GetBoolean(), record.GetProperty("pandits")[0].GetProperty("servesPostalCode").GetBoolean()));

        await customer.RefusedAsync(HttpStatusCode.BadRequest, "reason_invalid", "POST", $"{Mine}/{id}/cancel", null, null, "b1-2");
        booking = await customer.OkAsync("POST", $"{Mine}/{id}/cancel", new { reason = "Invented change of plans" }, null, "b1-2");
        Assert.Equal(("cancelled", "customer", "Invented change of plans"), (Text(booking, "status"), Text(booking, "cancelledBy"), Text(booking, "cancelReason")));
        seen = await StaffAsync("GET", first.Url(id), first.Token);
        Assert.Equal(("cancelled", "released", JsonValueKind.Null), (Text(seen, "status"), Text(seen, "assignment"), seen.GetProperty("contact").ValueKind));
        Assert.DoesNotContain("plans", seen.ToString(), StringComparison.Ordinal);
        Assert.Equal([id], Ids(await StaffAsync("GET", first.List("past"), first.Token)));
        Assert.Empty(Ids(await StaffAsync("GET", $"{Admin}?attention=pandit_no_longer_matches&postalCode={world.Code}", world.Admin)));

        // An administrator cancels: the customer learns by whom, but reads no reason of somebody else.
        id = Text(await customer.RequestAsync(world, At("13:00")), "id");
        await RefusedAsync(HttpStatusCode.PreconditionFailed, "version_mismatch", "POST", $"{Admin}/{id}/cancel", world.Admin, new { reason = "Invented" }, "b1-7");
        await StaffAsync("POST", $"{Admin}/{id}/cancel", world.Admin, new { reason = "Invented internal note" }, "b1-1");
        booking = await customer.OkAsync("GET", $"{Mine}/{id}");
        Assert.Equal(("cancelled", "administrator", JsonValueKind.Null), (Text(booking, "status"), Text(booking, "cancelledBy"), booking.GetProperty("cancelReason").ValueKind));
        await RefusedAsync(HttpStatusCode.Conflict, "booking_step_not_possible", "POST", $"{Admin}/{id}/outcome", world.Admin, new { outcome = "completed" }, "b1-2");
        // Refused steps are recorded as well, and no record holds the text.
        Assert.Equal(["pooja_booking.cancel Denied version_mismatch", "pooja_booking.cancel Succeeded", "pooja_booking.finish Denied booking_step_not_possible"], await AuditAsync(id));
        Assert.Empty(await RowsAsync("SELECT 1 FROM `admin_audit_events` WHERE `TargetType` = 'pooja_booking' AND CAST(`Changes` AS CHAR) LIKE '%Invented%'"));

        // All filters together, and pages.
        Assert.Equal([id], Ids(await StaffAsync("GET", $"{Admin}?status=cancelled&postalCode={world.Code}&from={Uri.EscapeDataString(At("12:00"))}&until={Uri.EscapeDataString(At("14:00"))}&poojaId={world.Pooja}", world.Admin)));
        var page = await StaffAsync("GET", $"{Admin}?postalCode={world.Code}&page=2&pageSize=2", world.Admin);
        Assert.Equal((3, 1), (page.GetProperty("totalCount").GetInt32(), Ids(page).Length));
        Assert.Equal(3, (await StaffAsync("GET", $"{Admin}?panditId={world.Pandits[0].Id}&pageSize=50", world.Admin)).GetProperty("totalCount").GetInt32() + (await StaffAsync("GET", $"{Admin}?panditId={world.Pandits[1].Id}&pageSize=50", world.Admin)).GetProperty("totalCount").GetInt32()
            - (await RowsAsync($"SELECT 1 FROM `pooja_booking_assignments` `a` JOIN `pooja_bookings` `b` ON `b`.`Id` = `a`.`BookingId` WHERE `b`.`PostalCode` = '{world.Code}' GROUP BY `b`.`Id` HAVING COUNT(DISTINCT `a`.`PanditId`) = 2")).Count);
    }

    // ---------------------------------------------------------------- who reaches what

    [Fact]
    public void TheEndpoints_AreExactlyTheKnownOnes()
    {
        static IEnumerable<string> Found(IServiceProvider services) => services.GetServices<EndpointDataSource>().SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText!.Contains("pooja-bookings", StringComparison.Ordinal))
            .Select(endpoint => $"{endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single()} {endpoint.RoutePattern.RawText} {string.Join(',', endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(data => data.Policy + data.Roles))}");
        Assert.Equal(AdminEndpoints.Select(known => $"{known.Method} api/v1/admin/pooja-bookings{known.Route} {AdminAuthorization.AdminOnly}").Order(StringComparer.Ordinal), Found(hosts.Admin.Services).Order(StringComparer.Ordinal));
        using var host = Host();
        Assert.Equal(CustomerEndpoints.Select(known => $"{known.Split(' ')[0]} api/v1/pooja-bookings{(known.Contains(' ', StringComparison.Ordinal) ? known.Split(' ')[1] : "")} CustomerOnly").Order(StringComparer.Ordinal),
            Found(host.Services).Order(StringComparer.Ordinal));
    }

    /// <summary>With the current version and accepted values, so that nothing but the authorization can be the reason for the refusal.</summary>
    [Fact]
    public async Task NobodyReachesTheBookingsOfSomebodyElse()
    {
        var world = await WorldAsync();
        var stranger = (await WorldAsync()).Pandits[0];
        await using var host = Host();
        using var client = host.CreateClient();
        var (customer, other) = (await SignUpAsync(host, client), await SignUpAsync(host, client));
        var id = Text(await customer.RequestAsync(world, At("10:00")), "id");
        var own = world.Pandits[0];
        var (_, shopOwner) = await hosts.Staff.SignInAsync(RoleCodes.PoojaShop);
        var before = await RowsAsync("SELECT `Id`, `Version`, `State` FROM `pooja_bookings` ORDER BY `Id`");

        string?[] foreign = [null, world.Admin, own.Token];
        foreach (var (method, route, body) in PanditEndpoints)
        {
            Task<ApiReply> TryAsync(Someone pandit, string? token) => hosts.Staff.SendAsync(new HttpMethod(method), $"{Partner}/{pandit.Id}/bookings{route.Replace("{bookingId:guid}", id, StringComparison.Ordinal)}", token, body, "\"b1-1\"");
            // Another Pandit's account, an administrator, and a shop owner on the right Pandit.
            foreach (var token in new[] { stranger.Token, world.Admin, shopOwner }) ShopApiDriver.AssertProblem(await TryAsync(own, token), HttpStatusCode.NotFound, "booking_not_found");
            // The right booking, but through one's own profile.
            if (route.Length > 0) ShopApiDriver.AssertProblem(await TryAsync(stranger, stranger.Token), HttpStatusCode.NotFound, "booking_not_found");
            Assert.Equal(HttpStatusCode.Unauthorized, (await TryAsync(own, null)).Status);
        }
        foreach (var (method, route, body) in AdminEndpoints)
        {
            var url = Admin + route.Replace("{bookingId:guid}", id, StringComparison.Ordinal);
            foreach (var token in new[] { own.Token, shopOwner }) Assert.Equal(HttpStatusCode.Forbidden, (await hosts.Staff.SendAsync(new HttpMethod(method), url, token, body, "\"b1-1\"")).Status);
            Assert.Equal(HttpStatusCode.Unauthorized, (await hosts.Staff.SendAsync(new HttpMethod(method), url, null, body, "\"b1-1\"")).Status);
        }
        Assert.Empty(Ids(await other.OkAsync("GET", Mine)));
        foreach (var candidate in new[] { id, Guid.NewGuid().ToString() })
        {
            await other.RefusedAsync(HttpStatusCode.NotFound, "booking_not_found", "GET", $"{Mine}/{candidate}");
            await other.RefusedAsync(HttpStatusCode.NotFound, "booking_not_found", "POST", $"{Mine}/{candidate}/cancel", new { reason = "Invented" }, null, "b1-1");
            await other.RefusedAsync(HttpStatusCode.NotFound, "booking_not_found", "POST", $"{Mine}/{candidate}/moves", new { startsAt = At("12:00") }, TwoHosts.NewKey(), "b1-1");
        }
        // No token, and one of the other host.
        foreach (var token in foreign)
            foreach (var (method, url) in new[] { ("GET", Mine), ("POST", Mine), ("GET", $"{Mine}/{id}"), ("POST", $"{Mine}/{id}/cancel"), ("POST", $"{Mine}/{id}/moves") })
                Assert.Equal(HttpStatusCode.Unauthorized, (await TwoHosts.RequestAsync(client, new HttpMethod(method), url, token, method == "POST" ? new { } : null)).Status);
        Assert.Equal(before, await RowsAsync("SELECT `Id`, `Version`, `State` FROM `pooja_bookings` ORDER BY `Id`"));

        // Whoever loses the profile loses the bookings with the next request.
        await StaffAsync("POST", $"{Pandits}/{own.Id}/deactivate", world.Admin, new { reason = "quality_concern" }, Text((await StaffAsync("GET", $"{Pandits}/{own.Id}", world.Admin)).GetProperty("provider"), "version"));
        var member = (await StaffAsync("GET", $"{Pandits}/{own.Id}/members", world.Admin))[0];
        await StaffAsync("POST", $"{Pandits}/{own.Id}/members/{Text(member, "id")}/revoke", world.Admin, null, Text(member, "version"));
        await RefusedAsync(HttpStatusCode.NotFound, "booking_not_found", "POST", own.Url(id, "/accept"), own.Token, null, "b1-1");
        await RefusedAsync(HttpStatusCode.NotFound, "booking_not_found", "GET", own.Url(id), own.Token);
    }

    /// <summary>Mandatory test 25: the permission is separate, granted to nobody by itself, and every access is written down, also a refused one.</summary>
    [Fact]
    public async Task ContactData_NeedAPermissionOfTheirOwn_AndEveryAccessIsAudited()
    {
        var world = await WorldAsync();
        await using var host = Host();
        using var client = host.CreateClient();
        var id = Text(await (await SignUpAsync(host, client)).RequestAsync(world, At("10:00")), "id");
        var contact = $"{Admin}/{id}/contact";
        Assert.Empty(await RowsAsync("SELECT 1 FROM `user_roles` `u` JOIN `roles` `r` ON `r`.`Id` = `u`.`RoleId` WHERE `r`.`Code` = 'BOOKING_CONTACT'"));

        // An ordinary administrator, also with a token that claims the permission.
        var (reader, ordinary) = await hosts.Staff.SignInAsync(RoleCodes.Admin);
        var forged = (await hosts.Staff.MintAsync(reader, [RoleCodes.Admin, RoleCodes.BookingContact])).Token;
        foreach (var token in new[] { ordinary, forged })
        {
            var refused = await hosts.Staff.SendAsync(HttpMethod.Get, contact, token);
            ShopApiDriver.AssertProblem(refused, HttpStatusCode.Forbidden, "booking_contact_forbidden");
            AssertNothingPersonal(refused.Body);
        }
        Assert.Equal(RefusedTwice, await AuditAsync(id));

        // The permission without the role of an administrator opens nothing.
        var (only, _) = await hosts.Staff.SeedUserAsync(true, RoleCodes.BookingContact);
        Assert.Equal(HttpStatusCode.Forbidden, (await hosts.Staff.SendAsync(HttpMethod.Get, contact, (await hosts.Staff.MintAsync(only, [RoleCodes.Admin, RoleCodes.BookingContact])).Token)).Status);

        // Nobody grants it to oneself; another administrator can, and it works with the next request.
        async Task<string> RolesAsync() => Text(await StaffAsync("GET", $"/api/v1/admin/users/{reader}", world.Admin), "version");
        ShopApiDriver.AssertProblem(await hosts.Staff.SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{reader}/roles/BOOKING_CONTACT", ordinary, ifMatch: $"\"{await RolesAsync()}\""), HttpStatusCode.Forbidden, "self_grant_forbidden");
        await StaffAsync("PUT", $"/api/v1/admin/users/{reader}/roles/BOOKING_CONTACT", world.Admin, null, await RolesAsync());
        var read = await StaffAsync("GET", contact, ordinary);
        Assert.Equal(Personal, ContactFields.Select(field => Text(read, field)));
        Assert.Equal((3, "pooja_booking.contact.read Succeeded"), ((await AuditAsync(id)).Length, (await AuditAsync(id))[^1]));
        Assert.Equal([reader.ToString()], (await RowsAsync($"SELECT `ActorUserId` FROM `admin_audit_events` WHERE `TargetId` = '{id}' AND `Outcome` = 'Succeeded'")).Select(row => row[0]));

        // Without a stored record there is no data.
        await ExecuteAsync("CREATE TRIGGER `refuse_audit` BEFORE INSERT ON `admin_audit_events` FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'Invented failure'");
        try
        {
            var failed = await hosts.Staff.SendAsync(HttpMethod.Get, contact, ordinary);
            Assert.Equal(HttpStatusCode.InternalServerError, failed.Status);
            AssertNothingPersonal(failed.Body);
        }
        finally
        {
            await ExecuteAsync("DROP TRIGGER `refuse_audit`");
        }

        await StaffAsync("DELETE", $"/api/v1/admin/users/{reader}/roles/BOOKING_CONTACT", world.Admin, null, await RolesAsync());
        await RefusedAsync(HttpStatusCode.Forbidden, "booking_contact_forbidden", "GET", contact, ordinary);
        // No other answer for administrators holds them, whoever asks; and neither does any record.
        foreach (var url in new[] { $"{Admin}/{id}", Admin, $"{Admin}/{id}/replacements" }) AssertNothingPersonal(await StaffAsync("GET", url, ordinary));
        foreach (var word in Personal)
            foreach (var column in new[] { "`admin_audit_events` WHERE CONCAT_WS(' ', `TargetId`, `Reason`, CAST(`Changes` AS CHAR))", "`outbox_messages` WHERE CAST(`Payload` AS CHAR)" })
                Assert.Empty(await RowsAsync($"SELECT 1 FROM {column} LIKE '%{word}%'"));
    }

    /// <summary>No browser or proxy may keep a copy, neither of an answer nor of a refusal.</summary>
    [Fact]
    public async Task NoAnswerMayBeStored_OnAnySide()
    {
        var world = await WorldAsync();
        await using var host = Host();
        using var client = host.CreateClient();
        using var staff = hosts.Admin.CreateClient();
        var customer = await SignUpAsync(host, client);
        var (id, unknown) = (Text(await customer.RequestAsync(world, At("10:00")), "id"), Guid.NewGuid());
        var pandit = world.Pandits[0];
        var (_, reader) = await hosts.Staff.SignInAsync(RoleCodes.Admin, RoleCodes.BookingContact);
        foreach (var (caller, token, url, status) in new[]
        {
            (client, customer.Token, Mine, HttpStatusCode.OK), (client, customer.Token, $"{Mine}/{id}", HttpStatusCode.OK), (client, customer.Token, $"{Mine}/{unknown}", HttpStatusCode.NotFound),
            (staff, pandit.Token, pandit.List("open"), HttpStatusCode.OK), (staff, pandit.Token, pandit.Url(id), HttpStatusCode.OK), (staff, pandit.Token, pandit.Url(unknown.ToString()), HttpStatusCode.NotFound),
            (staff, reader, Admin, HttpStatusCode.OK), (staff, reader, $"{Admin}/{id}", HttpStatusCode.OK), (staff, reader, $"{Admin}/{id}/replacements", HttpStatusCode.OK), (staff, reader, $"{Admin}/{id}/contact", HttpStatusCode.OK),
            (staff, world.Admin, $"{Admin}/{id}/contact", HttpStatusCode.Forbidden)
        })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new("Bearer", token);
            using var answer = await caller.SendAsync(request);
            Assert.Equal((url, status, true), (url, answer.StatusCode, answer.Headers.CacheControl?.NoStore is true));
        }
    }

    // ---------------------------------------------------------------- switch, input, limits and logs

    /// <summary>Off unless somebody writes true. What exists already stays readable, and nobody is tied to it.</summary>
    [Fact]
    public async Task WithoutTheSwitch_NothingNewIsBooked_ButABookingCanBeReadAndCancelled()
    {
        var world = await WorldAsync();
        string id;
        string token;
        await using (var on = Host())
        {
            using var client = on.CreateClient();
            token = (await TwoHosts.NewCustomerAsync(on, client)).Token;
            id = Text(await new Customer(client, token).RequestAsync(world, At("10:00")), "id");
        }
        await StaffAsync("POST", world.Pandits[0].Url(id, "/accept"), world.Pandits[0].Token, null, "b1-1");
        var user = Guid.Parse((await RowsAsync($"SELECT `CustomerUserId` FROM `pooja_bookings` WHERE `Id` = '{id}'")).Single()[0]);
        foreach (var settings in new (string, string?)[][] { [("PoojaBooking:Enabled", null)], [("PoojaBooking:Enabled", "yes")], [("PoojaCatalogue:Enabled", "false")] })
        {
            await using var off = Host(null, settings);
            using var client = off.CreateClient();
            var stranger = await SignUpAsync(off, client);
            await stranger.RefusedAsync(HttpStatusCode.NotFound, "booking_not_offered", "POST", Mine, world.Request(At("14:00")), TwoHosts.NewKey());
            await stranger.RefusedAsync(HttpStatusCode.NotFound, "booking_not_offered", "POST", $"{Mine}/{id}/moves", new { startsAt = At("14:00") }, TwoHosts.NewKey(), "b1-2");
            // The booking is given to the new account, because each host signs its own tokens.
            await ExecuteAsync($"UPDATE `pooja_bookings` SET `CustomerUserId` = (SELECT `Id` FROM `users` ORDER BY `CreatedAt` DESC LIMIT 1) WHERE `Id` = '{id}'");
            Assert.Equal("confirmed", Text(await stranger.OkAsync("GET", $"{Mine}/{id}"), "status"));
            if (settings[0].Item1 == "PoojaCatalogue:Enabled") Assert.Equal("cancelled", Text(await stranger.OkAsync("POST", $"{Mine}/{id}/cancel", new { reason = "Invented" }, null, "b1-2"), "status"));
        }
        Assert.NotEqual(Guid.Empty, user);
    }

    [Fact]
    public async Task WrongInput_IsNamed_AndBooksNothing()
    {
        var world = await WorldAsync();
        await using var host = Host();
        using var client = host.CreateClient();
        var customer = await SignUpAsync(host, client);
        JsonElement Changed(string field, object? value, bool inContact = false)
        {
            var body = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(world.Request(At("10:00"))))!;
            if (inContact)
            {
                var contact = JsonSerializer.Deserialize<Dictionary<string, object?>>(((JsonElement)body["contact"]!).GetRawText())!;
                contact[field] = value;
                body["contact"] = contact;
            }
            else body[field] = value;
            return JsonSerializer.SerializeToElement(body);
        }

        foreach (var (field, value) in new (string, object?)[] { ("poojaId", null), ("revisionId", null), ("startsAt", null), ("startsAt", "tomorrow"), ("startsAt", At("10:00")[..19]), ("postalCode", "41100"), ("postalCode", null), ("city", " "), ("city", "Pu\nne"), ("contact", null), ("chargeIds", new[] { Guid.NewGuid() }) })
            await customer.RefusedAsync(HttpStatusCode.BadRequest, "booking_request_invalid", "POST", Mine, Changed(field, value), TwoHosts.NewKey(), field: field);
        foreach (var (field, value) in new (string, object?)[] { ("name", null), ("name", new string('x', 201)), ("phone", "9812345678"), ("addressLine1", ""), ("state", null), ("instructions", new string('x', 1001)) })
            await customer.RefusedAsync(HttpStatusCode.BadRequest, "booking_request_invalid", "POST", Mine, Changed(field, value, inContact: true), TwoHosts.NewKey(), field: $"contact.{field}");
        await customer.RefusedAsync(HttpStatusCode.BadRequest, "booking_request_invalid", "POST", Mine, null, TwoHosts.NewKey(), field: "poojaId");
        foreach (var key in new[] { null, "short", new string('k', 101) }) await customer.RefusedAsync(HttpStatusCode.BadRequest, "idempotency_key_invalid", "POST", Mine, world.Request(At("10:00")), key);
        await customer.RefusedAsync(HttpStatusCode.Conflict, "pooja_changed", "POST", Mine, world.Request(At("10:00"), Guid.NewGuid().ToString()), TwoHosts.NewKey());
        foreach (var start in new[] { At("10:10"), At("20:00"), At("10:00", 90), At("10:00", -20) }) await customer.RefusedAsync(HttpStatusCode.Conflict, "time_not_available", "POST", Mine, world.Request(start), TwoHosts.NewKey());
        foreach (var (query, field) in new[] { ("page=0", "page"), ("pageSize=0", "pageSize"), ("pageSize=51", "pageSize"), ("page=2147483647&pageSize=50", "page") }) await customer.RefusedAsync(HttpStatusCode.BadRequest, "booking_request_invalid", "GET", $"{Mine}?{query}", field: field);
        Assert.Empty(await RowsAsync($"SELECT 1 FROM `pooja_bookings` WHERE `PostalCode` = '{world.Code}'"));

        // More than half a minute of an hour's budget is used above, so the rest is asked by somebody else.
        customer = await SignUpAsync(host, client);
        var id = Text(await customer.RequestAsync(world, At("10:00")), "id");
        await customer.RefusedAsync(HttpStatusCode.PreconditionRequired, "if_match_required", "POST", $"{Mine}/{id}/cancel", new { reason = "Invented" });
        await customer.RefusedAsync(HttpStatusCode.PreconditionFailed, "version_mismatch", "POST", $"{Mine}/{id}/cancel", new { reason = "Invented" }, null, "b1-9");
        await customer.RefusedAsync(HttpStatusCode.BadRequest, "booking_request_invalid", "POST", $"{Mine}/{id}/moves", new { }, TwoHosts.NewKey(), "b1-1", "startsAt");
        var pandit = world.Pandits[0];
        await RefusedAsync(HttpStatusCode.PreconditionRequired, "if_match_required", "POST", pandit.Url(id, "/accept"), pandit.Token);
        foreach (var body in new object?[] { null, new { }, new { outcome = "1" }, new { outcome = "Completed" }, new { outcome = "completed", absent = "customer" }, new { outcome = "not_held" }, new { outcome = "not_held", absent = "2" } })
        {
            await RefusedAsync(HttpStatusCode.BadRequest, "booking_request_invalid", "POST", pandit.Url(id, "/outcome"), pandit.Token, body, "b1-1");
            await RefusedAsync(HttpStatusCode.BadRequest, "booking_request_invalid", "POST", $"{Admin}/{id}/outcome", world.Admin, body, "b1-1");
        }
        await RefusedAsync(HttpStatusCode.BadRequest, "booking_request_invalid", "GET", pandit.List("everything"), pandit.Token);
        foreach (var query in new[] { "status=1", "status=Confirmed", "attention=x", "from=2027-03-01", "from=2027-03-02T00:00:00Z&until=2027-03-01T00:00:00Z", "postalCode=x", "panditId=x", "page=x", "pageSize=0" })
            await RefusedAsync(HttpStatusCode.BadRequest, "booking_request_invalid", "GET", $"{Admin}?{query}", world.Admin);
        foreach (var body in new object?[] { null, new { panditId = pandit.Id }, new { panditId = "x" }, new { panditId = pandit.Id, replacementId = Guid.NewGuid(), reason = "Invented", agreedByPhone = true, agreedAt = "2027-01-01T10:00:00" } })
            await RefusedAsync(HttpStatusCode.BadRequest, "booking_request_invalid", "POST", $"{Admin}/{id}/exchange", world.Admin, body, "b1-1");
    }

    /// <summary>Asking and cancelling in a loop would take the time of Pandits away without end, although never more than three requests are waiting.</summary>
    [Fact]
    public async Task OneAccount_CannotAskWithoutEnd()
    {
        var world = await WorldAsync();
        await using var host = Host(null, ("PublicPoojas:BookingRequestsPerHour", "2"));
        using var client = host.CreateClient();
        var (customer, other) = (await SignUpAsync(host, client), await SignUpAsync(host, client));
        for (var round = 0; round < 2; round++) await customer.OkAsync("POST", $"{Mine}/{Text(await customer.RequestAsync(world, At("10:00")), "id")}/cancel", new { reason = "Invented" }, null, "b1-1");
        await customer.RefusedAsync(HttpStatusCode.TooManyRequests, "too_many_requests", "POST", Mine, world.Request(At("10:00")), TwoHosts.NewKey());
        Assert.Equal(2, Ids(await customer.OkAsync("GET", Mine)).Length);
        await other.RequestAsync(world, At("10:00"));
    }

    private sealed class Lines : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> All { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull { All.Enqueue($"{state}"); return null; }
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => All.Enqueue($"{logLevel} {formatter(state, exception)} {exception}");
        public void Dispose() { }
    }

    /// <summary>With every message that the hosts can write, down to the finest level.</summary>
    [Fact]
    public async Task NoLogHoldsContactDataOrReasons_WhateverTheAnswer()
    {
        var world = await WorldAsync();
        using var lines = new Lines();
        await using var host = Host(lines, ("Logging:LogLevel:Default", "Trace"), ("Logging:LogLevel:Microsoft.AspNetCore", "Trace"));
        await using var admin = hosts.Admin.WithWebHostBuilder(builder => builder.UseSetting("Logging:LogLevel:Default", "Trace").UseSetting("Logging:LogLevel:Microsoft.AspNetCore", "Trace").ConfigureLogging(logging => logging.AddProvider(lines)));
        using var client = host.CreateClient();
        using var staff = admin.CreateClient();
        var customer = await SignUpAsync(host, client);
        var id = Text(await customer.RequestAsync(world, At("10:00")), "id");
        _ = await customer.SendAsync("POST", Mine, world.Request(At("10:00")), TwoHosts.NewKey());
        _ = await customer.SendAsync("POST", Mine, world.Request("x"), TwoHosts.NewKey());
        var pandit = world.Pandits[0];
        var (reader, _) = await hosts.Staff.SeedUserAsync(true, RoleCodes.Admin, RoleCodes.BookingContact);
        // Each host signs with a key of its own.
        async Task<string> MintAsync(Guid user)
        {
            await using var scope = admin.Services.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IIdentityStore>();
            var session = new Session { UserId = user, ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) };
            await store.SaveSessionAsync(session, default);
            return scope.ServiceProvider.GetRequiredService<ITokenService>().CreateAccessToken((await store.GetUserAsync(user, default))!, session, []).Token;
        }
        var (token, own) = (await MintAsync(reader), await MintAsync(pandit.User));
        async Task StepAsync(HttpStatusCode status, HttpMethod method, string url, string caller, object? body = null, string? version = null)
        {
            var reply = await ShopApiDriver.SendAsync(staff, method, url, caller, body, version is null ? null : $"\"{version}\"");
            Assert.True(reply.Status == status, reply.ToString());
        }
        await StepAsync(HttpStatusCode.OK, HttpMethod.Post, pandit.Url(id, "/accept"), own, null, "b1-1");
        await StepAsync(HttpStatusCode.OK, HttpMethod.Post, pandit.Url(id, "/report-unavailable"), own, new { reason = "Ringthebrassbell" }, "b1-2");
        await StepAsync(HttpStatusCode.OK, HttpMethod.Get, $"{Admin}/{id}/contact", token);
        await StepAsync(HttpStatusCode.PreconditionFailed, HttpMethod.Post, $"{Admin}/{id}/cancel", token, new { reason = "Ringthebrassbell" }, "b1-1");
        await customer.OkAsync("POST", $"{Mine}/{id}/cancel", new { reason = "Ringthebrassbell" }, null, "b1-3");
        // Both hosts wrote something, and the finest level was really on.
        foreach (var path in new[] { Mine, Partner, Admin }) Assert.Contains(lines.All, line => line.Contains(path, StringComparison.Ordinal));
        Assert.Contains(lines.All, line => line.StartsWith("Trace", StringComparison.Ordinal));
        foreach (var word in Personal) Assert.DoesNotContain(lines.All, line => line.Contains(word, StringComparison.Ordinal));
    }
}
