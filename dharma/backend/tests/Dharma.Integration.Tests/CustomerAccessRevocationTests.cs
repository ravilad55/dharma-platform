using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Identity.Infrastructure;
using Dharma.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Dharma.Integration.Tests;

/// <summary>
/// Immediate revocation on the customer API, against the isolated MySQL and Redis stack. Every test
/// signs in for real, changes the account or session in MySQL (or through the API) **after** the access
/// token was issued, and then reuses the same, still-unexpired access token. A 401 therefore proves the
/// per-request database check, not JWT expiry.
/// </summary>
public sealed class CustomerAccessRevocationTests(RedisMySqlWebApplicationFactory factory) : IClassFixture<RedisMySqlWebApplicationFactory>
{
    private const string Protected = "/api/v1/addresses";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient client = factory.CreateClient();

    // 1. Active customer with an active session can access a protected endpoint.
    [Fact]
    public async Task ActiveCustomerAndSession_CanAccessProtectedEndpoints()
    {
        var session = await SignInAsync("+919700000001");

        Assert.Equal(HttpStatusCode.OK, await GetAsync(Protected, session.AccessToken));
        Assert.Equal(HttpStatusCode.OK, await GetAsync("/api/v1/cart", session.AccessToken));
        Assert.Equal(HttpStatusCode.OK, await GetAsync("/api/v1/auth/me", session.AccessToken));
    }

    // 2. Deactivation after the token was issued prevents further access at once.
    [Fact]
    public async Task DeactivatingTheCustomer_RevokesAccessImmediately_WithTheSameToken()
    {
        var session = await SignInAsync("+919700000002");
        Assert.Equal(HttpStatusCode.OK, await GetAsync(Protected, session.AccessToken));

        await UpdateUserAsync(session.User.Id, user => user.IsActive = false);

        await AssertUnauthorizedAsync(Protected, session.AccessToken);
        await AssertUnauthorizedAsync("/api/v1/orders", session.AccessToken);
        await AssertUnauthorizedAsync("/api/v1/auth/me", session.AccessToken);

        // Reactivation restores access with the same token: the decision is made per request.
        await UpdateUserAsync(session.User.Id, user => user.IsActive = true);
        Assert.Equal(HttpStatusCode.OK, await GetAsync(Protected, session.AccessToken));
    }

    // 3. Revoking the session after the token was issued prevents further access at once.
    [Theory]
    [InlineData(SessionState.Revoked)]
    [InlineData(SessionState.SecurityRevoked)]
    [InlineData(SessionState.Expired)]
    public async Task EndingTheSessionInTheDatabase_RevokesAccessImmediately(SessionState state)
    {
        var session = await SignInAsync($"+91970000001{(int)state}");
        Assert.Equal(HttpStatusCode.OK, await GetAsync(Protected, session.AccessToken));

        await UpdateSessionAsync(session.SessionId, record => record.State = state);

        await AssertUnauthorizedAsync(Protected, session.AccessToken);
    }

