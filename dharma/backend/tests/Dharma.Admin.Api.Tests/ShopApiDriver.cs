using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Persistence;
using Dharma.Order.Domain;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Dharma.Tests.Isolation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MySqlConnector;

namespace Dharma.Admin.Api.Tests;

/// <summary>An HTTP answer: status, JSON body (default when there is none), ETag, correlation id and media type.</summary>
internal sealed record ApiReply(HttpStatusCode Status, JsonElement Body, string? ETag, string CorrelationId, string? ContentType)
{
    public string? Code => Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty("code", out var code) ? code.GetString() : null;

    public string? Text(string property) => Body.GetProperty(property).GetString();

    public override string ToString() => $"{(int)Status} {Code} {Body}";
}

/// <summary>The rows <see cref="ShopApiDriver.SeedTradeAsync"/> created for one shop.</summary>
internal sealed record ShopTrade(Guid CategoryId, Guid ProductId, Guid CartId, Guid OrderId);

/// <summary>
/// Step 6 helper for HTTP tests against the admin host on the isolated MySQL server: seeds users and
/// shops, signs in through OTP, mints tokens (with the host's own key or a foreign one), sends
/// requests, and reads the database, including whole-database snapshots (<see cref="DatabaseState"/>).
/// </summary>
internal sealed class ShopApiDriver(AdminMySqlFactory factory, string phonePrefix)
{
    public const string Shops = "/api/v1/admin/shops";
    public const string Users = "/api/v1/admin/users";
    public const string PartnerShops = "/api/v1/partner/shops";
    private const string Device = "step6-device";
    private const string ForeignSigningKey = "step6-a-key-this-host-has-never-trusted-0123456789";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    // Static: xUnit creates a new test class (and driver) for every test, while the database is per class.
    private static int sequence;

    public HttpClient Client { get; } = factory.CreateClient();

    public Task<ApiReply> SendAsync(HttpMethod method, string url, string? token, object? body = null, string? ifMatch = null) =>
        SendAsync(Client, method, url, token, body, ifMatch);

