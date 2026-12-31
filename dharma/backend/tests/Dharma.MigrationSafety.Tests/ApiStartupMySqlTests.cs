extern alias AdminApi;
extern alias CustomerApi;
using System.Net;
using Dharma.Tests.Isolation;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MySqlConnector;

namespace Dharma.MigrationSafety.Tests;

/// <summary>
/// The real start of both APIs, in every environment, against a database without tables and against one that is behind. "Production" is only
/// the name of the environment here: the database and Redis are always the isolated ones.
/// </summary>
public sealed class ApiStartupMySqlTests
{
    public static TheoryData<bool, string> HostsAndEnvironments
    {
        get
        {
            var data = new TheoryData<bool, string>();
            foreach (var environment in new[] { "Development", "Test", "Production" })
            {
                data.Add(false, environment);
                data.Add(true, environment);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(HostsAndEnvironments))]
    public async Task Start_AgainstAnEmptyDatabase_CreatesNothing(bool admin, string environment)
    {
        await using var database = await SafetyDatabase.CreateAsync();
        await StartAsync(admin, environment, database.ConnectionString, "lacks 32 migration(s)");
        Assert.Equal("no tables", await database.FingerprintAsync());
    }

    [Theory]
    [MemberData(nameof(HostsAndEnvironments))]
    public async Task Start_AgainstADatabaseThatIsBehind_ChangesNothing(bool admin, string environment)
    {
        await using var database = await SafetyDatabase.CreateAsync(SafetyDatabase.Last);
        var before = await database.FingerprintAsync();
        await StartAsync(admin, environment, database.ConnectionString, "lacks 18 migration(s)");
        Assert.Equal(before, await database.FingerprintAsync());
        Assert.Equal(14, (await database.HistoryAsync()).Count);
    }

    /// <summary>With an account that may only read, an attempt to change anything would fail the start.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Start_WithAReadOnlyAccount_DoesNotEvenTryToChangeTheSchema(bool admin)
    {
        await using var database = await SafetyDatabase.CreateAsync(SafetyDatabase.Last);
        var account = $"dharma_ro_{Guid.NewGuid():N}"[..30];
        await database.ServerAsync($"CREATE USER '{account}'@'%' IDENTIFIED BY '{account}'");
        try
        {
            await database.ServerAsync($"GRANT SELECT ON `{database.Name}`.* TO '{account}'@'%'");
            var connection = new MySqlConnectionStringBuilder(database.ConnectionString) { UserID = account, Password = account, Pooling = false }.ConnectionString;
            await StartAsync(admin, "Development", connection, "lacks 18 migration(s)");
            await StartAsync(admin, "Test", connection, "lacks 18 migration(s)");
        }
        finally
        {
            await database.ServerAsync($"DROP USER '{account}'@'%'");
        }
    }

    [Theory]
    [MemberData(nameof(HostsAndEnvironments))]
    public async Task Start_WithACompleteHistory_IsReady_AndWritesNoRows(bool admin, string environment)
    {
        await using var database = await SafetyDatabase.CreateAsync(SafetyDatabase.Last);
        await ApplyMySqlTests.PretendToBeCompleteAsync(database);
        var before = await database.FingerprintAsync();
        await StartAsync(admin, environment, database.ConnectionString, problem: null);
        Assert.Equal(before, await database.FingerprintAsync());
    }

    private static async Task StartAsync(bool admin, string environment, string connection, string? problem)
    {
        if (admin) await StartAsync(new IsolatedHost<AdminApi::Program>("Dharma.Admin.Api", environment, connection), environment, problem);
        else await StartAsync(new IsolatedHost<CustomerApi::Program>("Dharma.Api", environment, connection), environment, problem);
    }

    private static async Task StartAsync<TProgram>(IsolatedHost<TProgram> host, string environment, string? problem) where TProgram : class
    {
        await using (host)
        {
            if (problem is not null && environment == "Development")
            {
                var error = Assert.Throws<InvalidOperationException>(() => host.CreateClient());
                Assert.Contains(problem, error.Message, StringComparison.Ordinal);
                Assert.Contains("dharma-migrate", error.Message, StringComparison.Ordinal);
                return;
            }

            using var client = host.CreateClient();
            using var live = await client.GetAsync("/health/live");
            Assert.Equal(HttpStatusCode.OK, live.StatusCode);
            using var ready = await client.GetAsync("/health/ready");
            Assert.Equal(problem is null ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        }
    }

    /// <summary>
    /// The content root is a new directory that has only appsettings.json. So appsettings.Development.json, which names the Development
    /// database, is never read, and before the host starts its connection is compared with the isolated one.
    /// </summary>
    private sealed class IsolatedHost<TProgram> : WebApplicationFactory<TProgram> where TProgram : class
    {
        private readonly string contentRoot = Directory.CreateTempSubdirectory("dharma-safety-").FullName;
        private readonly string environment;
        private readonly string connection;

        public IsolatedHost(string project, string environment, string connection)
        {
            this.environment = environment;
            this.connection = connection;
            var backend = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(backend.FullName, "Dharma.sln"))) backend = backend.Parent!;
            File.Copy(Path.Combine(backend.FullName, "src", project, "appsettings.json"), Path.Combine(contentRoot, "appsettings.json"));
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(environment);
            builder.UseContentRoot(contentRoot);
            builder.UseSetting("ConnectionStrings:Default", connection);
            builder.UseSetting("Redis:ConnectionString", IsolatedTestInfrastructure.Resolve("dharma_it_unused").Redis);
            builder.UseSetting("Authentication:SigningKey", Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
            builder.UseSetting("Authentication:SigningKeyId", "safety-test");
            // The worker has nothing to do with migrations and would fail on tables that do not exist yet.
            builder.UseSetting("ReservationExpiry:Enabled", "false");
        }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            var host = builder.Build();
            var actual = new MySqlConnectionStringBuilder(host.Services.GetRequiredService<IConfiguration>().GetConnectionString("Default")!);
            if (actual.Port != IsolatedTestInfrastructure.MySqlPort || !actual.Database.StartsWith("dharma_it_", StringComparison.Ordinal))
                throw new NotSupportedException("The host would not use the isolated database.");
            host.Start();
            return host;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (Directory.Exists(contentRoot)) Directory.Delete(contentRoot, recursive: true);
        }
    }
}
