using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Auditing;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Admin.Api.Tests;

/// <summary>Category management API on the database-free admin host.</summary>
public sealed class AdminCategoryApiTests(AdminApiFactory factory) : IClassFixture<AdminApiFactory>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient client = factory.CreateClient();
    private InMemoryAdminAuditTrail Audit => factory.Services.GetRequiredService<InMemoryAdminAuditTrail>();

    [Fact]
    public async Task Admin_CreatesEditsDeactivatesAndReactivates_WithVersionsAndAudit()
    {
        var admin = await TokenAsync("+919430000001", RoleCodes.Admin);

        using var created = await SendAsync(HttpMethod.Post, "/api/v1/admin/product-categories", admin,
            new { name = "Havan samagri", description = "For havan", sortOrder = 7 }, correlationId: "cat-create-1");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var category = (await created.Content.ReadFromJsonAsync<AdminCategoryDto>(JsonOptions))!;
        Assert.Equal($"\"{category.Version}\"", created.Headers.ETag!.Tag);
        Assert.EndsWith($"/api/v1/admin/product-categories/{category.Id}", created.Headers.Location!.ToString(), StringComparison.Ordinal);

        using var details = await SendAsync(HttpMethod.Get, $"/api/v1/admin/product-categories/{category.Id}", admin);
        Assert.Equal(HttpStatusCode.OK, details.StatusCode);
        Assert.Equal($"\"{category.Version}\"", details.Headers.ETag!.Tag);

        using var updated = await SendAsync(HttpMethod.Put, $"/api/v1/admin/product-categories/{category.Id}", admin,
            new { name = "Havan items", description = (string?)null, sortOrder = 8 }, category.Version);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var afterUpdate = (await updated.Content.ReadFromJsonAsync<AdminCategoryDto>(JsonOptions))!;
        Assert.Equal(("Havan items", (string?)null, 8), (afterUpdate.Name, afterUpdate.Description, afterUpdate.SortOrder));

        using var deactivated = await SendAsync(HttpMethod.Post, $"/api/v1/admin/product-categories/{category.Id}/deactivate", admin, ifMatch: afterUpdate.Version);
        var inactive = (await deactivated.Content.ReadFromJsonAsync<AdminCategoryDto>(JsonOptions))!;
        Assert.False(inactive.IsActive);

        // Inactive categories stay visible and manageable for administrators.
        var inactiveList = await ListAsync(admin, "?status=inactive&pageSize=100");
        Assert.Contains(inactiveList.Items, c => c.Id == category.Id);
        Assert.DoesNotContain((await ListAsync(admin, "?status=active&pageSize=100")).Items, c => c.Id == category.Id);

        using var reactivated = await SendAsync(HttpMethod.Post, $"/api/v1/admin/product-categories/{category.Id}/activate", admin, ifMatch: inactive.Version);
        Assert.True((await reactivated.Content.ReadFromJsonAsync<AdminCategoryDto>(JsonOptions))!.IsActive);

        var records = Audit.Entries.Where(e => e.TargetId == category.Id.ToString()).Select(e => e.Action).ToArray();
        Assert.Equal([CategoryAdministrationService.CreateAction, CategoryAdministrationService.UpdateAction,
            CategoryAdministrationService.DeactivateAction, CategoryAdministrationService.ActivateAction], records);
        Assert.Contains(Audit.Entries, e => e.Actor.CorrelationId == "cat-create-1" && e.Outcome == AdminAuditOutcome.Succeeded);
    }

    [Fact]
    public async Task Validation_Conflicts_AndVersions_AreReportedAsProblems()
    {
        var admin = await TokenAsync("+919430000011", RoleCodes.Admin);
        var existing = factory.Catalog.AddCategory("Rudraksha");
        var version = EntityVersion.Of(existing.UpdatedAtUtc);

        using var invalid = await SendAsync(HttpMethod.Post, "/api/v1/admin/product-categories", admin, new { name = "", sortOrder = -1 });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using (var problem = JsonDocument.Parse(await invalid.Content.ReadAsStringAsync()))
        {
            Assert.Equal("category_invalid", problem.RootElement.GetProperty("code").GetString());
            var errors = problem.RootElement.GetProperty("errors");
            Assert.True(errors.TryGetProperty("name", out _));
            Assert.True(errors.TryGetProperty("sortOrder", out _));
        }

        using var duplicate = await SendAsync(HttpMethod.Post, "/api/v1/admin/product-categories", admin, new { name = "rudraksha" });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("category_name_taken", await CodeAsync(duplicate));

        using var noVersion = await SendAsync(HttpMethod.Put, $"/api/v1/admin/product-categories/{existing.Id}", admin, new { name = "Malas" });
        Assert.Equal(HttpStatusCode.PreconditionRequired, noVersion.StatusCode);

        using var stale = await SendAsync(HttpMethod.Put, $"/api/v1/admin/product-categories/{existing.Id}", admin, new { name = "Malas" }, "v1-1");
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("version_mismatch", await CodeAsync(stale));

        using var missing = await SendAsync(HttpMethod.Put, $"/api/v1/admin/product-categories/{Guid.NewGuid()}", admin, new { name = "Malas" }, version);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Get, "/api/v1/admin/product-categories?status=deleted", admin)).StatusCode);
        Assert.Equal("Rudraksha", factory.Catalog.Category(existing.Id)!.Name);
    }

    [Fact]
    public async Task ShopOwnersCustomersAndAnonymousCallers_CannotManageCategories()
    {
        var owner = await TokenAsync("+919430000021", RoleCodes.PoojaShop);
        var customer = await TokenAsync("+919430000022", RoleCodes.Customer);
        var existing = factory.Catalog.AddCategory("Owner cannot rename");
        var version = EntityVersion.Of(existing.UpdatedAtUtc);

        foreach (var token in new[] { owner, customer })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, "/api/v1/admin/product-categories", token)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, "/api/v1/admin/product-categories", token, new { name = "Hijack" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Put, $"/api/v1/admin/product-categories/{existing.Id}", token, new { name = "Hijack" }, version)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, $"/api/v1/admin/product-categories/{existing.Id}/deactivate", token, ifMatch: version)).StatusCode);
        }
        using var anonymous = await client.GetAsync("/api/v1/admin/product-categories");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal("Owner cannot rename", factory.Catalog.Category(existing.Id)!.Name);
        Assert.True(factory.Catalog.Category(existing.Id)!.IsActive);
    }

    private sealed record CategoryPage(AdminCategoryDto[] Items, int TotalCount);

    private async Task<CategoryPage> ListAsync(string token, string query)
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/v1/admin/product-categories" + query, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CategoryPage>(JsonOptions))!;
    }

    private async Task<string> TokenAsync(string phone, string role)
    {
        var user = await factory.SeedUserAsync(phone, role);
        return AdminApiFactory.MintAccessToken(user, await factory.SeedSessionAsync(user), AuthPolicyOptions.AdminAudience, role);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string token, object? body = null, string? ifMatch = null, string? correlationId = null)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", $"\"{ifMatch}\"");
        if (correlationId is not null) request.Headers.Add("X-Correlation-ID", correlationId);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }
}
