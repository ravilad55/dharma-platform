using System.Net;
using System.Text.Json;
using Dharma.Admin.Api.Authorization;
using Dharma.Identity.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Pandit providers over HTTP: the real admin API and the real customer API on one isolated MySQL database. Every request passes the real sign-in,
/// policies, services and store.
/// </summary>
public sealed class PanditProviderApiMySqlTests(TwoHosts hosts) : IClassFixture<TwoHosts>
{
    private const string Admin = "/api/v1/admin/pandits";
    private const string Partner = "/api/v1/partner/pandits";
    private static readonly string[] Checks = ["identity_seen", "phone_confirmed", "conversation_held", "reference_contacted"];
    private static readonly object AllPassed = new { checks = Checks.Select(check => new { check, passed = true }).ToArray() };

    /// <summary>Every endpoint, with a body that would be accepted and the kind of version that it needs.</summary>
    private static readonly (string Method, string Route, object? Body, char? Version)[] AdminEndpoints =
    [
        ("GET", "", null, null), ("POST", "", NewPandit(), null), ("GET", "/{panditId:guid}", null, null), ("PUT", "/{panditId:guid}/profile", NewPandit("Changed"), 'd'),
        ("POST", "/{panditId:guid}/verification/verify", AllPassed, 'd'), ("POST", "/{panditId:guid}/verification/reject", new { reason = "identity_not_confirmed" }, 'd'),
        ("POST", "/{panditId:guid}/verification/revoke", new { reason = "quality_concern" }, 'd'), ("POST", "/{panditId:guid}/verification/reopen", null, 'd'),
        ("GET", "/{panditId:guid}/verifications", null, null), ("POST", "/{panditId:guid}/activate", null, 'v'), ("POST", "/{panditId:guid}/deactivate", new { reason = "quality_concern" }, 'v'),
        ("GET", "/{panditId:guid}/members", null, null), ("POST", "/{panditId:guid}/members", new { userId = Guid.NewGuid() }, null),
        ("POST", "/{panditId:guid}/members/{membershipId:guid}/revoke", null, 'm'), ("POST", "/{panditId:guid}/members/{membershipId:guid}/restore", null, 'm'),
        ("POST", "/{panditId:guid}/members/{membershipId:guid}/replace", new { userId = Guid.NewGuid() }, 'm')
    ];

    private static object NewPandit(string displayName = "Pandit Asha Joshi", object? languages = null, object? experienceYears = null, string? description = "Vedic poojas at home", string? city = "Pune") =>
        new { legalName = "Asha Ramesh Joshi", displayName, description, experienceYears = experienceYears ?? 12, city, state = "Maharashtra", languages = languages ?? new[] { "Marathi", "Sanskrit" } };

    private static string[] Two(string first, string second) => [first, second];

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
    private static string Id(JsonElement resource) => resource.GetProperty("id").GetString()!;
    private static string Status(JsonElement pandit, string part) => pandit.GetProperty(part).GetProperty("status").GetString()!;
    private static string[] Missing(JsonElement pandit) => [.. pandit.GetProperty("missing").EnumerateArray().Select(code => code.GetString()!)];

    private async Task<string> AdministratorAsync() => (await hosts.Staff.SignInAsync(RoleCodes.Admin)).Token;

    /// <summary>A session of the admin API for an account without any role. The token claims to be an administrator: the server must not believe it.</summary>
    private async Task<(Guid Id, string Token)> PersonAsync()
    {
        var (id, _) = await hosts.Staff.SeedUserAsync(true);
        return (id, (await hosts.Staff.MintAsync(id, [RoleCodes.Admin, RoleCodes.PoojaShop])).Token);
    }

    private sealed record World(string Id, string Membership, Guid User, string Token);

    /// <summary>A Pandit with a linked account, not yet verified.</summary>
    private async Task<World> LinkedAsync(string admin)
    {
        var id = Id(await OkAsync("POST", Admin, admin, NewPandit()));
        var (user, token) = await PersonAsync();
        return new World(id, Id(await OkAsync("POST", $"{Admin}/{id}/members", admin, new { userId = user })), user, token);
    }

