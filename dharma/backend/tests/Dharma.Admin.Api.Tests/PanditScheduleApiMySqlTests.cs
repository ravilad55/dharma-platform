using System.Net;
using System.Text.Json;
using Dharma.Admin.Api.Authorization;
using Dharma.Identity.Domain;
using Dharma.Pandit.Domain;

namespace Dharma.Admin.Api.Tests;

/// <summary>Schedules over HTTP: the real admin API on an isolated MySQL database, with the real sign-in, policies, services and store.</summary>
public sealed class PanditScheduleApiMySqlTests(TwoHosts hosts) : IClassFixture<TwoHosts>
{
    private const string Admin = "/api/v1/admin/pandits";
    private const string Partner = "/api/v1/partner/pandits";
    private static readonly string[] Languages = ["Marathi"];
    private static readonly DateOnly Today = PanditTimeZone.Find("Asia/Kolkata").DateAt(DateTimeOffset.UtcNow);

    /// <summary>Both sides, with a body that would be accepted. Only administrators have the last ones; the check has its own tests in <see cref="PanditAvailabilityApiMySqlTests"/>.</summary>
    private static readonly (string Method, string Route, object? Body, bool Both)[] Endpoints =
    [
        ("GET", "", null, true), ("PUT", "/weekly-hours", Week(("monday", "09:00", "12:00")), true), ("POST", "/entries", Off(20), true), ("POST", "/entries/{entryId:guid}/cancel", null, true),
        ("PUT", "/settings", new { timeZone = "Asia/Kolkata", travelBufferMinutes = 90 }, false), ("GET", "/history", null, false),
        ("PUT", "/service-area", new { postalCodes = new[] { "411001" } }, false), ("PUT", "/poojas", new { poojaIds = Array.Empty<Guid>() }, false)
    ];

    /// <summary>For the list of all endpoints about Pandits in <see cref="PanditProviderApiMySqlTests"/>.</summary>
    internal static IEnumerable<string> KnownEndpoints =>
        Endpoints.Select(known => $"{known.Method} api/v1/admin/pandits/{{panditId:guid}}/schedule{known.Route} {AdminAuthorization.AdminOnly}")
            .Concat(Endpoints.Where(known => known.Both).Select(known => $"{known.Method} api/v1/partner/pandits/{{panditId:guid}}/schedule{known.Route} {AdminAuthorization.PanditPartner}"))
            .Append($"GET api/v1/admin/pandits/{{panditId:guid}}/schedule/check {AdminAuthorization.AdminOnly}")
            .Append($"GET api/v1/admin/pandits/{{panditId:guid}}/schedule/history/{{scheduleVersion:long}} {AdminAuthorization.AdminOnly}");

    private static string Date(int days) => ScheduleCodes.Date(Today.AddDays(days));
    private static object Week(params (string Day, string From, string Until)[] periods) => new { periods = periods.Select(period => new { day = period.Day, from = period.From, until = period.Until }).ToArray() };
    private static object Off(int days, string kind = "day_off") => new { kind, firstDate = Date(days) };
    private static object Part(string kind, int days, string from, string until) => new { kind, firstDate = Date(days), from, until };

    private Task<ApiReply> SendAsync(string method, string url, string? token, object? body = null, string? ifMatch = null) => hosts.Staff.SendAsync(new HttpMethod(method), url, token, body, ifMatch);

    private async Task<JsonElement> OkAsync(string method, string url, string token, object? body = null, string? ifMatch = null)
    {
        var reply = await SendAsync(method, url, token, body, ifMatch);
        Assert.True(reply.Status is HttpStatusCode.OK or HttpStatusCode.Created, $"{method} {url}: {reply}");
        return reply.Body;
    }

    private async Task RefusedAsync(HttpStatusCode status, string code, string method, string url, string token, object? body = null, string? ifMatch = null) =>
        ShopApiDriver.AssertProblem(await SendAsync(method, url, token, body, ifMatch), status, code);

