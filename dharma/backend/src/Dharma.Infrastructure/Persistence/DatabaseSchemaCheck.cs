using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Dharma.Infrastructure.Persistence;

/// <summary>
/// Which migrations of this build the database lacks. It only reads the migration history. Once nothing is missing, that is remembered:
/// a schema does not go back while a host is running.
/// </summary>
public sealed class DatabaseSchemaState(IServiceScopeFactory scopes)
{
    private volatile bool complete;

    public async Task<IReadOnlyList<string>> MissingMigrationsAsync(CancellationToken cancellationToken)
    {
        if (complete) return [];
        await using var scope = scopes.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<DharmaDbContext>().Database;
        // A host whose tests replace MySQL by another provider has no migration history.
        var missing = database.IsRelational() ? (await database.GetPendingMigrationsAsync(cancellationToken)).ToArray() : [];
        complete = missing.Length == 0;
        return missing;
    }

    internal static string Describe(IReadOnlyList<string> missing) =>
        $"The database lacks {missing.Count} migration(s) of this build, the first one is {missing[0]}. " +
        "No API applies migrations. Use the dharma-migrate command (docs/development/database-migrations.md).";
}

public static class DatabaseSchemaStartupCheck
{
    private static readonly Action<ILogger, string, Exception?> LogBehind =
        LoggerMessage.Define<string>(LogLevel.Error, new EventId(2101, "DatabaseSchemaBehind"), "{Problem}");

    private static readonly Action<ILogger, string, Exception?> LogUnreadable =
        LoggerMessage.Define<string>(LogLevel.Warning, new EventId(2102, "DatabaseSchemaUnknown"), "The migration history could not be read ({Error}).");

    /// <summary>
    /// Both hosts call this before they run. It reads and never writes. In Development a host with a schema that is behind stops, because its
    /// requests would only fail one by one. Elsewhere it starts and is not ready, so that a deployment sees it.
    /// </summary>
    public static async Task CheckDatabaseSchemaAsync(this IServiceProvider services)
    {
        // Without a connection string the host works in memory and has no schema.
        if (services.GetService<DatabaseSchemaState>() is not { } state) return;
        var logger = services.GetRequiredService<ILogger<DatabaseSchemaState>>();
        IReadOnlyList<string> missing;
        try
        {
            missing = await state.MissingMigrationsAsync(CancellationToken.None);
        }
#pragma warning disable CA1031 // An unreachable database must not stop the start; /health/ready reports it. Only the type is logged: messages can name the account.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogUnreadable(logger, exception.GetType().Name, null);
            return;
        }

        if (missing.Count == 0) return;
        var problem = DatabaseSchemaState.Describe(missing);
        if (services.GetRequiredService<IHostEnvironment>().IsDevelopment()) throw new InvalidOperationException(problem);
        LogBehind(logger, problem, null);
    }
}

/// <summary>Part of <c>/health/ready</c>: unhealthy while the database lacks a migration of this build, or its history cannot be read.</summary>
public sealed class DatabaseSchemaHealthCheck(DatabaseSchemaState state) : IHealthCheck
{
    public const string Name = "database-schema";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var missing = await state.MissingMigrationsAsync(cancellationToken);
            return missing.Count == 0 ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy(DatabaseSchemaState.Describe(missing));
        }
#pragma warning disable CA1031 // Any failure to read means "not ready". The exception is not passed on: its message can name the account.
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return HealthCheckResult.Unhealthy($"The migration history could not be read ({exception.GetType().Name}).");
        }
    }
}
