using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Dharma.Admin.Api.Authorization;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Endpoint-policy enforcement for the admin API, read from the running host's routing metadata so
/// that every controller action and minimal endpoint is covered, including ones added later.
/// <list type="bullet">
/// <item>Anonymous access only for the listed sign-in, root and health endpoints.</item>
/// <item>Every other endpoint names an explicit policy; nothing relies on the fallback policy or a
/// bare <c>[Authorize]</c>.</item>
/// <item><c>/admin</c> and catalog endpoints require ADMIN; <c>/partner</c> endpoints require
/// POOJA_SHOP and are scoped to a shop the caller owns.</item>
/// <item><c>/partner/food</c> belongs to food partners and has a policy and sweeps of its own (<see cref="FoodEndpointPolicyTests"/>).</item>
/// <item><c>/partner/pandits</c> belongs to Pandits, likewise (<see cref="PanditProviderApiMySqlTests"/>).</item>
/// </list>
/// </summary>
public sealed partial class AdminEndpointPolicyTests(AdminApiFactory factory) : IClassFixture<AdminApiFactory>
{
    private static readonly HashSet<string> AnonymousAllowed = new(StringComparer.Ordinal)
    {
        "POST api/v1/auth/request-otp",
        "POST api/v1/auth/verify-otp",
        "POST api/v1/auth/refresh",
        // The password sign-in: its callers have no token yet. The service itself admits only active ADMIN accounts and limits attempts.
        "POST api/v1/auth/admin/login",
        "GET api/v1",
        "* health/live",
        "* health/ready"
    };

    // Policies weaker than AdminOnly/PoojaShopOnly, and the only endpoints allowed to use them.
    private static readonly Dictionary<string, HashSet<string>> RestrictedPolicyUse = new(StringComparer.Ordinal)
    {
        [AdminAuthorization.PortalUser] = new(StringComparer.Ordinal) { "GET api/v1/auth/me" },
        [AdminAuthorization.ActiveSession] = new(StringComparer.Ordinal) { "POST api/v1/auth/logout" }
    };

    /// <summary>
    /// Every shop-owner endpoint, each with an ownership test below. A new /partner endpoint fails
    /// this test until it is added here and its ownership check is tested.
    /// </summary>
    private static readonly HashSet<string> KnownPartnerEndpoints = new(StringComparer.Ordinal)
    {
        "GET api/v1/partner/shops",
        "GET api/v1/partner/shops/{shopId:guid}",
        "GET api/v1/partner/shops/{shopId:guid}/product-categories",
        "GET api/v1/partner/shops/{shopId:guid}/products",
        "GET api/v1/partner/shops/{shopId:guid}/products/{productId:guid}",
        "POST api/v1/partner/shops/{shopId:guid}/products",
        "PUT api/v1/partner/shops/{shopId:guid}/products/{productId:guid}",
        "POST api/v1/partner/shops/{shopId:guid}/products/{productId:guid}/activate",
        "POST api/v1/partner/shops/{shopId:guid}/products/{productId:guid}/deactivate",
        "GET api/v1/partner/shops/{shopId:guid}/products/{productId:guid}/image",
        "PUT api/v1/partner/shops/{shopId:guid}/products/{productId:guid}/image",
        "DELETE api/v1/partner/shops/{shopId:guid}/products/{productId:guid}/image",
        "GET api/v1/partner/shops/{shopId:guid}/inventory/{productId:guid}",
        "GET api/v1/partner/shops/{shopId:guid}/inventory/{productId:guid}/movements",
        "POST api/v1/partner/shops/{shopId:guid}/inventory/{productId:guid}/opening-stock",
        "POST api/v1/partner/shops/{shopId:guid}/inventory/{productId:guid}/receipts",
        "POST api/v1/partner/shops/{shopId:guid}/inventory/{productId:guid}/adjustments",
        "POST api/v1/partner/shops/{shopId:guid}/inventory/{productId:guid}/write-offs",
        "POST api/v1/partner/shops/{shopId:guid}/inventory/{productId:guid}/stock-count",
        "GET api/v1/partner/shops/{shopId:guid}/orders",
        "GET api/v1/partner/shops/{shopId:guid}/orders/summary",
        "GET api/v1/partner/shops/{shopId:guid}/orders/{orderId:guid}",
        "POST api/v1/partner/shops/{shopId:guid}/orders/{orderId:guid}/confirm",
        "POST api/v1/partner/shops/{shopId:guid}/orders/{orderId:guid}/start-processing",
        "POST api/v1/partner/shops/{shopId:guid}/orders/{orderId:guid}/ready",
        "POST api/v1/partner/shops/{shopId:guid}/orders/{orderId:guid}/dispatch",
        "POST api/v1/partner/shops/{shopId:guid}/orders/{orderId:guid}/deliver",
        "POST api/v1/partner/shops/{shopId:guid}/orders/{orderId:guid}/cancel"
    };

