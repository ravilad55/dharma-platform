using System.Net;
using System.Text.Json;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Application;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Admin.Api.Tests;

/// <summary>The Pooja catalogue over HTTP, on the real admin and customer hosts and one isolated MySQL database: from a draft to what customers see.</summary>
public sealed class PoojaCatalogueApiMySqlTests(TwoHosts hosts) : IClassFixture<TwoHosts>
{
    private const string Poojas = "/api/v1/admin/poojas";
    private const string Categories = "/api/v1/admin/pooja-categories";
    private const string Public = "/api/v1/poojas";

    // ---------------------------------------------------------------- helpers

    private sealed record Item(string Name, bool IsMandatory, string SuppliedBy, string? Description = null, decimal? Quantity = null, string? Unit = null, Guid? ProductId = null);
    private sealed record Charge(string Name, string Description, long AmountMinor);
    private sealed record Body(Guid CategoryId, string Name, string ShortDescription, string Description, string? Instructions, string? LocationNotes, int DurationMinutes, int RequiredPandits, string[] Languages, long BasePriceMinor,
        Charge[] Charges, string SamagriArrangement, Item[] Samagri, int DisplayOrder);

    private static Body Content(Guid category, string name = "Satyanarayan Pooja") => new(category, name, "For the family", "The whole description", "Fast until noon", "A clean room", 150, 2, ["Marathi", "Hindi"], 210_000,
        [new("Flowers", "Fresh flowers", 50_000), new("Prasad", "For twenty guests", 75_050)], "customer", [new("Rice", true, "customer", "Unbroken", 1.5m, "kg"), new("Kalash", true, "pandit"), new("Incense", false, "dharma")], 10);

    private Task<ApiReply> SendAsync(string method, string url, string? token, object? body = null, string? ifMatch = null) => hosts.Staff.SendAsync(new HttpMethod(method), url, token, body, ifMatch);

    private async Task<JsonElement> OkAsync(string method, string url, string token, object? body = null, string? ifMatch = null)
    {
        var reply = await SendAsync(method, url, token, body, ifMatch);
        Assert.True(reply.Status is HttpStatusCode.OK or HttpStatusCode.Created, $"{method} {url}: {reply}");
        return reply.Body;
    }

    private async Task RefusedAsync(HttpStatusCode status, string code, string method, string url, string token, object? body = null, string? ifMatch = null, string? field = null)
    {
        var reply = await SendAsync(method, url, token, body, ifMatch);
        ShopApiDriver.AssertProblem(reply, status, code);
        if (field is not null) Assert.Equal([field], reply.Body.GetProperty("errors").EnumerateObject().Select(error => error.Name));
    }

    private static string Quote(JsonElement resource) => $"\"{resource.GetProperty("version").GetString()}\"";
    private static Guid Id(JsonElement resource) => resource.GetProperty("id").GetGuid();
    private static string? Text(JsonElement resource, string property) => resource.GetProperty(property).GetString();
    private static string[] Names(JsonElement resource) => [.. resource.EnumerateObject().Select(property => property.Name)];

    private async Task<(Guid Id, string Token)> ApproverAsync() => await hosts.Staff.SignInAsync(RoleCodes.Admin, RoleCodes.ContentApprover);
    private async Task<(Guid Id, string Token)> WriterAsync() => await hosts.Staff.SignInAsync(RoleCodes.Admin);

    private async Task<JsonElement> CategoryAsync(string approver, string? name = null, bool active = true)
    {
        var category = await OkAsync("POST", Categories, approver, new { name = name ?? PoojaSql.Unique("Category"), description = "For the home", displayOrder = 1 });
        return active ? await OkAsync("POST", $"{Categories}/{Id(category)}/activate", approver, ifMatch: Quote(category)) : category;
    }

    /// <summary>One step based on the present version.</summary>
    private async Task<JsonElement> StepAsync(string token, Guid pooja, string step, object? body = null)
    {
        var current = await OkAsync("GET", $"{Poojas}/{pooja}", token);
        return await OkAsync(step == "draft" ? "PUT" : "POST", $"{Poojas}/{pooja}/{step}", token, body, Quote(current));
    }

    private async Task<Guid> PublishedAsync(string approver, Body body)
    {
        var id = Id(await OkAsync("POST", Poojas, approver, body));
        await StepAsync(approver, id, "submit");
        await StepAsync(approver, id, "approve");
        await StepAsync(approver, id, "publish", new { revisionNumber = 1 });
        return id;
    }

    private Task<ApiReply> CustomerAsync(TwoHosts.Person customer, string url) => TwoHosts.RequestAsync(hosts.Customers, HttpMethod.Get, url, customer.Token);

    private async Task<string[]> RowsAsync(string sql)
    {
        await using var connection = await hosts.Database.OpenAsync();
        return [.. (await ShopMigrationKit.RowsAsync(connection, sql)).Select(row => string.Join(' ', row).TrimEnd())];
    }

    private Task<string[]> AuditAsync(Guid target) => RowsAsync($"SELECT `Action`, `Outcome`, COALESCE(`Reason`, '') FROM `admin_audit_events` WHERE `TargetId` = '{target}' ORDER BY `OccurredAtUtc`, `Id`");

    // ---------------------------------------------------------------- the whole way