    private static string Quote(JsonElement resource) => $"\"{resource.GetProperty("version").GetString()}\"";
    private static string[] Periods(JsonElement schedule) => [.. schedule.GetProperty("periods").EnumerateArray().Select(period => $"{period.GetProperty("day").GetString()} {period.GetProperty("from").GetString()}-{period.GetProperty("until").GetString()}")];
    private static string[] Entries(JsonElement schedule) => [.. schedule.GetProperty("entries").EnumerateArray().Select(entry =>
        $"{entry.GetProperty("kind").GetString()} {entry.GetProperty("firstDate").GetString()} {entry.GetProperty("lastDate").GetString()} {entry.GetProperty("from").GetString()}-{entry.GetProperty("until").GetString()}")];
    private static string EntryId(JsonElement schedule, int index = 0) => schedule.GetProperty("entries")[index].GetProperty("id").GetString()!;

    private async Task<string> AdministratorAsync() => (await hosts.Staff.SignInAsync(RoleCodes.Admin)).Token;

    /// <summary>The token claims to be an administrator: the server must not believe it.</summary>
    private async Task<(Guid Id, string Token)> PersonAsync()
    {
        var (id, _) = await hosts.Staff.SeedUserAsync(true);
        return (id, (await hosts.Staff.MintAsync(id, [RoleCodes.Admin, RoleCodes.PoojaShop])).Token);
    }

    private sealed record World(string Id, string Membership, Guid User, string Token)
    {
        public string AdminUrl => $"{Admin}/{Id}/schedule";
        public string OwnUrl => $"{Partner}/{Id}/schedule";
    }

    /// <summary>A Pandit with a linked account, neither verified nor active.</summary>
    private async Task<World> LinkedAsync(string admin)
    {
        var id = (await OkAsync("POST", Admin, admin, new { legalName = "Asha Ramesh Joshi", displayName = "Asha Joshi", experienceYears = 12, city = "Pune", state = "Maharashtra", languages = Languages })).GetProperty("id").GetString()!;
        var (user, token) = await PersonAsync();
        return new World(id, (await OkAsync("POST", $"{Admin}/{id}/members", admin, new { userId = user })).GetProperty("id").GetString()!, user, token);
    }

    private async Task<List<string[]>> RowsAsync(string sql)
    {
        await using var connection = await hosts.Database.OpenAsync();
        return await ShopMigrationKit.RowsAsync(connection, sql);
    }

