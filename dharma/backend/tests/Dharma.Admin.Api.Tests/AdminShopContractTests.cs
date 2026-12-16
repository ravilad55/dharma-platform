using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.PoojaSamagri.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.Swagger;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The published contract of the admin shop endpoints: the OpenAPI document generated from the
/// controller (operations, request bodies, the If-Match header, response codes and schemas), and the
/// list fields the admin portal already reads, which must not change.
/// </summary>
public sealed class AdminShopContractTests(AdminApiFactory factory) : IClassFixture<AdminApiFactory>
{
    private const string List = "/api/v1/admin/shops";
    private const string Item = "/api/v1/admin/shops/{id}";
    private const string Json = "application/json";

    [Fact]
    public void TheShopEndpoints_AreDocumented_WithTheirBodies_IfMatch_AndEveryResponse()
    {
        _ = factory.CreateClient();
        var document = factory.Services.GetRequiredService<ISwaggerProvider>().GetSwagger("v1");
        var expected = new (string Path, OperationType Method, string? Body, bool IfMatch, string Success, string Codes)[]
        {
            (List, OperationType.Get, null, false, "AdminShopDtoPagedResult", "200 400 401 403"),
            (Item, OperationType.Get, null, false, "AdminShopViewDto", "200 401 403 404"),
            (List, OperationType.Post, "CreateShopInput", false, "AdminShopDetailDto", "201 400 401 403 409"),
            (Item, OperationType.Put, "ShopProfileInput", true, "AdminShopDetailDto", "200 400 401 403 404 412 428"),
            ($"{Item}/activate", OperationType.Post, null, true, "AdminShopDetailDto", "200 401 403 404 409 412 428"),
            ($"{Item}/deactivate", OperationType.Post, "ShopDeactivationInput", true, "AdminShopDetailDto", "200 400 401 403 404 412 428"),
            ($"{Item}/ownership", OperationType.Put, "ShopOwnershipInput", true, "AdminShopDetailDto", "200 400 401 403 404 409 412 428")
        };

        // Exactly these seven operations are documented under the admin shop routes.
        var documented = document.Paths
            .Where(path => path.Key == List || path.Key.StartsWith(List + "/", StringComparison.Ordinal))
            .SelectMany(path => path.Value.Operations.Keys.Select(method => $"{method} {path.Key}"));
        Assert.Equal(expected.Select(e => $"{e.Method} {e.Path}").Order(StringComparer.Ordinal), documented.Order(StringComparer.Ordinal));

        var problems = new List<string>();
        foreach (var (path, method, body, ifMatch, success, codes) in expected)
        {
            var name = $"{method} {path}";
            var operation = document.Paths[path].Operations[method];
            var codeList = codes.Split(' ');
            var responses = operation.Responses.Keys.Order(StringComparer.Ordinal).ToArray();
            if (!codeList.SequenceEqual(responses)) problems.Add($"{name}: responses {string.Join(' ', responses)}, expected {codes}");
            if (SchemaOf(operation.Responses, codeList[0]) != success) problems.Add($"{name}: {codeList[0]} is not {success}");
            foreach (var code in codeList.Where(code => code is not ("200" or "201" or "401" or "403")))
                if (SchemaOf(operation.Responses, code) != "ProblemDetails") problems.Add($"{name}: {code} is not ProblemDetails");
            var requestBody = SchemaOf(operation.RequestBody?.Content);
            if (requestBody != body) problems.Add($"{name}: request body {requestBody ?? "none"}, expected {body ?? "none"}");
            var header = operation.Parameters.Any(p => p.In == ParameterLocation.Header && p.Name == "If-Match");
            if (header != ifMatch) problems.Add($"{name}: If-Match header {(header ? "documented" : "missing")}");
            if (path.StartsWith(Item, StringComparison.Ordinal)
                && !operation.Parameters.Any(p => p is { In: ParameterLocation.Path, Name: "id", Required: true } && p.Schema.Format == "uuid"))
                problems.Add($"{name}: the id path parameter is not a required uuid");
        }
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));

        // The list's filters, sort and paging are documented as query parameters.
        var listParameters = document.Paths[List].Operations[OperationType.Get].Parameters
            .Where(p => p.In == ParameterLocation.Query).Select(p => p.Name).Order(StringComparer.Ordinal);
        Assert.Equal(["operatedBy", "ownerUserId", "page", "pageSize", "search", "sortBy", "sortDirection", "status"], listParameters);

        // Request and response schemas carry the fields of the contract, and nothing that is not in it.
        Assert.Equal(["city", "contactEmail", "contactPhone", "description", "name", "operatedBy", "ownerUserId"], Properties(document, "CreateShopInput"));
        Assert.Equal(["city", "contactEmail", "contactPhone", "description", "name"], Properties(document, "ShopProfileInput"));
        Assert.Equal(["explanation", "reason"], Properties(document, "ShopDeactivationInput"));
        Assert.Equal(["operatedBy", "ownerUserId"], Properties(document, "ShopOwnershipInput"));
        Assert.Equal(
            ["city", "contactEmail", "contactPhone", "createdAtUtc", "description", "id", "isActive", "name", "operatedBy", "ownerUserId", "updatedAtUtc", "version"],
            Properties(document, "AdminShopDetailDto"));
    }

    [Fact]
    public async Task TheShopList_StillCarriesTheFieldsThePortalReads()
    {
        // admin/src/features/catalog: shopApi.listAll() calls GET admin/shops?page=1&pageSize=100 and
        // reads items[].id, name, ownerUserId (string or null) and isActive.
        var admin = await factory.SeedUserAsync("+919430000001", RoleCodes.Admin);
        var owner = await factory.SeedUserAsync("+919430000002", RoleCodes.PoojaShop);
        var partnerShop = Guid.NewGuid();
        var dharmaShop = Guid.NewGuid();
        factory.Shops.Add(partnerShop, owner.Id, "Contract partner shop");
        factory.Shops.Add(new ShopSnapshot(dharmaShop, null, "Contract dharma shop", false, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, ShopOperatedBy.Dharma));
        var token = AdminApiFactory.MintAccessToken(admin, await factory.SeedSessionAsync(admin), AuthPolicyOptions.AdminAudience, RoleCodes.Admin);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{List}?page=1&pageSize=100");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = body.RootElement;
        Assert.Equal((1, 100, JsonValueKind.Number), (root.GetProperty("page").GetInt32(), root.GetProperty("pageSize").GetInt32(), root.GetProperty("totalCount").ValueKind));
        var rows = root.GetProperty("items").EnumerateArray().ToDictionary(row => row.GetProperty("id").GetGuid());
        var partner = rows[partnerShop];
        Assert.Equal(("Contract partner shop", owner.Id.ToString(), true),
            (partner.GetProperty("name").GetString(), partner.GetProperty("ownerUserId").GetString(), partner.GetProperty("isActive").GetBoolean()));
        var dharma = rows[dharmaShop];
        Assert.Equal(("Contract dharma shop", JsonValueKind.Null, false),
            (dharma.GetProperty("name").GetString(), dharma.GetProperty("ownerUserId").ValueKind, dharma.GetProperty("isActive").GetBoolean()));
    }

    private static string? SchemaOf(OpenApiResponses responses, string code) =>
        responses.TryGetValue(code, out var response) ? SchemaOf(response.Content) : null;

    private static string? SchemaOf(IDictionary<string, OpenApiMediaType>? content) =>
        content is not null && content.TryGetValue(Json, out var media) ? media.Schema?.Reference?.Id : null;

    private static IEnumerable<string> Properties(OpenApiDocument document, string schema) =>
        document.Components.Schemas[schema].Properties.Keys.Order(StringComparer.Ordinal);
}
