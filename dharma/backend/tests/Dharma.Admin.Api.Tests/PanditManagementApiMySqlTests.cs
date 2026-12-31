using System.Net;
using System.Text.Json;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Admin.Api.Tests;

/// <summary>What the portal needs beyond the foundation, over HTTP on one isolated MySQL database: finding Pandits, editing a profile, replacing the account and repeating a creation.</summary>
public sealed class PanditManagementApiMySqlTests(TwoHosts hosts) : IClassFixture<TwoHosts>
{
    private const string Admin = "/api/v1/admin/pandits";
    private const string Partner = "/api/v1/partner/pandits";
    private static readonly string[] Marathi = ["Marathi"];
    private static readonly object AllPassed = new { checks = new[] { "identity_seen", "phone_confirmed", "conversation_held", "reference_contacted" }.Select(check => new { check, passed = true }).ToArray() };

    private static object Body(string displayName = "Pandit Asha Joshi", string legalName = "Asha Ramesh Joshi", string city = "Pune", string state = "Maharashtra", int? experienceYears = 12, string? description = null, string[]? languages = null) =>
        new { legalName, displayName, description, experienceYears, city, state, languages = languages ?? Marathi };

    private Task<ApiReply> SendAsync(string method, string url, string? token, object? body = null, string? ifMatch = null) => hosts.Staff.SendAsync(new HttpMethod(method), url, token, body, ifMatch);

    private async Task<JsonElement> OkAsync(string method, string url, string token, object? body = null, string? ifMatch = null)
    {
        var reply = await SendAsync(method, url, token, body, ifMatch);
        Assert.True(reply.Status is HttpStatusCode.OK or HttpStatusCode.Created, $"{method} {url}: {reply}");
        return reply.Body;
    }

    private async Task RefusedAsync(HttpStatusCode status, string code, string method, string url, string token, object? body = null, string? ifMatch = null) =>
        ShopApiDriver.AssertProblem(await SendAsync(method, url, token, body, ifMatch), status, code);

    private async Task<ApiReply> CreateAsync(string token, string? key, object? body = null, WebApplicationFactory<Program>? host = null)
    {
        using var client = (host ?? hosts.Admin).CreateDefaultClient(new KeyHeader(key));
        return await ShopApiDriver.SendAsync(client, HttpMethod.Post, Admin, token, body ?? Body());
    }

