extern alias CustomerApi;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Dharma.Identity.Domain;
using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit.Abstractions;
using CustomerHost = Dharma.Admin.Api.Tests.TwoHosts.CustomerHost;

namespace Dharma.Admin.Api.Tests;

/// <summary>The published Poojas and their free times for everybody (phase 4D), over HTTP on real MySQL and Redis: what they say, what they never say, the switch and the limits.</summary>
public sealed class PublicPoojaApiMySqlTests(TwoHosts hosts, ITestOutputHelper output) : IClassFixture<TwoHosts>
{
    private const string Pandits = "/api/v1/admin/pandits";
    private const string Poojas = "/api/v1/admin/poojas";
    private const string Public = "/api/v1/poojas";
    private static readonly string[] Languages = ["Marathi"];
    private static readonly string[] TimeFields = ["startsAt", "endsAt"];
    private static readonly DateOnly Day = PanditAvailability.Place.DateAt(DateTimeOffset.UtcNow).AddDays(10);
    private static int nextCode = 600000;

    private static string NewCode() => Interlocked.Increment(ref nextCode).ToString(CultureInfo.InvariantCulture);
    /// <summary>One that no other test uses, also not in an earlier run: budgets live for up to an hour.</summary>
    private static string NewAddress() => new IPAddress([10, .. Guid.NewGuid().ToByteArray().Take(3)]).ToString();
    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string TimesUrl(string pooja, string code, DateOnly? date = null) => $"{Public}/{pooja}/availability/times?postalCode={code}&date={Date(date ?? Day)}";
    private static string DatesUrl(string pooja, string code, DateOnly from, DateOnly to) => $"{Public}/{pooja}/availability/dates?postalCode={code}&from={Date(from)}&to={Date(to)}";

    // ---------------------------------------------------------------- hosts and requests

    private CustomerHost Host(params (string Key, string? Value)[] settings)
    {
        var all = new Dictionary<string, string?> { ["PanditAvailability:Enabled"] = "true" };
        foreach (var (key, value) in settings) all[key] = value;
        return hosts.OtherCustomerHost(all);
    }

    private sealed record Answer(HttpStatusCode Status, string Text, TimeSpan? RetryAfter, string? CacheControl)
    {
        public JsonElement Body => JsonDocument.Parse(Text).RootElement;
        public string[] Starts => [.. Body.GetProperty("times").EnumerateArray().Select(time => time.GetProperty("startsAt").GetString()!)];
        public string[] Dates => [.. Body.GetProperty("dates").EnumerateArray().Select(date => date.GetString()!)];
        public string? Code => Body.GetProperty("code").GetString();
        public override string ToString() => $"{(int)Status} {Text}";
    }

    private static async Task<Answer> GetAsync(HttpClient client, string url, string? address = null, string? token = null, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (address is not null) request.Headers.Add(CustomerHost.AddressHeader, address);
        if (token is not null) request.Headers.Authorization = new("Bearer", token);
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        using var response = await client.SendAsync(request);
        return new Answer(response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers.RetryAfter?.Delta, response.Headers.CacheControl?.ToString());
    }

    private static async Task<Answer> OkAsync(HttpClient client, string url, string? address = null, string? token = null)
    {
        var answer = await GetAsync(client, url, address, token);
        Assert.True(answer.Status == HttpStatusCode.OK, $"{url}: {answer}");
        return answer;
    }

    // ---------------------------------------------------------------- what administrators enter

    private async Task<JsonElement> SendAsync(string method, string url, string token, object? body = null, string? version = null)
    {
        var reply = await hosts.Staff.SendAsync(new HttpMethod(method), url, token, body, version is null ? null : $"\"{version}\"");
        Assert.True(reply.Status is HttpStatusCode.OK or HttpStatusCode.Created, $"{method} {url}: {reply}");
        return reply.Body;
    }

    private static string Text(JsonElement item, string property) => item.GetProperty(property).GetString()!;
    private async Task<string> ApproverAsync() => (await hosts.Staff.SignInAsync(RoleCodes.Admin, RoleCodes.ContentApprover)).Token;

