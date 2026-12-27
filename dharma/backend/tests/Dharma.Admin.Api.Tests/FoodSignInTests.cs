using System.Net;
using System.Text.Json;
using Dharma.Identity.Domain;
using static Dharma.Admin.Api.Tests.FoodApiKit;

namespace Dharma.Admin.Api.Tests;

/// <summary>Members of a food business sign in to the admin API with a code, without any account role. Database-free host.</summary>
public sealed class FoodSignInTests(AdminApiFactory factory) : IClassFixture<AdminApiFactory>
{
    private const string Device = "food-sign-in";

    [Theory]
    [InlineData("owner")]
    [InlineData("manager")]
    [InlineData("kitchen_staff")]
    public async Task AnActiveMember_SignsIn_AndReachesOnlyTheOwnBusiness(string role)
    {
        var kit = await CreateAsync(factory);
        var (business, _) = await kit.ApprovedAsync();
        var (user, membership) = await kit.MemberAsync(business, role);
        var session = await SignInAsync(kit, user);
        Assert.Empty(session.GetProperty("user").GetProperty("roles").EnumerateArray());
        var member = user with { Token = session.GetProperty("accessToken").GetString()! };
        Assert.Equal(business, Id(Assert.Single((await kit.GetAsync($"{PartnerRoot}/businesses", member)).EnumerateArray())));
        foreach (var url in new[] { $"{AdminRoot}/businesses", "/api/v1/admin/users", "/api/v1/admin/shops", "/api/v1/partner/shops", "/api/v1/products", "/api/v1/auth/me" })
            Assert.Equal(HttpStatusCode.Forbidden, (await kit.SendAsync(HttpMethod.Get, url, member)).Status);

        // A renewal works while the membership is active. After the revocation, access ends at once and the renewal ends the session.
        var renewed = await RefreshAsync(kit, session);
        Assert.Equal(HttpStatusCode.OK, renewed.Status);
        Assert.Equal(HttpStatusCode.OK, (await kit.ChangeMemberAsync(business, membership, HttpMethod.Post, "revoke")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.SendAsync(HttpMethod.Get, $"{PartnerRoot}/businesses/{business}", member)).Status);
        ShopApiDriver.AssertProblem(await RefreshAsync(kit, renewed.Body), HttpStatusCode.Unauthorized, "session_revoked");
        Assert.Equal(HttpStatusCode.Unauthorized, (await kit.SendAsync(HttpMethod.Get, $"{PartnerRoot}/businesses", member)).Status);
        await AssertNoCodeAsync(kit, user);
    }

    [Fact]
    public async Task WithoutAnActiveMembershipAndAccount_NoCodeIsSent()
    {
        var kit = await CreateAsync(factory);
        await AssertNoCodeAsync(kit, await kit.UserAsync(RoleCodes.Customer));
        var (business, _) = await kit.ApprovedAsync();
        var (inactive, _) = await kit.MemberAsync(business, "owner");
        inactive.Account.IsActive = false;
        await factory.Identity.SaveUserAsync(inactive.Account, default);
        await AssertNoCodeAsync(kit, inactive);
    }

    [Fact]
    public async Task ARevocationBetweenCodeAndSignIn_LooksLikeAWrongCode()
    {
        var kit = await CreateAsync(factory);
        var (business, _) = await kit.ApprovedAsync();
        var (user, membership) = await kit.MemberAsync(business, "manager");
        var challenge = await RequestAsync(kit, user);
        await kit.ChangeMemberAsync(business, membership, HttpMethod.Post, "revoke");
        ShopApiDriver.AssertProblem(await VerifyAsync(kit, user, challenge), HttpStatusCode.Unauthorized, "otp_invalid");
    }

    private string? CodeFor(FoodUser user) => factory.Otp.TryGetOtp(user.Account.Phone.Normalized, out var code) ? code : null;

    private async Task AssertNoCodeAsync(FoodApiKit kit, FoodUser user)
    {
        var before = CodeFor(user);
        await RequestAsync(kit, user); // answered like any other
        Assert.Equal(before, CodeFor(user));
    }

    private static async Task<string> RequestAsync(FoodApiKit kit, FoodUser user)
    {
        var reply = await kit.SendAsync(HttpMethod.Post, "/api/v1/auth/request-otp", null, new { phoneNumber = user.Account.Phone.Normalized, deviceId = Device });
        Assert.Equal(HttpStatusCode.Accepted, reply.Status);
        return reply.Text("challengeId")!;
    }

    private Task<ApiReply> VerifyAsync(FoodApiKit kit, FoodUser user, string challenge) => kit.SendAsync(HttpMethod.Post, "/api/v1/auth/verify-otp", null,
        new { challengeId = challenge, phoneNumber = user.Account.Phone.Normalized, otp = CodeFor(user), deviceId = Device });

    private async Task<JsonElement> SignInAsync(FoodApiKit kit, FoodUser user)
    {
        var reply = await VerifyAsync(kit, user, await RequestAsync(kit, user));
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        return reply.Body;
    }

    private static Task<ApiReply> RefreshAsync(FoodApiKit kit, JsonElement session) =>
        kit.SendAsync(HttpMethod.Post, "/api/v1/auth/refresh", null, new { refreshToken = session.GetProperty("refreshToken").GetString(), deviceId = Device });
}