    private sealed class KeyHeader(string? key) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (key is not null) Assert.True(request.Headers.TryAddWithoutValidation("Idempotency-Key", key));
            return base.SendAsync(request, cancellationToken);
        }
    }

    private static string Quote(JsonElement resource) => $"\"{resource.GetProperty("version").GetString()}\"";
    private static string Id(JsonElement resource) => resource.GetProperty("id").GetString()!;
    private static string[] Missing(JsonElement pandit) => [.. pandit.GetProperty("missing").EnumerateArray().Select(code => code.GetString()!)];

    private async Task<string> AdministratorAsync() => (await hosts.Staff.SignInAsync(RoleCodes.Admin)).Token;

    private async Task<(Guid Id, string Token)> PersonAsync()
    {
        var (id, _) = await hosts.Staff.SeedUserAsync(true);
        return (id, (await hosts.Staff.MintAsync(id, [])).Token);
    }

    private sealed record World(string Id, JsonElement Membership, Guid User, string Token);

    private async Task<World> LinkedAsync(string admin, object? body = null)
    {
        var id = Id(await OkAsync("POST", Admin, admin, body ?? Body()));
        var (user, token) = await PersonAsync();
        return new World(id, await OkAsync("POST", $"{Admin}/{id}/members", admin, new { userId = user }), user, token);
    }

    private async Task<JsonElement> DecideAsync(string admin, string pandit, string action, object? body = null)
    {
        var current = await OkAsync("GET", $"{Admin}/{pandit}", admin);
        return await OkAsync("POST", $"{Admin}/{pandit}/{action}", admin, body, Quote(action.StartsWith("verification", StringComparison.Ordinal) ? current : current.GetProperty("provider")));
    }

    private async Task<string[]> RowsAsync(string sql)
    {
        await using var connection = await hosts.Database.OpenAsync();
        return [.. (await ShopMigrationKit.RowsAsync(connection, sql)).Select(row => string.Join(' ', row).TrimEnd())];
    }

    private Task<string[]> AuditAsync(string target) => RowsAsync($"SELECT `Action`, `Outcome`, COALESCE(`Reason`, '') FROM `admin_audit_events` WHERE `TargetId` = '{target}' ORDER BY `OccurredAtUtc`, `Id`");

    // ---- finding ----

    [Fact]
    public async Task TheList_FindsPagesAndFilters_AndShowsNothingSensitive()
    {
        var admin = await AdministratorAsync();
        // A city of its own, because other tests share the database.
        const string city = "Wai 100%_\\";
        var waiting = Id(await OkAsync("POST", Admin, admin, Body("Pandit Om", "Secret Legalname", city)));
        var verified = await LinkedAsync(admin, Body("Pandit Hari", "Hari Legalname", city));
        await DecideAsync(admin, verified.Id, "verification/verify", AllPassed);
        var active = await LinkedAsync(admin, Body("Pandit Shri", "Shri Legalname", city));
        await DecideAsync(admin, active.Id, "verification/verify", AllPassed);
        await DecideAsync(admin, active.Id, "activate");
        async Task<JsonElement> ListAsync(string query) => await OkAsync("GET", $"{Admin}?{query}", admin);
        async Task<string[]> IdsAsync(string query) => [.. (await ListAsync($"search={Uri.EscapeDataString(city)}&{query}")).GetProperty("items").EnumerateArray().Select(Id)];

        var all = await ListAsync($"search={Uri.EscapeDataString(city)}");
        Assert.Equal((1, 20, 3), (all.GetProperty("page").GetInt32(), all.GetProperty("pageSize").GetInt32(), all.GetProperty("totalCount").GetInt32()));
        var items = all.GetProperty("items").EnumerateArray().ToArray();
        // The newest first.
        Assert.Equal([active.Id, verified.Id, waiting], items.Select(Id));
        Assert.Equal(["id", "displayName", "city", "state", "providerStatus", "verificationStatus", "missing", "createdAtUtc"], items[0].EnumerateObject().Select(property => property.Name));
        Assert.Equal([[], ["provider_inactive"], ["provider_inactive", "not_verified", "no_active_member"]], items.Select(Missing));
        Assert.DoesNotContain("Legalname", all.ToString(), StringComparison.Ordinal);

        Assert.Equal([active.Id], await IdsAsync("providerStatus=active"));
        Assert.Equal([active.Id, verified.Id], await IdsAsync("verificationStatus=verified"));
        Assert.Equal([verified.Id], await IdsAsync("verificationStatus=verified&providerStatus=inactive"));
        Assert.Empty(await IdsAsync("verificationStatus=revoked"));
        Assert.Equal([verified.Id], await IdsAsync("page=2&pageSize=1"));
        Assert.Empty(await IdsAsync("page=9"));
        Assert.Equal([waiting], (await ListAsync("search=pandit%20om")).GetProperty("items").EnumerateArray().Select(Id));
        // A legal name is not searched, and % _ \ are ordinary characters.
        foreach (var text in new[] { "Legalname", "Wai%Pune", "W_i 100", "100\\%" }) Assert.Equal(0, (await ListAsync($"search={Uri.EscapeDataString(text)}")).GetProperty("totalCount").GetInt32());

        // A revoked membership and a deactivated account count as a missing account.
        await hosts.Staff.SetAccountActiveAsync(active.User, false);
        Assert.Equal([["no_active_member"]], (await ListAsync($"search={Uri.EscapeDataString(city)}&providerStatus=active")).GetProperty("items").EnumerateArray().Select(Missing));

        foreach (var (field, query) in new[] { ("page", "page=0"), ("page", "page=1000001"), ("pageSize", "pageSize=0"), ("pageSize", "pageSize=101"), ("providerStatus", "providerStatus=Active"), ("verificationStatus", "verificationStatus=nothing"), ("search", "search=" + new string('x', 101)) })
        {
            var reply = await SendAsync("GET", $"{Admin}?{query}", admin);
            ShopApiDriver.AssertProblem(reply, HttpStatusCode.BadRequest, "pandit_request_invalid");
            Assert.Equal([field], reply.Body.GetProperty("errors").EnumerateObject().Select(error => error.Name));
        }
    }

    [Fact]
    public async Task TheList_LeavesOutTheOldCatalogue()
    {
        var admin = await AdministratorAsync();
        await using (var connection = await hosts.Database.OpenAsync())
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await ShopMigrationKit.ExecuteAsync(connection, transaction, "INSERT INTO `pandits` (`Id`, `DisplayName`, `ExperienceYears`, `City`, `State`, `Languages`, `Rating`, `ReviewCount`, `IsAvailable`, `IsActive`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
                "VALUES (UUID(), 'Catalogueonly', 10, 'Pune', 'Maharashtra', 'Marathi', 4.5, 12, 1, 1, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6))");
            await transaction.CommitAsync();
        }
        Assert.Equal(0, (await OkAsync("GET", $"{Admin}?search=Catalogueonly", admin)).GetProperty("totalCount").GetInt32());
    }

    // ---- the profile ----

    [Fact]
    public async Task AProfile_IsChanged_WithTheCurrentVersion_AndTheAuditNamesTheFieldsOnly()
    {
        var admin = await AdministratorAsync();
        var world = await LinkedAsync(admin);
        await DecideAsync(admin, world.Id, "verification/verify", AllPassed);
        var url = $"{Admin}/{world.Id}/profile";
        var before = await OkAsync("GET", $"{Admin}/{world.Id}", admin);
        var reply = await SendAsync("PUT", url, admin, Body(" Acharya Asha ", "Asha Kulkarni", "Nashik", experienceYears: 13, description: "Homam", languages: ["Hindi", "Marathi"]), Quote(before));
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal(Quote(reply.Body), reply.ETag);
        Assert.NotEqual(Quote(before), reply.ETag);
        Assert.Equal(("Asha Kulkarni", "Acharya Asha"), (reply.Body.GetProperty("legalName").GetString(), reply.Body.GetProperty("profile").GetProperty("displayName").GetString()));
        // Stored, and nothing else moved: the verification, the provider and its version.
        var after = await OkAsync("GET", $"{Admin}/{world.Id}", admin);
        Assert.Equal(reply.Body.ToString(), after.ToString());
        foreach (var part in new[] { "provider", "verification", "missing", "createdAtUtc" }) Assert.Equal(before.GetProperty(part).ToString(), after.GetProperty(part).ToString());
        Assert.Equal("Acharya Asha", (await OkAsync("GET", $"{Partner}/{world.Id}", world.Token)).GetProperty("profile").GetProperty("displayName").GetString());
        Assert.Equal(["Asha Kulkarni Acharya Asha"], await RowsAsync($"SELECT `LegalName`, `DisplayName` FROM `partner_organizations` WHERE `Id` = '{Id(after.GetProperty("provider"))}'"));

        // The version from before is stale, and nothing of the second request is saved.
        await RefusedAsync(HttpStatusCode.PreconditionFailed, "version_mismatch", "PUT", url, admin, Body("Too late"), Quote(before));
        await RefusedAsync(HttpStatusCode.PreconditionRequired, "precondition_required", "PUT", url, admin, Body("No version"));
        // The same values again are no change.
        Assert.Equal(Quote(after), Quote(await OkAsync("PUT", url, admin, Body("Acharya Asha", "Asha Kulkarni", "Nashik", experienceYears: 13, description: "Homam", languages: ["Hindi", "Marathi"]), Quote(after))));
        Assert.Equal(after.ToString(), (await OkAsync("GET", $"{Admin}/{world.Id}", admin)).ToString());

        Assert.Equal(["pandit.create Succeeded", "pandit.verification.verify Succeeded", "pandit.profile.update Succeeded", "pandit.profile.update Denied version_mismatch"], await AuditAsync(world.Id));
        var changes = Assert.Single(await RowsAsync($"SELECT CAST(`Changes` AS CHAR) FROM `admin_audit_events` WHERE `TargetId` = '{world.Id}' AND `Action` = 'pandit.profile.update' AND `Outcome` = 'Succeeded'"));
        Assert.Contains("legalName,displayName,description,experienceYears,city,languages", changes, StringComparison.Ordinal);
        foreach (var text in new[] { "Asha", "Kulkarni", "Nashik", "Homam" }) Assert.DoesNotContain(text, changes, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AProfile_HasTheSameRulesAsANewPandit()
    {
        var admin = await AdministratorAsync();
        var pandit = await OkAsync("POST", Admin, admin, Body());
        var url = $"{Admin}/{Id(pandit)}/profile";
        foreach (var (field, body) in new (string, object?)[]
                 {
                     ("legalName", null), ("legalName", Body(legalName: " ")), ("displayName", Body(new string('x', 201))), ("experienceYears", Body(experienceYears: 81)), ("experienceYears", Body(experienceYears: null)),
                     ("city", Body(city: "")), ("state", Body(state: "a\tb")), ("languages", Body(languages: [])), ("languages", Body(languages: ["Hindi", "HINDI"])), ("description", Body(description: new string('x', 2001)))
                 })
        {
            var reply = await SendAsync("PUT", url, admin, body, Quote(pandit));
            ShopApiDriver.AssertProblem(reply, HttpStatusCode.BadRequest, "pandit_request_invalid");
            Assert.Equal([field], reply.Body.GetProperty("errors").EnumerateObject().Select(error => error.Name));
        }
        foreach (var body in new[] { Body(description: "Call 98765 43210"), Body(description: "asha@example.com"), Body("Aadhaar 1234 5678 9012"), Body(city: "ABCDE1234F") })
            await RefusedAsync(HttpStatusCode.BadRequest, "private_data_not_allowed", "PUT", url, admin, body, Quote(pandit));
        await RefusedAsync(HttpStatusCode.NotFound, "pandit_not_found", "PUT", $"{Admin}/{Guid.NewGuid()}/profile", admin, Body(), "\"d1-1\"");
        Assert.Equal(pandit.ToString(), (await OkAsync("GET", $"{Admin}/{Id(pandit)}", admin)).ToString());
    }

    // ---- replacing the account ----

    [Fact]
    public async Task AReplacement_MovesTheAccess_AndLeavesVerificationHistoryAndProviderAlone()
    {
        var admin = await AdministratorAsync();
        var world = await LinkedAsync(admin);
        await DecideAsync(admin, world.Id, "verification/verify", AllPassed);
        var before = await DecideAsync(admin, world.Id, "activate");
        var history = (await OkAsync("GET", $"{Admin}/{world.Id}/verifications", admin)).ToString();
        var (next, nextToken) = await PersonAsync();
        var url = $"{Admin}/{world.Id}/members/{Id(world.Membership)}/replace";
        ShopApiDriver.AssertProblem(await SendAsync("GET", $"{Partner}/{world.Id}", nextToken), HttpStatusCode.NotFound, "pandit_not_found");

        var reply = await SendAsync("POST", url, admin, new { userId = next }, Quote(world.Membership));
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var (previous, current) = (reply.Body.GetProperty("previous"), reply.Body.GetProperty("current"));
        Assert.Equal((Id(world.Membership), "revoked", world.User), (Id(previous), previous.GetProperty("status").GetString(), previous.GetProperty("userId").GetGuid()));
        Assert.Equal(("active", next, true), (current.GetProperty("status").GetString(), current.GetProperty("userId").GetGuid(), current.GetProperty("accountIsActive").GetBoolean()));
        Assert.Equal(Quote(current), reply.ETag);

        // At once, for both, although the tokens stay valid.
        ShopApiDriver.AssertProblem(await SendAsync("GET", $"{Partner}/{world.Id}", world.Token), HttpStatusCode.NotFound, "pandit_not_found");
        Assert.Empty((await OkAsync("GET", Partner, world.Token)).EnumerateArray());
        Assert.Equal("verified", (await OkAsync("GET", $"{Partner}/{world.Id}", nextToken)).GetProperty("verificationStatus").GetString());
        // Active, verified, the same versions, no step in the history.
        Assert.Equal(before.ToString(), (await OkAsync("GET", $"{Admin}/{world.Id}", admin)).ToString());
        Assert.Equal(history, (await OkAsync("GET", $"{Admin}/{world.Id}/verifications", admin)).ToString());

        // The version was used, and the membership is over.
        await RefusedAsync(HttpStatusCode.PreconditionFailed, "version_mismatch", "POST", url, admin, new { userId = world.User }, Quote(world.Membership));
        await RefusedAsync(HttpStatusCode.Conflict, "member_revoked", "POST", url, admin, new { userId = (await PersonAsync()).Id }, Quote(previous));

        // The first account comes back with its own membership; there is no second one for it.
        var back = await OkAsync("POST", $"{Admin}/{world.Id}/members/{Id(current)}/replace", admin, new { userId = world.User }, Quote(current));
        Assert.Equal((Id(world.Membership), "active"), (Id(back.GetProperty("current")), back.GetProperty("current").GetProperty("status").GetString()));
        Assert.Equal(["active", "revoked"], (await OkAsync("GET", $"{Admin}/{world.Id}/members", admin)).EnumerateArray().Select(member => member.GetProperty("status").GetString()).Order(StringComparer.Ordinal));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync("GET", $"{Partner}/{world.Id}", world.Token)).Status);

        Assert.Equal(["pandit.member.link Succeeded", "pandit.member.replace Succeeded", "pandit.member.replace Denied version_mismatch", "pandit.member.replace Denied member_revoked"], await AuditAsync(Id(world.Membership)));
        var changes = Assert.Single(await RowsAsync($"SELECT CAST(`Changes` AS CHAR) FROM `admin_audit_events` WHERE `TargetId` = '{Id(world.Membership)}' AND `Action` = 'pandit.member.replace' AND `Outcome` = 'Succeeded'"));
        foreach (var value in new[] { world.User.ToString(), next.ToString(), Id(current), "verified" }) Assert.Contains(value, changes, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AReplacement_IsRefused_WithoutChangingAnything()
    {
        var admin = await AdministratorAsync();
        var (first, second) = (await LinkedAsync(admin), await LinkedAsync(admin));
        var url = $"{Admin}/{first.Id}/members/{Id(first.Membership)}/replace";
        var version = Quote(first.Membership);
        async Task CodeAsync(HttpStatusCode status, string code, object? body) => await RefusedAsync(status, code, "POST", url, admin, body, version);
        await CodeAsync(HttpStatusCode.Conflict, "member_active", new { userId = first.User });
        await CodeAsync(HttpStatusCode.Conflict, "account_has_pandit", new { userId = second.User });
        await CodeAsync(HttpStatusCode.NotFound, "user_not_found", new { userId = Guid.NewGuid() });
        await CodeAsync(HttpStatusCode.Conflict, "user_inactive", new { userId = (await hosts.Staff.SeedUserAsync(false)).Id });
        await CodeAsync(HttpStatusCode.BadRequest, "pandit_request_invalid", new { userId = Guid.Empty });
        await CodeAsync(HttpStatusCode.BadRequest, "pandit_request_invalid", null);
        var free = (await PersonAsync()).Id;
        // Only through its own Pandit.
        await RefusedAsync(HttpStatusCode.NotFound, "member_not_found", "POST", $"{Admin}/{first.Id}/members/{Id(second.Membership)}/replace", admin, new { userId = free }, Quote(second.Membership));
        await RefusedAsync(HttpStatusCode.NotFound, "pandit_not_found", "POST", $"{Admin}/{Guid.NewGuid()}/members/{Id(first.Membership)}/replace", admin, new { userId = free }, version);
        foreach (var world in new[] { first, second })
            Assert.Equal(world.Membership.ToString(), Assert.Single((await OkAsync("GET", $"{Admin}/{world.Id}/members", admin)).EnumerateArray()).ToString());
    }

    /// <summary>A replacement keeps the verification, so it must not make the verified profile the own one of who decided about it or of who replaces.</summary>
    [Fact]
    public async Task AReplacement_IsNoWayAroundTheIndependenceOfTheVerification()
    {
        var creator = await AdministratorAsync();
        var (verifierId, verifier) = await hosts.Staff.SignInAsync(RoleCodes.Admin);
        var (selfId, self) = await hosts.Staff.SignInAsync(RoleCodes.Admin);
        var world = await LinkedAsync(creator);
        var url = $"{Admin}/{world.Id}/members/{Id(world.Membership)}/replace";
        await DecideAsync(verifier, world.Id, "verification/verify", AllPassed);

        await RefusedAsync(HttpStatusCode.Conflict, "account_is_verifier", "POST", url, creator, new { userId = verifierId }, Quote(world.Membership));
        await RefusedAsync(HttpStatusCode.Conflict, "account_is_verifier", "POST", url, verifier, new { userId = verifierId }, Quote(world.Membership));
        await RefusedAsync(HttpStatusCode.Forbidden, "replacement_own_account", "POST", url, self, new { userId = selfId }, Quote(world.Membership));

        // Another administrator may link the account of an administrator who had nothing to do with it. That one never decides from then on, also not after being replaced.
        var current = (await OkAsync("POST", url, creator, new { userId = selfId }, Quote(world.Membership))).GetProperty("current");
        var version = Quote(await OkAsync("GET", $"{Admin}/{world.Id}", creator));
        await RefusedAsync(HttpStatusCode.Forbidden, "verification_own_profile", "POST", $"{Admin}/{world.Id}/verification/revoke", self, new { reason = "quality_concern" }, version);
        await OkAsync("POST", $"{Admin}/{world.Id}/members/{Id(current)}/replace", self, new { userId = world.User }, Quote(current));
        await RefusedAsync(HttpStatusCode.Forbidden, "verification_own_profile", "POST", $"{Admin}/{world.Id}/verification/revoke", self, new { reason = "quality_concern" }, version);

        // Without a verification nothing is taken over: whoever is linked then cannot verify the own profile.
        var pending = await LinkedAsync(creator);
        await OkAsync("POST", $"{Admin}/{pending.Id}/members/{Id(pending.Membership)}/replace", self, new { userId = selfId }, Quote(pending.Membership));
        await RefusedAsync(HttpStatusCode.Forbidden, "verification_own_profile", "POST", $"{Admin}/{pending.Id}/verification/verify", self, AllPassed, Quote(await OkAsync("GET", $"{Admin}/{pending.Id}", creator)));
    }

    // ---- repeating a creation ----

    [Fact]
    public async Task ACreationWithAKey_IsPerformedOnce_AlsoLaterAndAfterARestart()
    {
        var (adminId, admin) = await hosts.Staff.SignInAsync(RoleCodes.Admin);
        async Task<string> CountAsync() => Assert.Single(await RowsAsync($"SELECT COUNT(*) FROM `service_providers` WHERE `CreatedByUserId` = '{adminId}'"));
        var key = Guid.NewGuid().ToString();
        var first = await CreateAsync(admin, key);
        Assert.Equal(HttpStatusCode.Created, first.Status);
        // Spaces around a value are no difference.
        var second = await CreateAsync(admin, key, Body("  Pandit Asha Joshi "));
        Assert.Equal((first.Status, first.Body.ToString(), first.ETag), (second.Status, second.Body.ToString(), second.ETag));

        // Another request with the same key is refused, and names nothing of the first.
        var conflict = await CreateAsync(admin, key, Body("Pandit Other"));
        ShopApiDriver.AssertProblem(conflict, HttpStatusCode.Conflict, "idempotency_conflict");
        Assert.DoesNotContain(Id(first.Body), conflict.Body.ToString(), StringComparison.Ordinal);
        Assert.Equal("1", await CountAsync());

        // The answer stays the one of the creation, whatever happened to the Pandit since.
        var id = Id(first.Body);
        await OkAsync("PUT", $"{Admin}/{id}/profile", admin, Body("Renamed"), Quote(first.Body));
        Assert.Equal(first.Body.ToString(), (await CreateAsync(admin, key)).Body.ToString());
        Assert.Equal("Renamed", (await OkAsync("GET", $"{Admin}/{id}", admin)).GetProperty("profile").GetProperty("displayName").GetString());

        // A new host on the same database, with nothing in its memory.
        await using (var restarted = hosts.Admin.WithWebHostBuilder(_ => { }))
        {
            // It signs with a key of its own, so the administrator needs a session there.
            await using var scope = restarted.Services.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IIdentityStore>();
            var session = new Session { UserId = adminId, ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) };
            await store.SaveSessionAsync(session, default);
            var token = scope.ServiceProvider.GetRequiredService<ITokenService>().CreateAccessToken((await store.GetUserAsync(adminId, default))!, session, [RoleCodes.Admin]).Token;
            var repeated = await CreateAsync(token, key, host: restarted);
            Assert.Equal((HttpStatusCode.Created, first.Body.ToString()), (repeated.Status, repeated.Body.ToString()));
        }
        Assert.Equal("1", await CountAsync());
        Assert.Equal(["pandit.create Succeeded", "pandit.create Denied idempotency_conflict", "pandit.profile.update Succeeded"], await AuditAsync(id));

        // The key belongs to its administrator, and is stored as a hash only.
        var other = await CreateAsync(await AdministratorAsync(), key);
        Assert.Equal(HttpStatusCode.Created, other.Status);
        Assert.NotEqual(id, Id(other.Body));
        Assert.Empty(await RowsAsync($"SELECT 1 FROM `pandit_creation_requests` WHERE `RequestKey` LIKE '%{key}%'"));
    }

    [Fact]
    public async Task ACreationWithoutAKey_WorksAsBefore_AndAnInvalidKeyIsRefused()
    {
        var admin = await AdministratorAsync();
        var (first, second) = (await CreateAsync(admin, null), await CreateAsync(admin, null));
        Assert.Equal((HttpStatusCode.Created, HttpStatusCode.Created), (first.Status, second.Status));
        Assert.NotEqual(Id(first.Body), Id(second.Body));
        foreach (var key in new[] { "two words", "a,b", new string('k', 101) }) ShopApiDriver.AssertProblem(await CreateAsync(admin, key), HttpStatusCode.BadRequest, "idempotency_key_invalid");
        // The test client leaves out an empty header, a real one does not.
        var empty = await hosts.Admin.Server.SendAsync(context =>
        {
            (context.Request.Method, context.Request.Scheme, context.Request.Path, context.Request.ContentType) = ("POST", "https", Admin, "application/json");
            context.Request.Body = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(Body()));
            context.Request.Headers.Authorization = $"Bearer {admin}";
            context.Request.Headers["Idempotency-Key"] = string.Empty;
        });
        Assert.Equal((int)HttpStatusCode.BadRequest, empty.Response.StatusCode);
        Assert.Contains("idempotency_key_invalid", await new StreamReader(empty.Response.Body).ReadToEndAsync(), StringComparison.Ordinal);
        // A refused request uses no key up.
        var free = Guid.NewGuid().ToString();
        ShopApiDriver.AssertProblem(await CreateAsync(admin, free, Body(city: "")), HttpStatusCode.BadRequest, "pandit_request_invalid");
        Assert.Equal(HttpStatusCode.Created, (await CreateAsync(admin, free)).Status);
    }
}
