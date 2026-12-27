using MySqlConnector;

namespace Dharma.Infrastructure.Persistence;

/// <summary>
/// The only places where the migration command and the EF tools may connect. Everything that is not described here is refused.
/// No message contains a value from a connection string, because a mistyped one can hold the password in any field.
/// </summary>
public sealed class DatabaseTarget
{
    private const string TestDatabasePrefix = "dharma_it_";
    private readonly string[] hosts;
    private readonly uint port;
    private readonly Func<string, bool> acceptsDatabase;
    private readonly string databaseRule;

    private DatabaseTarget(string name, string[] hosts, uint port, Func<string, bool> acceptsDatabase, string databaseRule)
    {
        Name = name;
        this.hosts = hosts;
        this.port = port;
        this.acceptsDatabase = acceptsDatabase;
        this.databaseRule = databaseRule;
    }

    /// <summary>The throwaway databases on the server of docker-compose.test.yml.</summary>
    public static DatabaseTarget IsolatedTest { get; } = new("isolated-test", ["127.0.0.1"], 3307,
        name => name.Length > TestDatabasePrefix.Length && name.StartsWith(TestDatabasePrefix, StringComparison.Ordinal), $"named {TestDatabasePrefix}*");

    /// <summary>The database of docker-compose.yml on this machine.</summary>
    public static DatabaseTarget Development { get; } = new("development", ["127.0.0.1", "localhost"], 3306,
        name => name == "dharma", "named dharma");

    public string Name { get; }

    /// <summary>
    /// The target called <paramref name="name"/>. Production is refused on purpose: no production server exists yet, so there is nothing to
    /// compare a connection with. It gets its own entry, with its real host, once it is approved.
    /// </summary>
    public static DatabaseTarget Find(string name) => name switch
    {
        "isolated-test" => IsolatedTest,
        "development" => Development,
        "production" => throw new DatabaseTargetException("The target production is not configured yet. Its server must first be approved and described in DatabaseTarget."),
        _ => throw new DatabaseTargetException("Unknown target. Known targets: isolated-test, development.")
    };

    /// <summary>The connection, if it is complete and belongs to this target.</summary>
    /// <param name="connectionString">The connection string.</param>
    /// <param name="source">Where it came from, for the message.</param>
    public MySqlConnectionStringBuilder Accept(string? connectionString, string source)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new DatabaseTargetException($"{source} is not set. Name the database explicitly; there is no default.");

        MySqlConnectionStringBuilder connection;
        try
        {
            connection = new MySqlConnectionStringBuilder(connectionString);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or InvalidOperationException or OverflowException)
        {
            // Not kept as the inner exception: its message can quote the connection string.
            throw new DatabaseTargetException($"{source} is not a valid MySQL connection string.");
        }

        string[] required = ["Server", "Port", "Database", "User ID", "Password"];
        var missing = required.Where(key => !connection.ContainsKey(key) || string.IsNullOrWhiteSpace(Convert.ToString(connection[key], System.Globalization.CultureInfo.InvariantCulture))).ToArray();
        if (missing.Length > 0)
            throw new DatabaseTargetException($"{source} is incomplete. Missing: {string.Join(", ", missing)}.");
        if (!Matches(connection))
            throw new DatabaseTargetException($"{source} does not point to the target {Name}: {string.Join(" or ", hosts)}, port {port}, a database {databaseRule}.");

        // Pomelo needs the first two. The session holds the migration lock, so it must be one real connection and not a pooled one.
        connection.AllowUserVariables = true;
        connection.UseAffectedRows = false;
        connection.Pooling = false;
        connection.PersistSecurityInfo = false;
        return connection;
    }

    private bool Matches(MySqlConnectionStringBuilder connection) =>
        connection.ConnectionProtocol == MySqlConnectionProtocol.Sockets
        && hosts.Contains(connection.Server, StringComparer.OrdinalIgnoreCase)
        && connection.Port == port
        && acceptsDatabase(connection.Database);
}

/// <summary>A missing, incomplete or unexpected database target. The message is safe to show.</summary>
public sealed class DatabaseTargetException(string message) : InvalidOperationException(message);
