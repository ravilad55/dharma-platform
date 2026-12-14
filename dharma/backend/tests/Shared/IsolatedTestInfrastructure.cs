using MySqlConnector;
using StackExchange.Redis;

namespace Dharma.Tests.Isolation;

/// <summary>
/// Connection settings for database-backed tests, from DHARMA_TEST_MYSQL and DHARMA_TEST_REDIS.
/// Only the isolated test stack (docker-compose.test.yml: MySQL 3307, Redis 6380) is accepted, so a
/// test run can never connect to the development MySQL (3306) or Redis (6379).
/// </summary>
public static class IsolatedTestInfrastructure
{
    public const string MySqlVariable = "DHARMA_TEST_MYSQL";
    public const string RedisVariable = "DHARMA_TEST_REDIS";
    public const uint MySqlPort = 3307;
    public const int RedisPort = 6380;

    /// <summary>The MySQL connection string for a database named by this test run, and the Redis configuration.</summary>
    public static (string MySql, string Redis) Resolve(string databaseName)
    {
        var mySql = Environment.GetEnvironmentVariable(MySqlVariable);
        var redis = Environment.GetEnvironmentVariable(RedisVariable);
        if (string.IsNullOrWhiteSpace(mySql) || string.IsNullOrWhiteSpace(redis))
            throw new InvalidOperationException(
                $"Database-backed tests need {MySqlVariable} and {RedisVariable} pointing at the isolated test stack (docker-compose.test.yml).");

        var builder = new MySqlConnectionStringBuilder(mySql);
        if (builder.Port != MySqlPort)
            throw new InvalidOperationException($"{MySqlVariable} must use the isolated test port {MySqlPort}, not {builder.Port}.");
        if (!databaseName.StartsWith("dharma_it_", StringComparison.Ordinal))
            throw new InvalidOperationException("Test databases must be named dharma_it_*.");
        builder.Database = databaseName;

        var redisOptions = ConfigurationOptions.Parse(redis);
        if (redisOptions.EndPoints.Count == 0 || redisOptions.EndPoints.Any(endPoint => endPoint switch
            {
                System.Net.DnsEndPoint dns => dns.Port != RedisPort,
                System.Net.IPEndPoint ip => ip.Port != RedisPort,
                _ => true
            }))
            throw new InvalidOperationException($"{RedisVariable} must use the isolated test port {RedisPort}.");

        return (builder.ConnectionString, redis);
    }
}