    // 4. Logout prevents further protected access at once.
    [Fact]
    public async Task Logout_RevokesAccessImmediately()
    {
        var session = await SignInAsync("+919700000003");

        using var logout = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/logout") { Content = JsonContent.Create(new { sessionId = session.SessionId }) };
        logout.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(logout)).StatusCode);

        await AssertUnauthorizedAsync(Protected, session.AccessToken);
        await AssertUnauthorizedAsync("/api/v1/auth/me", session.AccessToken);
    }

    // 5. Refresh-token reuse detection revokes the session and the access token stops working.
    [Fact]
    public async Task RefreshTokenReuseDetection_RevokesAccessImmediately()
    {
        var session = await SignInAsync("+919700000004");
        var rotated = await RefreshAsync(session.RefreshToken);
        Assert.Equal(HttpStatusCode.OK, await GetAsync(Protected, rotated!.AccessToken));

        // Replaying the consumed refresh token is reuse: the whole family and the session are revoked.
        using var replay = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = session.RefreshToken, deviceId = "revocation-tests" });
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.Contains("refresh_reuse_detected", await replay.Content.ReadAsStringAsync());

        await AssertUnauthorizedAsync(Protected, rotated.AccessToken);
        await AssertUnauthorizedAsync(Protected, session.AccessToken);
    }

    // 6. Expired sessions (by time) are rejected even though the access token is still valid.
    [Fact]
    public async Task SessionPastItsExpiry_IsRejected()
    {
        var session = await SignInAsync("+919700000005");

        await UpdateSessionAsync(session.SessionId, record => record.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1));

        await AssertUnauthorizedAsync(Protected, session.AccessToken);
    }

    // 6/7. Unknown sessions and another user's session are rejected; so is a deleted or unknown user.
    [Fact]
    public async Task TokensForUnknownSessionsOtherUsersSessionsOrUnknownUsers_AreRejected()
    {
        var alice = await SignInAsync("+919700000006");
        var bob = await SignInAsync("+919700000007");

        // Alice's identity with Bob's session id: validly signed, but the session is not hers.
        var crossed = Mint(alice.User.Id, bob.SessionId);
        var unknownSession = Mint(alice.User.Id, Guid.NewGuid());
        var unknownUser = Mint(Guid.NewGuid(), alice.SessionId);
        var control = Mint(alice.User.Id, alice.SessionId);

        Assert.Equal(HttpStatusCode.OK, await GetAsync(Protected, control));
        await AssertUnauthorizedAsync(Protected, crossed);
        await AssertUnauthorizedAsync(Protected, unknownSession);
        await AssertUnauthorizedAsync(Protected, unknownUser);
    }

    // 9. Anonymous catalog access is unchanged and does not consult the session.
    [Fact]
    public async Task AnonymousCatalog_IsUnchanged_EvenWithARevokedToken()
    {
        var session = await SignInAsync("+919700000008");
        await UpdateSessionAsync(session.SessionId, record => record.State = SessionState.Revoked);

        using var anonymous = await client.GetAsync("/api/v1/product-categories");
        Assert.Equal(HttpStatusCode.OK, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await GetAsync("/api/v1/product-categories", session.AccessToken));
        Assert.Equal(HttpStatusCode.OK, await GetAsync("/api/v1/products?page=1&pageSize=5", session.AccessToken));
    }

    // 10. Customer sign-in, refresh and /me contracts are unchanged for a healthy session.
    [Fact]
    public async Task CustomerAuthenticationFlow_IsUnchanged()
    {
        var session = await SignInAsync("+919700000009");
        var rotated = await RefreshAsync(session.RefreshToken);

        Assert.NotNull(rotated);
        Assert.Equal(session.SessionId, rotated!.SessionId);
        Assert.Contains(RoleCodes.Customer, rotated.User.Roles);
        Assert.Equal(HttpStatusCode.OK, await GetAsync("/api/v1/auth/me", rotated.AccessToken));
    }

    private static string Mint(Guid userId, Guid sessionId) =>
        new JwtTokenService(Options.Create(new AuthPolicyOptions { SigningKey = RedisMySqlWebApplicationFactory.SigningKey, Issuer = AuthPolicyOptions.CustomerIssuer, Audience = AuthPolicyOptions.CustomerAudience }))
            .CreateAccessToken(new User { Id = userId, Phone = new PhoneNumber("+919700099999") }, new Session { Id = sessionId, UserId = userId }, [RoleCodes.Customer]).Token;

    private async Task<SessionBody> SignInAsync(string phone)
    {
        using var request = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = phone, deviceId = "revocation-tests" });
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
        var challenge = await request.Content.ReadFromJsonAsync<ChallengeBody>(JsonOptions);
        Assert.True(factory.TryGetOtp(phone, out var otp));
        using var verify = await client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { challengeId = challenge!.ChallengeId, phoneNumber = phone, otp, deviceId = "revocation-tests" });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        return (await verify.Content.ReadFromJsonAsync<SessionBody>(JsonOptions))!;
    }

    private async Task<SessionBody?> RefreshAsync(string refreshToken)
    {
        using var response = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken, deviceId = "revocation-tests" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<SessionBody>(JsonOptions);
    }

    private async Task<HttpStatusCode> GetAsync(string path, string accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    private async Task AssertUnauthorizedAsync(string path, string accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        // A challenge, not a 403: the client must sign in again.
        Assert.Contains("Bearer", response.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
    }

    private async Task UpdateUserAsync(Guid userId, Action<IdentityUserRecord> change)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        change(await db.IdentityUsers.SingleAsync(user => user.Id == userId));
        await db.SaveChangesAsync();
    }

    private async Task UpdateSessionAsync(Guid sessionId, Action<IdentitySessionRecord> change)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        change(await db.IdentitySessions.SingleAsync(session => session.Id == sessionId));
        await db.SaveChangesAsync();
    }

    private sealed record ChallengeBody(Guid ChallengeId);
    private sealed record UserBody(Guid Id, IReadOnlyList<string> Roles);
    private sealed record SessionBody(UserBody User, string AccessToken, string RefreshToken, Guid SessionId);
}
