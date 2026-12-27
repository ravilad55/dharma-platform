using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MySqlConnector;

namespace Dharma.Infrastructure.Persistence;

/// <summary>
/// For the EF command-line tools only. There is no default database:
/// <list type="bullet">
/// <item><c>dotnet ef migrations add Name ... -- --offline</c> works without any connection, and cannot open one.</item>
/// <item>With <see cref="ConnectionVariable"/> the tools reach a throwaway database of the isolated test server, and nothing else.</item>
/// </list>
/// Every other database is migrated by the dharma-migrate command (docs/development/database-migrations.md).
/// </summary>
public sealed class DharmaDbContextFactory : IDesignTimeDbContextFactory<DharmaDbContext>
{
    public const string ConnectionVariable = "DHARMA_DESIGNTIME_CONNECTION";
    public const string OfflineArgument = "--offline";

    /// <summary>The server version for which SQL is generated. Asking a server for its version would need a connection.</summary>
    public static MySqlServerVersion ServerVersion { get; } = new(new Version(8, 4, 0));

    public DharmaDbContext CreateDbContext(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Any(argument => argument != OfflineArgument))
            throw new DatabaseTargetException($"Unknown argument. The only one is {OfflineArgument}.");
        if (args.Length > 0) return CreateOffline();

        var connection = DatabaseTarget.IsolatedTest.Accept(Environment.GetEnvironmentVariable(ConnectionVariable),
            $"{ConnectionVariable} (or use \"-- {OfflineArgument}\" for work without a database)");
        return Create(connection.ConnectionString, connection);
    }

    /// <summary>A context for generating migrations and SQL. It refuses to open a connection.</summary>
    public static DharmaDbContext CreateOffline() => Create("Server=offline.invalid;Database=offline;AllowUserVariables=True;UseAffectedRows=False", null);

    private static DharmaDbContext Create(string connectionString, MySqlConnectionStringBuilder? accepted) =>
        new(new DbContextOptionsBuilder<DharmaDbContext>()
            .UseMySql(connectionString, ServerVersion)
            .AddInterceptors(new OnlyTheAcceptedServer(accepted))
            .Options);

    /// <summary>
    /// <c>dotnet ef database update --connection ...</c> replaces the connection string after the factory has checked it. So the check is
    /// repeated whenever a connection is opened.
    /// </summary>
    private sealed class OnlyTheAcceptedServer(MySqlConnectionStringBuilder? accepted) : DbConnectionInterceptor
    {
        public override InterceptionResult ConnectionOpening(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
        {
            Check(connection);
            return result;
        }

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            Check(connection);
            return ValueTask.FromResult(result);
        }

        private void Check(DbConnection connection)
        {
            if (accepted is null)
                throw new DatabaseTargetException($"{OfflineArgument} does not connect to a database.");

            var actual = new MySqlConnectionStringBuilder(connection.ConnectionString);
            // Without a database name EF creates the accepted database.
            if (actual.ConnectionProtocol != accepted.ConnectionProtocol || actual.Server != accepted.Server || actual.Port != accepted.Port
                || (actual.Database.Length > 0 && actual.Database != accepted.Database))
                throw new DatabaseTargetException($"The EF tools may only connect to the database in {ConnectionVariable}. The option --connection is refused.");
        }
    }
}
