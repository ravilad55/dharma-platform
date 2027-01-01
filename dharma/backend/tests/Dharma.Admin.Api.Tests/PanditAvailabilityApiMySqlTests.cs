using System.Globalization;
using System.Net;
using System.Text.Json;
using Dharma.Identity.Domain;
using Dharma.Pandit.Domain;

namespace Dharma.Admin.Api.Tests;

/// <summary>Area, Poojas and the check of free times over HTTP, with the real sign-in, policies, services and store.</summary>
public sealed class PanditAvailabilityApiMySqlTests(TwoHosts hosts) : IClassFixture<TwoHosts>
{
    private const string Admin = "/api/v1/admin/pandits";
    private const string Partner = "/api/v1/partner/pandits";
    private const string Poojas = "/api/v1/admin/poojas";
    private const string Categories = "/api/v1/admin/pooja-categories";
    private static readonly string[] Languages = ["Marathi"];
    private static readonly HttpStatusCode[] Closed = [HttpStatusCode.NotFound, HttpStatusCode.Forbidden];
    private static readonly string[] CheckFields = ["durationMinutes", "requiredPandits", "times", "missing"];
    private static readonly DateOnly Day = PanditTimeZone.Find("Asia/Kolkata").DateAt(DateTimeOffset.UtcNow).AddDays(10);

    private Task<ApiReply> SendAsync(string method, string url, string? token, object? body = null, string? ifMatch = null) => hosts.Staff.SendAsync(new HttpMethod(method), url, token, body, ifMatch);

    private async Task<JsonElement> OkAsync(string method, string url, string token, object? body = null, string? ifMatch = null)
    {
        var reply = await SendAsync(method, url, token, body, ifMatch);
        Assert.True(reply.Status is HttpStatusCode.OK or HttpStatusCode.Created, $"{method} {url}: {reply}");
        return reply.Body;
    }

    private async Task RefusedAsync(HttpStatusCode status, string code, string method, string url, string? token, object? body = null, string? ifMatch = null, string? field = null)
    {
        var reply = await SendAsync(method, url, token, body, ifMatch);
        ShopApiDriver.AssertProblem(reply, status, code);
        if (field is not null) Assert.Contains($"\"{field}\"", reply.Body.ToString(), StringComparison.Ordinal);
    }

    private static string Quote(JsonElement resource) => $"\"{resource.GetProperty("version").GetString()}\"";
    private static string[] Texts(JsonElement resource, string property) => [.. resource.GetProperty(property).EnumerateArray().Select(value => value.GetString()!)];
    private static object Codes(params string?[] postalCodes) => new { postalCodes };
    private static object Ids(params string?[] poojaIds) => new { poojaIds };

    private async Task<string> ApproverAsync() => (await hosts.Staff.SignInAsync(RoleCodes.Admin, RoleCodes.ContentApprover)).Token;

    private sealed record World(string Id, Guid User, string Token)
    {
        public string AdminUrl => $"{Admin}/{Id}/schedule";
        public string OwnUrl => $"{Partner}/{Id}/schedule";
        public string Check(string pooja, string code = "411001", string? date = null) => $"{AdminUrl}/check?poojaId={pooja}&postalCode={code}&date={date ?? ScheduleCodes.Date(Day)}";
    }

    /// <summary>A Pandit with a linked account, neither verified nor active.</summary>
    private async Task<World> LinkedAsync(string admin)
    {
        var id = (await OkAsync("POST", Admin, admin, new { legalName = "Asha Ramesh Joshi", displayName = "Asha Joshi", experienceYears = 12, city = "Pune", state = "Maharashtra", languages = Languages })).GetProperty("id").GetString()!;
        var (user, _) = await hosts.Staff.SeedUserAsync(true);
        await OkAsync("POST", $"{Admin}/{id}/members", admin, new { userId = user });
        // The token claims to be an administrator: the server must not believe it.
        return new World(id, user, (await hosts.Staff.MintAsync(user, [RoleCodes.Admin, RoleCodes.PoojaShop])).Token);
    }

    private async Task<(string Id, string Name)> PoojaAsync(string approver, bool publish)
    {
        var category = await OkAsync("POST", Categories, approver, new { name = PoojaSql.Unique("Category"), description = "For the home", displayOrder = 1 });
        await OkAsync("POST", $"{Categories}/{category.GetProperty("id").GetString()}/activate", approver, null, Quote(category));
        var name = PoojaSql.Unique("Pooja");
        var pooja = await OkAsync("POST", Poojas, approver, new
        {
            categoryId = category.GetProperty("id").GetString(), name, shortDescription = "For the family", description = "The whole description", durationMinutes = 90, requiredPandits = 1, languages = Languages,
            basePriceMinor = 210000, charges = Array.Empty<object>(), samagriArrangement = "customer", samagri = Array.Empty<object>(), displayOrder = 1
        });
        var id = pooja.GetProperty("id").GetString()!;
        if (publish)
            foreach (var step in new[] { "submit", "approve", "publish" }) await OkAsync("POST", $"{Poojas}/{id}/{step}", approver, step == "publish" ? new { revisionNumber = 1 } : null, Quote(await OkAsync("GET", $"{Poojas}/{id}", approver)));
        return (id, name);
    }

