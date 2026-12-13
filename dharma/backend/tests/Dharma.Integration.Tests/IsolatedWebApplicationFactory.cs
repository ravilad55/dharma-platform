using Dharma.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Integration.Tests;

/// <summary>
/// API host for tests that need no database or Redis. It runs in the Test environment, so startup
/// neither migrates nor seeds, and it blanks both connection settings so that values from
/// appsettings files or environment variables cannot reach a real server.
/// </summary>
public sealed class IsolatedWebApplicationFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Test");
        builder.UseSetting("ConnectionStrings:Default", string.Empty);
        builder.UseSetting("Redis:ConnectionString", string.Empty);
        builder.ConfigureServices(services =>
        {
            if (services.Any(descriptor => descriptor.ServiceType == typeof(DharmaDbContext)))
                throw new InvalidOperationException("The isolated test host must not register a database.");
        });
    }
}