    [Fact]
    public async Task APandit_PreparesTheOwnSchedule_AlsoBeforeTheVerification_AndAnAdministratorHelps()
    {
        var admin = await AdministratorAsync();
        var world = await LinkedAsync(admin);
        var reply = await SendAsync("GET", world.OwnUrl, world.Token);
        Assert.Equal((HttpStatusCode.OK, "\"s1-1\""), (reply.Status, reply.ETag));
        Assert.Equal(["panditId", "timeZone", "travelBufferMinutes", "periods", "entries", "serviceArea", "poojas", "lastChange", "version"], reply.Body.EnumerateObject().Select(property => property.Name));
        Assert.Equal(("Asia/Kolkata", 60, 0, 0, JsonValueKind.Null), (reply.Body.GetProperty("timeZone").GetString(), reply.Body.GetProperty("travelBufferMinutes").GetInt32(), Periods(reply.Body).Length, Entries(reply.Body).Length, reply.Body.GetProperty("lastChange").ValueKind));

        var schedule = await OkAsync("PUT", world.OwnUrl + "/weekly-hours", world.Token, Week(("saturday", "20:00", "24:00"), ("monday", "15:00", "18:00"), ("monday", "09:00", "12:00"), ("sunday", "00:00", "02:00")), "\"s1-1\"");
        Assert.Equal(["monday 09:00-12:00", "monday 15:00-18:00", "saturday 20:00-24:00", "sunday 00:00-02:00"], Periods(schedule));
        Assert.Equal(("s1-2", "pandit"), (schedule.GetProperty("version").GetString(), schedule.GetProperty("lastChange").GetProperty("by").GetString()));
        schedule = await OkAsync("POST", world.OwnUrl + "/entries", world.Token, new { kind = "holiday", firstDate = Date(5), lastDate = Date(7) }, Quote(schedule));
        schedule = await OkAsync("POST", world.OwnUrl + "/entries", world.Token, Part("special_hours", 2, "09:00", "24:00"), Quote(schedule));
        schedule = await OkAsync("POST", world.OwnUrl + "/entries", world.Token, Part("unavailable", 2, "13:00", "14:00"), Quote(schedule));
        schedule = await OkAsync("POST", world.OwnUrl + "/entries", world.Token, Off(0), Quote(schedule));
        Assert.Equal([$"day_off {Date(0)} {Date(0)} -", $"special_hours {Date(2)} {Date(2)} 09:00-24:00", $"unavailable {Date(2)} {Date(2)} 13:00-14:00", $"holiday {Date(5)} {Date(7)} -"], Entries(schedule));

        // The administrator sees the same, and changes on behalf of the Pandit.
        Assert.Equal(schedule.ToString(), (await OkAsync("GET", world.AdminUrl, admin)).ToString());
        schedule = await OkAsync("PUT", world.AdminUrl + "/settings", admin, new { timeZone = "Asia/Kolkata", travelBufferMinutes = 90 }, Quote(schedule));
        schedule = await OkAsync("POST", $"{world.AdminUrl}/entries/{EntryId(schedule)}/cancel", admin, null, Quote(schedule));
        Assert.Equal((90, 3, "administrator"), (schedule.GetProperty("travelBufferMinutes").GetInt32(), Entries(schedule).Length, schedule.GetProperty("lastChange").GetProperty("by").GetString()));
        // The hours, some of which keep their start.
        schedule = await OkAsync("PUT", world.AdminUrl + "/weekly-hours", admin, Week(("monday", "09:00", "13:00"), ("tuesday", "09:00", "12:00")), Quote(schedule));
        Assert.Equal(["monday 09:00-13:00", "tuesday 09:00-12:00"], Periods(await OkAsync("GET", world.OwnUrl, world.Token)));

        // Neither an administrator's account nor anything internal reaches the Pandit.
        var seen = (await OkAsync("GET", world.OwnUrl, world.Token)).ToString();
        Assert.DoesNotContain("userId", seen, StringComparison.OrdinalIgnoreCase);

        var history = (await OkAsync("GET", world.AdminUrl + "/history", admin)).EnumerateArray().ToArray();
        Assert.Equal([9, 8, 7, 6, 5, 4, 3, 2], history.Select(change => change.GetProperty("scheduleVersion").GetInt32()));
        Assert.Equal(["hours_changed administrator", "entry_cancelled administrator", "settings_changed administrator", "entry_added pandit", "entry_added pandit", "entry_added pandit", "entry_added pandit", "hours_changed pandit"],
            history.Select(change => $"{change.GetProperty("action").GetString()} {change.GetProperty("by").GetString()}"));
        Assert.Equal("mon 09:00-12:00 15:00-18:00; sat 20:00-24:00; sun 00:00-02:00", history[^1].GetProperty("summary").GetString());
        Assert.Equal((world.User, $"holiday {Date(5)} to {Date(7)}"), (history[^2].GetProperty("byUserId").GetGuid(), history[^2].GetProperty("summary").GetString()));

        var audit = await RowsAsync($"SELECT `Action`, `Outcome`, `ActorUserId`, CAST(`Changes` AS CHAR) FROM `admin_audit_events` WHERE `TargetId` = '{world.Id}' AND `Action` LIKE 'pandit.schedule.%' ORDER BY `OccurredAtUtc`, `Id`");
        Assert.Equal(["pandit.schedule.hours_changed", "pandit.schedule.entry_added", "pandit.schedule.entry_added", "pandit.schedule.entry_added", "pandit.schedule.entry_added", "pandit.schedule.settings_changed", "pandit.schedule.entry_cancelled", "pandit.schedule.hours_changed"], audit.Select(row => row[0]));
        Assert.All(audit, row => Assert.Equal("Succeeded", row[1]));
        Assert.All(audit.Take(5), row => Assert.Equal(world.User.ToString(), row[2]));
        Assert.Contains("mon 09:00-12:00", audit[0][3], StringComparison.Ordinal);
        Assert.Contains("administrator", audit[5][3], StringComparison.Ordinal);
    }

