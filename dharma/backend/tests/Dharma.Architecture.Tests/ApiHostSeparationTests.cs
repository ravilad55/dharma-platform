using System.Text.RegularExpressions;
using FluentAssertions;

namespace Dharma.Architecture.Tests;

/// <summary>
/// Dharma.Api (customer) and Dharma.Admin.Api (admin and shop owner) are two hosts over one modular
/// monolith: they must not depend on each other, must share Dharma.Infrastructure (one DbContext,
/// one database) and the module application services, and must not define their own persistence or
/// business services.
/// </summary>
public sealed partial class ApiHostSeparationTests
{
    private static readonly string[] Hosts = ["Dharma.Api", "Dharma.Admin.Api"];

    [Fact]
    public void HostsDoNotReferenceEachOther()
    {
        References("Dharma.Api").Should().NotContain(r => r.EndsWith("Dharma.Admin.Api.csproj", StringComparison.OrdinalIgnoreCase));
        References("Dharma.Admin.Api").Should().NotContain(r => r.EndsWith("\\Dharma.Api.csproj", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("Dharma.Api")]
    [InlineData("Dharma.Admin.Api")]
    public void BothHostsShareTheSameInfrastructureAndHostingLibrary(string host)
    {
        var references = References(host);
        references.Should().Contain(r => r.EndsWith("Dharma.Infrastructure.csproj", StringComparison.OrdinalIgnoreCase));
        references.Should().Contain(r => r.EndsWith("Dharma.Api.Hosting.csproj", StringComparison.OrdinalIgnoreCase));
        references.Should().Contain(r => r.EndsWith("Dharma.Identity.Application.csproj", StringComparison.OrdinalIgnoreCase));
        Source(host).Should().Contain(file => file.Text.Contains("AddDharmaInfrastructure(", StringComparison.Ordinal),
            "both hosts must compose the one shared infrastructure registration");
    }

    [Fact]
    public void ExactlyOneDbContextExistsInTheBackend()
    {
        var contexts = AllSource()
            .SelectMany(file => DbContextDeclaration().Matches(file.Text).Select(match => (file.Path, Name: match.Groups[1].Value)))
            .ToArray();

        contexts.Should().ContainSingle().Which.Name.Should().Be("DharmaDbContext");
        contexts.Single().Path.Should().Contain(Path.Combine("src", "Dharma.Infrastructure"));
    }

    [Theory]
    [InlineData("Dharma.Api")]
    [InlineData("Dharma.Admin.Api")]
    [InlineData("Dharma.Api.Hosting")]
    public void HostsDefineNoPersistenceOrBusinessServices(string project)
    {
        foreach (var file in Source(project))
        {
            file.Text.Should().NotContain("Microsoft.EntityFrameworkCore", $"{file.Path} must not use EF Core directly");
            file.Text.Should().NotContain("DbSet<", $"{file.Path} must not define persistence");
            file.Text.Should().NotContain("AddDbContext", $"{file.Path} must not register a database");
            ServiceImplementation().IsMatch(file.Text).Should().BeFalse($"{file.Path} must not implement module stores or services; they belong to the modules");
        }
    }

    [Fact]
    public void CustomerApiExposesNoAdminOrShopOwnerRoutes()
    {
        foreach (var file in Source("Dharma.Api"))
        {
            file.Text.Should().NotMatchRegex(@"Route\(""api/v1/(admin|partner)", $"{file.Path} is in the customer API");
            file.Text.Should().NotContain("\"admin/", $"{file.Path} is in the customer API");
            file.Text.Should().NotContain("RequestAdminOtpAsync", $"{file.Path} is in the customer API");
            file.Text.Should().NotContain("bootstrap-admin", $"{file.Path} is in the customer API");
        }
    }

    [Fact]
    public void AdminApiExposesNoCustomerRoutes()
    {
        foreach (var file in Source("Dharma.Admin.Api"))
        {
            file.Text.Should().NotMatchRegex(@"Route\(""api/v1/(cart|orders|addresses|pandits)", $"{file.Path} is in the admin API");
            file.Text.Should().NotContain("authService.RequestOtpAsync", $"{file.Path} must use the admin login flow");
            file.Text.Should().NotContain("authService.VerifyOtpAsync", $"{file.Path} must use the admin login flow");
        }
    }

    [Fact]
    public void EachHostDeclaresItsOwnClientAndTheAdminAudienceDiffers()
    {
        Program("Dharma.Api").Should().Contain("AuthClient.Customer").And.NotContain("AuthClient.Admin");
        Program("Dharma.Admin.Api").Should().Contain("AuthClient.Admin").And.NotContain("AuthClient.Customer");
        Settings("Dharma.Api").Should().Contain("\"Audience\": \"dharma-customer\"");
        Settings("Dharma.Admin.Api").Should().Contain("\"Audience\": \"dharma-admin-api\"");
        Settings("Dharma.Api").Should().Contain("\"Issuer\": \"dharma-api\"");
        Settings("Dharma.Admin.Api").Should().Contain("\"Issuer\": \"dharma-admin-api\"");
    }

    /// <summary>
    /// Signing keys are secrets, one per host, supplied by the environment or a secret store, so no
    /// committed settings file may contain one, or a key that the two hosts could end up sharing.
    /// </summary>
    [Theory]
    [InlineData("Dharma.Api")]
    [InlineData("Dharma.Admin.Api")]
    public void NoSettingsFileContainsASigningKey(string host)
    {
        foreach (var file in Directory.EnumerateFiles(Path.Combine(DependencyRulesTests.BackendRoot(), "src", host), "appsettings*.json", SearchOption.TopDirectoryOnly))
        {
            var text = File.ReadAllText(file);
            SigningKeyValue().IsMatch(text).Should().BeFalse($"{file} must not contain a JWT signing key");
        }
    }

    [Fact]
    public void AdminPoliciesDoNotTrustTokenRoleClaims()
    {
        var authorization = File.ReadAllText(Path.Combine(DependencyRulesTests.BackendRoot(), "src", "Dharma.Admin.Api", "Authorization", "AdminAuthorization.cs"));
        authorization.Should().NotContain("RequireRole(", "admin policies must re-read roles from the database on each request");
        authorization.Should().Contain("AddCurrentAccessValidation(loadRoles: true)");
        SharedCurrentAccess().Should().Contain("GetAccountAccessAsync", "the shared handler must re-read the account and session per request");
        foreach (var file in Source("Dharma.Admin.Api"))
            file.Text.Should().NotContain("Authorize(Roles", $"{file.Path} must use the database-revalidating policies");
    }

    [Fact]
    public void CustomerPoliciesRevalidateAccountAndSessionPerRequest()
    {
        var authorization = File.ReadAllText(Path.Combine(DependencyRulesTests.BackendRoot(), "src", "Dharma.Api", "Authorization", "AuthorizationPolicies.cs"));
        authorization.Should().Contain("AddCurrentAccessValidation(", "customer policies must check the account and session in the database");
        authorization.Should().Contain("options.DefaultPolicy", "plain [Authorize] must also run the per-request check");
        foreach (var file in Source("Dharma.Api"))
            file.Text.Should().NotContain("Authorize(Roles", $"{file.Path} must use the revalidating customer policies");
    }

    private static string SharedCurrentAccess() =>
        File.ReadAllText(Path.Combine(DependencyRulesTests.BackendRoot(), "src", "Dharma.Api.Hosting", "Authorization", "CurrentAccess.cs"));

    private static string[] References(string host) =>
        DependencyRulesTests.References(Path.Combine(DependencyRulesTests.BackendRoot(), "src", host, $"{host}.csproj"));

    private static string Program(string host) => File.ReadAllText(Path.Combine(DependencyRulesTests.BackendRoot(), "src", host, "Program.cs"));

    private static string Settings(string host) => File.ReadAllText(Path.Combine(DependencyRulesTests.BackendRoot(), "src", host, "appsettings.json"));

    private static IEnumerable<(string Path, string Text)> Source(string project) =>
        SourceFiles(Path.Combine(DependencyRulesTests.BackendRoot(), "src", project));

    private static IEnumerable<(string Path, string Text)> AllSource() =>
        SourceFiles(Path.Combine(DependencyRulesTests.BackendRoot(), "src"));

    private static IEnumerable<(string Path, string Text)> SourceFiles(string directory) =>
        Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(path => (path, File.ReadAllText(path)));

    [GeneratedRegex(@"class\s+(\w+)\s*(?:\([^)]*\))?\s*:\s*DbContext\b")]
    private static partial Regex DbContextDeclaration();

    // A class implementing a module port such as IAuthService, IShopStore or ICatalogQueryService.
    [GeneratedRegex(@"class\s+\w+[^{;]*:\s*[^{;]*\bI\w+(Store|Service|QueryService|Publisher)\b")]
    private static partial Regex ServiceImplementation();

    [GeneratedRegex("\"(SigningKey|Key)\"\\s*:\\s*\"[^\"]+\"")]
    private static partial Regex SigningKeyValue();
}