    private async Task<JsonElement> DecideAsync(string admin, string pandit, string action, object? body = null)
    {
        var current = await OkAsync("GET", $"{Admin}/{pandit}", admin);
        return await OkAsync("POST", $"{Admin}/{pandit}/{action}", admin, body, Quote(action.StartsWith("verification", StringComparison.Ordinal) ? current : current.GetProperty("provider")));
    }

    private async Task<string> MemberVersionAsync(string admin, World world) =>
        Quote((await OkAsync("GET", $"{Admin}/{world.Id}/members", admin)).EnumerateArray().Single(member => Id(member) == world.Membership));

    private async Task<string[]> AuditAsync(string target)
    {
        await using var connection = await hosts.Database.OpenAsync();
        return [.. (await ShopMigrationKit.RowsAsync(connection, $"SELECT `Action`, `Outcome`, COALESCE(`Reason`, '') FROM `admin_audit_events` WHERE `TargetId` = '{target}' ORDER BY `OccurredAtUtc`, `Id`")).Select(row => string.Join(' ', row).TrimEnd())];
    }

    [Fact]
    public void TheEndpoints_AreExactlyTheKnownOnes_EachWithItsOwnPolicyOnly_AndTheCustomerApiHasNone()
    {
        static IEnumerable<string> Found(IServiceProvider services) => services.GetServices<EndpointDataSource>().SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText!.Contains("pandits", StringComparison.Ordinal))
            .Select(endpoint => $"{endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single()} {endpoint.RoutePattern.RawText} {string.Join(',', endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(data => data.Policy + data.Roles))}");
        var expected = AdminEndpoints.Select(known => $"{known.Method} api/v1/admin/pandits{known.Route} {AdminAuthorization.AdminOnly}")
            .Append($"GET api/v1/partner/pandits {AdminAuthorization.PanditPartner}").Append($"GET api/v1/partner/pandits/{{panditId:guid}} {AdminAuthorization.PanditPartner}")
            // Tested on their own.
            .Concat(PanditScheduleApiMySqlTests.KnownEndpoints).Concat(PoojaBookingApiMySqlTests.KnownPanditEndpoints);
        Assert.Equal(expected.Order(StringComparer.Ordinal), Found(hosts.Admin.Services).Order(StringComparer.Ordinal));
    }

    /// <summary>From the first entry to a working provider and back, with every answer, the history and the audit.</summary>
    [Fact]
    public async Task APandit_IsCreated_Linked_Verified_Activated_AndRevoked_EachStepSeparately()
    {
        var admin = await AdministratorAsync();
        var reply = await SendAsync("POST", Admin, admin, NewPandit(" Pandit Asha Joshi "));
        Assert.Equal(HttpStatusCode.Created, reply.Status);
        var created = reply.Body;
        var id = Id(created);
        Assert.Equal(("inactive", "pending"), (Status(created, "provider"), Status(created, "verification")));
        Assert.Equal(["provider_inactive", "not_verified", "no_active_member"], Missing(created));
        Assert.Equal((Quote(created), "Pandit Asha Joshi"), (reply.ETag, created.GetProperty("profile").GetProperty("displayName").GetString()));

        // Neither verified nor activated without an account.
        await RefusedAsync(HttpStatusCode.Conflict, "account_required", "POST", $"{Admin}/{id}/verification/verify", admin, AllPassed, Quote(created));
        await RefusedAsync(HttpStatusCode.Conflict, "verification_required", "POST", $"{Admin}/{id}/activate", admin, null, Quote(created.GetProperty("provider")));
        var (user, token) = await PersonAsync();
        var membership = await OkAsync("POST", $"{Admin}/{id}/members", admin, new { userId = user });
        Assert.Equal(("active", user), (membership.GetProperty("status").GetString(), membership.GetProperty("userId").GetGuid()));
        // A link alone changes neither of the other two states.
        Assert.Equal(["provider_inactive", "not_verified"], Missing(await OkAsync("GET", $"{Admin}/{id}", admin)));

        await RefusedAsync(HttpStatusCode.BadRequest, "verification_checks_incomplete", "POST", $"{Admin}/{id}/verification/verify", admin, new { checks = new[] { new { check = "identity_seen", passed = true } } }, Quote(created));
        var verified = await DecideAsync(admin, id, "verification/verify", new { checks = Checks.Select(check => new { check, passed = true }), note = "Met on 2026-12-30" });
        Assert.Equal(("inactive", "verified"), (Status(verified, "provider"), Status(verified, "verification")));
        Assert.Equal(JsonValueKind.String, verified.GetProperty("verification").GetProperty("verifiedAtUtc").ValueKind);
        var active = await DecideAsync(admin, id, "activate");
        Assert.Equal(("active", 0), (Status(active, "provider"), Missing(active).Length));
        Assert.Equal("active", (await OkAsync("GET", $"{Partner}/{id}", token)).GetProperty("providerStatus").GetString());

        // Taking the verification away leaves the provider's own status alone, and it is not ready any more.
        var revoked = await DecideAsync(admin, id, "verification/revoke", new { reason = "information_incorrect", note = "Reference withdrew" });
        Assert.Equal(("active", "revoked", JsonValueKind.Null), (Status(revoked, "provider"), Status(revoked, "verification"), revoked.GetProperty("verification").GetProperty("verifiedAtUtc").ValueKind));
        Assert.Equal(["not_verified"], Missing(revoked));
        await RefusedAsync(HttpStatusCode.Conflict, "verification_status_conflict", "POST", $"{Admin}/{id}/verification/verify", admin, AllPassed, Quote(revoked));
        await DecideAsync(admin, id, "verification/reopen");
        await DecideAsync(admin, id, "verification/reject", new { reason = "reference_not_confirmed", checks = new[] { new { check = "reference_contacted", passed = false } } });
        var ended = await DecideAsync(admin, id, "deactivate", new { reason = "other", note = "Moved abroad" });
        Assert.Equal(("inactive", "other", "Moved abroad"), (Status(ended, "provider"), ended.GetProperty("provider").GetProperty("deactivation").GetProperty("reason").GetString(), ended.GetProperty("provider").GetProperty("deactivation").GetProperty("note").GetString()));

        var history = (await OkAsync("GET", $"{Admin}/{id}/verifications", admin)).EnumerateArray().ToArray();
        Assert.Equal([1, 2, 3, 4, 5], history.Select(step => step.GetProperty("number").GetInt32()));
        Assert.Equal([null, "pending", "verified", "revoked", "pending"], history.Select(step => step.GetProperty("fromStatus").GetString()));
        Assert.Equal(["pending", "verified", "revoked", "pending", "rejected"], history.Select(step => step.GetProperty("toStatus").GetString()));
        Assert.Equal(Checks, history[1].GetProperty("checks").EnumerateArray().Where(check => check.GetProperty("passed").GetBoolean()).Select(check => check.GetProperty("check").GetString()!));
        Assert.Equal(("Met on 2026-12-30", "information_incorrect"), (history[1].GetProperty("note").GetString(), history[2].GetProperty("reason").GetString()));

        Assert.Equal(["pandit.create Succeeded", "pandit.verification.verify Denied account_required", "pandit.provider.activate Denied verification_required", "pandit.verification.verify Succeeded", "pandit.provider.activate Succeeded",
            "pandit.verification.revoke Succeeded", "pandit.verification.verify Denied verification_status_conflict", "pandit.verification.reopen Succeeded", "pandit.verification.reject Succeeded", "pandit.provider.deactivate Succeeded"], await AuditAsync(id));
        Assert.Equal(["pandit.member.link Succeeded"], await AuditAsync(Id(membership)));
        // The audit has codes and ids, never names, descriptions or notes.
        await using var connection = await hosts.Database.OpenAsync();
        var changes = string.Concat((await ShopMigrationKit.RowsAsync(connection, $"SELECT COALESCE(CAST(`Changes` AS CHAR), '') FROM `admin_audit_events` WHERE `TargetId` IN ('{id}', '{Id(membership)}')")).Select(row => row[0]));
        Assert.Contains("check.identity_seen", changes, StringComparison.Ordinal);
        foreach (var text in new[] { "Asha", "Vedic", "Met on", "withdrew", "abroad" }) Assert.DoesNotContain(text, changes, StringComparison.Ordinal);
    }

    /// <summary>A real Pandit with current versions, so that nothing but the policy can be the reason for the refusal.</summary>
    [Fact]
    public async Task EveryAdministratorEndpoint_IsRefused_ToEverybodyElse_AlsoToThePanditItself()
    {
        var admin = await AdministratorAsync();
        var world = await LinkedAsync(admin);
        var (_, shopOwner) = await hosts.Staff.SignInAsync(RoleCodes.PoojaShop);
        var customer = await hosts.NewCustomerAsync();
        var before = await StateAsync();
        foreach (var endpoint in AdminEndpoints)
        {
            var url = Admin + endpoint.Route.Replace("{panditId:guid}", world.Id, StringComparison.Ordinal).Replace("{membershipId:guid}", world.Membership, StringComparison.Ordinal);
            var version = await VersionAsync(admin, world, endpoint.Version);
            foreach (var (name, token, expected) in new (string, string?, HttpStatusCode)[]
                     {
                         ("the Pandit", world.Token, HttpStatusCode.Forbidden), ("shop owner", shopOwner, HttpStatusCode.Forbidden), ("anonymous", null, HttpStatusCode.Unauthorized), ("customer app", customer.Token, HttpStatusCode.Unauthorized)
                     })
            {
                var reply = await SendAsync(endpoint.Method, url, token, endpoint.Body, version);
                Assert.True(reply.Status == expected, $"{endpoint.Method} {endpoint.Route} to {name}: {reply}");
            }
        }
        Assert.Equal(before, await StateAsync());

        async Task<string> StateAsync()
        {
            await using var connection = await hosts.Database.OpenAsync();
            return await ShopMigrationKit.ScalarAsync(connection, "SELECT CONCAT_WS('|', (SELECT COUNT(*) FROM `pandits`), (SELECT SUM(`Version`) FROM `pandits`), (SELECT SUM(`Version`) FROM `service_providers`), (SELECT SUM(`Version`) FROM `partner_memberships`), (SELECT COUNT(*) FROM `pandit_verifications`))");
        }
    }

    private async Task<string?> VersionAsync(string admin, World world, char? kind)
    {
        if (kind is null) return null;
        if (kind == 'm') return await MemberVersionAsync(admin, world);
        var pandit = await OkAsync("GET", $"{Admin}/{world.Id}", admin);
        return Quote(kind == 'd' ? pandit : pandit.GetProperty("provider"));
    }

    [Fact]
    public async Task EveryChange_NeedsTheCurrentVersionOfTheRightKind()
    {
        var admin = await AdministratorAsync();
        var world = await LinkedAsync(admin);
        foreach (var endpoint in AdminEndpoints.Where(endpoint => endpoint.Version is not null))
        {
            var url = Admin + endpoint.Route.Replace("{panditId:guid}", world.Id, StringComparison.Ordinal).Replace("{membershipId:guid}", world.Membership, StringComparison.Ordinal);
            await RefusedAsync(HttpStatusCode.PreconditionRequired, "precondition_required", endpoint.Method, url, admin, endpoint.Body);
            foreach (var wrong in new[] { "\"x\"", "*", $"\"{(endpoint.Version == 'd' ? 'v' : 'd')}1-1\"", $"\"{endpoint.Version}1-0\"" })
                await RefusedAsync(HttpStatusCode.BadRequest, "if_match_invalid", endpoint.Method, url, admin, endpoint.Body, wrong);
            await RefusedAsync(HttpStatusCode.PreconditionFailed, "version_mismatch", endpoint.Method, url, admin, endpoint.Body, $"\"{endpoint.Version}1-99\"");
        }
    }

    [Fact]
    public async Task APandit_SeesOnlyTheOwnProvider_WithoutAnythingInternal_AndOnlyWhileTheMembershipIsActive()
    {
        var admin = await AdministratorAsync();
        var (own, other) = (await LinkedAsync(admin), await LinkedAsync(admin));
        await DecideAsync(admin, own.Id, "verification/reject", new { reason = "other", note = "Secret remark" });

        var seen = await OkAsync("GET", $"{Partner}/{own.Id}", own.Token);
        Assert.Equal(["id", "profile", "providerStatus", "verificationStatus", "membershipStatus", "missing"], seen.EnumerateObject().Select(property => property.Name));
        Assert.Equal(("rejected", "inactive"), (seen.GetProperty("verificationStatus").GetString(), seen.GetProperty("providerStatus").GetString()));
        Assert.DoesNotContain("Secret", seen.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Ramesh", seen.ToString(), StringComparison.Ordinal);
        Assert.Equal([own.Id], (await OkAsync("GET", Partner, own.Token)).EnumerateArray().Select(Id));

        // Somebody else's Pandit answers exactly like an unknown one, also to an administrator and to an account without any membership.
        var unknown = await SendAsync("GET", $"{Partner}/{Guid.NewGuid()}", own.Token);
        ShopApiDriver.AssertProblem(unknown, HttpStatusCode.NotFound, "pandit_not_found");
        foreach (var token in new[] { other.Token, admin, (await PersonAsync()).Token })
        {
            var reply = await SendAsync("GET", $"{Partner}/{own.Id}", token);
            Assert.Equal((unknown.Status, unknown.Code, unknown.Text("title"), unknown.Text("detail")), (reply.Status, reply.Code, reply.Text("title"), reply.Text("detail")));
        }
        Assert.Empty((await OkAsync("GET", Partner, admin)).EnumerateArray());

        // A membership is no role and opens neither the food nor the shop endpoints.
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync("GET", $"/api/v1/partner/food/businesses/{own.Id}", own.Token)).Status);
        Assert.Empty((await OkAsync("GET", "/api/v1/partner/food/businesses", own.Token)).EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync("GET", "/api/v1/partner/shops", own.Token)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync("GET", "/api/v1/admin/shops", own.Token)).Status);

        // A revocation has effect with the next request, and so has a deactivated account.
        await OkAsync("POST", $"{Admin}/{own.Id}/members/{own.Membership}/revoke", admin, null, await MemberVersionAsync(admin, own));
        ShopApiDriver.AssertProblem(await SendAsync("GET", $"{Partner}/{own.Id}", own.Token), HttpStatusCode.NotFound, "pandit_not_found");
        Assert.Empty((await OkAsync("GET", Partner, own.Token)).EnumerateArray());
        await hosts.Staff.SetAccountActiveAsync(other.User, false);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync("GET", $"{Partner}/{other.Id}", other.Token)).Status);
        Assert.Equal(["provider_inactive", "not_verified", "no_active_member"], Missing(await OkAsync("GET", $"{Admin}/{other.Id}", admin)));
    }

    /// <summary>The account is linked by an administrator, and only then the sign-in of the admin API admits it.</summary>
    [Fact]
    public async Task OnlyALinkedAccount_IsAdmittedToTheSignIn()
    {
        var admin = await AdministratorAsync();
        var (user, phone) = await hosts.Staff.SeedUserAsync(true);
        var (_, unlinkedPhone) = await hosts.Staff.SeedUserAsync(true);
        var id = Id(await OkAsync("POST", Admin, admin, NewPandit()));
        await OkAsync("POST", $"{Admin}/{id}/members", admin, new { userId = user });
        Assert.True(await GetsACodeAsync(phone));
        Assert.False(await GetsACodeAsync(unlinkedPhone));

        async Task<bool> GetsACodeAsync(string number)
        {
            // The answer is the same for both, so it does not tell who is a partner.
            Assert.Equal(HttpStatusCode.Accepted, (await hosts.Staff.SendAsync(HttpMethod.Post, "/api/v1/auth/request-otp", null, new { phoneNumber = number, deviceId = "pandit-device" })).Status);
            return hosts.Admin.Otp.TryGetOtp(number, out _);
        }
    }

    [Fact]
    public async Task AnAdministratorWhoIsOrWasThePandit_NeverDecidesAboutTheOwnVerification()
    {
        var admin = await AdministratorAsync();
        var (selfId, self) = await hosts.Staff.SignInAsync(RoleCodes.Admin);
        var id = Id(await OkAsync("POST", Admin, admin, NewPandit()));
        var membership = await OkAsync("POST", $"{Admin}/{id}/members", self, new { userId = selfId });
        var version = Quote(await OkAsync("GET", $"{Admin}/{id}", admin));
        await RefusedAsync(HttpStatusCode.Forbidden, "verification_own_profile", "POST", $"{Admin}/{id}/verification/verify", self, AllPassed, version);
        // Not after taking the own account away either.
        await OkAsync("POST", $"{Admin}/{id}/members/{Id(membership)}/revoke", self, null, Quote(membership));
        await RefusedAsync(HttpStatusCode.Forbidden, "verification_own_profile", "POST", $"{Admin}/{id}/verification/verify", self, AllPassed, version);
        await OkAsync("POST", $"{Admin}/{id}/members", self, new { userId = (await PersonAsync()).Id });
        await RefusedAsync(HttpStatusCode.Forbidden, "verification_own_profile", "POST", $"{Admin}/{id}/verification/verify", self, AllPassed, version);
        Assert.Equal("verified", Status(await DecideAsync(admin, id, "verification/verify", AllPassed), "verification"));
        await RefusedAsync(HttpStatusCode.Forbidden, "verification_own_profile", "POST", $"{Admin}/{id}/verification/revoke", self, new { reason = "quality_concern" }, "\"d1-2\"");
        Assert.Equal(3, (await AuditAsync(id)).Count(entry => entry == "pandit.verification.verify Denied verification_own_profile"));
    }

    [Fact]
    public async Task TheRulesOfMemberships_Hold()
    {
        var admin = await AdministratorAsync();
        var (first, second) = (await LinkedAsync(admin), await LinkedAsync(admin));
        var link = $"{Admin}/{first.Id}/members";
        var free = await PersonAsync();
        await RefusedAsync(HttpStatusCode.Conflict, "member_exists", "POST", link, admin, new { userId = first.User });
        await RefusedAsync(HttpStatusCode.Conflict, "member_limit_reached", "POST", link, admin, new { userId = free.Id });
        await RefusedAsync(HttpStatusCode.BadRequest, "pandit_request_invalid", "POST", link, admin, new { userId = Guid.Empty });
        await RefusedAsync(HttpStatusCode.BadRequest, "pandit_request_invalid", "POST", link, admin);
        await RefusedAsync(HttpStatusCode.NotFound, "pandit_not_found", "POST", $"{Admin}/{Guid.NewGuid()}/members", admin, new { userId = free.Id });
        // A membership is found only through its own Pandit.
        await RefusedAsync(HttpStatusCode.NotFound, "member_not_found", "POST", $"{link}/{second.Membership}/revoke", admin, null, await MemberVersionAsync(admin, second));
        await RefusedAsync(HttpStatusCode.Conflict, "member_active", "POST", $"{link}/{first.Membership}/restore", admin, null, await MemberVersionAsync(admin, first));

        await OkAsync("POST", $"{link}/{first.Membership}/revoke", admin, null, await MemberVersionAsync(admin, first));
        await RefusedAsync(HttpStatusCode.Conflict, "member_revoked", "POST", $"{link}/{first.Membership}/revoke", admin, null, await MemberVersionAsync(admin, first));
        await RefusedAsync(HttpStatusCode.Conflict, "member_exists", "POST", link, admin, new { userId = first.User });
        await RefusedAsync(HttpStatusCode.Conflict, "account_has_pandit", "POST", link, admin, new { userId = second.User });
        await RefusedAsync(HttpStatusCode.NotFound, "user_not_found", "POST", link, admin, new { userId = Guid.NewGuid() });
        await RefusedAsync(HttpStatusCode.Conflict, "user_inactive", "POST", link, admin, new { userId = (await hosts.Staff.SeedUserAsync(false)).Id });
        Assert.Equal("active", (await OkAsync("POST", $"{link}/{first.Membership}/restore", admin, null, await MemberVersionAsync(admin, first))).GetProperty("status").GetString());

        // The checks were about this account, so nobody else takes the verified profile over.
        await DecideAsync(admin, first.Id, "verification/verify", AllPassed);
        await DecideAsync(admin, first.Id, "activate");
        await RefusedAsync(HttpStatusCode.Conflict, "provider_is_active", "POST", $"{link}/{first.Membership}/revoke", admin, null, await MemberVersionAsync(admin, first));
        await DecideAsync(admin, first.Id, "deactivate", new { reason = "requested_by_pandit" });
        await OkAsync("POST", $"{link}/{first.Membership}/revoke", admin, null, await MemberVersionAsync(admin, first));
        await RefusedAsync(HttpStatusCode.Conflict, "pandit_is_verified", "POST", link, admin, new { userId = free.Id });
        await RefusedAsync(HttpStatusCode.Conflict, "pandit_is_verified", "POST", $"{link}/{first.Membership}/restore", admin, null, await MemberVersionAsync(admin, first));
        await DecideAsync(admin, first.Id, "verification/revoke", new { reason = "requested_by_pandit" });
        await OkAsync("POST", link, admin, new { userId = free.Id });
        Assert.Equal(["active", "revoked"], (await OkAsync("GET", link, admin)).EnumerateArray().Select(member => member.GetProperty("status").GetString()).Order(StringComparer.Ordinal));
        // The earlier account may be linked to another Pandit now.
        var next = Id(await OkAsync("POST", Admin, admin, NewPandit()));
        await OkAsync("POST", $"{Admin}/{next}/members", admin, new { userId = first.User });
    }

    /// <summary>One person with a food business and a Pandit profile: neither gives anything in the other.</summary>
    [Fact]
    public async Task AFoodPartnerAndAPandit_CanBeTheSamePerson_WithoutSharedRights()
    {
        var admin = await AdministratorAsync();
        var (user, token) = await PersonAsync();
        var business = Id(await OkAsync("POST", "/api/v1/admin/food/businesses", admin, new { legalName = "Annapurna LLP", displayName = "Annapurna", contactPhone = "+912012345678", ownerUserId = user }));
        Assert.Empty((await OkAsync("GET", Partner, token)).EnumerateArray());
        await RefusedAsync(HttpStatusCode.NotFound, "pandit_not_found", "GET", $"{Partner}/{business}", token);
        await RefusedAsync(HttpStatusCode.NotFound, "pandit_not_found", "GET", $"{Admin}/{business}", admin);
        var pandit = await OkAsync("POST", Admin, admin, NewPandit());
        await OkAsync("POST", $"{Admin}/{Id(pandit)}/members", admin, new { userId = user });
        Assert.Equal([Id(pandit)], (await OkAsync("GET", Partner, token)).EnumerateArray().Select(Id));
        Assert.Equal([business], (await OkAsync("GET", "/api/v1/partner/food/businesses", token)).EnumerateArray().Select(Id));
        // The organisation of a Pandit is no food business, neither for its member nor for an administrator.
        var organization = Id(pandit.GetProperty("provider"));
        await RefusedAsync(HttpStatusCode.NotFound, "business_not_found", "GET", $"/api/v1/partner/food/businesses/{organization}", token);
        await RefusedAsync(HttpStatusCode.NotFound, "business_not_found", "GET", $"/api/v1/admin/food/businesses/{organization}/members", admin);
    }

    /// <summary>The customer API stays as it was: the old catalogue is served, and nothing of a real Pandit.</summary>
    [Fact]
    public async Task TheCustomerApi_StillServesTheOldCatalogue_AndNeverARealPandit()
    {
        var admin = await AdministratorAsync();
        var world = await LinkedAsync(admin);
        await DecideAsync(admin, world.Id, "verification/verify", AllPassed);
        await DecideAsync(admin, world.Id, "activate");
        var old = Guid.NewGuid();
        await using (var connection = await hosts.Database.OpenAsync())
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await ShopMigrationKit.ExecuteAsync(connection, transaction, "INSERT INTO `pandits` (`Id`, `DisplayName`, `ExperienceYears`, `City`, `State`, `Languages`, `Rating`, `ReviewCount`, `IsAvailable`, `IsActive`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
                $"VALUES ('{old}', 'Old catalogue', 10, 'Pune', 'Maharashtra', 'Marathi|Hindi', 4.5, 12, 1, 1, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6))");
            await transaction.CommitAsync();
        }
        var customer = await hosts.NewCustomerAsync();
        Task<ApiReply> GetAsync(string url) => ShopApiDriver.SendAsync(hosts.Customers, HttpMethod.Get, url, customer.Token);

        var list = await GetAsync("/api/v1/pandits?pageSize=100");
        var item = Assert.Single(list.Body.GetProperty("items").EnumerateArray());
        Assert.Equal(old.ToString(), Id(item));
        string[] summary = ["id", "displayName", "imageUrl", "shortDescription", "experienceYears", "city", "state", "languages", "rating", "reviewCount", "isAvailable", "primaryServiceName", "startingPrice", "currency"];
        Assert.Equal(summary, item.EnumerateObject().Select(property => property.Name));
        var details = await GetAsync($"/api/v1/pandits/{old}");
        Assert.Equal(HttpStatusCode.OK, details.Status);
        Assert.DoesNotContain("erif", details.Body.ToString(), StringComparison.Ordinal);
        foreach (var url in new[] { $"/api/v1/pandits/{world.Id}", $"/api/v1/pandits/{world.Id}/services" }) Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(url)).Status);
        foreach (var url in new[] { $"{Admin}/{world.Id}", Partner, $"{Partner}/{world.Id}" }) Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(url)).Status);
        // An administrator does not reach a row of the old catalogue as if it were a real Pandit.
        foreach (var route in new[] { "", "/verifications", "/members" }) await RefusedAsync(HttpStatusCode.NotFound, "pandit_not_found", "GET", $"{Admin}/{old}{route}", admin);
        await RefusedAsync(HttpStatusCode.NotFound, "pandit_not_found", "POST", $"{Admin}/{old}/verification/verify", admin, AllPassed, "\"d1-1\"");
    }

    [Fact]
    public async Task InvalidRequests_NameTheField_AndPrivateNumbersAreRefused()
    {
        var admin = await AdministratorAsync();
        foreach (var (field, body) in new (string, object)[]
                 {
                     ("displayName", NewPandit("  ")), ("displayName", NewPandit(new string('x', 201))), ("displayName", NewPandit("a\nb")), ("city", NewPandit(city: null)), ("experienceYears", NewPandit(experienceYears: -1)),
                     ("experienceYears", NewPandit(experienceYears: 81)), ("languages", NewPandit(languages: Array.Empty<string>())), ("languages", NewPandit(languages: Two("Hindi", "hindi"))),
                     ("languages", NewPandit(languages: Two("Hindi|Marathi", "Hindi"))), ("languages", NewPandit(languages: Enumerable.Range(0, 11).Select(i => $"L{i}"))), ("description", NewPandit(description: new string('x', 2001)))
                 })
        {
            var reply = await SendAsync("POST", Admin, admin, body);
            ShopApiDriver.AssertProblem(reply, HttpStatusCode.BadRequest, "pandit_request_invalid");
            Assert.Equal([field], reply.Body.GetProperty("errors").EnumerateObject().Select(error => error.Name));
        }
        await RefusedAsync(HttpStatusCode.BadRequest, "pandit_request_invalid", "POST", Admin, admin);
        await RefusedAsync(HttpStatusCode.BadRequest, "pandit_request_invalid", "POST", Admin, admin, NewPandit(experienceYears: "many"));
        foreach (var text in new[] { "Aadhaar 1234 5678 9012", "PAN ABCDE1234F", "Call 98765 43210", "asha@example.com" })
        {
            var reply = await SendAsync("POST", Admin, admin, NewPandit(description: text));
            ShopApiDriver.AssertProblem(reply, HttpStatusCode.BadRequest, "private_data_not_allowed");
            Assert.DoesNotContain(text, reply.Body.ToString(), StringComparison.Ordinal);
        }

        var world = await LinkedAsync(admin);
        var version = Quote(await OkAsync("GET", $"{Admin}/{world.Id}", admin));
        async Task DecisionAsync(string code, string action, object? body) => await RefusedAsync(HttpStatusCode.BadRequest, code, "POST", $"{Admin}/{world.Id}/verification/{action}", admin, body, version);
        await DecisionAsync("private_data_not_allowed", "verify", new { checks = Checks.Select(check => new { check, passed = true }), note = "Card 1234.5678.9012" });
        await DecisionAsync("pandit_request_invalid", "verify", new { checks = new[] { new { check = "aadhaar_copy", passed = true } } });
        await DecisionAsync("pandit_request_invalid", "verify", new { checks = new[] { new { check = "identity_seen" } } });
        await DecisionAsync("verification_checks_incomplete", "verify", null);
        await DecisionAsync("pandit_request_invalid", "reject", null);
        await DecisionAsync("pandit_request_invalid", "reject", new { reason = "Other" });
        await DecisionAsync("internal_note_required", "reject", new { reason = "other" });
        await DecisionAsync("internal_note_too_long", "reject", new { reason = "other", note = new string('x', 501) });
        await DecisionAsync("verification_checks_invalid", "reject", new { reason = "other", note = "x", checks = new[] { new { check = "identity_seen", passed = true }, new { check = "identity_seen", passed = false } } });
        Assert.Equal(["pandit.create Succeeded"], await AuditAsync(world.Id));
    }
}
