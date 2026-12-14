using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using Dharma.Api.Hosting.Authorization;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Integration.Tests;

/// <summary>
/// Per-request customer access validation without MySQL: a failing identity store must never let a
/// request through, and every controller action that is not explicitly anonymous must run the check.
/// </summary>
public sealed class CustomerAccessFailClosedTests(CustomerApiFactory factory) : IClassFixture<CustomerApiFactory>
{
    // 8. Database unavailable during validation: the request is refused and no detail leaks.
    [Fact]
    public async Task StoreFailureDuringValidation_FailsClosed_WithAGenericProblem()
    {
        var user = new User { Phone = new PhoneNumber("+919500000901") };
        var session = new Session { UserId = user.Id, FamilyId = Guid.NewGuid(), ExpiresAt = DateTimeOffset.UtcNow.AddDays(1) };
        await factory.Identity.SaveUserAsync(user, default);
        await factory.Identity.SaveSessionAsync(session, default);
        await factory.Identity.SaveRoleAsync(Role.Customer, default);
        await factory.Identity.SaveUserRoleAsync(new UserRole { UserId = user.Id, RoleId = Role.Customer.Id }, default);
        var token = CustomerApiFactory.MintAccessToken(user, session, AuthPolicyOptions.CustomerAudience, RoleCodes.Customer);

        using var failing = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IIdentityStore>(sp => FailingIdentityStore.Wrap(factory.Identity))));
        using var client = failing.CreateClient();

        foreach (var path in new[] { "/api/v1/auth/me", "/api/v1/cart", "/api/v1/addresses" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await client.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();

            Assert.False(response.IsSuccessStatusCode, $"{path} must not succeed when validation cannot run");
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.Contains("request-failed", body, StringComparison.Ordinal);
            Assert.DoesNotContain(FailingIdentityStore.Message, body, StringComparison.Ordinal);
            Assert.DoesNotContain("at Dharma.", body, StringComparison.Ordinal);
        }

        // The same token works once the store is healthy again, so only the failure caused the refusal.
        using var healthy = factory.CreateClient();
        using var check = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        check.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.OK, (await healthy.SendAsync(check)).StatusCode);
    }

    // Coverage: every non-anonymous customer action requires the per-request account and session check.
    [Fact]
    public async Task EveryProtectedCustomerEndpoint_RunsTheAccountAndSessionCheck()
    {
        _ = factory.CreateClient();
        var provider = factory.Services.GetRequiredService<IAuthorizationPolicyProvider>();
        var endpoints = factory.Services.GetServices<EndpointDataSource>().SelectMany(source => source.Endpoints)
            .Where(endpoint => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is not null)
            .ToList();
        Assert.NotEmpty(endpoints);

        var unprotected = new List<string>();
        var protectedCount = 0;
        foreach (var endpoint in endpoints)
        {
            if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null) continue;
            var policy = await AuthorizationPolicy.CombineAsync(provider,
                endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>(), endpoint.Metadata.GetOrderedMetadata<AuthorizationPolicy>());
            if (policy is null || !policy.Requirements.OfType<CurrentAccessRequirement>().Any(requirement => requirement.RequireActiveAccount))
                unprotected.Add(endpoint.DisplayName ?? endpoint.ToString()!);
            else
                protectedCount++;
        }

        Assert.Empty(unprotected);
        Assert.True(protectedCount >= 10, $"expected the customer API's protected actions, found {protectedCount}");
    }

    /// <summary>Delegates to the real store but throws on the lookups the access check performs.</summary>
    public class FailingIdentityStore : DispatchProxy
    {
        public const string Message = "simulated-database-outage-detail";
        private IIdentityStore inner = null!;

        public static IIdentityStore Wrap(IIdentityStore inner)
        {
            var proxy = Create<IIdentityStore, FailingIdentityStore>();
            ((FailingIdentityStore)(object)proxy).inner = inner;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name is nameof(IIdentityStore.GetUserAsync) or nameof(IIdentityStore.GetSessionAsync))
                throw new InvalidOperationException(Message);
            return targetMethod.Invoke(inner, args);
        }
    }
}
