using System.Net;
using System.Text.Json;
using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;
using static Dharma.Admin.Api.Tests.FoodApiKit;

namespace Dharma.Admin.Api.Tests;

/// <summary>Outlets and licences over HTTP: setting up, opening hours, closures, the pause, activation, and what an expired licence does.</summary>
public sealed class FoodOutletApiTests(AdminApiFactory factory) : IClassFixture<AdminApiFactory>
{
    [Fact]
    public async Task AnOwner_CreatesOutletsOfBothKinds_AsDrafts()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApplyAsync();
        foreach (var kind in new[] { "restaurant", "cloud_kitchen" })
        {
            var reply = await kit.SendAsync(HttpMethod.Post, $"{PartnerRoot}/businesses/{business}/outlets", owner, Outlet(kind));
            Assert.Equal((HttpStatusCode.Created, "\"o1-1\"", business), (reply.Status, reply.ETag, reply.Text("businessId")));
            var outlet = reply.Body.GetProperty("outlet");
            Assert.Equal((kind, "draft", "pending_approval", "Asia/Kolkata"), (Text(outlet, "kind"), Text(outlet, "status"), Text(outlet, "businessStatus"), Text(outlet.GetProperty("profile"), "timeZoneId")));
            Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (outlet.GetProperty("services").ValueKind, outlet.GetProperty("hours").ValueKind));
            Assert.Equal(reply.Body.ToString(), (await kit.GetAsync($"{PartnerRoot}/outlets/{Id(reply.Body)}", owner)).ToString());
            var record = Assert.Single(kit.Audit(Id(reply.Body)));
            Assert.Equal(("food.outlet.create", owner.Id), (record.Action, record.Actor.UserId));
        }
        Assert.Equal(2, (await kit.GetAsync($"{PartnerRoot}/businesses/{business}/outlets", owner)).GetArrayLength());
        var url = $"{PartnerRoot}/businesses/{business}/outlets";
        foreach (var body in new object?[] { null, Outlet("bakery"), Outlet("Restaurant"), Outlet(name: " ") }) await kit.RefusedAsync(HttpStatusCode.BadRequest, "food_request_invalid", HttpMethod.Post, url, owner, body);
        await kit.DecideAsync(business, "approve");
        await kit.DecideAsync(business, "suspend");
        await kit.RefusedAsync(HttpStatusCode.Conflict, "business_status_conflict", HttpMethod.Post, url, owner, Outlet());
    }

    [Fact]
    public async Task MembersOfARejectedBusiness_MayOnlyRead()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApplyAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        await kit.DecideAsync(business, "reject", new { reason = "not_eligible" });
        await kit.GetAsync($"{PartnerRoot}/outlets/{outlet}", owner);
        await kit.RefusedAsync(HttpStatusCode.Conflict, "business_status_conflict", HttpMethod.Put, $"{PartnerRoot}/outlets/{outlet}/hours", owner, AllWeek, "\"o1-1\"");
        await kit.RefusedAsync(HttpStatusCode.Conflict, "business_status_conflict", HttpMethod.Post, $"{PartnerRoot}/outlets/{outlet}/pause", owner, null, "\"p1-1\"");
    }

    [Fact]
    public async Task Members_ListOnlyWhatTheyReach()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApplyAsync();
        var (a, b) = (await kit.AddOutletAsync(business, owner, name: "B outlet"), await kit.AddOutletAsync(business, owner, name: "A outlet"));
        var (manager, _) = await kit.MemberAsync(business, "manager", a);
        var (idle, _) = await kit.MemberAsync(business, "kitchen_staff");
        async Task<string[]> ListAsync(FoodUser user) => [.. (await kit.GetAsync($"{PartnerRoot}/businesses/{business}/outlets", user)).EnumerateArray().Select(Id)];
        Assert.Equal([b, a], await ListAsync(owner));
        Assert.Equal([a], await ListAsync(manager));
        Assert.Empty(await ListAsync(idle));
    }

    [Fact]
    public async Task Services_FollowTheKind_AndAllThreeAreSaidExplicitly()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApprovedAsync();
        var (kitchen, restaurant) = (await kit.AddOutletAsync(business, owner, "cloud_kitchen"), await kit.AddOutletAsync(business, owner));
        var url = $"{PartnerRoot}/outlets/{kitchen}/services";
        await kit.RefusedAsync(HttpStatusCode.BadRequest, "cloud_kitchen_dine_in", HttpMethod.Put, url, owner, new { dineIn = true, takeaway = true, delivery = true }, "\"o1-1\"");
        await kit.RefusedAsync(HttpStatusCode.BadRequest, "outlet_no_service", HttpMethod.Put, url, owner, new { dineIn = false, takeaway = false, delivery = false }, "\"o1-1\"");
        await kit.RefusedAsync(HttpStatusCode.BadRequest, "food_request_invalid", HttpMethod.Put, url, owner, new { takeaway = true, delivery = true }, "\"o1-1\"");
        await kit.OkAsync(HttpMethod.Put, url, owner, new { dineIn = false, takeaway = false, delivery = true }, "\"o1-1\"");

        // Dine-in only: customers can find it, but it takes no order.
        await kit.OpenAsync(restaurant);
        var changed = await kit.OkAsync(HttpMethod.Put, $"{PartnerRoot}/outlets/{restaurant}/services", owner, new { dineIn = true, takeaway = false, delivery = false }, await kit.OutletVersionAsync(restaurant));
        Assert.Equal((true, "fulfilment_not_offered", "fulfilment_not_offered"), Orders(changed));
    }

    [Fact]
    public async Task APartner_ChangesContactAndDescription_ButNotWhatTheLicenceIsComparedWith()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApplyAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        var changed = await kit.OkAsync(HttpMethod.Put, $"{PartnerRoot}/outlets/{outlet}/contact", owner,
            new { contactPhone = "+912077777777", description = "Now with sweets", name = "Hijacked", addressLine1 = "Elsewhere", timeZoneId = "UTC", status = "active" }, "\"o1-1\"");
        var profile = changed.GetProperty("outlet").GetProperty("profile");
        Assert.Equal(("+912077777777", "Now with sweets", "Annapurna Kothrud", "1 Temple Road", "Asia/Kolkata", "draft"), (Text(profile, "contactPhone"), Text(profile, "description"), Text(profile, "name"),
            Text(profile, "addressLine1"), Text(profile, "timeZoneId"), Text(changed.GetProperty("outlet"), "status")));
        // An administrator may correct them.
        var corrected = await kit.OutletPutAsync(outlet, new { name = "Annapurna Baner", contactPhone = "+912077777777", addressLine1 = "2 Hill Road", city = "Pune", state = "MH", postalCode = "411045", country = "in", timeZoneId = "Asia/Kolkata" });
        Assert.Equal(("Annapurna Baner", "IN"), (Text(corrected.GetProperty("outlet").GetProperty("profile"), "name"), Text(corrected.GetProperty("outlet").GetProperty("profile"), "country")));
        await kit.RefusedAsync(HttpStatusCode.BadRequest, "time_zone_unknown", HttpMethod.Put, $"{AdminRoot}/outlets/{outlet}", kit.Admin,
            new { name = "A", contactPhone = "+912077777777", addressLine1 = "2", city = "P", state = "MH", postalCode = "4", country = "IN", timeZoneId = "India Standard Time" }, "\"o1-3\"");
    }

    [Fact]
    public async Task OpeningHours_AreTheWholeWeek_AndInvalidOnesNameTheField()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApplyAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        var url = $"{PartnerRoot}/outlets/{outlet}/hours";
        static object Week(params (string, string, string)[] periods) => new { periods = periods.Select(period => new { day = period.Item1, opensAt = period.Item2, closesAt = period.Item3 }).ToArray() };
        foreach (var (body, code, field) in new (object?, string, string?)[]
        {
            (null, "food_request_invalid", "periods"), (new { }, "food_request_invalid", "periods"), (new { periods = new object?[] { null } }, "food_request_invalid", "periods[0].day"),
            (Week(("monday", "09:00", "17:00"), ("Tuesday", "09:00", "17:00")), "food_request_invalid", "periods[1].day"), (Week(("monday", "9:00", "17:00")), "food_request_invalid", "periods[0].opensAt"),
            (Week(("monday", "09:00", "24:00")), "food_request_invalid", "periods[0].closesAt"), (Week([.. Enumerable.Repeat(("monday", "09:00", "10:00"), 71)]), "food_request_invalid", "periods"),
            (Week(("monday", "09:00", "09:00")), "opening_period_invalid", null), (Week(("monday", "09:00", "17:00"), ("monday", "16:00", "18:00")), "opening_periods_overlap", null)
        })
        {
            var reply = await kit.RefusedAsync(HttpStatusCode.BadRequest, code, HttpMethod.Put, url, owner, body, "\"o1-1\"");
            if (field is not null) Assert.True(reply.Body.GetProperty("errors").TryGetProperty(field, out _), reply.ToString());
        }
        await kit.OkAsync(HttpMethod.Put, url, owner, Week(("monday", "09:00", "14:00"), ("sunday", "18:00", "02:00")), "\"o1-1\"");
        var stored = (await kit.GetAsync($"{PartnerRoot}/outlets/{outlet}", owner)).GetProperty("outlet").GetProperty("hours").EnumerateArray().Select(period => $"{Text(period, "day")} {Text(period, "opensAt")}-{Text(period, "closesAt")}");
        Assert.Equal(["sunday 18:00-02:00", "monday 09:00-14:00"], stored);
    }

    [Fact]
    public async Task AClosure_ClosesTheOutlet_UntilItIsCancelled()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApprovedAsync();
        var (outlet, other) = (await kit.AddOutletAsync(business, owner), await kit.AddOutletAsync(business, owner));
        await kit.OpenAsync(outlet);
        var url = $"{PartnerRoot}/outlets/{outlet}/closures";
        var version = await kit.OutletVersionAsync(outlet);
        foreach (var (starts, ends, code) in new[]
        {
            ("2026-01-01T00:00:00", "2090-01-01T00:00:00Z", "food_request_invalid"), ("2026-01-01T00:00:00Z", null, "food_request_invalid"), ("2090-01-02T00:00:00Z", "2090-01-01T00:00:00Z", "closure_invalid")
        })
            await kit.RefusedAsync(HttpStatusCode.BadRequest, code, HttpMethod.Post, url, owner, new { startsAt = starts, endsAt = ends }, version);
        await kit.RefusedAsync(HttpStatusCode.Conflict, "closure_ended", HttpMethod.Post, url, owner, new { startsAt = "2020-01-01T00:00:00Z", endsAt = "2020-01-02T00:00:00Z" }, version);

        var closed = await kit.OkAsync(HttpMethod.Post, url, owner, new { startsAt = "2020-01-01T05:30:00+05:30", endsAt = "2090-01-01T00:00:00Z", reason = "Holiday" }, version);
        var closure = Assert.Single(closed.GetProperty("outlet").GetProperty("closures").EnumerateArray());
        Assert.Equal(("Holiday", new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero)), (Text(closure, "reason"), closure.GetProperty("startsAtUtc").GetDateTimeOffset()));
        Assert.Equal((true, "temporarily_closed", "temporarily_closed"), Orders(closed));
        // A closure is found only at its own outlet.
        await kit.RefusedAsync(HttpStatusCode.NotFound, "closure_not_found", HttpMethod.Post, $"{PartnerRoot}/outlets/{other}/closures/{Id(closure)}/cancel", owner, null, "\"o1-1\"");
        var open = await kit.OkAsync(HttpMethod.Post, $"{url}/{Id(closure)}/cancel", owner, null, Version(closed));
        Assert.Equal((0, "accepted"), (open.GetProperty("outlet").GetProperty("closures").GetArrayLength(), Orders(open).Item2));
        await kit.RefusedAsync(HttpStatusCode.Conflict, "closure_cancelled", HttpMethod.Post, $"{url}/{Id(closure)}/cancel", owner, null, Version(open));
    }

    [Fact]
    public async Task AnOutdatedPauseOrResume_NeverReplacesANewerOne_AndShowsTheCurrentPause()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApprovedAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        await kit.OpenAsync(outlet);
        var (cook, _) = await kit.MemberAsync(business, "kitchen_staff", outlet);
        var url = $"{PartnerRoot}/outlets/{outlet}";
        var (settings, first) = (await kit.OutletVersionAsync(outlet), await kit.PauseVersionAsync(outlet));

        var paused = await kit.SendAsync(HttpMethod.Post, url + "/pause", cook, null, first);
        Assert.Equal((HttpStatusCode.OK, "\"p1-2\"", true, JsonValueKind.Null), (paused.Status, paused.ETag, paused.Body.GetProperty("isPaused").GetBoolean(), paused.Body.GetProperty("pausedUntilUtc").ValueKind));
        Assert.Equal("outlet_paused", Orders(await kit.GetAsync(url, owner)).Item2);
        // The owner still sees "open" and wants a short pause: the longer one stays, and the answer shows it.
        foreach (var (action, body) in new (string, object?)[] { ("/pause", new { until = "2090-01-01T00:00:00Z" }), ("/resume", null) })
        {
            var stale = await kit.RefusedAsync(HttpStatusCode.PreconditionFailed, "version_mismatch", HttpMethod.Post, url + action, owner, body, first);
            Assert.Equal(paused.Body.ToString(), stale.Body.GetProperty("currentPause").ToString());
        }
        // The pause does not spoil an open form with settings, and the settings do not touch the pause.
        await kit.OkAsync(HttpMethod.Put, url + "/hours", owner, AllWeek, settings);
        Assert.Equal("\"p1-2\"", await kit.PauseVersionAsync(outlet));

        await kit.RefusedAsync(HttpStatusCode.BadRequest, "food_request_invalid", HttpMethod.Post, url + "/pause", cook, new { until = "tomorrow" }, "\"p1-2\"");
        await kit.RefusedAsync(HttpStatusCode.Conflict, "pause_end_invalid", HttpMethod.Post, url + "/pause", cook, new { until = "2020-01-01T00:00:00Z" }, "\"p1-2\"");
        var resumed = await kit.OkAsync(HttpMethod.Post, url + "/resume", owner, null, "\"p1-2\"");
        Assert.False(resumed.GetProperty("isPaused").GetBoolean());
        await kit.RefusedAsync(HttpStatusCode.Conflict, "outlet_not_paused", HttpMethod.Post, url + "/resume", cook, null, Version(resumed));
        Assert.Equal("accepted", Orders(await kit.GetAsync(url, owner)).Item2);
    }

    [Fact]
    public async Task OfTwentySimultaneousPauses_ExactlyOneWins()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApplyAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        var replies = await Task.WhenAll(Enumerable.Range(1, 20).Select(minute => Task.Run(() =>
            kit.SendAsync(HttpMethod.Post, $"{PartnerRoot}/outlets/{outlet}/pause", owner, new { until = $"2090-01-01T00:{minute:00}:00Z" }, "\"p1-1\""))));
        var winner = Assert.Single(replies, reply => reply.Status == HttpStatusCode.OK);
        Assert.All(replies.Where(reply => reply != winner), reply => Assert.Equal((HttpStatusCode.PreconditionFailed, winner.Body.ToString()), (reply.Status, reply.Body.GetProperty("currentPause").ToString())));
    }

    [Fact]
    public async Task AnActivation_NamesWhatIsMissing_AndOnlyAnAdministratorDecidesAboutOperation()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApplyAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        async Task MissingAsync(string code) => await kit.RefusedAsync(HttpStatusCode.Conflict, code, HttpMethod.Post, $"{AdminRoot}/outlets/{outlet}/activate", kit.Admin, null, await kit.OutletVersionAsync(outlet));
        await MissingAsync("business_not_approved");
        await kit.DecideAsync(business, "approve");
        await MissingAsync("licence_missing");
        await kit.OutletAsync(outlet, HttpMethod.Post, "licence/submit", new { number = "10012345678901", expiresOn = "2090-12-31" });
        await MissingAsync("licence_missing"); // submitted is not verified
        await kit.OutletAsync(outlet, HttpMethod.Post, "licence/accept");
        await MissingAsync("outlet_not_configured");
        await kit.OutletAsync(outlet, HttpMethod.Put, "services", new { dineIn = false, takeaway = true, delivery = false });
        await MissingAsync("outlet_not_configured");
        await kit.OutletAsync(outlet, HttpMethod.Put, "hours", AllWeek);
        var active = await kit.OutletAsync(outlet, HttpMethod.Post, "activate");
        Assert.Equal((true, "accepted", "fulfilment_not_offered"), Orders(active));
        await kit.RefusedAsync(HttpStatusCode.Conflict, "outlet_status_conflict", HttpMethod.Post, $"{AdminRoot}/outlets/{outlet}/activate", kit.Admin, null, Version(active));
        await kit.RefusedAsync(HttpStatusCode.Conflict, "outlet_status_conflict", HttpMethod.Post, $"{AdminRoot}/outlets/{outlet}/archive", kit.Admin, new { reason = "business_closed" }, Version(active));

        await kit.DecideAsync(business, "suspend");
        Assert.Equal((false, "business_suspended", "business_suspended"), Orders(await kit.GetAsync($"{PartnerRoot}/outlets/{outlet}", owner)));
        await kit.DecideAsync(business, "reinstate");
        Assert.Equal((false, "outlet_inactive", "outlet_inactive"), Orders(await kit.OutletAsync(outlet, HttpMethod.Post, "deactivate")));
        // The owner has no such endpoint. An unknown route falls under the default policy of the host (portal roles), therefore 403 and not 404;
        // that the partner routes do not exist is proven by the list of endpoints in FoodEndpointPolicyTests.
        var version = await kit.OutletVersionAsync(outlet);
        foreach (var root in new[] { PartnerRoot, AdminRoot })
            foreach (var action in new[] { "activate", "deactivate", "archive", "licence/submit", "licence/accept", "licence/refuse" })
                Assert.Equal(HttpStatusCode.Forbidden, (await kit.SendAsync(HttpMethod.Post, $"{root}/outlets/{outlet}/{action}", owner, null, version)).Status);
        Assert.Equal(version, await kit.OutletVersionAsync(outlet));
    }

    [Fact]
    public async Task ALicence_IsSubmittedAndVerifiedByTheSameAdministrator_AndBothAreTraceable()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApplyAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        await kit.RefusedAsync(HttpStatusCode.Conflict, "licence_not_submitted", HttpMethod.Post, $"{AdminRoot}/outlets/{outlet}/licence/accept", kit.Admin, null, "\"o1-1\"");
        foreach (var (body, code) in new (object?, string)[]
        {
            (null, "food_request_invalid"), (new { number = "10012345678901" }, "food_request_invalid"), (new { number = "10012345678901", expiresOn = "31-12-2090" }, "food_request_invalid"),
            (new { number = "1001234567890", expiresOn = "2090-12-31" }, "licence_number_invalid")
        })
            await kit.RefusedAsync(HttpStatusCode.BadRequest, code, HttpMethod.Post, $"{AdminRoot}/outlets/{outlet}/licence/submit", kit.Admin, body, "\"o1-1\"");

        var submitted = (await kit.OutletAsync(outlet, HttpMethod.Post, "licence/submit", new { number = "10012345678901", expiresOn = "2090-12-31" })).GetProperty("licence").GetProperty("submitted");
        Assert.Equal((kit.Admin.Id, "2090-12-31"), (submitted.GetProperty("submittedByUserId").GetGuid(), Text(submitted, "expiresOn")));
        var licence = (await kit.OutletAsync(outlet, HttpMethod.Post, "licence/accept")).GetProperty("licence");
        Assert.Equal((kit.Admin.Id, JsonValueKind.Null), (licence.GetProperty("verified").GetProperty("verifiedByUserId").GetGuid(), licence.GetProperty("submitted").ValueKind));

        var history = kit.Audit(outlet).Where(entry => entry.Action.StartsWith("food.licence", StringComparison.Ordinal) && entry.Outcome == AdminAuditOutcome.Succeeded).ToArray();
        Assert.Equal(["food.licence.submit", "food.licence.accept"], history.Select(entry => entry.Action));
        Assert.All(history, entry => Assert.Equal(kit.Admin.Id, entry.Actor.UserId));
        Assert.Equal(("10012345678901 until 2090-12-31", (string?)null), (history[0].After!["licenceSubmitted"], history[0].Before!["licenceSubmitted"]));

        // The partner sees the document, not who reviewed it.
        var seen = (await kit.GetAsync($"{PartnerRoot}/outlets/{outlet}", owner)).GetProperty("licence");
        Assert.Equal("10012345678901", Text(seen.GetProperty("verified"), "number"));
        Assert.DoesNotContain(kit.Admin.Id.ToString(), seen.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("licence_not_found")]
    [InlineData("licence_details_mismatch")]
    [InlineData("licence_not_in_force")]
    [InlineData("licence_expired")]
    public async Task ARefusedRenewal_ShowsItsReason_AndLeavesTheVerifiedLicenceInForce(string reason)
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApprovedAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        await kit.OpenAsync(outlet);
        await kit.OutletAsync(outlet, HttpMethod.Post, "licence/submit", new { number = "20012345678901", expiresOn = "2095-12-31" });
        foreach (var body in new object?[] { null, new { reason = "expired" }, new { reason = reason.ToUpperInvariant() } })
            await kit.RefusedAsync(HttpStatusCode.BadRequest, "food_request_invalid", HttpMethod.Post, $"{AdminRoot}/outlets/{outlet}/licence/refuse", kit.Admin, body, await kit.OutletVersionAsync(outlet));
        var refused = await kit.OutletAsync(outlet, HttpMethod.Post, "licence/refuse", new { reason });
        Assert.Equal((true, "accepted", "accepted"), Orders(refused));
        var seen = (await kit.GetAsync($"{PartnerRoot}/outlets/{outlet}", owner)).GetProperty("licence");
        Assert.Equal((reason, "10012345678901", JsonValueKind.Null), (Text(seen.GetProperty("lastRefusal"), "reason"), Text(seen.GetProperty("verified"), "number"), seen.GetProperty("inReview").ValueKind));
        var record = Assert.Single(kit.Audit(outlet), entry => entry.Action == "food.licence.refuse" && entry.Outcome == AdminAuditOutcome.Succeeded);
        Assert.Equal((kit.Admin.Id, reason), (record.Actor.UserId, record.After!["licenceRefusal"]));
    }

    [Fact]
    public async Task AnOutletWithAnExpiredLicence_StaysFindable_ButTakesNoOrders_UntilTheRenewalIsAccepted()
    {
        var kit = await CreateAsync(factory);
        var (business, owner) = await kit.ApprovedAsync();
        var outlet = await kit.AddOutletAsync(business, owner);
        await kit.OpenAsync(outlet);
        factory.Food.Rewrite(Guid.Parse(outlet), stored => stored with
        {
            Operation = stored.Operation with { Licence = OutletLicence.Restore(VerifiedLicence.Restore(new FssaiLicence("10012345678901", new DateOnly(2025, 12, 31)), kit.Admin.Id, DateTimeOffset.UnixEpoch), null, null) }
        });
        var expired = await kit.GetAsync($"{PartnerRoot}/outlets/{outlet}", owner);
        Assert.Equal((true, "licence_expired", "licence_expired", "active"), (Orders(expired).Item1, Orders(expired).Item2, Orders(expired).Item3, Text(expired.GetProperty("outlet"), "status")));
        await kit.OutletAsync(outlet, HttpMethod.Post, "licence/submit", new { number = "10012345678901", expiresOn = "2025-12-31" });
        await kit.RefusedAsync(HttpStatusCode.Conflict, "licence_expired", HttpMethod.Post, $"{AdminRoot}/outlets/{outlet}/licence/accept", kit.Admin, null, await kit.OutletVersionAsync(outlet));
        await kit.OutletAsync(outlet, HttpMethod.Post, "licence/submit", new { number = "10012345678901", expiresOn = "2090-12-31" });
        Assert.Equal((true, "accepted", "accepted"), Orders(await kit.OutletAsync(outlet, HttpMethod.Post, "licence/accept")));
    }

    private static (bool, string?, string?) Orders(JsonElement body)
    {
        var orders = body.GetProperty("outlet").GetProperty("orders");
        return (orders.GetProperty("isDiscoverable").GetBoolean(), Text(orders, "takeaway"), Text(orders, "delivery"));
    }

    private static string? Text(JsonElement body, string property) => body.GetProperty(property).GetString();
}
