using System.Collections.Concurrent;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Identity.Infrastructure;
using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Application;
using Dharma.Tests.Catalog;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The admin API with no database or Redis: in-memory identity store, captured OTP provider,
/// in-memory shop store and catalog, and a known signing key so tests can mint tokens for either
/// audience. Every request still goes through the real authentication, database-revalidating
/// authorization policies, controllers and AuthService.
/// </summary>
public sealed class AdminApiFactory : WebApplicationFactory<Program>
{
    public const string SigningKey = "admin-api-tests-signing-key-0123456789";
    public static readonly TimeSpan MinimumResponseTime = TimeSpan.FromMilliseconds(200);

    public CapturingOtpProvider Otp { get; } = new();
    public InMemoryShopStore Shops { get; } = new();
    public InMemoryCatalogAdminStore Catalog { get; } = new();
    public TempDirectoryImageStorage Images { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Test");
        builder.UseSetting("ConnectionStrings:Default", string.Empty);
        builder.UseSetting("Redis:ConnectionString", string.Empty);
        builder.UseSetting("Authentication:SigningKey", SigningKey);
        builder.UseSetting("Authentication:AdminOtpMinimumResponseTime", MinimumResponseTime.ToString());
        builder.ConfigureTestServices(services =>
        {
            if (services.Any(descriptor => descriptor.ServiceType == typeof(DharmaDbContext)))
                throw new InvalidOperationException("The isolated test host must not register a database.");
            services.AddSingleton<IOtpProvider>(Otp);
            services.AddSingleton<IShopStore>(Shops);
            services.AddSingleton<ICategoryAdminStore>(Catalog);
            services.AddSingleton<IProductAdminStore>(Catalog);
            services.AddSingleton<IProductImageStorage>(Images);
            services.AddSingleton<ICatalogQueryService, StubCatalog>();
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) Images.Dispose();
    }

    public IIdentityStore Identity => Services.GetRequiredService<IIdentityStore>();
    public ITokenService Tokens => Services.GetRequiredService<ITokenService>();

    public async Task<User> SeedUserAsync(string phone, params string[] roleCodes)
    {
        var user = new User { Phone = new PhoneNumber(phone), DisplayName = "Seeded" };
        await Identity.SaveUserAsync(user, default);
        foreach (var role in roleCodes.Select(RoleFor))
        {
            await Identity.SaveRoleAsync(role, default);
            await Identity.SaveUserRoleAsync(new UserRole { UserId = user.Id, RoleId = role.Id }, default);
        }
        return user;
    }

    public async Task<Session> SeedSessionAsync(User user)
    {
        var session = new Session { UserId = user.Id, ExpiresAt = DateTimeOffset.UtcNow.AddDays(1) };
        await Identity.SaveSessionAsync(session, default);
        return session;
    }

    /// <summary>An access token signed with this host's key and issuer, for any audience and any claimed roles.</summary>
    public static string MintAccessToken(User user, Session session, string audience, params string[] roles) =>
        Mint(user, session, audience, AuthPolicyOptions.AdminIssuer, SigningKey, null, roles);

    /// <summary>An access token with every setting chosen by the test.</summary>
    public static string Mint(User user, Session session, string audience, string issuer, string signingKey, string? keyId, params string[] roles) =>
        new JwtTokenService(Options.Create(new AuthPolicyOptions { SigningKey = signingKey, SigningKeyId = keyId, Audience = audience, Issuer = issuer }))
            .CreateAccessToken(user, session, roles).Token;

    private static Role RoleFor(string code) => code switch
    {
        RoleCodes.Admin => Role.Admin,
        RoleCodes.PoojaShop => Role.PoojaShop,
        RoleCodes.Customer => Role.Customer,
        _ => throw new ArgumentOutOfRangeException(nameof(code))
    };
}

public sealed class CapturingOtpProvider : IOtpProvider
{
    private readonly ConcurrentDictionary<string, string> otps = new();

    /// <summary>Simulates an SMS provider outage: rejects (false) or throws (true); null delivers.</summary>
    public bool? FailWithException { get; set; }

    public Task<OtpDeliveryResult> SendAsync(string normalizedPhone, string otp, CancellationToken cancellationToken = default)
    {
        if (FailWithException == true) throw new HttpRequestException($"provider outage for {normalizedPhone}");
        if (FailWithException == false) return Task.FromResult(new OtpDeliveryResult(false));
        otps[normalizedPhone] = otp;
        return Task.FromResult(new OtpDeliveryResult(true, "test-provider"));
    }

    public bool TryGetOtp(string normalizedPhone, out string? otp) => otps.TryGetValue(normalizedPhone, out otp);
}

public sealed class InMemoryShopStore : IShopStore
{
    private readonly ConcurrentDictionary<Guid, ShopSnapshot> shops = new();

    public void Add(Guid id, Guid ownerUserId, string name) =>
        shops[id] = new ShopSnapshot(id, ownerUserId, name, true, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

    public Task<ShopSnapshot?> GetShopAsync(Guid shopId, CancellationToken cancellationToken = default) =>
        Task.FromResult(shops.GetValueOrDefault(shopId));

    public Task<IReadOnlyList<ShopSnapshot>> ListShopsOwnedByAsync(Guid ownerUserId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ShopSnapshot>>(shops.Values.Where(s => s.OwnerUserId == ownerUserId).OrderBy(s => s.Name).ToArray());

    public Task<PagedResult<ShopSnapshot>> ListShopsAsync(ShopListQuery query, CancellationToken cancellationToken = default)
    {
        var all = shops.Values.OrderBy(s => s.Name).ToArray();
        return Task.FromResult(new PagedResult<ShopSnapshot>(all.Skip(query.Skip).Take(query.PageSize).ToArray(), query.Page, query.PageSize, all.Length));
    }
}

public sealed class StubCatalog : ICatalogQueryService
{
    private static readonly ProductCategoryDto Category = new(Guid.Parse("ec97e93d-85a1-4c47-a093-431edcbeb98b"), "Kits", null, 1);

    public Task<IReadOnlyList<ProductCategoryDto>> GetCategoriesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ProductCategoryDto>>([Category]);

    public Task<PagedResult<ProductSummaryDto>> GetProductsAsync(ProductQuery query, CancellationToken cancellationToken = default) =>
        Task.FromResult(new PagedResult<ProductSummaryDto>([], query.Page, query.PageSize, 0));

    public Task<ProductDetailsDto?> GetProductAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult<ProductDetailsDto?>(null);

    public Task<string?> GetVisibleProductImageKeyAsync(Guid id, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);
}