    private async Task<string> PoojaAsync(string admin, int pandits = 1, int minutes = 120, bool publish = true)
    {
        var category = await SendAsync("POST", "/api/v1/admin/pooja-categories", admin, new { name = PoojaSql.Unique("Category"), description = "For the home", displayOrder = 1 });
        await SendAsync("POST", $"/api/v1/admin/pooja-categories/{Text(category, "id")}/activate", admin, null, Text(category, "version"));
        var id = Text(await SendAsync("POST", Poojas, admin, new
        {
            categoryId = Text(category, "id"), name = PoojaSql.Unique("Pooja"), shortDescription = "For the family", description = "The whole description", durationMinutes = minutes, requiredPandits = pandits, languages = Languages,
            basePriceMinor = 210000, charges = Array.Empty<object>(), samagriArrangement = "customer", samagri = Array.Empty<object>(), displayOrder = 1
        }), "id");
        if (publish) foreach (var step in new[] { "submit", "approve", "publish" }) await StepAsync(admin, id, step, step == "publish" ? new { revisionNumber = 1 } : null);
        return id;
    }

    private async Task StepAsync(string admin, string pooja, string step, object? body = null) =>
        await SendAsync("POST", $"{Poojas}/{pooja}/{step}", admin, body, Text(await SendAsync("GET", $"{Poojas}/{pooja}", admin), "version"));

    private sealed record Someone(string Id, Guid User, string Token);

    /// <summary>Works every day at these hours. Verified and active unless told otherwise.</summary>
    private async Task<Someone> PanditAsync(string admin, string code, string[] poojas, string from = "09:00", string until = "18:00", bool verified = true)
    {
        var created = await SendAsync("POST", Pandits, admin, new { legalName = "Secretname Ramesh Joshi", displayName = "Secretname Joshi", experienceYears = 12, city = "Pune", state = "Maharashtra", languages = Languages });
        var id = Text(created, "id");
        var (user, _) = await hosts.Staff.SeedUserAsync(true);
        await SendAsync("POST", $"{Pandits}/{id}/members", admin, new { userId = user });
        var schedule = await SendAsync("PUT", $"{Pandits}/{id}/schedule/service-area", admin, new { postalCodes = new[] { code } }, "s1-1");
        schedule = await SendAsync("PUT", $"{Pandits}/{id}/schedule/poojas", admin, new { poojaIds = poojas }, Text(schedule, "version"));
        await SendAsync("PUT", $"{Pandits}/{id}/schedule/weekly-hours", admin, new { periods = Enum.GetValues<DayOfWeek>().Select(day => new { day = ScheduleCodes.Of(day), from, until }) }, Text(schedule, "version"));
        if (verified) await VerifyAsync(admin, id);
        return new Someone(id, user, (await hosts.Staff.MintAsync(user, [])).Token);
    }

    private async Task VerifyAsync(string admin, string id)
    {
        await SendAsync("POST", $"{Pandits}/{id}/verification/verify", admin, new { checks = Enum.GetValues<VerificationCheck>().Select(check => new { check = PanditCodes.Of(check), passed = true }) }, Text(await SendAsync("GET", $"{Pandits}/{id}", admin), "version"));
        await SendAsync("POST", $"{Pandits}/{id}/activate", admin, null, Text((await SendAsync("GET", $"{Pandits}/{id}", admin)).GetProperty("provider"), "version"));
    }

    private static string[] Starts(string from, string until, DateOnly? day = null)
    {
        var (start, end) = (TimeOnly.Parse(from, CultureInfo.InvariantCulture), TimeOnly.Parse(until, CultureInfo.InvariantCulture));
        return [.. Enumerable.Range(0, (int)(end - start).TotalMinutes / 30 + 1).Select(step => $"{Date(day ?? Day)}T{start.AddMinutes(30 * step):HH:mm}:00+05:30")];
    }

    // ---------------------------------------------------------------- what everybody reads