    public static async Task<ApiReply> SendAsync(HttpClient client, HttpMethod method, string url, string? token, object? body = null, string? ifMatch = null, string? correlationId = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null) request.Content = body as HttpContent ?? JsonContent.Create(body, options: JsonOptions);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        if (correlationId is not null) request.Headers.TryAddWithoutValidation("X-Correlation-ID", correlationId);
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        var parsed = default(JsonElement);
        if (text.Length > 0 && mediaType?.EndsWith("json", StringComparison.Ordinal) == true)
        {
            using var document = JsonDocument.Parse(text);
            parsed = document.RootElement.Clone();
        }
        return new ApiReply(response.StatusCode, parsed, response.Headers.ETag?.ToString(),
            response.Headers.TryGetValues("X-Correlation-ID", out var ids) ? ids.Single() : string.Empty, mediaType);
    }

    /// <summary>A ProblemDetails answer with the API's code and the request's correlation id as traceId.</summary>
    public static void AssertProblem(ApiReply reply, HttpStatusCode status, string code)
    {
        Assert.True(reply.Status == status && reply.Code == code, $"expected {(int)status} {code}, got {reply}");
        Assert.Equal("application/problem+json", reply.ContentType);
        Assert.Equal(reply.CorrelationId, reply.Body.GetProperty("traceId").GetString());
    }

    // ---- people and tokens ----

    public async Task<(Guid Id, string Phone)> SeedUserAsync(bool active, params string[] roleCodes)
    {
        var id = Guid.NewGuid();
        var phone = $"{phonePrefix}{Interlocked.Increment(ref sequence):D7}";
        await ExecuteAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            db.IdentityUsers.Add(new IdentityUserRecord { Id = id, PhoneNormalized = phone, PhoneLookupHash = phone, DisplayName = "Step 6", IsActive = active, CreatedAt = now, UpdatedAt = now });
            foreach (var role in new[] { Role.Admin, Role.PoojaShop, Role.Customer, Role.ContentApprover, Role.BookingContact })
            {
                if (!await db.IdentityRoles.AnyAsync(r => r.Code == role.Code))
                    db.IdentityRoles.Add(new IdentityRoleRecord { Id = role.Id, Code = role.Code, Description = role.Description });
            }
            await db.SaveChangesAsync();
            foreach (var code in roleCodes)
            {
                var roleId = (await db.IdentityRoles.SingleAsync(r => r.Code == code)).Id;
                db.IdentityUserRoles.Add(new IdentityUserRoleRecord { UserId = id, RoleId = roleId, AssignedAt = now });
            }
            await db.SaveChangesAsync();
        });
        return (id, phone);
    }

    /// <summary>A new active user with these roles, signed in through OTP like a real portal user.</summary>
    public async Task<(Guid Id, string Token)> SignInAsync(params string[] roleCodes)
    {
        var (id, phone) = await SeedUserAsync(true, roleCodes);
        using var request = await Client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = phone, deviceId = Device });
        var challenge = await request.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.True(factory.Otp.TryGetOtp(phone, out var otp));
        using var verify = await Client.PostAsJsonAsync("/api/v1/auth/verify-otp",
            new { challengeId = challenge.GetProperty("challengeId").GetGuid(), phoneNumber = phone, otp, deviceId = Device });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        return (id, (await verify.Content.ReadFromJsonAsync<JsonElement>(JsonOptions)).GetProperty("accessToken").GetString()!);
    }

    /// <summary>
    /// A token signed with this host's own key, for a new active session of <paramref name="sessionOwnerId"/>
    /// (by default the user), claiming whatever roles the test chooses: a forged claim, not a stolen key.
    /// </summary>
    public async Task<(string Token, Guid SessionId)> MintAsync(Guid userId, string[] claimedRoles, Guid? sessionOwnerId = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IIdentityStore>();
        var user = await store.GetUserAsync(userId, default) ?? new User { Id = userId, Phone = new PhoneNumber("+910000000001") };
        var session = new Session { UserId = sessionOwnerId ?? userId, ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) };
        await store.SaveSessionAsync(session, default);
        return (scope.ServiceProvider.GetRequiredService<ITokenService>().CreateAccessToken(user, session, claimedRoles).Token, session.Id);
    }

    /// <summary>A token with the host's issuer and audience but signed with a key the host never trusted.</summary>
    public async Task<string> MintWithForeignKeyAsync(Guid userId, string[] claimedRoles)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IIdentityStore>();
        var user = await store.GetUserAsync(userId, default) ?? throw new InvalidOperationException("Unknown user.");
        var session = new Session { UserId = userId, ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) };
        await store.SaveSessionAsync(session, default);
        var policy = scope.ServiceProvider.GetRequiredService<IOptions<AuthPolicyOptions>>().Value;
        return AdminApiFactory.Mint(user, session, policy.Audience, policy.Issuer, ForeignSigningKey, policy.SigningKeyId, claimedRoles);
    }

    public Task<int> RevokeSessionAsync(Guid sessionId) =>
        QueryAsync(db => db.IdentitySessions.Where(s => s.Id == sessionId).ExecuteUpdateAsync(set => set.SetProperty(s => s.State, SessionState.Revoked)));

    public Task<int> SetAccountActiveAsync(Guid userId, bool active) =>
        QueryAsync(db => db.IdentityUsers.Where(u => u.Id == userId).ExecuteUpdateAsync(set => set.SetProperty(u => u.IsActive, active)));

    // ---- shops and their trade ----

    public async Task<Guid> SeedShopAsync(ShopOperatedBy operatedBy, Guid? owner, bool active, string name)
    {
        var id = Guid.NewGuid();
        await ExecuteAsync(db =>
        {
            var now = EntityVersion.Truncate(DateTimeOffset.UtcNow.AddMinutes(-1));
            db.PoojaShops.Add(new PoojaShopRecord { Id = id, OperatedBy = operatedBy, OwnerUserId = owner, Name = name, IsActive = active, CreatedAtUtc = now, UpdatedAtUtc = now });
            return db.SaveChangesAsync();
        });
        return id;
    }

    /// <summary>For one shop: a category, an approved product, a customer's cart holding it, and an order of it.</summary>
    public async Task<ShopTrade> SeedTradeAsync(Guid shopId, Guid customerId)
    {
        var trade = new ShopTrade(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var tag = trade.ProductId.ToString("N")[..12];
        await ExecuteAsync(async db =>
        {
            var now = EntityVersion.Truncate(DateTimeOffset.UtcNow.AddMinutes(-1));
            db.ProductCategories.Add(new ProductCategoryRecord { Id = trade.CategoryId, Name = $"Category {tag}", SortOrder = 1, IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now });
            await db.SaveChangesAsync();
            db.Products.Add(new ProductRecord
            {
                Id = trade.ProductId, PoojaShopId = shopId, CategoryId = trade.CategoryId, Name = $"Diya {tag}", Sku = $"SKU-{tag}", Price = 149.50m,
                Currency = "INR", IsActive = true, IsAvailable = true, ApprovalStatus = ProductApprovalStatus.Approved, CreatedAtUtc = now, UpdatedAtUtc = now
            });
            db.Carts.Add(new CartRecord { Id = trade.CartId, CustomerId = customerId, ShopId = shopId, Currency = "INR", Status = CartStatus.Active, CreatedAtUtc = now, UpdatedAtUtc = now });
            db.Orders.Add(new OrderRecord
            {
                Id = trade.OrderId, OrderNumber = $"S6-{tag}", CustomerId = customerId, ShopId = shopId, Status = OrderStatus.Pending, Currency = "INR",
                Subtotal = 149.50m, TotalAmount = 149.50m, CreatedAtUtc = now, UpdatedAtUtc = now
            });
            await db.SaveChangesAsync();
            db.CartItems.Add(new CartItemRecord { Id = Guid.NewGuid(), CartId = trade.CartId, ProductId = trade.ProductId, Quantity = 1, UnitPrice = 149.50m, Currency = "INR", CreatedAtUtc = now, UpdatedAtUtc = now });
            db.OrderItems.Add(new OrderItemRecord
            {
                Id = Guid.NewGuid(), OrderId = trade.OrderId, ProductId = trade.ProductId, ProductNameSnapshot = $"Diya {tag}", SkuSnapshot = $"SKU-{tag}",
                Quantity = 1, UnitPrice = 149.50m, LineTotal = 149.50m, Currency = "INR"
            });
            await db.SaveChangesAsync();
        });
        return trade;
    }

    // ---- reading the database ----

    public Task<PoojaShopRecord> ShopAsync(Guid shopId) => QueryAsync(db => db.PoojaShops.AsNoTracking().SingleAsync(s => s.Id == shopId));

    public async Task<string> ShopVersionAsync(Guid shopId) => $"\"{EntityVersion.Of((await ShopAsync(shopId)).UpdatedAtUtc)}\"";

    public async Task<string> UserVersionAsync(Guid userId) => $"\"{RoleManagementService.VersionOf(await RolesAsync(userId))}\"";

    public Task<string[]> RolesAsync(Guid userId) => QueryAsync(async db =>
        (await db.IdentityUserRoles.AsNoTracking().Where(ur => ur.UserId == userId)
            .Join(db.IdentityRoles.AsNoTracking(), ur => ur.RoleId, r => r.Id, (ur, r) => r.Code).ToListAsync())
        .Order(StringComparer.Ordinal).ToArray());

    public Task<List<AdminAuditEventRecord>> AuditAsync(string correlationId) =>
        QueryAsync(db => db.AdminAuditEvents.AsNoTracking().Where(e => e.CorrelationId == correlationId).ToListAsync());

    public Task<List<AdminAuditEventRecord>> AuditOfTargetAsync(Guid targetId) =>
        QueryAsync(db => db.AdminAuditEvents.AsNoTracking().Where(e => e.TargetId == targetId.ToString()).OrderBy(e => e.OccurredAtUtc).ThenBy(e => e.Id).ToListAsync());

    /// <summary>Shops whose owner does not hold POOJA_SHOP. The rule is that there are none.</summary>
    public Task<int> ShopsOwnedWithoutPoojaShopAsync() => QueryAsync(db => db.PoojaShops.CountAsync(shop => shop.OwnerUserId != null
        && !db.IdentityUserRoles.Any(ur => ur.UserId == shop.OwnerUserId
            && db.IdentityRoles.Any(role => role.Id == ur.RoleId && role.Code == RoleCodes.PoojaShop))));

    public async Task<T> QueryAsync<T>(Func<DharmaDbContext, Task<T>> query)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<DharmaDbContext>());
    }

    public async Task ExecuteAsync(Func<DharmaDbContext, Task> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<DharmaDbContext>());
    }

    /// <summary>Every table of this host's test database: definition, row count and a digest of every row.</summary>
    public async Task<DatabaseState> CaptureAsync()
    {
        await using var connection = await OpenRawAsync();
        return await DatabaseState.CaptureAsync(connection);
    }

    public async Task<List<string[]>> RowsAsync(string sql)
    {
        await using var connection = await OpenRawAsync();
        return await ShopMigrationKit.RowsAsync(connection, sql);
    }

    private async Task<MySqlConnection> OpenRawAsync()
    {
        var name = await QueryAsync(db => Task.FromResult(db.Database.GetDbConnection().Database));
        var connection = new MySqlConnection(new MySqlConnectionStringBuilder(IsolatedTestInfrastructure.Resolve(name).MySql) { GuidFormat = MySqlGuidFormat.None }.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }
}
