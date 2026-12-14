using System.Net;
using Dharma.Api.Hosting.Configuration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Dharma.Integration.Tests;

public sealed class CorsConfigurationTests
{
    [Theory]
    [InlineData("*")]
    [InlineData("https://*.dharma.app")]
    [InlineData("https://admin.dharma.app/path")]
    [InlineData("https://user:pass@admin.dharma.app")]
    [InlineData("admin.dharma.app")]
    [InlineData("ftp://admin.dharma.app")]
    public void InvalidOrigins_FailStartup(string origin)
    {
        Assert.Throws<InvalidOperationException>(() => CorsConfiguration.ReadAllowedOrigins(Config(origin), new Env("Development")));
    }

    [Fact]
    public void HttpOrigins_AreRefusedOutsideDevelopmentAndTest()
    {
        Assert.Throws<InvalidOperationException>(() => CorsConfiguration.ReadAllowedOrigins(Config("http://admin.dharma.app"), new Env("Production")));
        Assert.Throws<InvalidOperationException>(() => CorsConfiguration.ReadAllowedOrigins(Config("http://admin.dharma.app"), new Env("Staging")));
        Assert.Equal(["http://localhost:5173"], CorsConfiguration.ReadAllowedOrigins(Config("http://localhost:5173"), new Env("Development")));
    }

    [Fact]
    public void Origins_AreNormalizedAndDeduplicated()
    {
        var origins = CorsConfiguration.ReadAllowedOrigins(Config("https://Admin.Dharma.app/", "https://admin.dharma.app", " "), new Env("Production"));

        Assert.Equal(["https://admin.dharma.app"], origins);
    }

    [Fact]
    public void NoConfiguredOrigins_AllowsNone()
    {
        Assert.Empty(CorsConfiguration.ReadAllowedOrigins(new ConfigurationBuilder().Build(), new Env("Production")));
    }

    private static IConfiguration Config(params string[] origins) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(origins.Select((origin, i) => new KeyValuePair<string, string?>($"{CorsConfiguration.SectionKey}:{i}", origin)))
            .Build();

    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "tests";
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

/// <summary>The API host applies the configured origins and never reflects other origins or allows credentials.</summary>
public sealed class CorsApiTests : IClassFixture<CorsApiTests.Factory>
{
    private const string AllowedOrigin = "http://localhost:5173";
    private readonly HttpClient client;

    public CorsApiTests(Factory factory) => client = factory.CreateClient();

    [Fact]
    public async Task AllowedOrigin_IsEchoed_WithoutCredentials()
    {
        var response = await Preflight(AllowedOrigin);

        Assert.Equal(AllowedOrigin, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.False(response.Headers.Contains("Access-Control-Allow-Credentials"));
    }

    [Fact]
    public async Task OtherOrigin_IsNotAllowed()
    {
        var response = await Preflight("https://evil.example");

        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    private Task<HttpResponseMessage> Preflight(string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Options, "/api/v1/auth/me");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "GET");
        request.Headers.Add("Access-Control-Request-Headers", "authorization");
        return client.SendAsync(request);
    }

    public sealed class Factory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Test");
            builder.UseSetting("ConnectionStrings:Default", string.Empty);
            builder.UseSetting("Redis:ConnectionString", string.Empty);
            builder.UseSetting($"{CorsConfiguration.SectionKey}:0", AllowedOrigin);
        }
    }
}