    /// <summary>
    /// Partner endpoints whose ownership check needs MySQL: inventory is decided under the shop's row lock, which this database-free host
    /// cannot provide. InventoryApiMySqlTests sends each of them as another owner (404, nothing changed, a refused change recorded as
    /// Denied) and as an administrator (403); OrderActionApiMySqlTests does the same for the order endpoints (doc 28 §20). Every other
    /// partner endpoint is swept below.
    /// </summary>
    private static readonly HashSet<string> DatabaseCheckedPartnerEndpoints = new(StringComparer.Ordinal)
    {
        "GET api/v1/partner/shops/{shopId:guid}/inventory/{productId:guid}",
        "GET api/v1/partner/shops/{shopId:guid}/inventory/{productId:guid}/movements",
        "POST api/v1/partner/shops/{shopId:guid}/inventory/{productId:guid}/opening-stock",
        "POST api/v1/partner/shops/{shopId:guid}/inventory/{productId:guid}/receipts",
        "POST api/v1/partner/shops/{shopId:guid}/inventory/{productId:guid}/adjustments",
        "POST api/v1/partner/shops/{shopId:guid}/inventory/{productId:guid}/write-offs",
        "POST api/v1/partner/shops/{shopId:guid}/inventory/{productId:guid}/stock-count",
        "GET api/v1/partner/shops/{shopId:guid}/orders/{orderId:guid}",
        "POST api/v1/partner/shops/{shopId:guid}/orders/{orderId:guid}/confirm",
        "POST api/v1/partner/shops/{shopId:guid}/orders/{orderId:guid}/start-processing",
        "POST api/v1/partner/shops/{shopId:guid}/orders/{orderId:guid}/ready",
        "POST api/v1/partner/shops/{shopId:guid}/orders/{orderId:guid}/dispatch",
        "POST api/v1/partner/shops/{shopId:guid}/orders/{orderId:guid}/deliver",
        "POST api/v1/partner/shops/{shopId:guid}/orders/{orderId:guid}/cancel"
    };

    /// <summary>
    /// Partner endpoints without a shop id: they are filtered by the signed-in owner instead, and
    /// have their own test below. Every other partner endpoint must be scoped by {shopId:guid}.
    /// </summary>
    private static readonly HashSet<string> OwnerFilteredPartnerEndpoints = new(StringComparer.Ordinal)
    {
        "GET api/v1/partner/shops"
    };

    private static readonly HashSet<string> KnownPolicies = new(StringComparer.Ordinal)
    {
        AdminAuthorization.AdminOnly, AdminAuthorization.ContentApprover, AdminAuthorization.PoojaShopOnly, AdminAuthorization.PortalUser, AdminAuthorization.ActiveSession, AdminAuthorization.FoodPartner, AdminAuthorization.PanditPartner
    };

    /// <summary>
    /// The central shop administration endpoints. A new or renamed one fails the inventory test until it
    /// is added here, so no shop endpoint appears without review.
    /// </summary>
    private static readonly string[] AdminShopEndpoints =
    [
        "GET api/v1/admin/shops",
        "GET api/v1/admin/shops/{id:guid}",
        "POST api/v1/admin/shops",
        "PUT api/v1/admin/shops/{id:guid}",
        "POST api/v1/admin/shops/{id:guid}/activate",
        "POST api/v1/admin/shops/{id:guid}/deactivate",
        "PUT api/v1/admin/shops/{id:guid}/ownership"
    ];

