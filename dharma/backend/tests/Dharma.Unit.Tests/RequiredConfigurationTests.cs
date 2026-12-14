using Dharma.Identity.Application;
using Dharma.Identity.Infrastructure;
using Dharma.Infrastructure;
using Dharma.Infrastructure.Persistence;
using Dharma.Infrastructure.Redis;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;

namespace Dharma.Unit.Tests;

/// <summary>
/// Startup configuration safeguards. Registration only: nothing here opens a database or Redis
/// connection, because both are created lazily.
/// </summary>
public sealed class RequiredConfigurationTests
{
    private const string Database = "Server=unused.invalid;Database=unused;User=unused;Password=not-a-real-secret;";
    private const string Redis = "unused.invalid:6379";

    [Theory]
    [InlineData("Production", null, Redis, "ConnectionStrings:Default")]
    [InlineData("Production", Database, null, "Redis:ConnectionString")]
    [InlineData("Production", null, null, "ConnectionStrings:Default, Redis:ConnectionString")]
    [InlineData("Production", " ", Redis, "ConnectionStrings:Default")]
    [InlineData("Staging", null, Redis, "ConnectionStrings:Default")]
    [InlineData("Staging", Database, null, "Redis:ConnectionString")]
    [InlineData("Staging", null, null, "ConnectionStrings:Default, Redis:ConnectionString")]
    [InlineData("QA", null, null, "ConnectionStrings:Default, Redis:ConnectionString")]
    public void DeployedEnvironment_FailsWhenRequiredSettingIsMissing(string environment, string? database, string? redis, string missing)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Register(environment, database, redis));

        Assert.Equal($"Missing required configuration for the {environment} environment: {missing}.", exception.Message);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void DeployedEnvironment_WithSettings_UsesDurableServices(string environment)
    {
        var services = Register(environment, Database, Redis);

        Assert.Equal(typeof(RedisDistributedLock), Implementation<IDistributedLock>(services));
        Assert.Equal(typeof(RedisAuthRateLimiter), Implementation<IAuthRateLimiter>(services));
        Assert.Equal(typeof(EfIdentityStore), Implementation<IIdentityStore>(services));
        Assert.Equal(typeof(EfAuditPublisher), Implementation<IAuditPublisher>(services));
        Assert.Equal(typeof(EfTransactionBoundary), Implementation<ITransactionBoundary>(services));
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Test")]
    public void LocalEnvironment_WithoutSettings_KeepsLocalFallbacks(string environment)
    {
        var services = Register(environment, null, null);

        Assert.Equal(typeof(NoOpDistributedLock), Implementation<IDistributedLock>(services));
        Assert.Equal(typeof(NoOpAuthRateLimiter), Implementation<IAuthRateLimiter>(services));
        // The in-memory store is one singleton behind both identity interfaces (factory
        // registrations), so resolve it rather than reading the descriptor's implementation type.
        using var provider = services.BuildServiceProvider();
        var identityStore = provider.GetRequiredService<IIdentityStore>();
        Assert.IsType<InMemoryIdentityStore>(identityStore);
        Assert.Same(identityStore, provider.GetRequiredService<IRoleAdministrationStore>());
    }

    // The last registration of a service is the one dependency injection resolves.
    private static Type? Implementation<TService>(IServiceCollection services) =>
        services.Last(descriptor => descriptor.ServiceType == typeof(TService)).ImplementationType;

    private static IServiceCollection Register(string environment, string? database, string? redis)
    {
        var configuration = new DictionaryConfiguration(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Default"] = database,
            ["Redis:ConnectionString"] = redis
        }, string.Empty);
        return new ServiceCollection().AddDharmaInfrastructure(configuration, new DevelopmentEnvironment { EnvironmentName = environment });
    }

    // Just enough of IConfiguration for registration, without adding a configuration package.
    private sealed class DictionaryConfiguration(IReadOnlyDictionary<string, string?> values, string path) : IConfigurationSection
    {
        public string Path => path;
        public string Key => path[(path.LastIndexOf(':') + 1)..];
        public string? Value { get => values.GetValueOrDefault(path); set => throw new NotSupportedException(); }
        public string? this[string key] { get => values.GetValueOrDefault(Child(key)); set => throw new NotSupportedException(); }
        public IConfigurationSection GetSection(string key) => new DictionaryConfiguration(values, Child(key));
        public IEnumerable<IConfigurationSection> GetChildren() => [];
        public IChangeToken GetReloadToken() => throw new NotSupportedException();
        private string Child(string key) => path.Length == 0 ? key : $"{path}:{key}";
    }
}