    [Fact]
    public async Task FromADraftToCustomers_AndASecondVersion_ThatReplacesTheFirstOnlyWhenItIsPublished()
    {
        var (writerId, writer) = await WriterAsync();
        var (approverId, approver) = await ApproverAsync();
        var customer = await hosts.NewCustomerAsync();
        var category = Id(await CategoryAsync(approver));
        async Task<ApiReply> SeenAsync(Guid id) => await CustomerAsync(customer, $"{Public}/{id}");

        var created = await SendAsync("POST", Poojas, writer, Content(category));
        Assert.Equal(HttpStatusCode.Created, created.Status);
        Assert.Equal((Quote(created.Body), "never_published", JsonValueKind.Null), (created.ETag, Text(created.Body, "publication"), created.Body.GetProperty("live").ValueKind));
        var id = Id(created.Body);
        var draft = created.Body.GetProperty("working");
        Assert.Equal((1, "draft", writerId, 210_000, "INR", 2, 150), (draft.GetProperty("number").GetInt32(), Text(draft, "status"), draft.GetProperty("createdByUserId").GetGuid(), draft.GetProperty("basePriceMinor").GetInt64(), Text(draft, "currency"),
            draft.GetProperty("requiredPandits").GetInt32(), draft.GetProperty("durationMinutes").GetInt32()));
        // Read again it is the same, in the same order.
        Assert.Equal(created.Body.ToString(), (await OkAsync("GET", $"{Poojas}/{id}", writer)).ToString());
        Assert.Equal(["Rice customer 1.500 kg True", "Kalash pandit   True", "Incense dharma   False"], draft.GetProperty("samagri").EnumerateArray()
            .Select(item => $"{Text(item, "name")} {Text(item, "suppliedBy")} {(item.GetProperty("quantity").ValueKind == JsonValueKind.Null ? "" : item.GetProperty("quantity").GetDecimal().ToString("0.000", System.Globalization.CultureInfo.InvariantCulture))} {Text(item, "unit")} {item.GetProperty("isMandatory").GetBoolean()}"));

        // Nothing is visible before the publication, whatever happens in between.
        foreach (var (step, token) in new[] { ("submit", writer), ("approve", approver) })
        {
            ShopApiDriver.AssertProblem(await SeenAsync(id), HttpStatusCode.NotFound, "pooja_not_found");
            await StepAsync(token, id, step);
        }
        ShopApiDriver.AssertProblem(await SeenAsync(id), HttpStatusCode.NotFound, "pooja_not_found");
        var published = await StepAsync(approver, id, "publish", new { revisionNumber = 1 });
        Assert.Equal(("published", "released", JsonValueKind.Null), (Text(published, "publication"), Text(published.GetProperty("live"), "status"), published.GetProperty("working").ValueKind));

        var first = TwoHosts.AssertOk(await SeenAsync(id)).Body;
        Assert.Equal(["id", "revisionId", "categoryId", "categoryName", "name", "shortDescription", "description", "instructions", "locationNotes", "durationMinutes", "requiredPandits", "languages", "basePriceMinor", "currency",
            "optionalCharges", "samagriArrangement", "samagri"], Names(first));
        Assert.Equal(["id", "name", "description", "amountMinor"], Names(first.GetProperty("optionalCharges")[0]));
        Assert.Equal(["name", "description", "quantity", "unit", "isMandatory", "suppliedBy", "productId"], Names(first.GetProperty("samagri")[0]));
        Assert.Equal((210_000, 75_050, 2, "customer"), (first.GetProperty("basePriceMinor").GetInt64(), first.GetProperty("optionalCharges")[1].GetProperty("amountMinor").GetInt64(), first.GetProperty("requiredPandits").GetInt32(), Text(first, "samagriArrangement")));

        // The second version: customers keep the first one, down to the last character, until the new one is published.
        await StepAsync(writer, id, "revisions");
        await StepAsync(writer, id, "draft", Content(category, "Satyanarayan Katha") with { BasePriceMinor = 250_000, RequiredPandits = 1, Charges = [], Samagri = [new("Rice", true, "dharma")], SamagriArrangement = "dharma" });
        await StepAsync(writer, id, "submit");
        var rejected = await StepAsync(approver, id, "reject", new { note = "Secretnote about the price" });
        Assert.Equal(("rejected", "released", "published"), (Text(rejected.GetProperty("working"), "status"), Text(rejected.GetProperty("live"), "status"), Text(rejected, "publication")));
        await StepAsync(writer, id, "draft", Content(category, "Satyanarayan Katha") with { BasePriceMinor = 240_000, Charges = [] });
        await StepAsync(writer, id, "submit");
        await StepAsync(approver, id, "approve");
        var still = TwoHosts.AssertOk(await SeenAsync(id)).Body;
        Assert.Equal(first.ToString(), still.ToString());
        await StepAsync(approver, id, "publish", new { revisionNumber = 2 });
        var second = TwoHosts.AssertOk(await SeenAsync(id)).Body;
        Assert.Equal(("Satyanarayan Katha", 240_000, 0), (Text(second, "name"), second.GetProperty("basePriceMinor").GetInt64(), second.GetProperty("optionalCharges").GetArrayLength()));
        Assert.NotEqual(first.GetProperty("revisionId").GetGuid(), second.GetProperty("revisionId").GetGuid());

        // Both versions are kept, and the first is unchanged: a later booking can refer to it.
        var revisions = (await OkAsync("GET", $"{Poojas}/{id}/revisions", writer)).EnumerateArray().ToArray();
        Assert.Equal([(1, "released", 210_000L), (2, "released", 240_000L)], revisions.Select(revision => (revision.GetProperty("number").GetInt32(), Text(revision, "status")!, revision.GetProperty("basePriceMinor").GetInt64())));
        Assert.Equal(first.GetProperty("revisionId").GetGuid(), Id(revisions[0]));
        Assert.Equal(draft.GetProperty("samagri").ToString(), revisions[0].GetProperty("samagri").ToString());

        var history = (await OkAsync("GET", $"{Poojas}/{id}/history", writer)).EnumerateArray().ToArray();
        Assert.Equal(["created 1", "submitted 1", "approved 1", "published 1", "revision_started 2", "submitted 2", "rejected 2", "submitted 2", "approved 2", "published 2"], history.Select(entry => $"{Text(entry, "step")} {entry.GetProperty("revisionNumber").GetInt32()}"));
        Assert.Equal((writerId, approverId, "Secretnote about the price"), (history[0].GetProperty("byUserId").GetGuid(), history[2].GetProperty("byUserId").GetGuid(), Text(history[6], "note")));

        // Taken back: gone at once. Then the same version again, without another approval.
        var unpublished = await StepAsync(approver, id, "unpublish", new { note = "Checking" });
        Assert.Equal("unpublished", Text(unpublished, "publication"));
        ShopApiDriver.AssertProblem(await SeenAsync(id), HttpStatusCode.NotFound, "pooja_not_found");
        await StepAsync(approver, id, "publish", new { revisionNumber = 2 });
        Assert.Equal(second.ToString(), TwoHosts.AssertOk(await SeenAsync(id)).Body.ToString());
        await StepAsync(approver, id, "unpublish");
        await StepAsync(approver, id, "archive", new { note = "No longer offered" });
        ShopApiDriver.AssertProblem(await SeenAsync(id), HttpStatusCode.NotFound, "pooja_not_found");

        Assert.Equal(
        [
            "pooja.create Succeeded", "pooja.submit Succeeded", "pooja.approve Succeeded", "pooja.publish Succeeded", "pooja.revision.start Succeeded", "pooja.draft.update Succeeded", "pooja.submit Succeeded", "pooja.reject Succeeded",
            "pooja.draft.update Succeeded", "pooja.submit Succeeded", "pooja.approve Succeeded", "pooja.publish Succeeded", "pooja.unpublish Succeeded", "pooja.publish Succeeded", "pooja.unpublish Succeeded", "pooja.archive Succeeded"
        ], await AuditAsync(id));
        // The audit names fields and prices, and never the texts or the notes.
        var audit = string.Join('\n', await RowsAsync($"SELECT * FROM `admin_audit_events` WHERE `TargetId` = '{id}'"));
        Assert.Contains("changedFields", audit, StringComparison.Ordinal);
        Assert.Contains("250000", audit, StringComparison.Ordinal);
        foreach (var text in new[] { "Secretnote", "Checking", "whole description", "Satyanarayan", "Rice" }) Assert.DoesNotContain(text, audit, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- who may do what

    private static readonly (string Method, string Path, object? Body)[] ApproverOnly =
    [
        ("POST", $"{Categories}", new { name = "x", displayOrder = 1 }), ("PUT", $"{Categories}/{{0}}", new { name = "x", displayOrder = 1 }), ("POST", $"{Categories}/{{0}}/activate", null), ("POST", $"{Categories}/{{0}}/deactivate", null),
        ("POST", $"{Poojas}/{{1}}/approve", null), ("POST", $"{Poojas}/{{1}}/reject", new { note = "x" }), ("POST", $"{Poojas}/{{1}}/publish", new { revisionNumber = 1 }), ("POST", $"{Poojas}/{{1}}/unpublish", null), ("POST", $"{Poojas}/{{1}}/archive", null)
    ];

    [Fact]
    public async Task OnlyAnAdministratorWithTheSecondRole_DecidesWhatCustomersRead()
    {
        var (_, approver) = await ApproverAsync();
        var (_, writer) = await WriterAsync();
        var category = Id(await CategoryAsync(approver));
        var pooja = await OkAsync("POST", Poojas, writer, Content(category));
        pooja = await OkAsync("POST", $"{Poojas}/{Id(pooja)}/submit", writer, ifMatch: Quote(pooja));

        // The role alone, a shop owner with it, and claims that the account does not have: nothing.
        var (roleOnly, _) = await hosts.Staff.SeedUserAsync(true, RoleCodes.ContentApprover);
        var (shopOwner, _) = await hosts.Staff.SeedUserAsync(true, RoleCodes.PoojaShop, RoleCodes.ContentApprover);
        var forged = (await hosts.Staff.MintAsync(roleOnly, [RoleCodes.Admin, RoleCodes.ContentApprover])).Token;
        var owner = (await hosts.Staff.MintAsync(shopOwner, [RoleCodes.Admin, RoleCodes.PoojaShop, RoleCodes.ContentApprover])).Token;
        var before = await RowsAsync("SELECT * FROM `poojas` ORDER BY `Id`");
        foreach (var (method, path, body) in ApproverOnly)
        {
            var url = string.Format(System.Globalization.CultureInfo.InvariantCulture, path, category, Id(pooja));
            foreach (var token in new[] { writer, forged, owner }) Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(method, url, token, body, Quote(pooja))).Status);
            Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(method, url, null, body, Quote(pooja))).Status);
        }
        foreach (var url in new[] { Poojas, Categories, $"{Poojas}/{Id(pooja)}", $"{Poojas}/{Id(pooja)}/revisions", $"{Poojas}/{Id(pooja)}/history" })
            foreach (var token in new[] { forged, owner }) Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync("GET", url, token)).Status);
        Assert.Equal(before, await RowsAsync("SELECT * FROM `poojas` ORDER BY `Id`"));

        // A customer reaches none of it, and an administrator is no customer.
        var customer = await hosts.NewCustomerAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync("GET", Poojas, customer.Token)).Status);
        // Reading what is published needs no sign-in (D17), and a token of the other API counts as none.
        Assert.Equal(HttpStatusCode.OK, (await TwoHosts.RequestAsync(hosts.Customers, HttpMethod.Get, Public, approver)).Status);
        Assert.Equal(HttpStatusCode.OK, (await TwoHosts.RequestAsync(hosts.Customers, HttpMethod.Get, Public, null)).Status);
    }

    [Fact]
    public async Task TheSecondRole_IsGrantedByAnotherAdministrator_AndActsOnTheNextRequest()
    {
        var (_, root) = await WriterAsync();
        var (target, token) = await WriterAsync();
        var category = Id(await CategoryAsync((await ApproverAsync()).Token));
        var pooja = await OkAsync("POST", Poojas, token, Content(category));
        pooja = await OkAsync("POST", $"{Poojas}/{Id(pooja)}/submit", token, ifMatch: Quote(pooja));
        Task<ApiReply> ApproveAsync() => SendAsync("POST", $"{Poojas}/{Id(pooja)}/approve", token, ifMatch: Quote(pooja));
        async Task<string> RolesVersionAsync() => Quote(await OkAsync("GET", $"/api/v1/admin/users/{target}", root));

        Assert.Equal(HttpStatusCode.Forbidden, (await ApproveAsync()).Status);
        ShopApiDriver.AssertProblem(await SendAsync("PUT", $"/api/v1/admin/users/{target}/roles/CONTENT_APPROVER", token, ifMatch: await RolesVersionAsync()), HttpStatusCode.Forbidden, "self_grant_forbidden");
        await OkAsync("PUT", $"/api/v1/admin/users/{target}/roles/CONTENT_APPROVER", root, ifMatch: await RolesVersionAsync());
        Assert.Contains(target, (await OkAsync("GET", "/api/v1/admin/users?role=CONTENT_APPROVER&pageSize=100", root)).GetProperty("items").EnumerateArray().Select(user => Id(user)));
        Assert.Equal(HttpStatusCode.OK, (await ApproveAsync()).Status);
        await OkAsync("DELETE", $"/api/v1/admin/users/{target}/roles/CONTENT_APPROVER", root, ifMatch: await RolesVersionAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await StepReplyAsync(token, Id(pooja), "publish", new { revisionNumber = 1 })).Status);
    }

    private async Task<ApiReply> StepReplyAsync(string token, Guid pooja, string step, object? body = null) => await SendAsync("POST", $"{Poojas}/{pooja}/{step}", token, body, Quote(await OkAsync("GET", $"{Poojas}/{pooja}", token)));

    // ---------------------------------------------------------------- refusals

    [Fact]
    public async Task StepsVersionsAndFields_AreChecked_AndARefusalChangesNothing()
    {
        var (_, admin) = await ApproverAsync();
        var category = Id(await CategoryAsync(admin));
        var other = Id(await CategoryAsync(admin));
        var pooja = await OkAsync("POST", Poojas, admin, Content(category));
        var url = $"{Poojas}/{Id(pooja)}";
        var tag = Quote(pooja);
        const string state = "SELECT p.*, r.* FROM `poojas` p JOIN `pooja_revisions` r ON r.`PoojaId` = p.`Id` ORDER BY p.`Id`, r.`Number`";
        var before = await RowsAsync(state);

        // The version.
        await RefusedAsync((HttpStatusCode)428, "precondition_required", "POST", $"{url}/submit", admin);
        await RefusedAsync(HttpStatusCode.BadRequest, "if_match_invalid", "POST", $"{url}/submit", admin, ifMatch: "\"c1-1\"");
        await RefusedAsync(HttpStatusCode.PreconditionFailed, "version_mismatch", "POST", $"{url}/submit", admin, ifMatch: "\"p1-7\"");
        await RefusedAsync(HttpStatusCode.PreconditionFailed, "version_mismatch", "PUT", $"{url}/draft", admin, Content(category, "Other"), "\"p1-7\"");
        // The state.
        foreach (var (step, body) in new (string, object?)[] { ("withdraw", null), ("approve", null), ("reject", new { note = "x" }), ("publish", new { revisionNumber = 1 }), ("unpublish", null) })
            await RefusedAsync(HttpStatusCode.Conflict, "pooja_step_not_possible", "POST", $"{url}/{step}", admin, body, tag);
        await RefusedAsync(HttpStatusCode.Conflict, "pooja_draft_exists", "POST", $"{url}/revisions", admin, ifMatch: tag);
        // Something that does not exist.
        foreach (var path in new[] { "", "/revisions", "/history" }) await RefusedAsync(HttpStatusCode.NotFound, "pooja_not_found", "GET", $"{Poojas}/{Guid.NewGuid()}{path}", admin);
        await RefusedAsync(HttpStatusCode.NotFound, "pooja_not_found", "POST", $"{Poojas}/{Guid.NewGuid()}/submit", admin, ifMatch: tag);
        // The content.
        async Task WrongAsync(string field, object? body)
        {
            await RefusedAsync(HttpStatusCode.BadRequest, "pooja_request_invalid", "PUT", $"{url}/draft", admin, body, tag, field);
            await RefusedAsync(HttpStatusCode.BadRequest, "pooja_request_invalid", "POST", Poojas, admin, body, field: field);
        }
        var valid = Content(category);
        await WrongAsync("categoryId", valid with { CategoryId = Guid.NewGuid() });
        await WrongAsync("name", valid with { Name = "" });
        await WrongAsync("requiredPandits", valid with { RequiredPandits = 0 });
        await WrongAsync("basePriceMinor", valid with { BasePriceMinor = 0 });
        await WrongAsync("charges[0].amountMinor", valid with { Charges = [new("Flowers", "x", -1)] });
        await WrongAsync("samagriArrangement", valid with { SamagriArrangement = "Customer" });
        await WrongAsync("samagri[1].suppliedBy", valid with { Samagri = [new("Rice", true, "customer"), new("Ghee", true, "shop")] });
        await WrongAsync("samagri[1].productId", valid with { Samagri = [new("Rice", true, "customer"), new("Ghee", true, "dharma", ProductId: Guid.NewGuid())] });
        await WrongAsync("name", null);
        await WrongAsync("categoryId", new { });
        // Not a whole number of paise: it is refused while it is read, never rounded.
        var fraction = await SendAsync("POST", Poojas, admin, new { categoryId = category, basePriceMinor = 2100.5 });
        ShopApiDriver.AssertProblem(fraction, HttpStatusCode.BadRequest, "pooja_request_invalid");
        await RefusedAsync(HttpStatusCode.BadRequest, "private_data_not_allowed", "PUT", $"{url}/draft", admin, valid with { Instructions = "Call 98765 43210" }, tag);
        Assert.Equal(before, await RowsAsync(state));

        // The same content again changes nothing, not even the version.
        Assert.Equal(tag, Quote(await OkAsync("PUT", $"{url}/draft", admin, valid, tag)));
        // One change is one version, and a longer or shorter list replaces the old one.
        var changed = await OkAsync("PUT", $"{url}/draft", admin, valid with { CategoryId = other, Charges = [new("Only", "One", 1)], Samagri = [.. Enumerable.Range(1, 5).Select(number => new Item($"Item {number}", true, "pandit"))] }, tag);
        Assert.Equal(("\"p1-2\"", 1, 5), (Quote(changed), changed.GetProperty("working").GetProperty("charges").GetArrayLength(), changed.GetProperty("working").GetProperty("samagri").GetArrayLength()));
        Assert.Equal(changed.ToString(), (await OkAsync("GET", url, admin)).ToString());

        // A submitted one cannot be edited, and a rejection needs its note.
        changed = await OkAsync("POST", $"{url}/submit", admin, ifMatch: Quote(changed));
        await RefusedAsync(HttpStatusCode.Conflict, "pooja_step_not_possible", "PUT", $"{url}/draft", admin, valid, Quote(changed));
        await RefusedAsync(HttpStatusCode.BadRequest, "internal_note_required", "POST", $"{url}/reject", admin, new { note = " " }, Quote(changed), "note");
        await RefusedAsync(HttpStatusCode.BadRequest, "internal_note_required", "POST", $"{url}/reject", admin, null, Quote(changed), "note");
        changed = await OkAsync("POST", $"{url}/approve", admin, ifMatch: Quote(changed));
        await RefusedAsync(HttpStatusCode.BadRequest, "pooja_request_invalid", "POST", $"{url}/publish", admin, null, Quote(changed), "revisionNumber");
        await RefusedAsync(HttpStatusCode.Conflict, "pooja_step_not_possible", "POST", $"{url}/publish", admin, new { revisionNumber = 2 }, Quote(changed));
        changed = await OkAsync("POST", $"{url}/publish", admin, new { revisionNumber = 1 }, Quote(changed));
        await RefusedAsync(HttpStatusCode.Conflict, "pooja_step_not_possible", "POST", $"{url}/archive", admin, null, Quote(changed));
        await RefusedAsync(HttpStatusCode.Conflict, "pooja_step_not_possible", "PUT", $"{url}/draft", admin, valid, Quote(changed));
        changed = await OkAsync("POST", $"{url}/unpublish", admin, null, Quote(changed));
        changed = await OkAsync("POST", $"{url}/archive", admin, null, Quote(changed));
        foreach (var step in new[] { "revisions", "submit", "archive" }) await RefusedAsync(HttpStatusCode.Conflict, "pooja_archived", "POST", $"{url}/{step}", admin, ifMatch: Quote(changed));
        // Refusals about a state are recorded, mistakes in a request are not.
        var audit = await AuditAsync(Id(pooja));
        Assert.Contains("pooja.publish Denied pooja_step_not_possible", audit);
        Assert.Contains("pooja.submit Denied version_mismatch", audit);
        Assert.DoesNotContain(audit, row => row.Contains("invalid", StringComparison.Ordinal) || row.Contains("required", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- categories

    [Fact]
    public async Task Categories_AreUnique_NeverDeleted_AndTakeTheirPoojasWithThemWhenTheyAreInactive()
    {
        var (_, admin) = await ApproverAsync();
        var customer = await hosts.NewCustomerAsync();
        var name = PoojaSql.Unique("Griha");
        var category = await CategoryAsync(admin, name, active: false);
        var url = $"{Categories}/{Id(category)}";
        Assert.Equal((false, 0, "\"c1-1\""), (category.GetProperty("isActive").GetBoolean(), category.GetProperty("publishedPoojas").GetInt32(), Quote(category)));
        await RefusedAsync(HttpStatusCode.Conflict, "pooja_category_name_taken", "POST", Categories, admin, new { name = name.ToUpperInvariant(), displayOrder = 1 });
        await RefusedAsync(HttpStatusCode.BadRequest, "pooja_request_invalid", "POST", Categories, admin, new { name }, field: "displayOrder");
        var second = await CategoryAsync(admin);
        await RefusedAsync(HttpStatusCode.Conflict, "pooja_category_name_taken", "PUT", $"{Categories}/{Id(second)}", admin, new { name, displayOrder = 1 }, Quote(second));
        Assert.Contains("pooja.category.update Denied pooja_category_name_taken", await AuditAsync(Id(second)));
        await RefusedAsync((HttpStatusCode)428, "precondition_required", "POST", $"{url}/activate", admin);
        await RefusedAsync(HttpStatusCode.PreconditionFailed, "version_mismatch", "POST", $"{url}/activate", admin, ifMatch: "\"c1-9\"");
        await RefusedAsync(HttpStatusCode.NotFound, "pooja_category_not_found", "POST", $"{Categories}/{Guid.NewGuid()}/activate", admin, ifMatch: "\"c1-1\"");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await SendAsync("DELETE", url, admin)).Status);

        // A Pooja can be written and approved in an inactive category, but not published.
        var pooja = Id(await OkAsync("POST", Poojas, admin, Content(Id(category), $"Vastu {name}")));
        await StepAsync(admin, pooja, "submit");
        await StepAsync(admin, pooja, "approve");
        ShopApiDriver.AssertProblem(await StepReplyAsync(admin, pooja, "publish", new { revisionNumber = 1 }), HttpStatusCode.Conflict, "pooja_category_inactive");
        category = await OkAsync("POST", $"{url}/activate", admin, ifMatch: Quote(category));
        await StepAsync(admin, pooja, "publish", new { revisionNumber = 1 });

        async Task<(bool Category, bool List, HttpStatusCode Details)> SeenAsync() => (
            TwoHosts.AssertOk(await CustomerAsync(customer, $"{Public}/categories")).Body.EnumerateArray().Any(row => Id(row) == Id(category)),
            TwoHosts.AssertOk(await CustomerAsync(customer, $"{Public}?categoryId={Id(category)}")).Body.GetProperty("totalCount").GetInt32() == 1, (await CustomerAsync(customer, $"{Public}/{pooja}")).Status);
        Assert.Equal((true, true, HttpStatusCode.OK), await SeenAsync());
        var listed = (await OkAsync("GET", Categories, admin)).EnumerateArray().Single(row => Id(row) == Id(category));
        Assert.Equal((1, true), (listed.GetProperty("publishedPoojas").GetInt32(), listed.GetProperty("isActive").GetBoolean()));

        category = await OkAsync("POST", $"{url}/deactivate", admin, ifMatch: Quote(category));
        Assert.Equal((false, false, HttpStatusCode.NotFound), await SeenAsync());
        // Doing it twice changes nothing.
        Assert.Equal(Quote(category), Quote(await OkAsync("POST", $"{url}/deactivate", admin, ifMatch: Quote(category))));
        category = await OkAsync("POST", $"{url}/activate", admin, ifMatch: Quote(category));
        category = await OkAsync("PUT", url, admin, new { name = name + " new", description = "Changed", displayOrder = 3 }, Quote(category));
        Assert.Equal((true, true, HttpStatusCode.OK), await SeenAsync());
        var shown = TwoHosts.AssertOk(await CustomerAsync(customer, $"{Public}/categories")).Body.EnumerateArray().Single(row => Id(row) == Id(category));
        Assert.Equal(["id", "name", "description", "poojaCount"], Names(shown));
        Assert.Equal((name + " new", "Changed", 1), (Text(shown, "name"), Text(shown, "description"), shown.GetProperty("poojaCount").GetInt32()));
        Assert.Equal(["pooja.category.create Succeeded", "pooja.category.activate Denied version_mismatch", "pooja.category.activate Succeeded", "pooja.category.deactivate Succeeded", "pooja.category.activate Succeeded", "pooja.category.update Succeeded"],
            await AuditAsync(Id(category)));
    }

    // ---------------------------------------------------------------- finding

    [Fact]
    public async Task TheLists_FilterSearchAndPage_ForAdministratorsAndForCustomers()
    {
        var (_, admin) = await ApproverAsync();
        var customer = await hosts.NewCustomerAsync();
        var category = Id(await CategoryAsync(admin));
        async Task<string[]> IdsAsync(string query) => [.. (await OkAsync("GET", $"{Poojas}?categoryId={category}&{query}", admin)).GetProperty("items").EnumerateArray().Select(row => Id(row).ToString())];
        async Task<Guid> NewAsync(string name, int order, params string[] steps)
        {
            var id = Id(await OkAsync("POST", Poojas, admin, Content(category, name) with { DisplayOrder = order }));
            foreach (var step in steps) await StepAsync(admin, id, step, step switch { "publish" => new { revisionNumber = 1 }, "reject" => new { note = "x" }, _ => null });
            return id;
        }
        var draft = await NewAsync("Draft", 1);
        var pending = await NewAsync("Pending", 1, "submit");
        var rejected = await NewAsync("Rejected", 1, "submit", "reject");
        var approved = await NewAsync("Approved", 1, "submit", "approve");
        var shown = await NewAsync("Shown 100%_\\", 5, "submit", "approve", "publish");
        var changing = await NewAsync("Changing", 2, "submit", "approve", "publish", "revisions");
        var hidden = await NewAsync("Hidden", 1, "submit", "approve", "publish", "unpublish");
        var archived = await NewAsync("Archived", 1, "archive");

        Assert.Equal(new[] { archived, hidden, changing, shown, approved, rejected, pending, draft }.Select(id => id.ToString()), await IdsAsync("pageSize=100"));
        foreach (var (status, expected) in new (string, Guid[])[] { ("draft", [changing, draft]), ("pending_approval", [pending]), ("rejected", [rejected]), ("approved", [approved]), ("published", [changing, shown]), ("unpublished", [hidden]), ("archived", [archived]) })
            Assert.Equal(expected.Select(id => id.ToString()), await IdsAsync("status=" + status));
        Assert.Equal([changing.ToString()], await IdsAsync("page=3&pageSize=1"));
        Assert.Equal([shown.ToString()], await IdsAsync("search=" + Uri.EscapeDataString("100%_\\")));
        Assert.Empty(await IdsAsync("search=" + Uri.EscapeDataString("Dra%t")));
        Assert.Equal(8, (await IdsAsync("search=family")).Length);
        foreach (var (field, query) in new[] { ("status", "status=released"), ("page", "page=0"), ("pageSize", "pageSize=101"), ("search", "search=" + new string('x', 101)) })
            await RefusedAsync(HttpStatusCode.BadRequest, "pooja_request_invalid", "GET", $"{Poojas}?{query}", admin, field: field);
        await RefusedAsync(HttpStatusCode.BadRequest, "pooja_request_invalid", "GET", $"{Poojas}?categoryId=x", admin, field: "categoryId");
        var row = (await OkAsync("GET", $"{Poojas}?categoryId={category}&status=published&search=Changing", admin)).GetProperty("items")[0];
        Assert.Equal(("published", "draft", 1, 2), (Text(row, "publication"), Text(row, "revisionStatus"), row.GetProperty("liveRevisionNumber").GetInt32(), row.GetProperty("lastRevisionNumber").GetInt32()));

        // Customers: only the two published ones, by display order, and never the draft of the second.
        await StepAsync(admin, changing, "draft", Content(category, "Unreleasedname") with { DisplayOrder = 9 });
        var page = TwoHosts.AssertOk(await CustomerAsync(customer, $"{Public}?categoryId={category}")).Body;
        Assert.Equal((2, 1, 20), (page.GetProperty("totalCount").GetInt32(), page.GetProperty("page").GetInt32(), page.GetProperty("pageSize").GetInt32()));
        Assert.Equal([changing, shown], page.GetProperty("items").EnumerateArray().Select(Id));
        Assert.Equal(["id", "categoryId", "categoryName", "name", "shortDescription", "durationMinutes", "requiredPandits", "basePriceMinor", "hasOptionalCharges", "currency"], Names(page.GetProperty("items")[0]));
        Assert.True(page.GetProperty("items")[0].GetProperty("hasOptionalCharges").GetBoolean());
        Assert.Equal(0, TwoHosts.AssertOk(await CustomerAsync(customer, $"{Public}?search=Unreleasedname")).Body.GetProperty("totalCount").GetInt32());
        Assert.Equal([shown], TwoHosts.AssertOk(await CustomerAsync(customer, $"{Public}?categoryId={category}&page=2&pageSize=1")).Body.GetProperty("items").EnumerateArray().Select(Id));
        foreach (var id in new[] { draft, pending, rejected, approved, hidden, archived }) ShopApiDriver.AssertProblem(await CustomerAsync(customer, $"{Public}/{id}"), HttpStatusCode.NotFound, "pooja_not_found");
        ShopApiDriver.AssertProblem(await CustomerAsync(customer, $"{Public}?page=0"), HttpStatusCode.BadRequest, "pooja_request_invalid");
    }

    // ---------------------------------------------------------------- products of the shop

    [Fact]
    public async Task AProductLink_IsOnlyAReference_AndCustomersGetItOnlyWhileTheShopShowsTheProduct()
    {
        var (_, admin) = await ApproverAsync();
        var customer = await hosts.NewCustomerAsync();
        var category = Id(await CategoryAsync(admin));
        var shop = await hosts.NewShopAsync();
        var (diya, lamp) = (await hosts.NewProductAsync(shop, 5), await hosts.NewProductAsync(shop, null));
        const string stock = "SELECT * FROM `inventory_items` ORDER BY `ProductId`";
        const string retail = "SELECT (SELECT COUNT(*) FROM `orders`), (SELECT COUNT(*) FROM `carts`), (SELECT COUNT(*) FROM `cart_items`), (SELECT COUNT(*) FROM `inventory_movements`)";
        var (products, items, counts) = (await RowsAsync("SELECT * FROM `products` ORDER BY `Id`"), await RowsAsync(stock), await RowsAsync(retail));
        // One product twice, and one supplied by the customer: all allowed.
        var id = await PublishedAsync(admin, Content(category) with { SamagriArrangement = "dharma", Samagri = [new("Diya", true, "dharma", ProductId: diya), new("Second diya", false, "customer", ProductId: diya), new("Lamp", true, "dharma", ProductId: lamp), new("Rice", true, "customer")] });

        async Task<string?[]> LinksAsync() => [.. TwoHosts.AssertOk(await CustomerAsync(customer, $"{Public}/{id}")).Body.GetProperty("samagri").EnumerateArray().Select(item => Text(item, "productId"))];
        Assert.Equal(new string?[] { diya.ToString(), diya.ToString(), lamp.ToString(), null }, await LinksAsync());
        var product = (await OkAsync("GET", $"{Poojas}/{id}", admin)).GetProperty("live").GetProperty("samagri")[0].GetProperty("product");
        Assert.Equal(["id", "name", "shopName", "isVisibleToCustomers"], Names(product));
        Assert.Equal((diya, "Brass diya", "Life cycle shop", true), (Id(product), Text(product, "name"), Text(product, "shopName"), product.GetProperty("isVisibleToCustomers").GetBoolean()));
        // Neither the products nor stock, carts or orders were touched.
        Assert.Equal(products, await RowsAsync("SELECT * FROM `products` ORDER BY `Id`"));
        Assert.Equal(items, await RowsAsync(stock));
        Assert.Equal(counts, await RowsAsync(retail));

        // Each reason for which the shop hides a product also hides the link. The two lists of conditions are compared with each other.
        foreach (var hide in new Action<ProductRecord>[]
                 {
                     row => row.IsActive = false, row => row.IsAvailable = false, row => row.ApprovalStatus = ProductApprovalStatus.PendingReview, row => row.Category.IsActive = false, row => row.Shop.IsActive = false
                 })
        {
            await ChangeAsync(diya, hide);
            Assert.Equal(HttpStatusCode.NotFound, (await CustomerAsync(customer, $"/api/v1/products/{diya}")).Status);
            Assert.All((await LinksAsync()).Take(2), Assert.Null);
            Assert.False((await OkAsync("GET", $"{Poojas}/{id}", admin)).GetProperty("live").GetProperty("samagri")[0].GetProperty("product").GetProperty("isVisibleToCustomers").GetBoolean());
            await ChangeAsync(diya, row => (row.IsActive, row.IsAvailable, row.ApprovalStatus, row.Category.IsActive, row.Shop.IsActive) = (true, true, ProductApprovalStatus.Approved, true, true));
            Assert.Equal(HttpStatusCode.OK, (await CustomerAsync(customer, $"/api/v1/products/{diya}")).Status);
            Assert.Equal(diya.ToString(), (await LinksAsync())[0]);
        }
        // The linked product cannot be deleted under the checklist.
        await using var connection = await hosts.Database.OpenAsync();
        await using var delete = new MySqlConnector.MySqlCommand($"DELETE FROM `products` WHERE `Id` = '{lamp}'", connection);
        Assert.Equal(MySqlConnector.MySqlErrorCode.RowIsReferenced2, (await Assert.ThrowsAsync<MySqlConnector.MySqlException>(() => delete.ExecuteNonQueryAsync())).ErrorCode);
    }

    private Task ChangeAsync(Guid product, Action<ProductRecord> change) => hosts.Staff.ExecuteAsync(async db =>
    {
        var row = await db.Products.Include(item => item.Category).Include(item => item.Shop).SingleAsync(item => item.Id == product);
        change(row);
        await db.SaveChangesAsync();
    });

    // ---------------------------------------------------------------- the switch, and what was there before

    [Fact]
    public async Task WithoutAToken_TheCatalogueAnswersAsToACustomer()
    {
        var (_, admin) = await ApproverAsync();
        var customer = await hosts.NewCustomerAsync();
        var category = Id(await CategoryAsync(admin));
        var id = await PublishedAsync(admin, Content(category));
        foreach (var url in new[] { $"{Public}?categoryId={category}", $"{Public}/{id}" })
            Assert.Equal(TwoHosts.AssertOk(await CustomerAsync(customer, url)).Body.ToString(), TwoHosts.AssertOk(await TwoHosts.RequestAsync(hosts.Customers, HttpMethod.Get, url, null)).Body.ToString());
        Assert.Contains(TwoHosts.AssertOk(await TwoHosts.RequestAsync(hosts.Customers, HttpMethod.Get, $"{Public}/categories", null)).Body.EnumerateArray(), row => Id(row) == category);
        ShopApiDriver.AssertProblem(await TwoHosts.RequestAsync(hosts.Customers, HttpMethod.Get, $"{Public}/{Guid.NewGuid()}", null), HttpStatusCode.NotFound, "pooja_not_found");
    }

    [Fact]
    public async Task SwitchedOff_TheCatalogueIsNotThere_AndTheOldOnesStillAre()
    {
        var (_, admin) = await ApproverAsync();
        var customer = await hosts.NewCustomerAsync();
        var id = await PublishedAsync(admin, Content(Id(await CategoryAsync(admin))));
        Assert.Equal(HttpStatusCode.OK, (await CustomerAsync(customer, $"{Public}/{id}")).Status);
        await using var host = hosts.OtherCustomerHost(poojaCatalogue: "false");
        using var client = host.CreateClient();
        customer = await TwoHosts.NewCustomerAsync(host, client);
        foreach (var url in new[] { Public, $"{Public}/categories", $"{Public}/{id}" }) ShopApiDriver.AssertProblem(await TwoHosts.RequestAsync(client, HttpMethod.Get, url, customer.Token), HttpStatusCode.NotFound, "pooja_not_found");
        foreach (var url in new[] { "/api/v1/pandits", "/api/v1/products", "/api/v1/cart" }) Assert.Equal(HttpStatusCode.OK, (await TwoHosts.RequestAsync(client, HttpMethod.Get, url, customer.Token)).Status);
    }

    [Fact]
    public async Task ADeactivatedAdministrator_CanDoNothing()
    {
        var (user, token) = await ApproverAsync();
        await hosts.Staff.SetAccountActiveAsync(user, false);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync("GET", Poojas, token)).Status);
    }
}