    [Fact]
    public async Task Times_NeedEnoughReadyPanditsAtOnce_AndNameNobody()
    {
        var admin = await ApproverAsync();
        var (pooja, code) = (await PoojaAsync(admin, pandits: 2), NewCode());
        await using var host = Host();
        using var client = host.CreateClient();
        var address = NewAddress();
        async Task<string[]> TimesAsync() => (await OkAsync(client, TimesUrl(pooja, code), address)).Starts;

        // Nobody, and one of two, look the same.
        var nobody = await OkAsync(client, TimesUrl(pooja, code), address);
        var first = await PanditAsync(admin, code, [pooja], "09:00", "14:00");
        var one = await OkAsync(client, TimesUrl(pooja, code), address);
        Assert.Equal(nobody.Text, one.Text);
        Assert.Empty(one.Starts);
        // The second one counts from the moment of the verification, and only for the time that both have.
        var second = await PanditAsync(admin, code, [pooja], "11:00", "18:00", verified: false);
        Assert.Empty(await TimesAsync());
        await VerifyAsync(admin, second.Id);
        Assert.Equal(Starts("11:00", "12:00"), await TimesAsync());
        // Somewhere else, or for another Pooja, these two do not count.
        Assert.Empty((await OkAsync(client, TimesUrl(pooja, NewCode()), address)).Starts);
        Assert.Empty((await OkAsync(client, TimesUrl(await PoojaAsync(admin), code), address)).Starts);

        var times = await OkAsync(client, TimesUrl(pooja, code), address);
        var dates = await OkAsync(client, DatesUrl(pooja, code, Day, Day.AddDays(30)), address);
        Assert.Equal(["revisionId", "timeZone", "times"], times.Body.EnumerateObject().Select(field => field.Name));
        Assert.Equal(["revisionId", "timeZone", "dates"], dates.Body.EnumerateObject().Select(field => field.Name));
        Assert.All(times.Body.GetProperty("times").EnumerateArray(), time => Assert.Equal(TimeFields, time.EnumerateObject().Select(field => field.Name)));
        Assert.Equal(($"{Date(Day)}T13:00:00+05:30", "Asia/Kolkata"), (times.Body.GetProperty("times")[0].GetProperty("endsAt").GetString(), times.Body.GetProperty("timeZone").GetString()));
        Assert.Equal(Enumerable.Range(0, 31).Select(days => Date(Day.AddDays(days))), dates.Dates);
        var revision = (await OkAsync(client, $"{Public}/{pooja}", address)).Body.GetProperty("revisionId").GetString();
        Assert.Equal((revision, revision), (times.Body.GetProperty("revisionId").GetString(), dates.Body.GetProperty("revisionId").GetString()));
        foreach (var answer in new[] { nobody, one, times, dates, await OkAsync(client, $"{Public}/{pooja}", address), await OkAsync(client, Public, address) })
            foreach (var secret in new[] { "Secretname", first.Id, second.Id, first.User.ToString(), second.User.ToString(), "missing", "areaServed", "reason", "panditId", "+91", "approver", "createdBy" })
                Assert.DoesNotContain(secret, answer.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(("no-store", "no-store"), (times.CacheControl, dates.CacheControl));

        // An exception of one of them takes the day away, without a word about it.
        var schedule = await SendAsync("GET", $"{Pandits}/{first.Id}/schedule", admin);
        await SendAsync("POST", $"{Pandits}/{first.Id}/schedule/entries", admin, new { kind = "day_off", firstDate = Date(Day), lastDate = Date(Day) }, Text(schedule, "version"));
        Assert.Equal(nobody.Text, (await OkAsync(client, TimesUrl(pooja, code), address)).Text);
        Assert.Equal(30, (await OkAsync(client, DatesUrl(pooja, code, Day, Day.AddDays(30)), address)).Dates.Length);

        // Whoever asks gets the same, also with a token that is worth nothing here.
        var customer = await hosts.NewCustomerAsync();
        var (_, shopOwner) = await hosts.Staff.SignInAsync(RoleCodes.PoojaShop);
        var expected = (await OkAsync(client, TimesUrl(pooja, code, Day.AddDays(1)), address)).Text;
        foreach (var token in new[] { customer.Token, shopOwner, first.Token, admin, "nonsense" }) Assert.Equal(expected, (await OkAsync(client, TimesUrl(pooja, code, Day.AddDays(1)), address, token)).Text);

        // What customers cannot see has no times.
        await StepAsync(admin, pooja, "unpublish", new { note = "Internal words" });
        foreach (var hidden in new[] { pooja, await PoojaAsync(admin, publish: false), Guid.NewGuid().ToString() })
            foreach (var url in new[] { TimesUrl(hidden, code), DatesUrl(hidden, code, Day, Day), $"{Public}/{hidden}" })
            {
                var answer = await GetAsync(client, url, address);
                Assert.Equal((HttpStatusCode.NotFound, "pooja_not_found"), (answer.Status, answer.Code));
                Assert.DoesNotContain("Internal words", answer.Text, StringComparison.Ordinal);
            }
    }

    [Fact]
    public async Task TheWindow_TheLongestRequest_AndWrongInput()
    {
        var admin = await ApproverAsync();
        var (pooja, code) = (await PoojaAsync(admin), NewCode());
        await PanditAsync(admin, code, [pooja], "00:00", "24:00");
        await using var host = Host(("PublicPoojas:AvailabilityRequestsPerMinute", "1000"));
        using var client = host.CreateClient();
        var address = NewAddress();

        var before = DateTimeOffset.UtcNow;
        var all = new List<DateTimeOffset>();
        var today = PanditAvailability.Place.DateAt(before);
        for (var from = today.AddDays(-5); from <= today.AddDays(95); from = from.AddDays(1)) all.AddRange((await OkAsync(client, TimesUrl(pooja, code, from), address, null)).Starts.Select(start => DateTimeOffset.Parse(start, CultureInfo.InvariantCulture)));
        Assert.DoesNotContain(all, start => start < before.AddHours(24) || start > DateTimeOffset.UtcNow.AddDays(90));
        Assert.InRange(all[0], before.AddHours(24), before.AddHours(24).AddMinutes(31));
        Assert.InRange(all[^1], before.AddDays(90).AddMinutes(-30), DateTimeOffset.UtcNow.AddDays(90));
        Assert.All(all, start => Assert.True(start.Offset == TimeSpan.FromMinutes(330) && start.Minute % 30 == 0 && start.Second == 0));
        Assert.Equal(all.Order(), all);
        Assert.Equal(all.Count, all.Distinct().Count());

        // The dates are those of the times.
        var second = NewAddress();
        var dates = new List<string>();
        for (var from = today.AddDays(-5); from <= today.AddDays(95); from = from.AddDays(31)) dates.AddRange((await OkAsync(client, DatesUrl(pooja, code, from, from.AddDays(30)), second)).Dates);
        Assert.Equal(all.Select(start => Date(DateOnly.FromDateTime(start.DateTime))).Distinct(), dates);
        foreach (var far in new[] { DateOnly.MinValue, DateOnly.MaxValue }) Assert.Empty((await OkAsync(client, TimesUrl(pooja, code, far), second)).Starts);

        var root = $"{Public}/{pooja}/availability";
        foreach (var (url, wrong) in new[]
        {
            (DatesUrl(pooja, code, Day, Day.AddDays(31)), "date_range_invalid"), (DatesUrl(pooja, code, Day, Day.AddDays(-1)), "date_range_invalid"), (DatesUrl(pooja, code, DateOnly.MinValue, DateOnly.MaxValue), "date_range_invalid"),
            ($"{root}/times?date=2027-03-01", "pin_code_invalid"), (TimesUrl(pooja, "01100"), "pin_code_invalid"), (TimesUrl(pooja, "011001"), "pin_code_invalid"), (TimesUrl(pooja, "%E0%A5%AB11001"), "pin_code_invalid"),
            ($"{root}/times?postalCode={code}", "date_invalid"), ($"{root}/times?postalCode={code}&date=2027-02-30", "date_invalid"), ($"{root}/times?postalCode={code}&date=01/03/2027", "date_invalid"),
            ($"{root}/dates?postalCode={code}&to=2027-03-01", "date_invalid"), ($"{root}/dates?postalCode={code}&from=2027-03-01", "date_invalid")
        })
        {
            var answer = await GetAsync(client, url, second);
            Assert.Equal((url, HttpStatusCode.BadRequest, wrong), (url, answer.Status, answer.Code));
        }
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(client, $"{Public}/x/availability/times?postalCode={code}&date=2027-03-01", second)).Status);
    }

    /// <summary>Neither a booking nor a hold, and no other door was opened.</summary>
    [Fact]
    public async Task AskingWritesNothing_AndEverythingElseStillNeedsItsSignIn()
    {
        var admin = await ApproverAsync();
        var (pooja, code) = (await PoojaAsync(admin), NewCode());
        var pandit = await PanditAsync(admin, code, [pooja]);
        await using var host = Host();
        using var client = host.CreateClient();
        var address = NewAddress();
        async Task<string> RowsAsync()
        {
            await using var connection = await hosts.Database.OpenAsync();
            var tables = (await ShopMigrationKit.RowsAsync(connection, "SELECT `TABLE_NAME` FROM `information_schema`.`TABLES` WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_TYPE` = 'BASE TABLE' ORDER BY 1")).Select(row => row[0]).ToArray();
            Assert.Contains("pandit_schedules", tables);
            return string.Join('\n', (await ShopMigrationKit.RowsAsync(connection, string.Join(" UNION ALL ", tables.Select(table => $"SELECT '{table}', CAST(COUNT(*) AS CHAR) FROM `{table}`")))).Select(row => string.Join(' ', row)));
        }
        var before = await RowsAsync();
        Assert.NotEmpty((await OkAsync(client, TimesUrl(pooja, code), address)).Starts);
        await OkAsync(client, DatesUrl(pooja, code, Day, Day.AddDays(30)), address);
        foreach (var method in new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Delete })
            foreach (var url in new[] { TimesUrl(pooja, code), Public, $"{Public}/{pooja}" })
                Assert.Equal(HttpStatusCode.MethodNotAllowed, (await TwoHosts.RequestAsync(client, method, url, null, method == HttpMethod.Delete ? null : new { })).Status);
        Assert.Equal(before, await RowsAsync());

        foreach (var url in new[] { "/api/v1/pandits", $"/api/v1/pandits/{pandit.Id}", $"/api/v1/pandits/{pandit.Id}/availability?date=2027-03-01", "/api/v1/addresses", "/api/v1/cart", "/api/v1/orders", "/api/v1/auth/me" })
            Assert.Equal((url, HttpStatusCode.Unauthorized), (url, (await GetAsync(client, url, address)).Status));
        foreach (var url in new[] { Pandits, $"{Pandits}/{pandit.Id}/schedule", $"/api/v1/partner/pandits/{pandit.Id}/schedule", Poojas })
            Assert.Equal((url, HttpStatusCode.Unauthorized), (url, (await hosts.Staff.SendAsync(HttpMethod.Get, url, null)).Status));
    }

    // ---------------------------------------------------------------- the switch

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("false")]
    [InlineData("yes")]
    [InlineData("1")]
    public async Task WithoutAnExplicitTrue_ThereAreNoTimes_ForAnybody(string? setting)
    {
        var admin = await ApproverAsync();
        var pooja = await PoojaAsync(admin);
        await using var host = Host(("PanditAvailability:Enabled", setting));
        using var client = host.CreateClient();
        var customer = await TwoHosts.NewCustomerAsync(host, client);
        foreach (var token in new[] { null, customer.Token })
            foreach (var url in new[] { TimesUrl(pooja, "411001"), DatesUrl(pooja, "411001", Day, Day), TimesUrl(Guid.NewGuid().ToString(), "411001"), TimesUrl(pooja, "wrong") })
            {
                var answer = await GetAsync(client, url, NewAddress(), token);
                Assert.Equal((HttpStatusCode.NotFound, "availability_not_offered"), (answer.Status, answer.Code));
            }
        // The catalogue has a switch of its own, and without it there are no times either.
        await OkAsync(client, $"{Public}/{pooja}", NewAddress());
        await using var hidden = Host(("PoojaCatalogue:Enabled", "false"));
        using var other = hidden.CreateClient();
        Assert.Equal("availability_not_offered", (await GetAsync(other, TimesUrl(pooja, "411001"), NewAddress())).Code);
    }

    // ---------------------------------------------------------------- limits

    [Fact]
    public async Task ALimitCountsForAllInstancesTogether_AlsoAtTheSameMoment()
    {
        var pooja = await PoojaAsync(await ApproverAsync());
        (string, string?)[] settings = [("PublicPoojas:AvailabilityRequestsPerMinute", "12"), ("PublicPoojas:CatalogueRequestsPerMinute", "7")];
        await using var firstHost = Host(settings);
        await using var secondHost = Host(settings);
        using var first = firstHost.CreateClient();
        using var second = secondHost.CreateClient();
        var address = NewAddress();
        foreach (var (url, limit) in new[] { (TimesUrl(pooja, "411001"), 12), (Public, 7) })
        {
            var answers = await Task.WhenAll(Enumerable.Range(0, 40).Select(number => GetAsync(number % 2 == 0 ? first : second, url, address)));
            Assert.Equal((limit, 40 - limit), (answers.Count(answer => answer.Status == HttpStatusCode.OK), answers.Count(answer => answer.Status == HttpStatusCode.TooManyRequests)));
            var refused = answers.First(answer => answer.Status == HttpStatusCode.TooManyRequests);
            Assert.Equal(("too_many_requests", "no-store"), (refused.Code, refused.CacheControl));
            Assert.InRange(refused.RetryAfter!.Value.TotalSeconds, 1, 60);
        }
        // Words about oneself do not help; another connection has a budget of its own.
        Assert.Equal(HttpStatusCode.TooManyRequests, (await GetAsync(first, Public, address, null, ("X-Forwarded-For", NewAddress()), ("X-Device-Id", "new"), ("User-Agent", "other"))).Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await GetAsync(first, Public, address, "nonsense")).Status);
        await OkAsync(first, Public, NewAddress());
        // So has a signed-in customer, wherever the requests come from.
        var customer = await TwoHosts.NewCustomerAsync(firstHost, first);
        for (var count = 0; count < 7; count++) await OkAsync(first, Public, count % 2 == 0 ? address : NewAddress(), customer.Token);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await GetAsync(first, Public, NewAddress(), customer.Token)).Status);
    }

    [Fact]
    public async Task ManyPinCodesAndManyDays_AreLimited_AndARefusalCostsNothing()
    {
        var pooja = await PoojaAsync(await ApproverAsync());
        await using var host = Host(("PublicPoojas:PostalCodesPerHour", "3"), ("PublicPoojas:AvailabilityDaysPerHour", "70"));
        using var client = host.CreateClient();
        var address = NewAddress();
        foreach (var code in new[] { "411001", "411002", "411003", "411001", "411002" }) await OkAsync(client, TimesUrl(pooja, code), address);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var refused = await GetAsync(client, TimesUrl(pooja, "411004"), address);
            Assert.Equal(HttpStatusCode.TooManyRequests, refused.Status);
            Assert.InRange(refused.RetryAfter!.Value.TotalMinutes, 50, 60);
        }
        await OkAsync(client, TimesUrl(pooja, "411003"), address);
        // 6 days are used. 62 more fit, then 2 single ones, and then nothing.
        foreach (var _ in new[] { 1, 2 }) await OkAsync(client, DatesUrl(pooja, "411001", Day, Day.AddDays(30)), address);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await GetAsync(client, DatesUrl(pooja, "411001", Day, Day.AddDays(2)), address)).Status);
        foreach (var _ in new[] { 1, 2 }) await OkAsync(client, TimesUrl(pooja, "411001"), address);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await GetAsync(client, TimesUrl(pooja, "411001"), address)).Status);
        // The catalogue has a budget of its own.
        await OkAsync(client, Public, address);
    }

    [Fact]
    public async Task ABudgetComesBackAfterItsPeriod_AndIsTakenAsAWholeOrNotAtAll()
    {
        await using var host = Host();
        var budgets = host.Services.GetRequiredService<IRequestBudgets>();
        var caller = $"test:{Guid.NewGuid()}";
        RequestBudget Short(int cost = 1) => new("short", 2, TimeSpan.FromMilliseconds(1500), cost);
        RequestBudget Long(string value) => new("long", 1, TimeSpan.FromMinutes(1), DistinctValue: value);
        Assert.Null(await budgets.SpendAsync(caller, [Short(), Long("a")]));
        // The second budget refuses, so the first one keeps its last unit.
        Assert.InRange((await budgets.SpendAsync(caller, [Short(), Long("b")]))!.Value, TimeSpan.FromSeconds(50), TimeSpan.FromMinutes(1));
        Assert.Null(await budgets.SpendAsync(caller, [Short(), Long("a")]));
        Assert.InRange((await budgets.SpendAsync(caller, [Short()]))!.Value, TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1500));
        Assert.Null(await budgets.SpendAsync($"{caller}-other", [Short()]));
        await Task.Delay(1700);
        Assert.Null(await budgets.SpendAsync(caller, [Short(2), Long("a")]));
        Assert.NotNull(await budgets.SpendAsync(caller, [Short()]));
    }

    [Fact]
    public async Task OnlyATrustedProxy_NamesTheAddressOfTheClient()
    {
        await using var host = Host(("PublicPoojas:CatalogueRequestsPerMinute", "2"), ("PublicPoojas:TrustedProxies:0", "192.168.0.0/16"), ("PublicPoojas:TrustedProxies:1", "172.16.0.0/12"));
        using var client = host.CreateClient();
        const string Proxy = "192.168.4.4";
        Task<Answer> ThroughAsync(string connection, string forwarded) => GetAsync(client, Public, connection, null, ("X-Forwarded-For", forwarded));
        var (one, two) = (NewAddress(), NewAddress());
        // Two proxies in a row, and a client who invents an address of its own each time.
        for (var count = 0; count < 2; count++) Assert.Equal(HttpStatusCode.OK, (await ThroughAsync(Proxy, $"{NewAddress()}, {one}, 172.16.9.9")).Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await ThroughAsync(Proxy, $"{NewAddress()}, {one}, 172.16.9.9")).Status);
        Assert.Equal(HttpStatusCode.OK, (await ThroughAsync(Proxy, two)).Status);
        // Past the proxies the header is only words.
        var outside = NewAddress();
        for (var count = 0; count < 2; count++) Assert.Equal(HttpStatusCode.OK, (await ThroughAsync(outside, NewAddress())).Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await ThroughAsync(outside, NewAddress())).Status);
        // A whole /64 of IPv6 is one caller.
        var network = $"2001:db8:{Guid.NewGuid().ToString("N")[..4]}:{Guid.NewGuid().ToString("N")[..4]}";
        foreach (var (end, status) in new[] { ("::1", HttpStatusCode.OK), (":1:2:3:4", HttpStatusCode.OK), ("::ffff", HttpStatusCode.TooManyRequests) }) Assert.Equal(status, (await GetAsync(client, Public, network + end)).Status);
    }

    [Fact]
    public async Task WithoutRedis_EverythingIsRefusedQuickly_AndNothingIsUnlimited()
    {
        var pooja = await PoojaAsync(await ApproverAsync());
        // Nobody listens there.
        await using var host = Host(("Redis:ConnectionString", "127.0.0.1:1,connectTimeout=3000,connectRetry=1"));
        using var client = host.CreateClient();
        var clock = Stopwatch.StartNew();
        for (var round = 0; round < 10; round++)
            foreach (var url in new[] { TimesUrl(pooja, "411001"), DatesUrl(pooja, "411001", Day, Day), Public, $"{Public}/categories", $"{Public}/{pooja}" })
            {
                var answer = await GetAsync(client, url, NewAddress());
                Assert.Equal((HttpStatusCode.ServiceUnavailable, "temporarily_unavailable", "no-store", 10d), (answer.Status, answer.Code, answer.CacheControl, answer.RetryAfter!.Value.TotalSeconds));
                Assert.DoesNotContain("redis", answer.Text, StringComparison.OrdinalIgnoreCase);
            }
        // 50 requests wait once for a second, and not each.
        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
    }

    // ---------------------------------------------------------------- logs and speed

    private sealed class Lines : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> All { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull { All.Enqueue($"{state}"); return null; }
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => All.Enqueue($"{logLevel} {formatter(state, exception)} {exception}");
        public void Dispose() { }
    }

    [Fact]
    public async Task NoLogNamesThePinCode_WhateverTheAnswer()
    {
        var pooja = await PoojaAsync(await ApproverAsync());
        foreach (var redis in new[] { null, "127.0.0.1:1,connectTimeout=500" })
        {
            using var lines = new Lines();
            var settings = new Dictionary<string, string?> { ["PanditAvailability:Enabled"] = "true", ["PublicPoojas:PostalCodesPerHour"] = "1" };
            if (redis is not null) settings["Redis:ConnectionString"] = redis;
            await using var host = new CustomerHost(hosts.Database.Name) { Settings = settings, Log = lines };
            using var client = host.CreateClient();
            var address = NewAddress();
            foreach (var url in new[] { TimesUrl(pooja, "412207"), DatesUrl(pooja, "412207", Day, Day), TimesUrl(pooja, "412208"), TimesUrl(Guid.NewGuid().ToString(), "412207"), TimesUrl(pooja, "41220"), $"{Public}/{pooja}/availability/times?postalCode=412207&date=x" })
                _ = await GetAsync(client, url, address);
            Assert.NotEmpty(lines.All);
            Assert.DoesNotContain(lines.All, line => line.Contains("41220", StringComparison.Ordinal) || line.Contains("postalCode=", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(redis is null ? 0 : 1, lines.All.Count(line => line.Contains("cannot be counted", StringComparison.Ordinal) && line.StartsWith("Error", StringComparison.Ordinal)));
        }
    }

    /// <summary>Over HTTP, with the limits in Redis and 40 Pandits who all serve the PIN code. The goals are those of the plan for phase 4.</summary>
    [Fact]
    public async Task ADayAndAMonth_AreAnsweredInTime()
    {
        var admin = await ApproverAsync();
        var (pooja, code) = (await PoojaAsync(admin, pandits: 3), NewCode());
        await Parallel.ForEachAsync(Enumerable.Range(0, 40), new ParallelOptions { MaxDegreeOfParallelism = 6 }, async (_, _) => await PanditAsync(admin, code, [pooja]));
        await using var host = Host();
        using var client = host.CreateClient();
        var address = NewAddress();
        Assert.Equal(Starts("09:00", "16:00"), (await OkAsync(client, TimesUrl(pooja, code), address)).Starts);
        foreach (var (name, url, goal) in new[] { ("1 day", TimesUrl(pooja, code), 500), ("31 days", DatesUrl(pooja, code, Day, Day.AddDays(30)), 1000), ("catalogue", Public, 500) })
        {
            var times = new List<double>();
            for (var count = 0; count < 15; count++)
            {
                var clock = Stopwatch.StartNew();
                await OkAsync(client, url, address);
                times.Add(clock.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{name}: median {times[7]:F0} ms, slowest {times[^1]:F0} ms"));
            Assert.InRange(times[7], 0, goal);
        }
    }
}