    [Fact]
    public async Task SendingTheSameAgain_ChangesNothing()
    {
        var admin = await AdministratorAsync();
        var world = await LinkedAsync(admin);
        // Also before anything is stored.
        Assert.Equal("s1-1", (await OkAsync("PUT", world.OwnUrl + "/weekly-hours", world.Token, Week(), "\"s1-1\"")).GetProperty("version").GetString());
        Assert.Equal("s1-1", (await OkAsync("PUT", world.AdminUrl + "/settings", admin, new { timeZone = "Asia/Kolkata", travelBufferMinutes = 60 }, "\"s1-1\"")).GetProperty("version").GetString());
        Assert.Empty(await RowsAsync($"SELECT 1 FROM `pandit_schedules` WHERE `PanditId` = '{world.Id}'"));
        var schedule = await OkAsync("PUT", world.OwnUrl + "/weekly-hours", world.Token, Week(("monday", "09:00", "12:00"), ("friday", "09:00", "12:00")), "\"s1-1\"");
        Assert.Equal(schedule.ToString(), (await OkAsync("PUT", world.OwnUrl + "/weekly-hours", world.Token, Week(("friday", "09:00", "12:00"), ("monday", "09:00", "12:00")), Quote(schedule))).ToString());
        Assert.Single(await RowsAsync($"SELECT 1 FROM `pandit_schedule_events` WHERE `PanditId` = '{world.Id}'"));
    }

    [Fact]
    public async Task EveryChange_NeedsTheCurrentVersionOfTheSchedule()
    {
        var admin = await AdministratorAsync();
        var world = await LinkedAsync(admin);
        var entry = EntryId(await OkAsync("POST", world.OwnUrl + "/entries", world.Token, Off(3), "\"s1-1\""));
        foreach (var (method, route, body, both) in Endpoints.Where(endpoint => endpoint.Method != "GET"))
            foreach (var (root, token) in both ? new[] { (world.AdminUrl, admin), (world.OwnUrl, world.Token) } : [(world.AdminUrl, admin)])
            {
                var url = root + route.Replace("{entryId:guid}", entry, StringComparison.Ordinal);
                await RefusedAsync(HttpStatusCode.PreconditionRequired, "precondition_required", method, url, token, body);
                foreach (var wrong in new[] { "\"x\"", "*", "\"d1-2\"", "\"s1-0\"" }) await RefusedAsync(HttpStatusCode.BadRequest, "if_match_invalid", method, url, token, body, wrong);
                await RefusedAsync(HttpStatusCode.PreconditionFailed, "version_mismatch", method, url, token, body, "\"s1-1\"");
            }
        Assert.Equal("s1-2", (await OkAsync("GET", world.OwnUrl, world.Token)).GetProperty("version").GetString());
    }