    [Fact]
    public void TheAdminShopEndpoints_AreExactlyTheKnownSeven_EachRequiringOnlyAdminOnly()
    {
        var shops = Endpoints()
            .Where(endpoint => endpoint.Pattern == "api/v1/admin/shops" || endpoint.Pattern.StartsWith("api/v1/admin/shops/", StringComparison.Ordinal))
            .ToArray();

        Assert.Equal(AdminShopEndpoints.Order(StringComparer.Ordinal), shops.Select(endpoint => endpoint.Key).Order(StringComparer.Ordinal));
        Assert.All(shops, endpoint =>
        {
            Assert.False(endpoint.Anonymous, endpoint.Key);
            Assert.Equal(AdminAuthorization.AdminOnly, Assert.Single(endpoint.Policies));
        });
    }

    [Fact]
    public async Task EveryProtectedEndpoint_Answers401_ToAnonymousCallers_AndToCustomerAudienceTokens()
    {
        // A real, active administrator with a live session: only the token's audience is wrong.
        var admin = await factory.SeedUserAsync("+919420000031", RoleCodes.Admin);
        var customerToken = AdminApiFactory.MintAccessToken(admin, await factory.SeedSessionAsync(admin), AuthPolicyOptions.CustomerAudience, RoleCodes.Admin);
        using var client = factory.CreateClient();
        var protectedEndpoints = Endpoints().Where(endpoint => !endpoint.Anonymous && endpoint.Method != "*").ToArray();
        Assert.Contains(protectedEndpoints, endpoint => endpoint.Key == "POST api/v1/admin/shops/{id:guid}/activate");
        var problems = new List<string>();

        foreach (var endpoint in protectedEndpoints)
        {
            foreach (var token in new[] { null, customerToken })
            {
                using var request = new HttpRequestMessage(new HttpMethod(endpoint.Method), "/" + FillRoute(endpoint.Pattern, Guid.NewGuid()));
                if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                request.Headers.TryAddWithoutValidation("If-Match", "\"v1-1\"");
                using var response = await client.SendAsync(request);
                if (response.StatusCode != HttpStatusCode.Unauthorized)
                    problems.Add($"{endpoint.Key} answered {(int)response.StatusCode} to {(token is null ? "an anonymous caller" : "a customer-audience token")}");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void EveryEndpoint_IsAnonymousByIntent_OrNamesAnExplicitPolicy()
    {
        var endpoints = Endpoints();
        Assert.NotEmpty(endpoints);
        var problems = new List<string>();

        foreach (var endpoint in endpoints)
        {
            if (endpoint.Anonymous)
            {
                if (!AnonymousAllowed.Contains(endpoint.Key)) problems.Add($"{endpoint.Key}: anonymous but not in the allowlist");
                continue;
            }
            if (endpoint.AuthorizeData.Count == 0)
            {
                problems.Add($"{endpoint.Key}: no [Authorize]; it would fall back to {AdminAuthorization.PortalUser}");
                continue;
            }
            foreach (var data in endpoint.AuthorizeData)
            {
                if (string.IsNullOrEmpty(data.Policy)) problems.Add($"{endpoint.Key}: bare [Authorize] (default policy) instead of a named policy");
                else if (!KnownPolicies.Contains(data.Policy)) problems.Add($"{endpoint.Key}: unknown policy {data.Policy}");
                if (!string.IsNullOrEmpty(data.Roles)) problems.Add($"{endpoint.Key}: [Authorize(Roles)] trusts token claims; use a policy");
            }
            // It checks no role, so it is allowed only where the food services check the membership.
            if (endpoint.Policies.Contains(AdminAuthorization.FoodPartner) && !IsFoodPartner(endpoint)) problems.Add($"{endpoint.Key}: {AdminAuthorization.FoodPartner} is reserved for {FoodPartnerRoot}");
            if (endpoint.Policies.Contains(AdminAuthorization.PanditPartner) && !IsPanditPartner(endpoint)) problems.Add($"{endpoint.Key}: {AdminAuthorization.PanditPartner} is reserved for {PanditPartnerRoot}");
            foreach (var policy in endpoint.Policies)
                if (RestrictedPolicyUse.TryGetValue(policy, out var allowed) && !allowed.Contains(endpoint.Key))
                    problems.Add($"{endpoint.Key}: {policy} is reserved for {string.Join(", ", allowed)}");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    /// <summary>The other direction of the allowlist: an entry whose endpoint is gone or protected by now must not stay behind as an open permission.</summary>
    [Fact]
    public void TheAnonymousEndpoints_AreExactlyTheAllowlist() =>
        Assert.Equal(AnonymousAllowed.Order(StringComparer.Ordinal),
            Endpoints().Where(endpoint => endpoint.Anonymous).Select(endpoint => endpoint.Key).Distinct().Order(StringComparer.Ordinal));

    /// <summary>Why the password sign-in may be anonymous: it needs no token, but gives one only to an administrator with the right password.</summary>
    [Fact]
    public async Task ThePasswordSignIn_NeedsNoToken_ButAdmitsOnlyAdministratorsWithTheRightPassword()
    {
        const string password = "correct horse battery staple";
        await SeedPasswordAsync(await factory.SeedUserAsync("+919420000041", RoleCodes.Admin), "policy.admin", password);
        await SeedPasswordAsync(await factory.SeedUserAsync("+919420000042", RoleCodes.PoojaShop), "policy.owner", password);
        using var client = factory.CreateClient();

        async Task<(HttpStatusCode Status, string Body)> SignInAsync(string username, string secret)
        {
            using var response = await client.PostAsJsonAsync("/api/v1/auth/admin/login", new { username, password = secret });
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        var admitted = await SignInAsync("policy.admin", password);
        Assert.Equal(HttpStatusCode.OK, admitted.Status);
        Assert.Contains("accessToken", admitted.Body, StringComparison.Ordinal);

        foreach (var (username, secret) in new[] { ("policy.admin", "wrong horse battery staple"), ("policy.owner", password), ("policy.nobody", password) })
        {
            var refused = await SignInAsync(username, secret);
            Assert.Equal(HttpStatusCode.Unauthorized, refused.Status);
            Assert.Contains(AdminPasswordAuthService.InvalidCredentialsCode, refused.Body, StringComparison.Ordinal);
            Assert.DoesNotContain("accessToken", refused.Body, StringComparison.Ordinal);
        }
    }

    private async Task SeedPasswordAsync(User user, string username, string password)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var now = DateTimeOffset.UtcNow;
        await scope.ServiceProvider.GetRequiredService<IPasswordCredentialStore>().SaveAsync(new PasswordCredential
        {
            UserId = user.Id,
            Username = username,
            NormalizedUsername = Username.Normalize(username),
            PasswordHash = scope.ServiceProvider.GetRequiredService<ICredentialHasher>().Hash(password),
            CreatedAt = now,
            UpdatedAt = now,
            PasswordChangedAt = now
        }, CancellationToken.None);
    }

    [Fact]
    public void AdminAndCatalogEndpoints_RequireAdmin_PartnerEndpoints_RequireShopOwner()
    {
        var problems = new List<string>();
        foreach (var endpoint in Endpoints().Where(endpoint => !endpoint.Anonymous && !endpoint.Pattern.StartsWith("api/v1/auth/", StringComparison.Ordinal)))
        {
            var required = IsFoodPartner(endpoint) ? AdminAuthorization.FoodPartner
                : IsPanditPartner(endpoint) ? AdminAuthorization.PanditPartner
                : endpoint.Pattern.StartsWith("api/v1/partner/", StringComparison.Ordinal) ? AdminAuthorization.PoojaShopOnly : AdminAuthorization.AdminOnly;
            if (!endpoint.Policies.Contains(required)) problems.Add($"{endpoint.Key}: requires {required}");
        }
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));

        // The fallback policy itself still requires an active portal account; it is never anonymous.
        var options = factory.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<AuthorizationOptions>>().Value;
        Assert.NotNull(options.FallbackPolicy);
    }

    /// <summary>Every endpoint that decides what customers read. A new one fails this test until it is added here; the refusals are tested below.</summary>
    private static readonly string[] ContentApproverEndpoints =
    [
        "POST api/v1/admin/pooja-categories",
        "PUT api/v1/admin/pooja-categories/{categoryId:guid}",
        "POST api/v1/admin/pooja-categories/{categoryId:guid}/activate",
        "POST api/v1/admin/pooja-categories/{categoryId:guid}/deactivate",
        "POST api/v1/admin/poojas/{poojaId:guid}/approve",
        "POST api/v1/admin/poojas/{poojaId:guid}/reject",
        "POST api/v1/admin/poojas/{poojaId:guid}/publish",
        "POST api/v1/admin/poojas/{poojaId:guid}/unpublish",
        "POST api/v1/admin/poojas/{poojaId:guid}/archive"
    ];

    [Fact]
    public async Task EveryContentApproverEndpoint_RefusesOrdinaryAdministrators_EvenWithAForgedClaim()
    {
        var endpoints = Endpoints().Where(endpoint => endpoint.Policies.Contains(AdminAuthorization.ContentApprover)).ToArray();
        Assert.Equal(ContentApproverEndpoints.Order(StringComparer.Ordinal), endpoints.Select(endpoint => endpoint.Key).Order(StringComparer.Ordinal));
        var admin = await factory.SeedUserAsync("+919420000041", RoleCodes.Admin);
        var approverOnly = await factory.SeedUserAsync("+919420000042", RoleCodes.ContentApprover);
        using var client = factory.CreateClient();
        foreach (var user in new[] { admin, approverOnly })
        {
            var forged = AdminApiFactory.MintAccessToken(user, await factory.SeedSessionAsync(user), AuthPolicyOptions.AdminAudience, RoleCodes.Admin, RoleCodes.ContentApprover);
            foreach (var endpoint in endpoints)
            {
                using var request = new HttpRequestMessage(new HttpMethod(endpoint.Method), "/" + FillRoute(endpoint.Pattern, Guid.NewGuid()));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", forged);
                request.Headers.TryAddWithoutValidation("If-Match", "\"p1-1\"");
                using var response = await client.SendAsync(request);
                Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{endpoint.Key} answered {(int)response.StatusCode}");
            }
        }
    }

    [Fact]
    public async Task EveryAdminOnlyEndpoint_RefusesShopOwners_EvenWithForgedAdminClaims()
    {
        var owner = await factory.SeedUserAsync("+919420000001", RoleCodes.PoojaShop);
        var session = await factory.SeedSessionAsync(owner);
        var forged = AdminApiFactory.MintAccessToken(owner, session, AuthPolicyOptions.AdminAudience, RoleCodes.Admin, RoleCodes.PoojaShop);
        using var client = factory.CreateClient();

        var adminOnly = Endpoints().Where(endpoint => endpoint.Policies.Contains(AdminAuthorization.AdminOnly)).ToArray();
        Assert.Contains(adminOnly, endpoint => endpoint.Pattern.StartsWith("api/v1/admin/users", StringComparison.Ordinal));
        foreach (var endpoint in adminOnly)
        {
            using var request = new HttpRequestMessage(new HttpMethod(endpoint.Method), "/" + FillRoute(endpoint.Pattern, Guid.NewGuid()));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", forged);
            request.Headers.TryAddWithoutValidation("If-Match", "\"r1-any\"");
            using var response = await client.SendAsync(request);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{endpoint.Key} answered {(int)response.StatusCode} to a shop owner");
        }
    }

    [Fact]
    public async Task EveryPartnerEndpoint_IsKnown_ShopScoped_AndRefusesAnotherOwnersShop()
    {
        var partner = Endpoints().Where(endpoint => endpoint.Pattern.StartsWith("api/v1/partner/", StringComparison.Ordinal) && !IsFoodPartner(endpoint) && !IsPanditPartner(endpoint)).ToArray();
        Assert.Equal(KnownPartnerEndpoints.Order(StringComparer.Ordinal), partner.Select(endpoint => endpoint.Key).Order(StringComparer.Ordinal));
        Assert.All(partner.Where(endpoint => !OwnerFilteredPartnerEndpoints.Contains(endpoint.Key)),
            endpoint => Assert.Contains("{shopId:guid}", endpoint.Pattern, StringComparison.Ordinal));

        var ownerA = await factory.SeedUserAsync("+919420000011", RoleCodes.PoojaShop);
        var ownerB = await factory.SeedUserAsync("+919420000012", RoleCodes.PoojaShop);
        var admin = await factory.SeedUserAsync("+919420000013", RoleCodes.Admin);
        var shopA = Guid.NewGuid();
        var shopB = Guid.NewGuid();
        factory.Shops.Add(shopA, ownerA.Id, "Shop A");
        factory.Shops.Add(shopB, ownerB.Id, "Shop B");
        await factory.Orders.AddShopAsync(shopA, ownerA.Id, "Shop A"); // the order lists read shops from a store of their own
        var category = factory.Catalog.AddCategory($"Policy sweep {Guid.NewGuid():N}");
        // With a stored image, so the image endpoint has something to serve to the right owner.
        var imageKey = PoojaSamagri.Application.ProductImageKeys.New(Guid.NewGuid(), ".png");
        await factory.Images.SaveAsync(imageKey, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], "image/png");
        var productA = factory.Catalog.AddProduct(shopA, "Shop A", category, "Shop A lamp", "SWEEP-A", imageUrl: imageKey);
        var tokenA = AdminApiFactory.MintAccessToken(ownerA, await factory.SeedSessionAsync(ownerA), AuthPolicyOptions.AdminAudience, RoleCodes.PoojaShop);
        var tokenB = AdminApiFactory.MintAccessToken(ownerB, await factory.SeedSessionAsync(ownerB), AuthPolicyOptions.AdminAudience, RoleCodes.PoojaShop);
        var adminToken = AdminApiFactory.MintAccessToken(admin, await factory.SeedSessionAsync(admin), AuthPolicyOptions.AdminAudience, RoleCodes.Admin);
        using var client = factory.CreateClient();
        var values = new Dictionary<string, Guid>(StringComparer.Ordinal) { ["shopId"] = shopA, ["productId"] = productA.Id };

        partner = partner.Where(endpoint => !DatabaseCheckedPartnerEndpoints.Contains(endpoint.Key)).ToArray();
        foreach (var endpoint in partner.Where(endpoint => endpoint.Method == "GET" && !OwnerFilteredPartnerEndpoints.Contains(endpoint.Key)))
        {
            var url = "/" + FillRoute(endpoint.Pattern, values);
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, url, tokenA));
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(client, url, tokenB));
            Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(client, url, adminToken));
        }

        // Every write on shop A's data, sent by shop B's owner with a valid body and the current
        // version, is answered as missing and changes nothing; an administrator is refused outright.
        var version = Dharma.SharedKernel.Abstractions.EntityVersion.Of(productA.UpdatedAtUtc);
        foreach (var endpoint in partner.Where(endpoint => endpoint.Method != "GET"))
        {
            var url = "/" + FillRoute(endpoint.Pattern, values);
            Assert.True(await WriteStatusAsync(client, endpoint, url, tokenB, version, category.Id) == HttpStatusCode.NotFound, $"{endpoint.Key} did not refuse another owner");
            Assert.True(await WriteStatusAsync(client, endpoint, url, adminToken, version, category.Id) == HttpStatusCode.Forbidden, $"{endpoint.Key} did not refuse an administrator");
        }
        var unchanged = factory.Catalog.Product(productA.Id)!;
        Assert.Equal(("Shop A lamp", true, (string?)imageKey, productA.UpdatedAtUtc), (unchanged.Name, unchanged.IsActive, unchanged.ImageUrl, unchanged.UpdatedAtUtc));
        Assert.Contains(imageKey, factory.Images.Keys); // the image file was not removed either
        Assert.DoesNotContain((await factory.Catalog.ListProductsAsync(PoojaSamagri.Application.AdminProductQuery.Create(pageSize: 100))).Items,
            product => product.Name == "Intruder product");
    }

    private static async Task<HttpStatusCode> WriteStatusAsync(HttpClient client, EndpointInfo endpoint, string url, string token, string version, Guid categoryId)
    {
        using var request = new HttpRequestMessage(new HttpMethod(endpoint.Method), url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        if (endpoint.Pattern.EndsWith("/image", StringComparison.Ordinal) && endpoint.Method == "PUT")
        {
            var form = new MultipartFormDataContent();
            var file = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13]);
            file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            form.Add(file, "file", "lamp.png");
            request.Content = form;
        }
        else if (endpoint.Method is "POST" or "PUT" && (endpoint.Pattern.EndsWith("/products", StringComparison.Ordinal) || endpoint.Pattern.EndsWith("{productId:guid}", StringComparison.Ordinal)))
        {
            request.Content = System.Net.Http.Json.JsonContent.Create(new { categoryId, name = "Intruder product", sku = "SWEEP-A", price = 1m, isAvailable = true });
        }
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    [Fact]
    public async Task OwnerFilteredPartnerList_ReturnsOnlyTheCallersShops()
    {
        var ownerA = await factory.SeedUserAsync("+919420000021", RoleCodes.PoojaShop);
        var ownerB = await factory.SeedUserAsync("+919420000022", RoleCodes.PoojaShop);
        var admin = await factory.SeedUserAsync("+919420000023", RoleCodes.Admin);
        var shopA = Guid.NewGuid();
        var shopB = Guid.NewGuid();
        factory.Shops.Add(shopA, ownerA.Id, "List shop A");
        factory.Shops.Add(shopB, ownerB.Id, "List shop B");
        using var client = factory.CreateClient();

        async Task<string> BodyAsync(User user, string role)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/partner/shops");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",
                AdminApiFactory.MintAccessToken(user, await factory.SeedSessionAsync(user), AuthPolicyOptions.AdminAudience, role));
            using var response = await client.SendAsync(request);
            return $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}";
        }

        var listA = await BodyAsync(ownerA, RoleCodes.PoojaShop);
        Assert.StartsWith("200 ", listA, StringComparison.Ordinal);
        Assert.Contains(shopA.ToString(), listA, StringComparison.Ordinal);
        Assert.DoesNotContain(shopB.ToString(), listA, StringComparison.Ordinal);
        Assert.DoesNotContain(shopA.ToString(), await BodyAsync(ownerB, RoleCodes.PoojaShop), StringComparison.Ordinal);
        Assert.StartsWith("403 ", await BodyAsync(admin, RoleCodes.Admin), StringComparison.Ordinal);
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, string url, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    private sealed record EndpointInfo(string Method, string Pattern, bool Anonymous, IReadOnlyList<IAuthorizeData> AuthorizeData)
    {
        public string Key => $"{Method} {Pattern}";
        public HashSet<string> Policies => AuthorizeData.Select(data => data.Policy).OfType<string>().ToHashSet(StringComparer.Ordinal);
    }

    private const string FoodPartnerRoot = "api/v1/partner/food/";

    private const string PanditPartnerRoot = "api/v1/partner/pandits";

    private static bool IsPanditPartner(EndpointInfo endpoint) => endpoint.Pattern == PanditPartnerRoot || endpoint.Pattern.StartsWith(PanditPartnerRoot + "/", StringComparison.Ordinal);

    private static bool IsFoodPartner(EndpointInfo endpoint) => endpoint.Pattern.StartsWith(FoodPartnerRoot, StringComparison.Ordinal);

    private List<EndpointInfo> Endpoints()
    {
        _ = factory.CreateClient();
        return factory.Services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .SelectMany(endpoint =>
            {
                var methods = endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods;
                var pattern = (endpoint.RoutePattern.RawText ?? string.Empty).Trim('/');
                var anonymous = endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;
                var authorize = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
                return (methods is { Count: > 0 } ? methods : ["*"]).Select(method => new EndpointInfo(method, pattern, anonymous, authorize));
            })
            .ToList();
    }

    private static string FillRoute(string pattern, Guid id) => FillRoute(pattern, new Dictionary<string, Guid>(StringComparer.Ordinal), id);

    private static string FillRoute(string pattern, Dictionary<string, Guid> values, Guid? fallback = null) =>
        RouteParameter().Replace(pattern, match => match.Groups["name"].Value switch
        {
            "roleCode" => RoleCodes.Admin,
            "scheduleVersion" => "1", // a number: with an id the route would not match, and nothing would be checked
            var name when values.TryGetValue(name, out var value) => value.ToString(),
            _ => (fallback ?? Guid.NewGuid()).ToString()
        });

    [GeneratedRegex("\\{(?<name>[A-Za-z]+)(:[^}]*)?\\}")]
    private static partial Regex RouteParameter();
}
