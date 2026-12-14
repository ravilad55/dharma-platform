using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dharma.Identity.Domain;
using Microsoft.AspNetCore.Hosting;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The public admin request-otp response, over HTTP: eligible, ineligible and unknown phones, and an
/// SMS-provider outage, all produce the same status, headers and body shape, no sooner than the
/// configured minimum response time.
/// </summary>
public sealed class AdminOtpResponseTests(AdminApiFactory factory) : IClassFixture<AdminApiFactory>
{
    private const string Device = "otp-response-device";
    private readonly HttpClient client = factory.CreateClient();

    [Fact]
    public async Task EligibleIneligibleUnknownAndProviderFailure_AreIndistinguishable()
    {
        await factory.SeedUserAsync("+919500000001", RoleCodes.Admin);
        await factory.SeedUserAsync("+919500000002", RoleCodes.Customer);
        await factory.SeedUserAsync("+919500000003", RoleCodes.PoojaShop);
        await factory.SeedUserAsync("+919500000005", RoleCodes.Admin);
        var inactive = await factory.SeedUserAsync("+919500000004", RoleCodes.Admin);
        inactive.IsActive = false;
        await factory.Identity.SaveUserAsync(inactive, default);

        var eligible = await RequestAsync("+919500000001");
        var customer = await RequestAsync("+919500000002");
        var unknown = await RequestAsync("+919500000099");
        var inactiveAdmin = await RequestAsync("+919500000004");
        factory.Otp.FailWithException = false;
        var rejected = await RequestAsync("+919500000003");
        factory.Otp.FailWithException = true;
        var thrown = await RequestAsync("+919500000005");
        factory.Otp.FailWithException = null;

        var all = new[] { eligible, customer, unknown, inactiveAdmin, rejected, thrown };
        foreach (var response in all)
        {
            Assert.Equal(HttpStatusCode.Accepted, response.Status);
            Assert.Equal(eligible.ContentType, response.ContentType);
            Assert.Equal(eligible.HeaderNames, response.HeaderNames);
            Assert.Equal(eligible.PropertyNames, response.PropertyNames);
            Assert.True(response.Elapsed >= AdminApiFactory.MinimumResponseTime, $"Took {response.Elapsed.TotalMilliseconds} ms.");
            Assert.DoesNotContain("provider", response.Body, StringComparison.OrdinalIgnoreCase);
        }

        Assert.True(factory.Otp.TryGetOtp("+919500000001", out _));
        Assert.False(factory.Otp.TryGetOtp("+919500000002", out _));
        Assert.False(factory.Otp.TryGetOtp("+919500000099", out _));
        Assert.False(factory.Otp.TryGetOtp("+919500000004", out _));
        Assert.Null(await factory.Identity.GetUserByPhoneAsync("+919500000099", default));
    }

    [Theory]
    [InlineData("00:00:00")]
    [InlineData("00:00:31")]
    public void MinimumResponseTime_OutsideTheAllowedRange_StopsTheHostFromStarting(string value)
    {
        using var misconfigured = factory.WithWebHostBuilder(builder =>
            builder.UseSetting("Authentication:AdminOtpMinimumResponseTime", value));

        var error = Assert.ThrowsAny<Exception>(() => misconfigured.CreateClient());

        Assert.Contains("AdminOtpMinimumResponseTime", error.ToString(), StringComparison.Ordinal);
    }

    private async Task<Observed> RequestAsync(string phone)
    {
        var stopwatch = Stopwatch.StartNew();
        using var response = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = phone, deviceId = Device });
        var body = await response.Content.ReadAsStringAsync();
        stopwatch.Stop();

        using var json = JsonDocument.Parse(body);
        return new Observed(
            response.StatusCode,
            response.Content.Headers.ContentType?.ToString(),
            string.Join(",", response.Headers.Select(h => h.Key).Order(StringComparer.Ordinal)),
            string.Join(",", json.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)),
            body,
            stopwatch.Elapsed);
    }

    private sealed record Observed(HttpStatusCode Status, string? ContentType, string HeaderNames, string PropertyNames, string Body, TimeSpan Elapsed);
}