    private async Task<List<string[]>> RowsAsync(string sql)
    {
        await using var connection = await hosts.Database.OpenAsync();
        return await ShopMigrationKit.RowsAsync(connection, sql);
    }

    [Fact]
    public async Task AreaPoojasAndCheck_FromTheFirstEntryToFreeTimes()
    {
        var admin = await ApproverAsync();
        var world = await LinkedAsync(admin);
        var (published, publishedName) = await PoojaAsync(admin, publish: true);
        var (draft, draftName) = await PoojaAsync(admin, publish: false);

        // Before the verification, and before anything else was entered.
        var schedule = await OkAsync("PUT", world.AdminUrl + "/service-area", admin, Codes("411002", "411001"), "\"s1-1\"");
        Assert.Equal(["411001", "411002"], Texts(schedule, "serviceArea"));
        schedule = await OkAsync("PUT", world.AdminUrl + "/poojas", admin, Ids(published, draft), Quote(schedule));
        Assert.Equal(new[] { (draft, draftName, false), (published, publishedName, true) }.OrderBy(pooja => pooja.Item2, StringComparer.Ordinal),
            schedule.GetProperty("poojas").EnumerateArray().Select(pooja => (pooja.GetProperty("poojaId").GetString()!, pooja.GetProperty("name").GetString()!, pooja.GetProperty("isPublished").GetBoolean())).OrderBy(pooja => pooja.Item2, StringComparer.Ordinal));
        // The Pandit reads the same.
        Assert.Equal(schedule.ToString(), (await OkAsync("GET", world.OwnUrl, world.Token)).ToString());
        // The same once more, in another order, changes nothing.
        Assert.Equal("s1-3", (await OkAsync("PUT", world.AdminUrl + "/service-area", admin, Codes("411001", "411002"), Quote(schedule))).GetProperty("version").GetString());
        Assert.Equal("s1-3", (await OkAsync("PUT", world.AdminUrl + "/poojas", admin, Ids(draft, published), Quote(schedule))).GetProperty("version").GetString());

        var check = await OkAsync("GET", world.Check(published), admin);
        Assert.Equal(CheckFields, check.EnumerateObject().Select(property => property.Name));
        Assert.Equal(["provider_inactive", "not_verified", "no_working_time"], Texts(check, "missing"));
        Assert.Equal((90, 1, 0), (check.GetProperty("durationMinutes").GetInt32(), check.GetProperty("requiredPandits").GetInt32(), check.GetProperty("times").GetArrayLength()));
        check = await OkAsync("GET", world.Check(draft, "110001"), admin);
        Assert.Equal(["provider_inactive", "not_verified", "pooja_not_published", "pin_code_not_served"], Texts(check, "missing"));
        Assert.Equal(JsonValueKind.Null, check.GetProperty("durationMinutes").ValueKind);

        schedule = await OkAsync("PUT", world.OwnUrl + "/weekly-hours", world.Token, new { periods = new[] { new { day = ScheduleCodes.Of(Day.DayOfWeek), from = "22:00", until = "24:00" }, new { day = ScheduleCodes.Of(Day.AddDays(1).DayOfWeek), from = "00:00", until = "01:00" } } }, Quote(schedule));
        var pandit = await OkAsync("GET", $"{Admin}/{world.Id}", admin);
        var names = Enum.GetValues<VerificationCheck>().Select(value => new { check = PanditCodes.Of(value), passed = true }).ToArray();
        await OkAsync("POST", $"{Admin}/{world.Id}/verification/verify", admin, new { checks = names }, Quote(pandit));
        await OkAsync("POST", $"{Admin}/{world.Id}/activate", admin, null, Quote((await OkAsync("GET", $"{Admin}/{world.Id}", admin)).GetProperty("provider")));
        check = await OkAsync("GET", world.Check(published), admin);
        Assert.Empty(Texts(check, "missing"));
        string At(DateOnly day, string time) => $"{ScheduleCodes.Date(day)}T{time}:00+05:30";
        Assert.Equal([(At(Day, "22:00"), At(Day, "23:30")), (At(Day, "22:30"), At(Day.AddDays(1), "00:00")), (At(Day, "23:00"), At(Day.AddDays(1), "00:30")), (At(Day, "23:30"), At(Day.AddDays(1), "01:00"))],
            check.GetProperty("times").EnumerateArray().Select(time => (time.GetProperty("startsAt").GetString()!, time.GetProperty("endsAt").GetString()!)));
        foreach (var date in new[] { Day.AddDays(-10), Day.AddDays(-11), Day.AddDays(81), DateOnly.MinValue, DateOnly.MaxValue })
            Assert.Equal(["outside_booking_window"], Texts(await OkAsync("GET", world.Check(published, date: ScheduleCodes.Date(date)), admin), "missing"));
        // Asking changes nothing.
        Assert.Equal(schedule.ToString(), (await OkAsync("GET", world.AdminUrl, admin)).ToString());

        schedule = await OkAsync("PUT", world.AdminUrl + "/service-area", admin, Codes("411003", "411001"), Quote(schedule));
        schedule = await OkAsync("PUT", world.AdminUrl + "/poojas", admin, Ids(), Quote(schedule));
        Assert.Equal(["pooja_not_performed"], Texts(await OkAsync("GET", world.Check(published), admin), "missing"));
        var history = (await OkAsync("GET", world.AdminUrl + "/history", admin)).EnumerateArray().Select(change => $"{change.GetProperty("action").GetString()} {change.GetProperty("by").GetString()} {change.GetProperty("summary").GetString()}").ToArray();
        var both = string.Join(", ", new[] { draftName, publishedName }.Order(StringComparer.Ordinal));
        Assert.Equal([$"poojas_changed administrator 0 in total; removed {both}", "service_area_changed administrator 2 in total; added 411003; removed 411002"], history[..2]);
        Assert.Equal([$"poojas_changed administrator 2 in total; added {both}", "service_area_changed administrator 2 in total; added 411001, 411002"], history[^2..]);
        var audit = await RowsAsync($"SELECT `Action`, `Outcome`, CAST(`Changes` AS CHAR) FROM `admin_audit_events` WHERE `TargetId` = '{world.Id}' AND `Action` IN ('pandit.schedule.service_area_changed', 'pandit.schedule.poojas_changed') ORDER BY `OccurredAtUtc`, `Id`");
        Assert.Equal(4, audit.Count);
        Assert.All(audit, row => Assert.Equal("Succeeded", row[1]));
        Assert.Contains("411001, 411002", audit[0][2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task WrongInput_IsNamed_AndChangesNothing()
    {
        var admin = await ApproverAsync();
        var world = await LinkedAsync(admin);
        var (pooja, _) = await PoojaAsync(admin, publish: true);
        const string Tag = "\"s1-1\"";
        var (area, poojas) = (world.AdminUrl + "/service-area", world.AdminUrl + "/poojas");
        foreach (var body in new object?[] { null, new { }, new { postalCodes = (object?)null } }) await RefusedAsync(HttpStatusCode.BadRequest, "pandit_request_invalid", "PUT", area, admin, body, Tag, "postalCodes");
        foreach (var code in new[] { null, "41100", "041100", "41100x" }) await RefusedAsync(HttpStatusCode.BadRequest, "pin_code_invalid", "PUT", area, admin, Codes("411001", code), Tag);
        await RefusedAsync(HttpStatusCode.BadRequest, "pin_code_repeated", "PUT", area, admin, Codes("411001", "411001"), Tag);
        string[] Many(int count) => [.. Enumerable.Range(400000, count).Select(code => code.ToString(CultureInfo.InvariantCulture))];
        await RefusedAsync(HttpStatusCode.BadRequest, "service_area_too_large", "PUT", area, admin, Codes(Many(201)), Tag);
        foreach (var body in new object?[] { null, new { }, new { poojaIds = (object?)null } }) await RefusedAsync(HttpStatusCode.BadRequest, "pandit_request_invalid", "PUT", poojas, admin, body, Tag, "poojaIds");
        await RefusedAsync(HttpStatusCode.BadRequest, "pandit_request_invalid", "PUT", poojas, admin, Ids("x"), Tag);
        await RefusedAsync(HttpStatusCode.BadRequest, "schedule_poojas_invalid", "PUT", poojas, admin, Ids(pooja, pooja), Tag);
        await RefusedAsync(HttpStatusCode.BadRequest, "schedule_poojas_invalid", "PUT", poojas, admin, Ids([.. Enumerable.Range(0, 201).Select(_ => Guid.NewGuid().ToString())]), Tag);
        await RefusedAsync(HttpStatusCode.NotFound, "pooja_not_found", "PUT", poojas, admin, Ids(pooja, Guid.NewGuid().ToString()), Tag);
        Assert.Empty(await RowsAsync($"SELECT 1 FROM `pandit_schedules` WHERE `PanditId` = '{world.Id}'"));

        var root = world.AdminUrl + "/check";
        await RefusedAsync(HttpStatusCode.BadRequest, "pandit_request_invalid", "GET", $"{root}?postalCode=411001&date=2027-03-01", admin, field: "poojaId");
        await RefusedAsync(HttpStatusCode.BadRequest, "pandit_request_invalid", "GET", $"{root}?poojaId=x&postalCode=411001&date=2027-03-01", admin, field: "poojaId");
        await RefusedAsync(HttpStatusCode.BadRequest, "pandit_request_invalid", "GET", $"{root}?poojaId={pooja}&postalCode=411001", admin, field: "date");
        await RefusedAsync(HttpStatusCode.BadRequest, "pandit_request_invalid", "GET", world.Check(pooja, date: "2027-02-30"), admin, field: "date");
        await RefusedAsync(HttpStatusCode.BadRequest, "pin_code_invalid", "GET", $"{root}?poojaId={pooja}&date=2027-03-01", admin, field: "postalCode");
        await RefusedAsync(HttpStatusCode.NotFound, "pooja_not_found", "GET", world.Check(Guid.NewGuid().ToString()), admin);

        // The largest area fits, and the history names the beginning and the number of the rest.
        var schedule = await OkAsync("PUT", area, admin, Codes(Many(200)), Tag);
        Assert.Equal(200, Texts(schedule, "serviceArea").Length);
        var summary = (await OkAsync("GET", world.AdminUrl + "/history", admin))[0].GetProperty("summary").GetString()!;
        Assert.StartsWith("200 in total; added 400000, 400001, ", summary, StringComparison.Ordinal);
        Assert.EndsWith(" and 145 more", summary, StringComparison.Ordinal);
        Assert.Empty(Texts(await OkAsync("PUT", area, admin, Codes(), Quote(schedule)), "serviceArea"));
    }

    /// <summary>With the current version and accepted values, so that nothing but the authorization can be the reason for the refusal.</summary>
    [Fact]
    public async Task NobodyButAnAdministrator_ChangesAreaAndPoojas_OrAsksForTimes()
    {
        var admin = await ApproverAsync();
        var (world, other) = (await LinkedAsync(admin), await LinkedAsync(admin));
        var (pooja, _) = await PoojaAsync(admin, publish: true);
        var schedule = await OkAsync("PUT", world.AdminUrl + "/service-area", admin, Codes("411001"), "\"s1-1\"");
        var (_, shopOwner) = await hosts.Staff.SignInAsync(RoleCodes.PoojaShop);
        var customer = await hosts.NewCustomerAsync();
        var query = world.Check(pooja)[world.AdminUrl.Length..];
        foreach (var (method, path, body) in new[] { ("PUT", "/service-area", Codes("411002")), ("PUT", "/poojas", Ids(pooja)), ("GET", query, (object?)null) })
        {
            foreach (var (token, expected) in new[] { ((string?)null, HttpStatusCode.Unauthorized), (customer.Token, HttpStatusCode.Unauthorized), (shopOwner, HttpStatusCode.Forbidden), (world.Token, HttpStatusCode.Forbidden), (other.Token, HttpStatusCode.Forbidden) })
                Assert.Equal((path, expected), (path, (await SendAsync(method, world.AdminUrl + path, token, body, Quote(schedule))).Status));
            // There is nothing like it for Pandits, and nothing at all for customers.
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(method, world.OwnUrl + path, world.Token, body, Quote(schedule))).Status);
        }
        foreach (var url in new[] { $"/api/v1/poojas/{pooja}/availability/dates", $"/api/v1/poojas/{pooja}/availability/times", $"/api/v1/poojas/{pooja}/availability" })
            Assert.Contains((await TwoHosts.RequestAsync(hosts.Customers, HttpMethod.Get, url + "?postalCode=411001&date=2027-03-01", customer.Token)).Status, Closed);
        Assert.Equal(schedule.ToString(), (await OkAsync("GET", world.AdminUrl, admin)).ToString());
        await RefusedAsync(HttpStatusCode.NotFound, "pandit_not_found", "GET", $"{Admin}/{Guid.NewGuid()}/schedule{query}", admin);
        // A field that a Pandit is not asked for is not taken over silently either.
        await OkAsync("PUT", world.OwnUrl + "/weekly-hours", world.Token, new { periods = Array.Empty<object>(), postalCodes = Languages, poojaIds = Languages, travelBufferMinutes = 0 }, Quote(schedule));
        Assert.Equal(schedule.ToString(), (await OkAsync("GET", world.AdminUrl, admin)).ToString());
    }
}
