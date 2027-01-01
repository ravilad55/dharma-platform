using System.Security.Cryptography;
using MySqlConnector;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>Installs scripts/db/runtime-user-grants.sql, on the isolated test server only.</summary>
internal static class GrantsScript
{
    /// <summary>
    /// A root connection for the grants script. It uses user variables, which MySqlConnector refuses unless the connection
    /// allows them. IsolatedTestInfrastructure checks port and name; the host is checked here, before connecting.
    /// </summary>
    public static async Task<MySqlConnection> OpenRootAsync(string connectionString)
    {
        var settings = new MySqlConnectionStringBuilder(connectionString) { AllowUserVariables = true, GuidFormat = MySqlGuidFormat.None };
        Assert.Equal(("127.0.0.1", 3307u), (settings.Server, settings.Port));
        Assert.StartsWith("dharma_it_", settings.Database, StringComparison.Ordinal);
        var connection = new MySqlConnection(settings.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    public static async Task InstallAsync(MySqlConnection connection)
    {
        foreach (var statement in SqlScript.Statements(await File.ReadAllTextAsync(SqlScript.Locate("scripts/db/runtime-user-grants.sql"))))
        {
            await using var command = new MySqlCommand(statement, connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}

/// <summary>Not parallel with other tests: some tests change a server-wide setting (mandatory_roles, partial_revokes) for a moment.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RuntimeGrantsTestGroup
{
    public const string Name = "Runtime grants";
}

/// <summary>
/// One fully migrated dharma_it_* database with the procedure installed. Dropped at the end. The database is shared by the class; the root
/// connection is not: every test gets its own (<see cref="Root"/>), so a connection that breaks fails one test instead of every later one.
/// </summary>
public sealed class RuntimeGrantsFixture : IAsyncLifetime
{
    private readonly MigrationDatabase database = MigrationDatabase.CreateNew();

    internal string Database => database.Name;

    /// <summary>
    /// The root connection of the running test, opened before and closed after each test by <see cref="RuntimeGrantsMySqlTests"/>. Safe to
    /// keep here because the collection runs alone and the tests of a class run one at a time.
    /// </summary>
    internal MySqlConnection Root { get; set; } = null!;
    internal PreMigrationSeed Seeded { get; private set; } = null!;

    /// <summary>A new root connection of its own: not pooled, so a broken session is never handed to another test.</summary>
    internal Task<MySqlConnection> OpenRootAsync() =>
        GrantsScript.OpenRootAsync(new MySqlConnectionStringBuilder(database.ConnectionString) { Pooling = false }.ConnectionString);

    public async Task InitializeAsync()
    {
        await database.MigrateToAsync(ShopMigrationKit.PreviousMigration);
        Seeded = await PreMigrationData.SeedAsync(database, withSeedShop: true);
        await database.MigrateToAsync(null);
        await using var setup = await OpenRootAsync();
        await GrantsScript.InstallAsync(setup);
        await ExecuteAsync(setup, "CREATE VIEW `movements_view` AS SELECT * FROM `inventory_movements`");
        await ExecuteAsync(setup, "CREATE PROCEDURE `touch_movements`() UPDATE `inventory_movements` SET `Note` = 'x'");
        // One row in each protected table, so that a change that should be refused would really change something.
        await ExecuteAsync(setup, "INSERT INTO `inventory_items` (`ProductId`, `OnHandQuantity`, `ReservedQuantity`, `Unit`, `LastMovementNumber`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
            $"VALUES ('{Seeded.PartnerProductId}', 5, 0, 'Piece', 1, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6))");
        await ExecuteAsync(setup, InsertMovement());
        await ExecuteAsync(setup, InsertStockCount());
        await ExecuteAsync(setup, InsertAuditEvent());
        await ExecuteAsync(setup, InsertAuthAuditEvent());
        // The other shop's order is reserved here; the partner's order stays free for InsertReservation. Its history exists already.
        await ExecuteAsync(setup, "INSERT INTO `inventory_items` (`ProductId`, `OnHandQuantity`, `ReservedQuantity`, `Unit`, `LastMovementNumber`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
            $"SELECT `ProductId`, 5, 1, 'Piece', 1, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6) FROM `order_items` WHERE `OrderId` <> '{Seeded.PartnerOrderId}'");
        await ExecuteAsync(setup, InsertReservation("<>"));
        await ExecuteAsync(setup, InsertOrderAction());
        await ExecuteAsync(setup, InsertCheckoutKey());
    }

    public async Task DisposeAsync() => await database.DisposeAsync();

    private int movements;

    internal string InsertMovement() =>
        "INSERT INTO `inventory_movements` (`Id`, `ProductId`, `MovementNumber`, `ShopId`, `Type`, `OnHandBefore`, `OnHandDelta`, `OnHandAfter`, `ReservedDelta`, `ReservedAfter`, `ActorType`, `RequestKey`, `RequestLine`, `RequestFingerprint`, `CorrelationId`, `OccurredAtUtc`) " +
        $"VALUES ('{Guid.NewGuid()}', '{Seeded.PartnerProductId}', {++movements}, '{Seeded.PartnerShopId}', 'Receipt', 0, 5, 5, 0, 0, 'System', 'k{movements}', 1, 'f', 'c', UTC_TIMESTAMP(6))";

    internal string InsertStockCount() =>
        "INSERT INTO `inventory_stock_counts` (`Id`, `ProductId`, `ShopId`, `ExpectedQuantity`, `CountedQuantity`, `ReservedQuantity`, `ResultVersionUtc`, `ActorType`, `ActorUserId`, `RequestKey`, `RequestFingerprint`, `CorrelationId`, `OccurredAtUtc`) " +
        $"VALUES ('{Guid.NewGuid()}', '{Seeded.PartnerProductId}', '{Seeded.PartnerShopId}', 5, 5, 0, UTC_TIMESTAMP(6), 'Partner', '{Seeded.PartnerOwnerId}', '{Guid.NewGuid()}', 'f', 'c', UTC_TIMESTAMP(6))";

    /// <summary>A line can be reserved once, so the tests run this in a transaction that they roll back.</summary>
    internal string InsertReservation(string comparison = "=") =>
        "INSERT INTO `inventory_reservations` (`OrderItemId`, `OrderId`, `ProductId`, `Quantity`, `CreatedAtUtc`) " +
        $"SELECT `Id`, `OrderId`, `ProductId`, `Quantity`, UTC_TIMESTAMP(6) FROM `order_items` WHERE `OrderId` {comparison} '{Seeded.PartnerOrderId}'";

    internal string InsertOrderAction() =>
        ReservationWorld.Action(Seeded.PartnerOrderId, "cancel", "Partner", $"client:{Guid.NewGuid():N}");

    internal string InsertOrderHistory() => ReservationWorld.History(Seeded.PartnerOrderId, Guid.NewGuid());

    internal string InsertCheckoutKey() =>
        "INSERT INTO `order_idempotency_records` (`Id`, `CustomerId`, `Key`, `RequestFingerprint`, `OrderId`, `CreatedAtUtc`) " +
        $"SELECT '{Guid.NewGuid()}', `CustomerId`, '{Guid.NewGuid():N}', 'f', `Id`, UTC_TIMESTAMP(6) FROM `orders` WHERE `Id` = '{Seeded.PartnerOrderId}'";

    internal static string InsertAuditEvent() =>
        "INSERT INTO `admin_audit_events` (`Id`, `OccurredAtUtc`, `ActorUserId`, `Action`, `TargetType`, `TargetId`, `Outcome`, `CorrelationId`) " +
        $"VALUES ('{Guid.NewGuid()}', UTC_TIMESTAMP(6), '{Guid.NewGuid()}', 'test.grant.check', 'user', 'x', 'Succeeded', 'grants')";

    internal static string InsertAuthAuditEvent() =>
        "INSERT INTO `auth_audit_events` (`Id`, `EventType`, `OccurredAt`, `Outcome`, `CorrelationId`) " +
        $"VALUES ('{Guid.NewGuid()}', 'TestGrantCheck', UTC_TIMESTAMP(6), 'Succeeded', 'grants')";

    /// <summary>The name for a database-level grant, where _ is a wildcard unless it is escaped.</summary>
    internal string EscapedDatabase => Database.Replace("_", "\\_", StringComparison.Ordinal);

    internal async Task<TestAccount> CreateAccountAsync(string host = "%")
    {
        // Test-only credential for a throwaway user on the isolated server; it is never logged.
        var account = new TestAccount(this, $"dharma_rt_{Guid.NewGuid():N}"[..30], host, Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));
        await ExecuteAsync(Root, $"CREATE USER {account.Grantee} IDENTIFIED BY '{account.Password}'");
        return account;
    }

    internal Task CallAsync(TestAccount account, MySqlConnection? caller = null) =>
        ExecuteAsync(caller ?? Root, $"CALL `{Database}`.dharma_grant_runtime_privileges('{Database}', '{account.User}', '{account.Host}')");

    internal static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}

/// <summary>A throwaway MySQL user. Dropping it also removes every grant it has.</summary>
internal sealed record TestAccount(RuntimeGrantsFixture Fixture, string User, string Host, string Password) : IAsyncDisposable
{
    public string Grantee => $"'{User}'@'{Host}'";

    public async Task<string[]> GrantsAsync() =>
        (await ShopMigrationKit.RowsAsync(Fixture.Root, $"SHOW GRANTS FOR {Grantee}")).Select(row => row[0]).Order(StringComparer.Ordinal).ToArray();

    public async Task<MySqlConnection> OpenAsync(string? database = null)
    {
        var settings = new MySqlConnectionStringBuilder(Fixture.Root.ConnectionString) { UserID = User, Password = Password, Pooling = false, Database = database ?? Fixture.Database, AllowUserVariables = true, Server = "127.0.0.1", Port = 3307 };
        var connection = new MySqlConnection(settings.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    /// <summary>Drops the user over a connection of its own, so that the user is removed even if the test broke its root connection.</summary>
    public async ValueTask DisposeAsync()
    {
        await using var root = await Fixture.OpenRootAsync();
        await RuntimeGrantsFixture.ExecuteAsync(root, $"DROP USER IF EXISTS {Grantee}");
    }
}

/// <summary>
/// scripts/db/runtime-user-grants.sql with real MySQL users: what the runtime user can do afterwards, which broader grants are
/// corrected, and which are refused without changing anything.
/// </summary>
[Collection(RuntimeGrantsTestGroup.Name)]
public sealed class RuntimeGrantsMySqlTests(RuntimeGrantsFixture fixture, ITestOutputHelper output) : IClassFixture<RuntimeGrantsFixture>, IAsyncLifetime
{
    private const string History = "__EFMigrationsHistory";

    /// <summary>A fresh root connection for this test only.</summary>
    public async Task InitializeAsync() => fixture.Root = await fixture.OpenRootAsync();

    public async Task DisposeAsync()
    {
        await fixture.Root.DisposeAsync();
        fixture.Root = null!;
    }

    [Fact]
    public async Task NewUser_GetsExactlyTheDocumentedPrivileges_AndASecondRunChangesNothing()
    {
        await using var account = await fixture.CreateAccountAsync();
        await LogAsync("before", account);

        await fixture.CallAsync(account);
        var first = await account.GrantsAsync();
        await LogAsync("after run 1", account);
        Assert.Equal(await ExpectedGrantsAsync(account), first);
        await AssertProtectedAsync(account);

        await fixture.CallAsync(account);
        Assert.Equal(first, await account.GrantsAsync());
        output.WriteLine("after run 2: identical");
        await AssertProtectedAsync(account);
    }

    /// <summary>Grants that the procedure narrows itself: {db} and {user} are replaced.</summary>
    [Theory]
    [InlineData("GRANT SELECT, INSERT, UPDATE, DELETE ON `{db}`.* TO {user}")]
    [InlineData("GRANT SELECT, INSERT ON `{db}`.* TO {user}")]
    [InlineData("GRANT SELECT, INSERT, UPDATE, DELETE ON `{exact}`.* TO {user}")]
    [InlineData("GRANT DELETE ON `{exact}`.* TO {user}")]
    [InlineData("GRANT UPDATE ON `{db}`.`inventory_movements` TO {user}")]
    // What an older version of the procedure grants on a table it does not know.
    [InlineData("GRANT INSERT, UPDATE, DELETE ON `{db}`.`inventory_stock_counts` TO {user}")]
    [InlineData("GRANT UPDATE (`Note`) ON `{db}`.`inventory_stock_counts` TO {user}")]
    [InlineData("GRANT INSERT, UPDATE, DELETE ON `{db}`.`inventory_reservations` TO {user}")]
    [InlineData("GRANT UPDATE (`Quantity`) ON `{db}`.`inventory_reservations` TO {user}")]
    [InlineData("GRANT INSERT, UPDATE, DELETE ON `{db}`.`order_action_requests` TO {user}")]
    [InlineData("GRANT UPDATE (`Note`) ON `{db}`.`order_action_requests` TO {user}")]
    [InlineData("GRANT INSERT, UPDATE, DELETE ON `{db}`.`order_status_history` TO {user}")]
    [InlineData("GRANT UPDATE (`Reason`) ON `{db}`.`order_status_history` TO {user}")]
    [InlineData("GRANT INSERT, UPDATE, DELETE ON `{db}`.`order_idempotency_records` TO {user}")]
    [InlineData("GRANT UPDATE (`OrderId`) ON `{db}`.`order_idempotency_records` TO {user}")]
    [InlineData("GRANT SELECT, INSERT, UPDATE, DELETE ON `{db}`.`auth_audit_events` TO {user}")]
    [InlineData("GRANT UPDATE (`Outcome`) ON `{db}`.`auth_audit_events` TO {user}")]
    [InlineData("GRANT UPDATE, DELETE ON `{db}`.`admin_audit_events` TO {user}")]
    [InlineData("GRANT INSERT, UPDATE, DELETE ON `{db}`.`__EFMigrationsHistory` TO {user}")]
    [InlineData("GRANT UPDATE (`Note`) ON `{db}`.`inventory_movements` TO {user}")]
    [InlineData("GRANT UPDATE (`Outcome`, `Reason`) ON `{db}`.`admin_audit_events` TO {user}")]
    [InlineData("GRANT INSERT (`MigrationId`), UPDATE (`ProductVersion`) ON `{db}`.`__EFMigrationsHistory` TO {user}")]
    public async Task BroaderGrant_IsCorrected(string grant)
    {
        await using var account = await fixture.CreateAccountAsync();
        await GrantAsync(account, grant);
        await LogAsync("before", account);

        await fixture.CallAsync(account);

        await LogAsync("after", account);
        // A table-level SELECT is harmless next to the database-level one, so it is retained.
        string[] WithoutTableSelect(string[] grants) => grants.Select(grant => grant.Replace("GRANT SELECT, INSERT ON", "GRANT INSERT ON", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(await ExpectedGrantsAsync(account), WithoutTableSelect(await account.GrantsAsync()));
        await AssertProtectedAsync(account);
        await fixture.CallAsync(account);
        Assert.Equal(await ExpectedGrantsAsync(account), WithoutTableSelect(await account.GrantsAsync()));
    }

    /// <summary>Grants that the procedure reports and leaves alone, with a part of the message that names them.</summary>
    [Theory]
    // Global.
    [InlineData("GRANT UPDATE ON *.* TO {user}", "global (*.*) UPDATE")]
    [InlineData("GRANT DELETE ON *.* TO {user}", "global (*.*) DELETE")]
    [InlineData("GRANT INSERT ON *.* TO {user}", "global (*.*) INSERT")]
    [InlineData("GRANT DROP ON *.* TO {user}", "global (*.*) DROP")]
    [InlineData("GRANT ALL PRIVILEGES ON *.* TO {user}", "global (*.*) INSERT, UPDATE, DELETE, CREATE, DROP")]
    [InlineData("GRANT SYSTEM_VARIABLES_ADMIN ON *.* TO {user}", "global dynamic SYSTEM_VARIABLES_ADMIN")]
    // Database.
    [InlineData("GRANT ALL PRIVILEGES ON `{db}`.* TO {user}", "DROP, ALTER, CREATE")]
    [InlineData("GRANT DROP ON `{db}`.* TO {user}", "DROP ON")]
    [InlineData("GRANT ALTER ON `{db}`.* TO {user}", "ALTER ON")]
    [InlineData("GRANT TRIGGER ON `{db}`.* TO {user}", "TRIGGER ON")]
    [InlineData("GRANT EXECUTE ON `{db}`.* TO {user}", "EXECUTE ON")]
    [InlineData("GRANT SELECT ON `{db}`.* TO {user} WITH GRANT OPTION", "GRANT OPTION ON")]
    [InlineData("GRANT ALL PRIVILEGES ON `{exact}`.* TO {user}", "DROP, ALTER, CREATE")]
    [InlineData("GRANT DROP ON `{exact}`.* TO {user}", "DROP ON")]
    // Harmless on the exact name, but this spelling also covers other databases.
    [InlineData("GRANT SHOW VIEW ON `{db}`.* TO {user}", "SHOW VIEW ON")]
    // Wildcard database names.
    [InlineData("GRANT UPDATE ON `dharma\\_it\\_%`.* TO {user}", "UPDATE ON `dharma\\_it\\_%`.*")]
    [InlineData("GRANT DELETE ON `%`.* TO {user}", "DELETE ON `%`.*")]
    [InlineData("GRANT DROP ON `dharma%`.* TO {user}", "DROP ON `dharma%`.*")]
    // Protected tables.
    [InlineData("GRANT DROP ON `{db}`.`inventory_movements` TO {user}", "Drop ON")]
    [InlineData("GRANT DROP ON `{db}`.`inventory_stock_counts` TO {user}", "Drop ON")]
    [InlineData("GRANT ALL PRIVILEGES ON `{db}`.`admin_audit_events` TO {user}", "Select,Insert,Update,Delete,Create,Drop")]
    [InlineData("GRANT DROP ON `{db}`.`auth_audit_events` TO {user}", "Drop ON")]
    [InlineData("GRANT DROP ON `{db}`.`order_idempotency_records` TO {user}", "Drop ON")]
    [InlineData("GRANT ALTER ON `{db}`.`__EFMigrationsHistory` TO {user}", "Alter ON")]
    // Ways around the tables.
    [InlineData("GRANT UPDATE ON `{db}`.`movements_view` TO {user}", "Update ON view `movements_view`")]
    [InlineData("GRANT EXECUTE ON PROCEDURE `{db}`.`touch_movements` TO {user}", "routine grant")]
    [InlineData("GRANT UPDATE ON `mysql`.* TO {user}", "UPDATE ON `mysql`.*")]
    [InlineData("GRANT INSERT ON `mysql`.`tables_priv` TO {user}", "Insert ON `mysql`.`tables_priv`")]
    public async Task GrantThatCannotBeNarrowedSafely_IsRefused_AndNothingChanges(string grant, string reported)
    {
        await using var account = await fixture.CreateAccountAsync();
        await GrantAsync(account, grant);
        await AssertRefusedAsync(account, reported);
    }

    [Fact]
    public async Task Role_IsRefused_EvenAHarmlessOne_AndAnInheritedOne()
    {
        await using var account = await fixture.CreateAccountAsync();
        await using var outer = await fixture.CreateAccountAsync();
        await using var inner = await fixture.CreateAccountAsync();
        await GrantAsync(account, "GRANT SELECT ON `{db}`.* TO {user}");
        await GrantAsync(outer, "GRANT SELECT ON `{db}`.* TO {user}");
        await ExecuteAsync($"GRANT {outer.Grantee} TO {account.Grantee}");
        await AssertRefusedAsync(account, $"role (cannot be verified) {outer.User}");

        // The role itself inherits UPDATE from another role, and the user really can use it.
        await GrantAsync(inner, "GRANT UPDATE ON `{db}`.* TO {user}");
        await ExecuteAsync($"GRANT {inner.Grantee} TO {outer.Grantee}");
        await AssertRefusedAsync(account, $"role (cannot be verified) {outer.User}");
        await using (var app = await account.OpenAsync())
        {
            await RuntimeGrantsFixture.ExecuteAsync(app, "SET ROLE ALL");
            await RuntimeGrantsFixture.ExecuteAsync(app, "UPDATE `inventory_movements` SET `Note` = `Note`");
        }

        await ExecuteAsync($"REVOKE {outer.Grantee} FROM {account.Grantee}");
        await fixture.CallAsync(account);
        await AssertProtectedAsync(account);
    }

    [Fact]
    public async Task MandatoryRole_IsRefused()
    {
        await using var account = await fixture.CreateAccountAsync();
        await using var role = await fixture.CreateAccountAsync();
        try
        {
            await ExecuteAsync($"SET GLOBAL mandatory_roles = '{role.User}'");
            await AssertRefusedAsync(account, "mandatory_roles (cannot be verified)");
        }
        finally
        {
            await ExecuteAsync("SET GLOBAL mandatory_roles = ''");
        }
        await fixture.CallAsync(account);
    }

    [Fact]
    public async Task ProxyGrant_IsRefused()
    {
        await using var account = await fixture.CreateAccountAsync();
        await using var other = await fixture.CreateAccountAsync();
        // Root may grant PROXY only as root@localhost on this server, so the row is written as that grant would write it.
        await ExecuteAsync($"INSERT INTO mysql.proxies_priv (Host, User, Proxied_host, Proxied_user, With_grant, Grantor) VALUES ('%', '{account.User}', '%', '{other.User}', 0, 'test')");
        try
        {
            await AssertRefusedAsync(account, $"PROXY ON {other.User}");
        }
        finally
        {
            await ExecuteAsync($"DELETE FROM mysql.proxies_priv WHERE User = '{account.User}'");
        }
    }

    [Theory]
    [InlineData("GRANT UPDATE ON `{db}`.* TO {user}", "UPDATE ON")]
    [InlineData("GRANT DELETE ON `{db}`.`inventory_movements` TO {user}", "Delete ON")]
    [InlineData("GRANT UPDATE (`Note`) ON `{db}`.`inventory_movements` TO {user}", "columns:Update ON")]
    public async Task GrantToTheSameNameAtAnotherHost_IsRefused(string grant, string reported)
    {
        await using var account = await fixture.CreateAccountAsync();
        await using var sibling = account with { Host = "192.0.2.1" };
        await ExecuteAsync($"CREATE USER {sibling.Grantee} IDENTIFIED BY '{account.Password}'");
        await GrantAsync(sibling, grant);
        await AssertRefusedAsync(account, reported);
    }

    [Fact]
    public async Task GrantToTheAnonymousUser_IsRefused()
    {
        await using var account = await fixture.CreateAccountAsync();
        // A host that nothing connects from, so the anonymous user is never used.
        await using var anonymous = new TestAccount(fixture, "", "192.0.2.1", "");
        await ExecuteAsync($"CREATE USER {anonymous.Grantee} IDENTIFIED BY '{account.Password}'");
        await GrantAsync(anonymous, "GRANT DELETE ON `{db}`.* TO {user}");
        await AssertRefusedAsync(account, "DELETE ON");
    }

    [Fact]
    public async Task HarmlessAndUnrelatedPrivileges_AreRetained()
    {
        await using var account = await fixture.CreateAccountAsync();
        await GrantAsync(account, "GRANT PROCESS ON *.* TO {user}");
        await GrantAsync(account, "GRANT SHOW VIEW ON `{exact}`.* TO {user}");
        await GrantAsync(account, "GRANT ALTER ON `{db}`.`roles` TO {user}");
        await GrantAsync(account, "GRANT DROP ON `unrelated_database`.* TO {user}");

        await fixture.CallAsync(account);

        var grants = await account.GrantsAsync();
        Assert.Contains(grants, grant => grant.StartsWith("GRANT PROCESS ON *.*", StringComparison.Ordinal));
        Assert.Contains(grants, grant => grant.StartsWith($"GRANT SELECT, SHOW VIEW ON `{fixture.EscapedDatabase}`.*", StringComparison.Ordinal));
        Assert.Contains(grants, grant => grant.StartsWith($"GRANT INSERT, UPDATE, DELETE, ALTER ON `{fixture.Database}`.`roles`", StringComparison.Ordinal));
        Assert.Contains(grants, grant => grant.StartsWith("GRANT DROP ON `unrelated_database`.*", StringComparison.Ordinal));
        await AssertProtectedAsync(account);
    }

    [Fact]
    public async Task CallerWhoCannotReadAllPrivilegeTables_GetsAClearError_AndNothingChanges()
    {
        await using var account = await fixture.CreateAccountAsync();
        // A grant that the caller cannot see. An information_schema query would return nothing for it.
        await GrantAsync(account, "GRANT DROP ON `{db}`.* TO {user}");
        await using var caller = await fixture.CreateAccountAsync();
        await GrantAsync(caller, "GRANT SELECT, INSERT, UPDATE, DELETE, EXECUTE ON `{exact}`.* TO {user} WITH GRANT OPTION");
        var before = await account.GrantsAsync();

        async Task AssertUnreadableAsync()
        {
            await using var connection = await caller.OpenAsync();
            var error = await Assert.ThrowsAsync<MySqlException>(() => fixture.CallAsync(account, connection));
            output.WriteLine(error.Message);
            Assert.Equal("45000", error.SqlState);
            Assert.StartsWith("Nothing changed: cannot read the mysql privilege tables.", error.Message, StringComparison.Ordinal);
            Assert.Equal(before, await account.GrantsAsync());
        }

        await AssertUnreadableAsync();
        // Every table but one is still not enough, and neither are some columns of the last one.
        foreach (var table in new[] { "user", "global_grants", "db", "tables_priv", "procs_priv", "proxies_priv" })
        {
            await ExecuteAsync($"GRANT SELECT ON mysql.`{table}` TO {caller.Grantee}");
            await AssertUnreadableAsync();
        }
        await ExecuteAsync($"GRANT SELECT (TO_USER) ON mysql.role_edges TO {caller.Grantee}");
        await AssertUnreadableAsync();

        // With the documented privileges, and no more, the caller sees the grant, and can finish once it is gone.
        await ExecuteAsync($"GRANT SELECT ON mysql.* TO {caller.Grantee}");
        await using var allowed = await caller.OpenAsync();
        var refused = await Assert.ThrowsAsync<MySqlException>(() => fixture.CallAsync(account, allowed));
        Assert.Contains("DROP ON", refused.Message, StringComparison.Ordinal);
        await GrantAsync(account, "REVOKE DROP ON `{db}`.* FROM {user}");
        await fixture.CallAsync(account, allowed);
        Assert.Equal(await ExpectedGrantsAsync(account), await account.GrantsAsync());
    }

    [Theory]
    [InlineData("{db}", "no_such_user", "%", "this user and host do not exist")]
    [InlineData("dharma_it_no_such_database", "{user}", "%", "the database does not exist")]
    [InlineData("mysql", "{user}", "%", "Not an application database name")]
    [InlineData("dharma_it_%", "{user}", "%", "the database does not exist")]
    [InlineData("dharma\\\\_it", "{user}", "%", "Not an application database name")]
    [InlineData("dharma_it_a_b_c_d_e_f_g_h_i_j_k_l_m_n_o_p_q_r_s_t_u_v_w_x_y_z", "{user}", "%", "longer than the 64 characters")]
    [InlineData("{db}", "{user}", "", "are required")]
    public async Task InvalidArguments_AreRefused(string database, string user, string host, string message)
    {
        await using var account = await fixture.CreateAccountAsync();
        var before = await account.GrantsAsync();
        var error = await Assert.ThrowsAsync<MySqlException>(() => ExecuteAsync(
            $"CALL dharma_grant_runtime_privileges('{database.Replace("{db}", fixture.Database)}', '{user.Replace("{user}", account.User)}', '{host}')"));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
        Assert.Equal(before, await account.GrantsAsync());
    }

    /// <summary>
    /// Two databases whose names differ only where _ or % would match. The user gets the first one and nothing on the second,
    /// also when an older version of the procedure had granted the unescaped name, which covers both.
    /// </summary>
    [Theory]
    [InlineData("_", "X", false, false)]
    [InlineData("_", "X", true, false)]
    [InlineData("%", "XYZ", false, false)]
    [InlineData("%", "XYZ", true, false)]
    [InlineData("_", "X", false, true)]
    [InlineData("%", "XYZ", false, true)]
    public async Task DatabaseNameWithAWildcard_GrantsNothingOnALookalike(string wildcard, string instead, bool olderGrant, bool partialRevokes)
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        var intended = $"dharma_it_wc{id}{wildcard}a";
        var lookalike = $"dharma_it_wc{id}{instead}a";
        var escaped = intended.Replace("_", "\\_", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal);
        string[] tables = ["admin_audit_events", "auth_audit_events", "inventory_movements", "inventory_stock_counts", "inventory_reservations", "order_action_requests", "order_status_history", "order_idempotency_records",
            "food_order_items", "food_order_item_addons", "food_order_contacts", "food_order_events", "food_payment_events", "food_payment_notifications", "pandit_verifications", "pandit_verification_checks", "pandit_creation_requests", "pooja_events", "pandit_schedule_events", "pooja_booking_charges", "pooja_booking_samagri", "pooja_booking_events", History, "roles"];
        string[] Attempts(string database, string table) =>
        [
            $"SELECT * FROM `{database}`.`{table}`", $"INSERT INTO `{database}`.`{table}` VALUES (1)", $"UPDATE `{database}`.`{table}` SET `Id` = 2",
            $"DELETE FROM `{database}`.`{table}`", $"TRUNCATE TABLE `{database}`.`{table}`", $"DROP TABLE `{database}`.`{table}`"
        ];

        await using var account = await fixture.CreateAccountAsync();
        try
        {
            await ExecuteAsync($"SET GLOBAL partial_revokes = {(partialRevokes ? "ON" : "OFF")}");
            foreach (var database in new[] { intended, lookalike })
            {
                await ExecuteAsync($"CREATE DATABASE `{database}`");
                foreach (var table in tables) await ExecuteAsync($"CREATE TABLE `{database}`.`{table}` (`Id` int NULL)");
            }
            if (olderGrant)
            {
                await ExecuteAsync($"GRANT SELECT, INSERT ON `{intended}`.* TO {account.Grantee}");
                await using var before = await account.OpenAsync(lookalike);
                await RuntimeGrantsFixture.ExecuteAsync(before, "INSERT INTO `roles` VALUES (1)");
                output.WriteLine($"before: the unescaped grant on {intended} can write to {lookalike}");
            }

            await VerifyAsync(partialRevokes ? intended : escaped);
            if (partialRevokes)
            {
                // Back to the default: the plain name is a wildcard now, and the next call replaces that grant.
                await ExecuteAsync("SET GLOBAL partial_revokes = OFF");
                await VerifyAsync(escaped);
            }
        }
        finally
        {
            await ExecuteAsync("SET GLOBAL partial_revokes = OFF");
            await ExecuteAsync($"DROP DATABASE IF EXISTS `{intended}`");
            await ExecuteAsync($"DROP DATABASE IF EXISTS `{lookalike}`");
        }

        async Task VerifyAsync(string grantedName)
        {
            async Task CallAsync() => await ExecuteAsync($"CALL dharma_grant_runtime_privileges('{intended}', '{account.User}', '{account.Host}')");
            await CallAsync();
            var grants = await account.GrantsAsync();
            foreach (var grant in grants) output.WriteLine(grant);
            Assert.Contains($"GRANT SELECT ON `{grantedName}`.* TO `{account.User}`@`%`", grants);
            Assert.Equal(grantedName, Assert.Single(await ShopMigrationKit.RowsAsync(fixture.Root, $"SELECT `Db` FROM mysql.db WHERE `User` = '{account.User}'"))[0]);
            Assert.DoesNotContain(grants, grant => grant.Contains(lookalike, StringComparison.Ordinal));
            await CallAsync();
            Assert.Equal(grants, await account.GrantsAsync());

            await using var app = await account.OpenAsync(intended);
            foreach (var table in tables)
            {
                var allowed = table switch { History => 1, "roles" => 4, _ => 2 };
                foreach (var (sql, index) in Attempts(intended, table).Select((sql, index) => (sql, index)))
                {
                    if (index < allowed) await RuntimeGrantsFixture.ExecuteAsync(app, sql);
                    else await AssertDeniedAsync(app, sql);
                }
                foreach (var sql in Attempts(lookalike, table)) await AssertDeniedAsync(app, sql);
            }
            var opened = await Assert.ThrowsAsync<MySqlException>(() => account.OpenAsync(lookalike));
            output.WriteLine($"denied: {opened.Message}");
            Assert.Equal(MySqlErrorCode.DatabaseAccessDenied, opened.ErrorCode);
        }
    }

    private async Task AssertDeniedAsync(MySqlConnection app, string sql)
    {
        var error = await Assert.ThrowsAsync<MySqlException>(() => RuntimeGrantsFixture.ExecuteAsync(app, sql));
        Assert.True(error.ErrorCode == MySqlErrorCode.TableAccessDenied, $"{sql}: {error.Number} {error.Message}");
        output.WriteLine($"denied: {sql} -> {error.Message}");
    }

    private Task ExecuteAsync(string sql) => RuntimeGrantsFixture.ExecuteAsync(fixture.Root, sql);

    private Task GrantAsync(TestAccount account, string grant) =>
        ExecuteAsync(grant.Replace("{db}", fixture.Database, StringComparison.Ordinal).Replace("{exact}", fixture.EscapedDatabase, StringComparison.Ordinal).Replace("{user}", account.Grantee, StringComparison.Ordinal));

    private async Task AssertRefusedAsync(TestAccount account, string reported)
    {
        var before = await account.GrantsAsync();
        var error = await Assert.ThrowsAsync<MySqlException>(() => fixture.CallAsync(account));
        output.WriteLine(error.Message);
        Assert.Equal("45000", error.SqlState);
        Assert.StartsWith("Refused, nothing changed. Revoke first: ", error.Message, StringComparison.Ordinal);
        Assert.Contains(reported, error.Message, StringComparison.Ordinal);
        Assert.Equal(before, await account.GrantsAsync());
    }

    private async Task<string[]> ExpectedGrantsAsync(TestAccount account)
    {
        var tables = await ShopMigrationKit.RowsAsync(fixture.Root, "SELECT `TABLE_NAME` FROM information_schema.TABLES WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_TYPE` = 'BASE TABLE'");
        var to = $"TO `{account.User}`@`{account.Host}`";
        return tables.Select(row => row[0]).Where(table => table != History)
            .Select(table => $"GRANT {(table is "admin_audit_events" or "auth_audit_events" or "inventory_movements" or "inventory_stock_counts" or "inventory_reservations" or "order_action_requests" or "order_status_history" or "order_idempotency_records"
                or "food_order_items" or "food_order_item_addons" or "food_order_contacts" or "food_order_events" or "food_payment_events" or "food_payment_notifications" or "pandit_verifications" or "pandit_verification_checks" or "pandit_creation_requests" or "pooja_events" or "pandit_schedule_events" or "pooja_booking_charges" or "pooja_booking_samagri" or "pooja_booking_events" ? "INSERT" : "INSERT, UPDATE, DELETE")} ON `{fixture.Database}`.`{table}` {to}")
            .Append($"GRANT USAGE ON *.* {to}").Append($"GRANT SELECT ON `{fixture.EscapedDatabase}`.* {to}")
            .Order(StringComparer.Ordinal).ToArray();
    }

    /// <summary>Logs in as the runtime user and tries everything, instead of trusting the list of grants.</summary>
    private async Task AssertProtectedAsync(TestAccount account)
    {
        await using var app = await account.OpenAsync();
        foreach (var sql in new[]
                 {
                     fixture.InsertMovement(), fixture.InsertStockCount(), RuntimeGrantsFixture.InsertAuditEvent(), RuntimeGrantsFixture.InsertAuthAuditEvent(),
                     "START TRANSACTION", fixture.InsertReservation(), "ROLLBACK", fixture.InsertOrderAction(), fixture.InsertOrderHistory(), fixture.InsertCheckoutKey(),
                     "SELECT COUNT(*) FROM `inventory_reservations`", "SELECT COUNT(*) FROM `order_action_requests`", "SELECT COUNT(*) FROM `order_status_history`",
                     "SELECT COUNT(*) FROM `auth_audit_events`", "SELECT COUNT(*) FROM `order_idempotency_records`",
                     "SELECT COUNT(*) FROM `inventory_movements`", "SELECT COUNT(*) FROM `inventory_stock_counts`", "SELECT COUNT(*) FROM `admin_audit_events`", $"SELECT COUNT(*) FROM `{History}`",
                     "UPDATE `roles` SET `Description` = `Description`", "DELETE FROM `user_roles` WHERE `UserId` = 'no-such-user'",
                     "SELECT `Id` FROM `roles` FOR UPDATE"
                 })
            await RuntimeGrantsFixture.ExecuteAsync(app, sql);

        foreach (var sql in new[]
                 {
                     "UPDATE `inventory_movements` SET `Note` = 'x'", "DELETE FROM `inventory_movements`", "TRUNCATE TABLE `inventory_movements`",
                     "DROP TABLE `inventory_movements`", "ALTER TABLE `inventory_movements` ADD `x` int NULL",
                     "REPLACE INTO `inventory_movements` SELECT * FROM `inventory_movements`",
                     "UPDATE `inventory_stock_counts` SET `Note` = 'x'", "DELETE FROM `inventory_stock_counts`", "TRUNCATE TABLE `inventory_stock_counts`",
                     "DROP TABLE `inventory_stock_counts`", "ALTER TABLE `inventory_stock_counts` ADD `x` int NULL",
                     "REPLACE INTO `inventory_stock_counts` SELECT * FROM `inventory_stock_counts`",
                     "UPDATE `inventory_reservations` SET `Quantity` = 9", "DELETE FROM `inventory_reservations`", "TRUNCATE TABLE `inventory_reservations`", "DROP TABLE `inventory_reservations`",
                     "REPLACE INTO `inventory_reservations` SELECT * FROM `inventory_reservations`",
                     "UPDATE `order_action_requests` SET `Note` = 'x'", "DELETE FROM `order_action_requests`", "TRUNCATE TABLE `order_action_requests`", "DROP TABLE `order_action_requests`",
                     "UPDATE `order_status_history` SET `Reason` = 'x'", "DELETE FROM `order_status_history`", "TRUNCATE TABLE `order_status_history`", "DROP TABLE `order_status_history`",
                     "UPDATE `order_idempotency_records` SET `RequestFingerprint` = 'x'", "DELETE FROM `order_idempotency_records`", "TRUNCATE TABLE `order_idempotency_records`", "DROP TABLE `order_idempotency_records`",
                     "REPLACE INTO `order_idempotency_records` SELECT * FROM `order_idempotency_records`",
                     "UPDATE `admin_audit_events` SET `Outcome` = 'Failed'", "DELETE FROM `admin_audit_events`", "TRUNCATE TABLE `admin_audit_events`", "DROP TABLE `admin_audit_events`",
                     "UPDATE `auth_audit_events` SET `Outcome` = 'Failed'", "DELETE FROM `auth_audit_events`", "TRUNCATE TABLE `auth_audit_events`", "DROP TABLE `auth_audit_events`",
                     $"INSERT INTO `{History}` VALUES ('x', 'x')", $"UPDATE `{History}` SET `ProductVersion` = 'x'", $"DELETE FROM `{History}`", $"DROP TABLE `{History}`"
                 })
        {
            await AssertDeniedAsync(app, sql);
        }
    }

    private async Task LogAsync(string when, TestAccount account)
    {
        output.WriteLine($"--- {when}");
        foreach (var grant in await account.GrantsAsync()) output.WriteLine(grant);
    }
}