    /// <summary>A real schedule with the current version, so that nothing but the authorization can be the reason for the refusal.</summary>
    [Fact]
    public async Task NobodyElse_ReadsOrChangesASchedule()
    {
        var admin = await AdministratorAsync();
        var (world, other) = (await LinkedAsync(admin), await LinkedAsync(admin));
        var schedule = await OkAsync("POST", world.OwnUrl + "/entries", world.Token, Off(3), "\"s1-1\"");
        var (_, shopOwner) = await hosts.Staff.SignInAsync(RoleCodes.PoojaShop);
        var customer = await hosts.NewCustomerAsync();
        foreach (var (method, route, body, both) in Endpoints)
        {
            var path = route.Replace("{entryId:guid}", EntryId(schedule), StringComparison.Ordinal);
            // The Pandit itself is no administrator either.
            foreach (var (token, expected) in new[] { ((string?)null, HttpStatusCode.Unauthorized), (customer.Token, HttpStatusCode.Unauthorized), (shopOwner, HttpStatusCode.Forbidden), (world.Token, HttpStatusCode.Forbidden), (other.Token, HttpStatusCode.Forbidden) })
                Assert.Equal((path, expected), (path, (await SendAsync(method, world.AdminUrl + path, token, body, Quote(schedule))).Status));
            if (!both)
            {
                // There is no such endpoint, and what does not exist is forbidden like everything that is not allowed explicitly.
                Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(method, world.OwnUrl + path, world.Token, body, Quote(schedule))).Status);
                continue;
            }
            foreach (var token in new[] { null, customer.Token }) Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(method, world.OwnUrl + path, token, body, Quote(schedule))).Status);
            // Another Pandit, an account without a membership and an administrator get the answer for an unknown Pandit.
            var unknown = await SendAsync(method, $"{Partner}/{Guid.NewGuid()}/schedule{path}", other.Token, body, Quote(schedule));
            foreach (var token in new[] { other.Token, admin, (await PersonAsync()).Token })
            {
                var reply = await SendAsync(method, world.OwnUrl + path, token, body, Quote(schedule));
                ShopApiDriver.AssertProblem(reply, HttpStatusCode.NotFound, "pandit_not_found");
                Assert.Equal((unknown.Code, unknown.Text("title"), unknown.Text("detail")), (reply.Code, reply.Text("title"), reply.Text("detail")));
            }
        }
        Assert.Equal(schedule.ToString(), (await OkAsync("GET", world.AdminUrl, admin)).ToString());

        // An exception of somebody else cannot be cancelled with the own schedule.
        await OkAsync("POST", other.OwnUrl + "/entries", other.Token, Off(3), "\"s1-1\"");
        await RefusedAsync(HttpStatusCode.NotFound, "schedule_entry_not_found", "POST", $"{other.OwnUrl}/entries/{EntryId(schedule)}/cancel", other.Token, null, "\"s1-2\"");

        // Taking the account away has effect with the next request; the schedule stays for the administrator.
        var member = (await OkAsync("GET", $"{Admin}/{world.Id}/members", admin)).EnumerateArray().Single(row => row.GetProperty("id").GetString() == world.Membership);
        await OkAsync("POST", $"{Admin}/{world.Id}/members/{world.Membership}/revoke", admin, null, Quote(member));
        await RefusedAsync(HttpStatusCode.NotFound, "pandit_not_found", "GET", world.OwnUrl, world.Token);
        await RefusedAsync(HttpStatusCode.NotFound, "pandit_not_found", "POST", world.OwnUrl + "/entries", world.Token, Off(4), Quote(schedule));
        Assert.Equal(schedule.ToString(), (await OkAsync("GET", world.AdminUrl, admin)).ToString());
        await hosts.Staff.SetAccountActiveAsync(other.User, false);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync("GET", other.OwnUrl, other.Token)).Status);
    }

    [Fact]
    public async Task AnUnknownPandit_AndOneOfTheOldCatalogue_HaveNoSchedule()
    {
        var admin = await AdministratorAsync();
        var old = Guid.NewGuid();
        await using (var connection = await hosts.Database.OpenAsync())
        await using (var command = new MySqlConnector.MySqlCommand(PanditProviderSchemaMySqlTests.OldPandit(old), connection)) await command.ExecuteNonQueryAsync();
        foreach (var id in new[] { old, Guid.NewGuid() })
            foreach (var (method, route, body, _) in Endpoints)
                await RefusedAsync(HttpStatusCode.NotFound, "pandit_not_found", method, $"{Admin}/{id}/schedule{route.Replace("{entryId:guid}", Guid.NewGuid().ToString(), StringComparison.Ordinal)}", admin, body, "\"s1-1\"");
    }

    [Fact]
    public async Task WrongInput_IsNamed_AndChangesNothing()
    {
        var admin = await AdministratorAsync();
        var world = await LinkedAsync(admin);
        const string Tag = "\"s1-1\"";
        async Task WrongAsync(string code, string? field, string method, string url, string token, object? body)
        {
            var reply = await SendAsync(method, url, token, body, Tag);
            ShopApiDriver.AssertProblem(reply, HttpStatusCode.BadRequest, code);
            if (field is not null) Assert.Contains(field, reply.Body.ToString(), StringComparison.Ordinal);
        }
        var (hours, entries, settings) = (world.OwnUrl + "/weekly-hours", world.OwnUrl + "/entries", world.AdminUrl + "/settings");
        foreach (var (field, body) in new (string, object?)[]
                 {
                     ("periods", null), ("periods", new { }), ("periods[0]", new { periods = new object?[] { null } }), ("periods[0].day", Week(("Monday", "09:00", "12:00"))), ("periods[1].from", Week(("monday", "09:00", "12:00"), ("monday", "9:00", "12:00"))),
                     ("periods[0].until", Week(("monday", "09:00", "24:15"))), ("periods", Week([.. Enumerable.Repeat(("monday", "09:00", "12:00"), 43)]))
                 }) await WrongAsync("pandit_request_invalid", field, "PUT", hours, world.Token, body);
        await WrongAsync("schedule_hours_invalid", null, "PUT", hours, world.Token, Week(("monday", "20:00", "02:00")));
        await WrongAsync("schedule_hours_invalid", null, "PUT", hours, world.Token, Week(("monday", "09:10", "12:00")));
        await WrongAsync("schedule_hours_overlap", null, "PUT", hours, world.Token, Week(("monday", "09:00", "12:00"), ("monday", "11:45", "13:00")));
        foreach (var (field, body) in new (string, object?)[]
                 {
                     ("kind", null), ("kind", new { firstDate = Date(1) }), ("kind", Off(1, "festival")), ("firstDate", new { kind = "day_off" }), ("firstDate", new { kind = "day_off", firstDate = "31-12-2027" }),
                     ("lastDate", new { kind = "day_off", firstDate = Date(1), lastDate = "x" }), ("from", Part("unavailable", 1, "x", "10:00")), ("until", Part("unavailable", 1, "09:00", ""))
                 }) await WrongAsync("pandit_request_invalid", field, "POST", entries, world.Token, body);
        foreach (var body in new[] { Off(-1), Off(401), Off(1, "unavailable"), Part("day_off", 1, "09:00", "10:00"), new { kind = "day_off", firstDate = Date(2), lastDate = Date(1) } })
            await WrongAsync("schedule_entry_invalid", null, "POST", entries, world.Token, body);
        await WrongAsync("pandit_request_invalid", "timeZone", "PUT", settings, admin, new { travelBufferMinutes = 60 });
        foreach (var minutes in new int?[] { null, -15, 50, 255 }) await WrongAsync("pandit_request_invalid", "travelBufferMinutes", "PUT", settings, admin, new { timeZone = "Asia/Kolkata", travelBufferMinutes = minutes });
        await WrongAsync("time_zone_unknown", null, "PUT", settings, admin, new { timeZone = "India Standard Time", travelBufferMinutes = 60 });
        Assert.Empty(await RowsAsync($"SELECT 1 FROM `pandit_schedules` WHERE `PanditId` = '{world.Id}'"));
    }

    /// <summary>The largest week that is allowed. The history keeps it whole.</summary>
    [Fact]
    public async Task TheLargestWeek_IsStoredCompletely_AndCancelledExceptionsDoNotReturn()
    {
        var admin = await AdministratorAsync();
        var world = await LinkedAsync(admin);
        string[] days = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];
        var schedule = await OkAsync("PUT", world.OwnUrl + "/weekly-hours", world.Token, Week([.. days.SelectMany(day => Enumerable.Range(0, 6).Select(index => (day, $"{index * 2 + 8:00}:00", $"{index * 2 + 9:00}:00")))]), "\"s1-1\"");
        Assert.Equal(42, Periods(schedule).Length);
        Assert.EndsWith("sun 08:00-09:00 10:00-11:00 12:00-13:00 14:00-15:00 16:00-17:00 18:00-19:00", (await OkAsync("GET", world.AdminUrl + "/history", admin))[0].GetProperty("summary").GetString(), StringComparison.Ordinal);
        schedule = await OkAsync("POST", world.OwnUrl + "/entries", world.Token, Off(1), Quote(schedule));
        var url = $"{world.OwnUrl}/entries/{EntryId(schedule)}/cancel";
        schedule = await OkAsync("POST", url, world.Token, null, Quote(schedule));
        Assert.Empty(Entries(schedule));
        await RefusedAsync(HttpStatusCode.NotFound, "schedule_entry_not_found", "POST", url, world.Token, null, Quote(schedule));
        Assert.Equal([["1", world.User.ToString()]], await RowsAsync($"SELECT `CancelledAtUtc` IS NOT NULL, `CancelledByUserId` FROM `pandit_calendar_entries` WHERE `PanditId` = '{world.Id}'"));
    }
}
