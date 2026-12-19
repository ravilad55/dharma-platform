using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Persistence;
using Dharma.Order.Domain;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Dharma.Tests.Isolation;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using MySqlConnector;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Phase 1.5 Step 6: the shop operating-model migration (<c>AddShopOperatingModel</c>) on the isolated
/// MySQL test server (port 3307, databases named dharma_it_*). Every test creates, migrates and drops
/// its own database, so none of them can reach the development server.
/// </summary>
public sealed class ShopMigrationMySqlTests(ITestOutputHelper output)
{
    [Fact]
    public async Task EveryMigration_AppliesToAnEmptyDatabase_AndTheResultMatchesTheModel()
    {
        await using var database = MigrationDatabase.CreateNew();
        await database.MigrateToAsync(null);

        await using (var db = database.CreateContext())
        {
            var all = db.Database.GetMigrations().ToArray();
            Assert.Equal(all, (await db.Database.GetAppliedMigrationsAsync()).ToArray());
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            // The shop migration directly follows the product-approval migration.
            var shop = Array.IndexOf(all, ShopMigrationKit.ShopMigration);
            Assert.True(shop > 0, "The shop operating-model migration is missing.");
            Assert.Equal(ShopMigrationKit.PreviousMigration, all[shop - 1]);
            // The model has no change that a migration does not cover.
            Assert.False(db.Database.HasPendingModelChanges());
            output.WriteLine($"{all.Length} migrations applied to an empty database; last: {all[^1]}");
        }

        await using var connection = await database.OpenAsync();
        // The inventory migrations add two more references to the shops; nothing else about the shop table differs.
        await ShopMigrationKit.AssertShopSchemaAsync(connection,
            ["inventory_movements", "ShopId", "pooja_shops", "Id", "RESTRICT"], ["inventory_stock_counts", "ShopId", "pooja_shops", "Id", "RESTRICT"]);
        Assert.Empty(await ShopMigrationKit.OrphansAsync(connection));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpDownUpDown_OnExistingData_ChangesOnlyTheShops_AndEveryRollbackRestoresTheExactState(bool withSeedShop)
    {
        await using var database = MigrationDatabase.CreateNew();
        await database.MigrateToAsync(ShopMigrationKit.PreviousMigration);
        var seeded = await PreMigrationData.SeedAsync(database, withSeedShop);

        var report = await ShopMigrationKit.VerifyUpDownAsync(database);

        Assert.Equal(seeded.ShopIds.Count, report.Shops);
        Assert.Equal(withSeedShop ? 1 : 0, report.DharmaShopsAfterUp);
        Assert.Equal(seeded.ShopIds.Count - report.DharmaShopsAfterUp, report.PartnerShopsAfterUp);
        foreach (var line in report.Lines) output.WriteLine(line);
    }

    [Theory]
    [InlineData("another_dharma_shop")]
    [InlineData("former_owner_deleted")]
    public async Task ARefusedRollback_ChangesNothing_AndSucceedsOnceEveryShopHasAnOwner(string situation)
    {
        await using var database = MigrationDatabase.CreateNew();
        await database.MigrateToAsync(ShopMigrationKit.PreviousMigration);
        var seeded = await PreMigrationData.SeedAsync(database, withSeedShop: true);
        await database.MigrateToAsync(ShopMigrationKit.ShopMigration);

        var otherDharmaShop = Guid.NewGuid();
        await using (var db = database.CreateContext())
        {
            if (situation == "another_dharma_shop")
            {
                // An administrator created a Dharma-operated shop after the upgrade.
                var now = EntityVersion.Truncate(DateTimeOffset.UtcNow);
                db.PoojaShops.Add(new PoojaShopRecord
                {
                    Id = otherDharmaShop, OperatedBy = ShopOperatedBy.Dharma, OwnerUserId = null, Name = "Dharma Pune",
                    IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now
                });
                await db.SaveChangesAsync();
            }
            else
            {
                // The seed shop's former owner account no longer exists, so it cannot be given back.
                var former = Guid.Parse(ShopMigrationKit.SeedShopFormerOwnerId);
                await db.IdentityUsers.Where(user => user.Id == former).ExecuteDeleteAsync();
            }
        }

        DatabaseState before;
        await using (var connection = await database.OpenAsync())
            before = await DatabaseState.CaptureAsync(connection);

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => database.MigrateToAsync(ShopMigrationKit.PreviousMigration));
        Assert.Equal(ShopMigrationKit.InvalidUseOfNull, ShopMigrationKit.MySqlErrorOf(failure).Number);

        // Nothing changed: schema, migration history and every row of every table.
        await using (var connection = await database.OpenAsync())
            DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after the refused rollback");

        // The documented way out: give every owner-less shop an owner first, then roll back.
        await using (var db = database.CreateContext())
        {
            if (situation == "another_dharma_shop")
                await db.PoojaShops.Where(shop => shop.Id == otherDharmaShop).ExecuteUpdateAsync(set => set
                    .SetProperty(shop => shop.OperatedBy, ShopOperatedBy.Partner)
                    .SetProperty(shop => shop.OwnerUserId, seeded.PartnerOwnerId));
            else
                await db.PoojaShops.Where(shop => shop.Id == seeded.SeedShopId).ExecuteUpdateAsync(set => set
                    .SetProperty(shop => shop.OperatedBy, ShopOperatedBy.Partner)
                    .SetProperty(shop => shop.OwnerUserId, seeded.PartnerOwnerId));
        }
        await database.MigrateToAsync(ShopMigrationKit.PreviousMigration);

        await using (var connection = await database.OpenAsync())
        {
            var owners = await ShopMigrationKit.RowsAsync(connection, "SELECT `Id`, `OwnerUserId` FROM `pooja_shops` ORDER BY `Id`");
            var expectedSeedOwner = situation == "another_dharma_shop" ? ShopMigrationKit.SeedShopFormerOwnerId : seeded.PartnerOwnerId.ToString();
            Assert.Contains(owners, row => row[0] == seeded.SeedShopId.ToString() && row[1] == expectedSeedOwner);
            Assert.DoesNotContain(owners, row => row[1] == ShopMigrationKit.Null);
            Assert.Empty(await ShopMigrationKit.OrphansAsync(connection));
        }
    }

    [Fact]
    public async Task TheDatabase_EnforcesTheOwnershipRule_AndEveryShopForeignKey()
    {
        await using var database = MigrationDatabase.CreateNew();
        await database.MigrateToAsync(ShopMigrationKit.PreviousMigration);
        var seeded = await PreMigrationData.SeedAsync(database, withSeedShop: true);
        await database.MigrateToAsync(ShopMigrationKit.ShopMigration);

        await using var connection = await database.OpenAsync();
        var before = await DatabaseState.CaptureAsync(connection);
        var now = "UTC_TIMESTAMP(6)";
        string Shop(string operatedBy, string owner) =>
            $"INSERT INTO `pooja_shops` (`Id`, `OperatedBy`, `OwnerUserId`, `Name`, `IsActive`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
            $"VALUES ('{Guid.NewGuid()}', {operatedBy}, {owner}, 'Rule test', 1, {now}, {now})";
        var partnerOwner = $"'{seeded.PartnerOwnerId}'";
        var unknownUser = $"'{Guid.NewGuid()}'";
        var unknownShop = Guid.NewGuid();

        await using (var transaction = await connection.BeginTransactionAsync())
        {
            // The check constraint: Dharma shops have no owner; partner shops have one; nothing else.
            foreach (var sql in new[]
            {
                Shop("'Dharma'", partnerOwner),
                Shop("'Partner'", "NULL"),
                Shop("'Marketplace'", "NULL"),
                Shop("'Marketplace'", partnerOwner),
                Shop("NULL", partnerOwner),
                $"UPDATE `pooja_shops` SET `OwnerUserId` = NULL WHERE `Id` = '{seeded.PartnerShopId}'",
                $"UPDATE `pooja_shops` SET `OperatedBy` = 'Partner' WHERE `Id` = '{seeded.SeedShopId}'",
                $"UPDATE `pooja_shops` SET `OwnerUserId` = {partnerOwner} WHERE `Id` = '{seeded.SeedShopId}'"
            })
            {
                var error = await Assert.ThrowsAsync<MySqlException>(() => ShopMigrationKit.ExecuteAsync(connection, transaction, sql));
                Assert.True(error.Number is ShopMigrationKit.CheckConstraintViolated or ShopMigrationKit.ColumnCannotBeNull, $"{sql}: {error.Number} {error.Message}");
            }

            // Foreign keys: an owner, product, cart or order must point at rows that exist ...
            foreach (var sql in new[]
            {
                Shop("'Partner'", unknownUser),
                $"UPDATE `pooja_shops` SET `OwnerUserId` = {unknownUser} WHERE `Id` = '{seeded.PartnerShopId}'",
                $"UPDATE `products` SET `PoojaShopId` = '{unknownShop}' WHERE `Id` = '{seeded.PartnerProductId}'",
                $"UPDATE `carts` SET `ShopId` = '{unknownShop}' WHERE `Id` = '{seeded.PartnerCartId}'",
                $"UPDATE `orders` SET `ShopId` = '{unknownShop}' WHERE `Id` = '{seeded.PartnerOrderId}'"
            })
            {
                var error = await Assert.ThrowsAsync<MySqlException>(() => ShopMigrationKit.ExecuteAsync(connection, transaction, sql));
                Assert.True(error.Number == ShopMigrationKit.NoReferencedRow, $"{sql}: {error.Number} {error.Message}");
            }

            // ... and nothing a shop depends on, or that depends on a shop, can be deleted from under it.
            // Two extra shops show that a cart alone, and an order alone, each keep their shop.
            var (cartOnlyShop, orderOnlyShop) = (Guid.NewGuid(), Guid.NewGuid());
            foreach (var id in new[] { cartOnlyShop, orderOnlyShop })
                await ShopMigrationKit.ExecuteAsync(connection, transaction,
                    $"INSERT INTO `pooja_shops` (`Id`, `OperatedBy`, `OwnerUserId`, `Name`, `IsActive`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ('{id}', 'Dharma', NULL, 'Dependent test', 1, {now}, {now})");
            await ShopMigrationKit.ExecuteAsync(connection, transaction,
                "INSERT INTO `carts` (`Id`, `CustomerId`, `ShopId`, `Currency`, `Status`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
                $"VALUES ('{Guid.NewGuid()}', '{seeded.PartnerOwnerId}', '{cartOnlyShop}', 'INR', 1, {now}, {now})");
            await ShopMigrationKit.ExecuteAsync(connection, transaction,
                "INSERT INTO `orders` (`Id`, `OrderNumber`, `CustomerId`, `ShopId`, `Status`, `Currency`, `Subtotal`, `TaxAmount`, `DiscountAmount`, `DeliveryFee`, `TotalAmount`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
                $"VALUES ('{Guid.NewGuid()}', 'DH-S6-RULE', '{seeded.PartnerOwnerId}', '{orderOnlyShop}', 1, 'INR', 0, 0, 0, 0, 0, {now}, {now})");
            foreach (var sql in new[]
            {
                $"DELETE FROM `users` WHERE `Id` = '{seeded.PartnerOwnerId}'",
                $"DELETE FROM `pooja_shops` WHERE `Id` = '{seeded.PartnerShopId}'",
                $"DELETE FROM `pooja_shops` WHERE `Id` = '{seeded.SeedShopId}'",
                $"DELETE FROM `pooja_shops` WHERE `Id` = '{seeded.InactiveShopId}'",
                $"DELETE FROM `pooja_shops` WHERE `Id` = '{cartOnlyShop}'",
                $"DELETE FROM `pooja_shops` WHERE `Id` = '{orderOnlyShop}'"
            })
            {
                var error = await Assert.ThrowsAsync<MySqlException>(() => ShopMigrationKit.ExecuteAsync(connection, transaction, sql));
                Assert.True(error.Number == ShopMigrationKit.RowIsReferenced, $"{sql}: {error.Number} {error.Message}");
            }

            // Valid rows are accepted.
            await ShopMigrationKit.ExecuteAsync(connection, transaction, Shop("'Dharma'", "NULL"));
            await ShopMigrationKit.ExecuteAsync(connection, transaction, Shop("'Partner'", partnerOwner));
            await ShopMigrationKit.ExecuteAsync(connection, transaction,
                $"UPDATE `pooja_shops` SET `OperatedBy` = 'Partner', `OwnerUserId` = {partnerOwner} WHERE `Id` = '{seeded.SeedShopId}'");
            await transaction.RollbackAsync();
        }

        DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after the rolled-back rule checks");
    }

    /// <summary>
    /// Spellings that the column's collation (utf8mb4_0900_ai_ci) treats as equal to a canonical value, or nearly so.
    /// Characters outside ASCII are escaped, because several of them look the same or are invisible.
    /// </summary>
    private static readonly string[] NonCanonicalOperatedBy =
    [
        // Case.
        "dharma", "DHARMA", "dHARMA", "DharmA", "partner", "PARTNER", "pARTNER", "PartneR",
        // Accents: precomposed, then as a combining mark.
        "Dh\u00E2rma", "Dharm\u00E1", "\u1E0Charma", "P\u00E4rtner", "Partn\u00E9r", "Part\u00F1er",
        "Dha\u0302rma", "Partne\u0301r",
        // Full-width letters, invisible characters and spaces.
        "\uFF24harma", "\uFF30artner", "Dha\u200Brma", "Partner\u200D", "Dharma\0", "Partner\0",
        "Dharma ", " Dharma", "Partner ", " Partner", "Dharma\t", "Partner\n",
        // Not an operating type at all.
        "", "Other"
    ];

    [Fact]
    public async Task TheDatabase_AcceptsOnlyTheExactOperatingTypeValues_AndARefusedWriteChangesNothing()
    {
        await using var database = MigrationDatabase.CreateNew();
        await database.MigrateToAsync(ShopMigrationKit.PreviousMigration);
        var seeded = await PreMigrationData.SeedAsync(database, withSeedShop: true);
        await database.MigrateToAsync(ShopMigrationKit.ShopMigration);
        await using var connection = await database.OpenAsync();

        // No transaction: every statement commits on its own, so anything a refused write left behind would stay.
        async Task<int> WriteAsync(string sql, string operatedBy, Guid? owner, Guid id)
        {
            await using var command = new MySqlCommand(sql, connection);
            command.Parameters.AddWithValue("@operatedBy", operatedBy);
            command.Parameters.AddWithValue("@owner", owner?.ToString());
            command.Parameters.AddWithValue("@id", id.ToString());
            command.Parameters.AddWithValue("@validId", Guid.NewGuid().ToString());
            return await command.ExecuteNonQueryAsync();
        }
        const string columns = "INSERT INTO `pooja_shops` (`Id`, `OperatedBy`, `OwnerUserId`, `Name`, `IsActive`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ";
        const string row = "(@id, @operatedBy, @owner, 'Spelling test', 1, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6))";
        const string insert = columns + row;
        const string insertAfterAValidRow = columns + "(@validId, 'Dharma', NULL, 'Valid row', 1, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6)), " + row;
        const string updateType = "UPDATE `pooja_shops` SET `OperatedBy` = @operatedBy WHERE `Id` = @id";
        const string updateTypeAndOwner = "UPDATE `pooja_shops` SET `OperatedBy` = @operatedBy, `OwnerUserId` = @owner, `Name` = 'Changed' WHERE `Id` = @id";

        var before = await DatabaseState.CaptureAsync(connection);
        var wronglyAccepted = new List<string>();
        var refused = 0;
        async Task RefusedAsync(string what, string sql, string operatedBy, Guid? owner, Guid id)
        {
            try
            {
                await WriteAsync(sql, operatedBy, owner, id);
                wronglyAccepted.Add($"{what} {Uri.EscapeDataString(operatedBy)} owner={(owner is null ? "none" : "set")}");
            }
            catch (MySqlException error) when (error.Number == ShopMigrationKit.CheckConstraintViolated)
            {
                Assert.Contains(ShopRules.OwnershipCheckConstraint, error.Message, StringComparison.Ordinal);
                refused++;
            }
        }

        foreach (var value in NonCanonicalOperatedBy)
        {
            // With and without an owner, so the owner half of the rule can never be the reason for both refusals.
            foreach (var owner in new Guid?[] { null, seeded.PartnerOwnerId })
            {
                await RefusedAsync("insert", insert, value, owner, Guid.NewGuid());
                await RefusedAsync("multi-row insert", insertAfterAValidRow, value, owner, Guid.NewGuid());
                await RefusedAsync("update", updateTypeAndOwner, value, owner, seeded.PartnerShopId);
            }
            // Changing only the type of a valid shop; its owner stays as it is.
            await RefusedAsync("respell partner shop", updateType, value, null, seeded.PartnerShopId);
            await RefusedAsync("respell Dharma shop", updateType, value, null, seeded.SeedShopId);
        }

        Assert.True(wronglyAccepted.Count == 0, $"{wronglyAccepted.Count} writes were accepted:\n{string.Join('\n', wronglyAccepted)}");
        Assert.Equal(NonCanonicalOperatedBy.Length * 8, refused);
        DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after the refused writes");

        // The canonical values are accepted by insert and by update, stored byte for byte, and readable by the application.
        var (dharmaShop, partnerShop) = (Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(1, await WriteAsync(insert, "Dharma", null, dharmaShop));
        Assert.Equal(1, await WriteAsync(insert, "Partner", seeded.PartnerOwnerId, partnerShop));
        Assert.Equal(1, await WriteAsync(updateTypeAndOwner, "Partner", seeded.PartnerOwnerId, seeded.SeedShopId));
        Assert.Equal(1, await WriteAsync(updateTypeAndOwner, "Dharma", null, seeded.PartnerShopId));
        var expected = new Dictionary<Guid, ShopOperatedBy>
        {
            [dharmaShop] = ShopOperatedBy.Dharma, [partnerShop] = ShopOperatedBy.Partner,
            [seeded.SeedShopId] = ShopOperatedBy.Partner, [seeded.PartnerShopId] = ShopOperatedBy.Dharma
        };
        foreach (var (id, operatedBy) in expected)
            Assert.Equal(Convert.ToHexString(Encoding.UTF8.GetBytes(operatedBy.ToString())),
                await ShopMigrationKit.ScalarAsync(connection, $"SELECT HEX(`OperatedBy`) FROM `pooja_shops` WHERE `Id` = '{id}'"));
        await using (var db = database.CreateContext())
        {
            var read = await db.PoojaShops.AsNoTracking().ToDictionaryAsync(shop => shop.Id, shop => shop.OperatedBy);
            Assert.All(expected, pair => Assert.Equal(pair.Value, read[pair.Key]));
        }
        output.WriteLine($"{refused} writes of {NonCanonicalOperatedBy.Length} non-canonical values refused; 4 canonical writes accepted");
    }
}

/// <summary>
/// The same Up/Down verification on a copy of the development database that was loaded into the
/// test server (never the development server itself). Skipped unless DHARMA_TEST_DEV_COPY names the
/// copy; <see cref="IsolatedTestInfrastructure"/> still insists on port 3307 and a dharma_it_* name.
/// The copy must be at the migration before <c>AddShopOperatingModel</c>; the test leaves it there.
/// </summary>
public sealed class DevDataCopyMigrationMySqlTests(ITestOutputHelper output)
{
    public const string Variable = "DHARMA_TEST_DEV_COPY";

    [DevDataCopyFact]
    public async Task ShopMigration_OnACopyOfTheDevelopmentData_IsExact_InBothDirections()
    {
        var name = Environment.GetEnvironmentVariable(Variable)!.Trim();
        await using var database = MigrationDatabase.Existing(name);
        await database.AssertExistsAsync();

        var report = await ShopMigrationKit.VerifyUpDownAsync(database);

        foreach (var line in report.Lines) output.WriteLine(line);
        Assert.True(report.Shops > 0, "The copy has no shops; is it really a copy of the development data?");
    }
}

/// <summary>A fact that runs only when <see cref="DevDataCopyMigrationMySqlTests.Variable"/> names a database copy.</summary>
public sealed class DevDataCopyFactAttribute : FactAttribute
{
    public DevDataCopyFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(DevDataCopyMigrationMySqlTests.Variable)))
            Skip = $"Set {DevDataCopyMigrationMySqlTests.Variable} to a dharma_it_* copy of the development database on the test server (port 3307).";
    }
}

/// <summary>A database on the isolated test server. Databases this class creates are dropped on dispose; existing ones never are.</summary>
internal sealed class MigrationDatabase : IAsyncDisposable
{
    private readonly bool owned;

    private MigrationDatabase(string name, bool owned)
    {
        Name = name;
        this.owned = owned;
        ConnectionString = IsolatedTestInfrastructure.Resolve(name).MySql;
    }

    public string Name { get; }

    public string ConnectionString { get; }

    /// <summary>A new database. <paramref name="purpose"/> is part of its name and shows which tests created it.</summary>
    public static MigrationDatabase CreateNew(string purpose = "mig") => new($"dharma_it_{purpose}_{Guid.NewGuid():N}", owned: true);

    public static MigrationDatabase Existing(string name) => new(name, owned: false);

    public DharmaDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<DharmaDbContext>().UseMySql(ConnectionString, ServerVersion.AutoDetect(ConnectionString)).Options);

    /// <summary>Migrates up or down to <paramref name="target"/> (null: the latest). Creates the database if needed.</summary>
    public async Task MigrateToAsync(string? target)
    {
        await using var db = CreateContext();
        await db.GetService<IMigrator>().MigrateAsync(target);
    }

    /// <summary>A raw connection; char(36) columns are read as the text stored, not parsed as Guids.</summary>
    public async Task<MySqlConnection> OpenAsync()
    {
        var connection = new MySqlConnection(new MySqlConnectionStringBuilder(ConnectionString) { GuidFormat = MySqlGuidFormat.None }.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    public async Task AssertExistsAsync()
    {
        var server = new MySqlConnectionStringBuilder(ConnectionString) { Database = string.Empty };
        await using var connection = new MySqlConnection(server.ConnectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand("SELECT COUNT(*) FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = @name", connection);
        command.Parameters.AddWithValue("@name", Name);
        Assert.True(Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture) == 1, $"Database {Name} does not exist on the test server.");
    }

    public async ValueTask DisposeAsync()
    {
        if (!owned) return;
        await using var db = CreateContext();
        if (db.Database.GetDbConnection().Database != Name)
            throw new InvalidOperationException("Refusing to drop a database that this test did not create.");
        await db.Database.EnsureDeletedAsync();
    }
}

/// <summary>What <see cref="ShopMigrationKit.VerifyUpDownAsync"/> found.</summary>
internal sealed record MigrationReport(int Shops, int DharmaShopsAfterUp, int PartnerShopsAfterUp, List<string> Lines);

internal static class ShopMigrationKit
{
    public const string PreviousMigration = "20261214094716_AddProductApprovalStatus";
    public const string ShopMigration = "20261214144613_AddShopOperatingModel";
    public const string SeedShopId = "0f2eff0a-93e9-42a9-ae8b-2e702e4c57bb";
    public const string SeedShopFormerOwnerId = "b6b72062-259f-4dd3-a50f-4d265f1c51e1";
    public const string Null = "␀";

    // MySQL error numbers.
    public const int InvalidUseOfNull = 1138;
    public const int ColumnCannotBeNull = 1048;
    public const int RowIsReferenced = 1451;
    public const int NoReferencedRow = 1452;
    public const int CheckConstraintViolated = 3819;

    private static readonly string[] ChangedByTheMigration = ["pooja_shops", "__EFMigrationsHistory"];

    private static readonly string[][] ExpectedShopColumns =
    [
        ["City", "varchar(100)", "YES", Null],
        ["ContactEmail", "varchar(254)", "YES", Null],
        ["ContactPhone", "varchar(32)", "YES", Null],
        ["CreatedAtUtc", "datetime(6)", "NO", Null],
        ["Description", "varchar(500)", "YES", Null],
        ["Id", "char(36)", "NO", Null],
        ["IsActive", "tinyint(1)", "NO", Null],
        ["Name", "varchar(200)", "NO", Null],
        ["OperatedBy", "varchar(20)", "NO", "Partner"],
        ["OwnerUserId", "char(36)", "YES", Null],
        ["UpdatedAtUtc", "datetime(6)", "NO", Null]
    ];

    private static readonly string[][] ExpectedShopIndexes =
    [
        ["IX_pooja_shops_Name", "Name", "1"],
        ["IX_pooja_shops_OperatedBy_IsActive_Name", "OperatedBy,IsActive,Name", "1"],
        ["IX_pooja_shops_OwnerUserId", "OwnerUserId", "1"],
        ["PRIMARY", "Id", "0"]
    ];

    private static readonly string[][] ExpectedShopForeignKeys =
    [
        ["carts", "ShopId", "pooja_shops", "Id", "RESTRICT"],
        ["orders", "ShopId", "pooja_shops", "Id", "RESTRICT"],
        ["pooja_shops", "OwnerUserId", "users", "Id", "RESTRICT"],
        ["products", "PoojaShopId", "pooja_shops", "Id", "RESTRICT"]
    ];

    /// <summary>
    /// Up, Down, Up, Down from the migration before the shop migration, comparing every table each time:
    /// <list type="bullet">
    /// <item>Up changes only <c>pooja_shops</c> (and the migration history). Every shop keeps its id, name, status
    /// and timestamps; the seed shop becomes Dharma-operated with no owner; every other shop becomes
    /// partner-operated and keeps its owner. Products, carts, orders and everything else are untouched.</item>
    /// <item>Down restores the exact earlier state: schema, history and every row of every table.</item>
    /// <item>No foreign key has an orphan at any point.</item>
    /// </list>
    /// The database is left where it started, at <see cref="PreviousMigration"/>.
    /// </summary>
    public static async Task<MigrationReport> VerifyUpDownAsync(MigrationDatabase database)
    {
        var lines = new List<string>();
        await using (var db = database.CreateContext())
        {
            var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
            Assert.True(applied.Count > 0 && applied[^1] == PreviousMigration, $"{database.Name} must be at {PreviousMigration}, not {(applied.Count == 0 ? "empty" : applied[^1])}.");
            Assert.Contains(ShopMigration, await db.Database.GetPendingMigrationsAsync());
            lines.Add($"{database.Name}: {applied.Count} migrations applied, last {applied[^1]}");
        }

        DatabaseState before;
        List<string[]> shopsBefore;
        await using (var connection = await database.OpenAsync())
        {
            before = await DatabaseState.CaptureAsync(connection);
            shopsBefore = await RowsAsync(connection, ShopCoreColumns);
            Assert.Empty(await OrphansAsync(connection));
        }
        lines.Add($"before: {before.Tables.Count} tables, {before.Tables.Values.Sum(t => t.Rows)} rows, {shopsBefore.Count} shops, no orphans");
        lines.AddRange(before.Tables.Select(t => $"  {t.Key} rows={t.Value.Rows} digest={t.Value.Digest[..16]}"));

        await database.MigrateToAsync(ShopMigration);
        DatabaseState up;
        int dharma, partner;
        await using (var connection = await database.OpenAsync())
        {
            up = await DatabaseState.CaptureAsync(connection);
            DatabaseState.AssertSame(before, up, "after Up (tables the migration does not touch)", ChangedByTheMigration);

            var history = await RowsAsync(connection, "SELECT `MigrationId` FROM `__EFMigrationsHistory` ORDER BY `MigrationId`");
            Assert.Equal(before.Tables["__EFMigrationsHistory"].Rows + 1, history.Count);
            Assert.Equal(ShopMigration, history[^1][0]);

            // Same shops, same names, status and timestamps; only the seed shop loses its owner.
            var expected = shopsBefore.Select(row => row[0] == SeedShopId ? new[] { row[0], Null }.Concat(row[2..]).ToArray() : row).ToList();
            Assert.Equal(expected, await RowsAsync(connection, ShopCoreColumns));
            var expectedModel = shopsBefore.Select(row => new[] { row[0], row[0] == SeedShopId ? "Dharma" : "Partner", Null, Null, Null, Null }).ToList();
            Assert.Equal(expectedModel, await RowsAsync(connection,
                "SELECT `Id`, `OperatedBy`, `Description`, `ContactPhone`, `ContactEmail`, `City` FROM `pooja_shops` ORDER BY `Id`"));

            Assert.Equal("0", await ScalarAsync(connection,
                "SELECT COUNT(*) FROM `pooja_shops` WHERE NOT ((`OperatedBy` = 'Dharma' AND `OwnerUserId` IS NULL) OR (`OperatedBy` = 'Partner' AND `OwnerUserId` IS NOT NULL))"));
            await AssertShopSchemaAsync(connection);
            Assert.Empty(await OrphansAsync(connection));
            dharma = int.Parse(await ScalarAsync(connection, "SELECT COUNT(*) FROM `pooja_shops` WHERE `OperatedBy` = 'Dharma'"), CultureInfo.InvariantCulture);
            partner = int.Parse(await ScalarAsync(connection, "SELECT COUNT(*) FROM `pooja_shops` WHERE `OperatedBy` = 'Partner'"), CultureInfo.InvariantCulture);
        }
        lines.Add($"after Up: only pooja_shops and the history changed; {dharma} Dharma shop(s), {partner} partner shop(s); rule holds on every row; no orphans");

        await database.MigrateToAsync(PreviousMigration);
        await using (var connection = await database.OpenAsync())
            DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after Down");
        lines.Add("after Down: schema, history and every row identical to before");

        await database.MigrateToAsync(ShopMigration);
        await using (var connection = await database.OpenAsync())
            DatabaseState.AssertSame(up, await DatabaseState.CaptureAsync(connection), "after Up again");
        lines.Add("after Up again: identical to the first Up");

        await database.MigrateToAsync(PreviousMigration);
        await using (var connection = await database.OpenAsync())
            DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after Down again");
        lines.Add("after Down again: identical to before (left at the previous migration)");

        return new MigrationReport(shopsBefore.Count, dharma, partner, lines);
    }

    private const string ShopCoreColumns =
        "SELECT `Id`, `OwnerUserId`, `Name`, `IsActive`, `CreatedAtUtc`, `UpdatedAtUtc` FROM `pooja_shops` ORDER BY `Id`";

    /// <summary>
    /// The shop table after the migration: columns, the ownership check, indexes and foreign keys (all RESTRICT).
    /// <paramref name="laterForeignKeys"/> are the references that later migrations add.
    /// </summary>
    public static async Task AssertShopSchemaAsync(MySqlConnection connection, params string[][] laterForeignKeys)
    {
        Assert.Equal(ExpectedShopColumns, await RowsAsync(connection,
            "SELECT `COLUMN_NAME`, `COLUMN_TYPE`, `IS_NULLABLE`, `COLUMN_DEFAULT` FROM information_schema.COLUMNS " +
            "WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = 'pooja_shops' ORDER BY `COLUMN_NAME`"));

        var checks = await RowsAsync(connection,
            "SELECT tc.`CONSTRAINT_NAME`, tc.`ENFORCED`, cc.`CHECK_CLAUSE` FROM information_schema.TABLE_CONSTRAINTS tc " +
            "JOIN information_schema.CHECK_CONSTRAINTS cc ON cc.`CONSTRAINT_SCHEMA` = tc.`CONSTRAINT_SCHEMA` AND cc.`CONSTRAINT_NAME` = tc.`CONSTRAINT_NAME` " +
            "WHERE tc.`TABLE_SCHEMA` = DATABASE() AND tc.`TABLE_NAME` = 'pooja_shops' AND tc.`CONSTRAINT_TYPE` = 'CHECK'");
        var check = Assert.Single(checks);
        Assert.Equal((ShopRules.OwnershipCheckConstraint, "YES"), (check[0], check[1]));
        // Both values are compared byte for byte, not with the column's case- and accent-insensitive collation.
        Assert.Equal(2, check[2].Split("cast(`OperatedBy` as char charset binary) = ").Length - 1);
        Assert.Contains("`OwnerUserId` is null", check[2], StringComparison.Ordinal);
        Assert.Contains("`OwnerUserId` is not null", check[2], StringComparison.Ordinal);

        Assert.Equal(ExpectedShopIndexes, await RowsAsync(connection,
            "SELECT `INDEX_NAME`, GROUP_CONCAT(`COLUMN_NAME` ORDER BY `SEQ_IN_INDEX`), MAX(`NON_UNIQUE`) FROM information_schema.STATISTICS " +
            "WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = 'pooja_shops' GROUP BY `INDEX_NAME` ORDER BY `INDEX_NAME`"));

        Assert.Equal(ExpectedShopForeignKeys.Concat(laterForeignKeys).OrderBy(key => key[0], StringComparer.Ordinal), await RowsAsync(connection,
            "SELECT rc.`TABLE_NAME`, k.`COLUMN_NAME`, rc.`REFERENCED_TABLE_NAME`, k.`REFERENCED_COLUMN_NAME`, rc.`DELETE_RULE` " +
            "FROM information_schema.REFERENTIAL_CONSTRAINTS rc JOIN information_schema.KEY_COLUMN_USAGE k " +
            "ON k.`CONSTRAINT_SCHEMA` = rc.`CONSTRAINT_SCHEMA` AND k.`CONSTRAINT_NAME` = rc.`CONSTRAINT_NAME` AND k.`TABLE_NAME` = rc.`TABLE_NAME` " +
            "WHERE rc.`CONSTRAINT_SCHEMA` = DATABASE() AND (rc.`TABLE_NAME` = 'pooja_shops' OR rc.`REFERENCED_TABLE_NAME` = 'pooja_shops') " +
            "ORDER BY rc.`TABLE_NAME`, k.`COLUMN_NAME`"));
    }

    /// <summary>Every foreign key of the database, with the number of rows whose parent is missing. Only keys with orphans are returned.</summary>
    public static async Task<List<string>> OrphansAsync(MySqlConnection connection)
    {
        var keys = await RowsAsync(connection,
            "SELECT `CONSTRAINT_NAME`, `TABLE_NAME`, `COLUMN_NAME`, `REFERENCED_TABLE_NAME`, `REFERENCED_COLUMN_NAME` FROM information_schema.KEY_COLUMN_USAGE " +
            "WHERE `TABLE_SCHEMA` = DATABASE() AND `REFERENCED_TABLE_NAME` IS NOT NULL ORDER BY `TABLE_NAME`, `CONSTRAINT_NAME`, `ORDINAL_POSITION`");
        Assert.NotEmpty(keys);
        var orphans = new List<string>();
        foreach (var key in keys.GroupBy(k => (Name: k[0], Table: k[1], Parent: k[3])))
        {
            var columns = key.ToList();
            var notNull = string.Join(" AND ", columns.Select(k => $"c.`{k[2]}` IS NOT NULL"));
            var match = string.Join(" AND ", columns.Select(k => $"p.`{k[4]}` = c.`{k[2]}`"));
            var count = await ScalarAsync(connection,
                $"SELECT COUNT(*) FROM `{key.Key.Table}` c WHERE {notNull} AND NOT EXISTS (SELECT 1 FROM `{key.Key.Parent}` p WHERE {match})");
            if (count != "0") orphans.Add($"{key.Key.Name}: {count} orphan row(s) in {key.Key.Table}");
        }
        return orphans;
    }

    public static async Task<List<string[]>> RowsAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string[]>();
        while (await reader.ReadAsync())
        {
            var row = new string[reader.FieldCount];
            for (var i = 0; i < row.Length; i++) row[i] = Format(reader.GetValue(i));
            rows.Add(row);
        }
        return rows;
    }

    public static async Task<string> ScalarAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        return Format(await command.ExecuteScalarAsync() ?? DBNull.Value);
    }

    public static async Task ExecuteAsync(MySqlConnection connection, MySqlTransaction transaction, string sql)
    {
        await using var command = new MySqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync();
    }

    public static MySqlException MySqlErrorOf(Exception exception)
    {
        var current = exception;
        while (current is not MySqlException && current.InnerException is not null) current = current.InnerException;
        return Assert.IsType<MySqlException>(current);
    }

    /// <summary>A value as text, the same way whatever its type: NULL as <see cref="Null"/>, times to the microsecond.</summary>
    public static string Format(object value) => value switch
    {
        DBNull => Null,
        byte[] bytes => Convert.ToHexString(bytes),
        DateTime time => time.ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture),
        DateTimeOffset time => time.ToString("O", CultureInfo.InvariantCulture),
        bool flag => flag ? "1" : "0",
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty
    };
}

/// <summary>One table: its definition (SHOW CREATE TABLE), row count, and a digest of every row's values.</summary>
internal sealed record TableState(string Definition, int Rows, string Digest);

/// <summary>Every base table of a database, and its triggers, captured so that two moments can be compared exactly.</summary>
internal sealed record DatabaseState(SortedDictionary<string, TableState> Tables, List<string> Triggers)
{
    private const char ColumnSeparator = '\u001F';

    public static async Task<DatabaseState> CaptureAsync(MySqlConnection connection)
    {
        var tables = new SortedDictionary<string, TableState>(StringComparer.Ordinal);
        var names = await ShopMigrationKit.RowsAsync(connection,
            "SELECT `TABLE_NAME` FROM information_schema.TABLES WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_TYPE` = 'BASE TABLE' ORDER BY `TABLE_NAME`");
        foreach (var name in names.Select(row => row[0]))
        {
            var definition = (await ShopMigrationKit.RowsAsync(connection, $"SHOW CREATE TABLE `{name}`"))[0][1];
            var (rows, digest) = await DigestAsync(connection, name);
            tables[name] = new TableState(definition, rows, digest);
        }
        var triggers = (await ShopMigrationKit.RowsAsync(connection,
                "SELECT `TRIGGER_NAME`, `EVENT_MANIPULATION`, `EVENT_OBJECT_TABLE`, `ACTION_TIMING`, `ACTION_STATEMENT` FROM information_schema.TRIGGERS " +
                "WHERE `TRIGGER_SCHEMA` = DATABASE() ORDER BY `TRIGGER_NAME`"))
            .Select(row => string.Join(ColumnSeparator, row)).ToList();
        return new DatabaseState(tables, triggers);
    }

    /// <summary>Asserts that every table (except <paramref name="except"/>) has the same definition and rows, and the triggers are the same.</summary>
    public static void AssertSame(DatabaseState expected, DatabaseState actual, string moment, string[]? except = null)
    {
        Assert.Equal(expected.Tables.Keys, actual.Tables.Keys);
        Assert.Equal(expected.Triggers, actual.Triggers);
        foreach (var (name, table) in expected.Tables)
        {
            if (except?.Contains(name) == true) continue;
            var other = actual.Tables[name];
            Assert.True(table.Definition == other.Definition, $"{moment}: the definition of {name} changed.\nbefore: {table.Definition}\nafter:  {other.Definition}");
            Assert.True(table.Rows == other.Rows && table.Digest == other.Digest, $"{moment}: the rows of {name} changed ({table.Rows} -> {other.Rows} rows).");
        }
    }

    /// <summary>SHA-256 of the sorted rows; each row is its column names and values, so the physical order does not matter.</summary>
    private static async Task<(int Rows, string Digest)> DigestAsync(MySqlConnection connection, string table)
    {
        await using var command = new MySqlCommand($"SELECT * FROM `{table}`", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        var header = new StringBuilder();
        for (var i = 0; i < reader.FieldCount; i++) header.Append(reader.GetName(i)).Append(ColumnSeparator);
        while (await reader.ReadAsync())
        {
            var row = new StringBuilder();
            for (var i = 0; i < reader.FieldCount; i++) row.Append(ShopMigrationKit.Format(reader.GetValue(i))).Append(ColumnSeparator);
            rows.Add(row.ToString());
        }
        rows.Sort(StringComparer.Ordinal);
        var text = $"{header}\n{string.Join('\n', rows)}";
        return (rows.Count, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
    }
}

/// <summary>The ids of the rows <see cref="PreMigrationData.SeedAsync"/> created.</summary>
internal sealed record PreMigrationSeed(
    Guid SeedShopId, Guid PartnerShopId, Guid InactiveShopId, Guid PartnerOwnerId,
    Guid PartnerProductId, Guid PartnerCartId, Guid PartnerOrderId, List<Guid> ShopIds);

/// <summary>Data as it looked before the shop migration: every shop has an owner, and shops have no operating model yet.</summary>
internal static class PreMigrationData
{
    public static async Task<PreMigrationSeed> SeedAsync(MigrationDatabase database, bool withSeedShop)
    {
        var now = EntityVersion.Truncate(DateTimeOffset.UtcNow.AddDays(-2));
        var seedShop = Guid.Parse(ShopMigrationKit.SeedShopId);
        var formerOwner = Guid.Parse(ShopMigrationKit.SeedShopFormerOwnerId);
        var (ownerA, ownerB, customer1, customer2) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (shopA, shopB) = (Guid.NewGuid(), Guid.NewGuid());

        await using (var db = database.CreateContext())
        {
            foreach (var role in new[] { Role.Customer, Role.PoojaShop, Role.Admin })
                db.IdentityRoles.Add(new IdentityRoleRecord { Id = role.Id, Code = role.Code, Description = role.Description });
            // Like the development data: the seed shop's owner is a plain account without roles.
            if (withSeedShop) AddUser(db, formerOwner, "+910000000000", active: true, now);
            AddUser(db, ownerA, "+919811100001", active: true, now, Role.PoojaShop);
            AddUser(db, ownerB, "+919811100002", active: false, now, Role.PoojaShop);
            AddUser(db, customer1, "+919811100003", active: true, now, Role.Customer);
            AddUser(db, customer2, "+919811100004", active: true, now, Role.Customer);
            await db.SaveChangesAsync();
        }

        // pooja_shops before the migration: no OperatedBy or profile columns, and OwnerUserId NOT NULL.
        await using (var connection = await database.OpenAsync())
        {
            var shops = new List<(Guid Id, Guid Owner, string Name, bool Active)> { (shopA, ownerA, "Ganesh Pooja Mart", true), (shopB, ownerB, "Closed Mart", false) };
            if (withSeedShop) shops.Insert(0, (seedShop, formerOwner, "Dharma Samagri Store", true));
            foreach (var (id, owner, name, active) in shops)
            {
                await using var command = new MySqlCommand(
                    "INSERT INTO `pooja_shops` (`Id`, `OwnerUserId`, `Name`, `IsActive`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES (@id, @owner, @name, @active, @at, @at)", connection);
                command.Parameters.AddWithValue("@id", id.ToString());
                command.Parameters.AddWithValue("@owner", owner.ToString());
                command.Parameters.AddWithValue("@name", name);
                command.Parameters.AddWithValue("@active", active);
                command.Parameters.AddWithValue("@at", now.UtcDateTime);
                await command.ExecuteNonQueryAsync();
            }
        }

        var cartShop = withSeedShop ? seedShop : shopA;
        var shopIds = withSeedShop ? new List<Guid> { seedShop, shopA, shopB } : [shopA, shopB];
        var products = new Dictionary<Guid, List<ProductRecord>>();
        Guid partnerCart, partnerOrder;
        await using (var db = database.CreateContext())
        {
            var category = new ProductCategoryRecord { Id = Guid.NewGuid(), Name = "Diyas", SortOrder = 1, IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now };
            db.ProductCategories.Add(category);
            await db.SaveChangesAsync();

            for (var s = 0; s < shopIds.Count; s++)
            {
                products[shopIds[s]] = Enumerable.Range(0, 2).Select(n => new ProductRecord
                {
                    Id = Guid.NewGuid(), PoojaShopId = shopIds[s], CategoryId = category.Id, Name = $"Diya {s}-{n}", Sku = $"DIYA-{s}-{n}",
                    Price = 100 + n, Currency = "INR", IsActive = true, IsAvailable = n == 0,
                    ApprovalStatus = n == 0 ? ProductApprovalStatus.Approved : ProductApprovalStatus.PendingReview, CreatedAtUtc = now, UpdatedAtUtc = now
                }).ToList();
                db.Products.AddRange(products[shopIds[s]]);
            }
            db.CustomerAddresses.Add(new CustomerAddressRecord
            {
                Id = Guid.NewGuid(), CustomerId = customer1, DefaultForCustomerId = customer1, Label = "Home", ContactName = "Customer One",
                ContactPhone = "+919811100003", AddressLine1 = "1 Temple Road", City = "Pune", State = "MH", PostalCode = "411001",
                Country = "IN", IsDefault = true, CreatedAtUtc = now, UpdatedAtUtc = now
            });
            await db.SaveChangesAsync();

            var carts = new[] { (Customer: customer1, Shop: cartShop), (Customer: customer2, Shop: shopA) }
                .Select(c => new CartRecord { Id = Guid.NewGuid(), CustomerId = c.Customer, ShopId = c.Shop, Currency = "INR", Status = CartStatus.Active, CreatedAtUtc = now, UpdatedAtUtc = now })
                .ToList();
            partnerCart = carts[1].Id;
            var orders = new[] { (Customer: customer1, Shop: cartShop, Number: "DH-S6-0001"), (Customer: customer2, Shop: shopA, Number: "DH-S6-0002") }
                .Select(o => new OrderRecord
                {
                    Id = Guid.NewGuid(), OrderNumber = o.Number, CustomerId = o.Customer, ShopId = o.Shop, Status = OrderStatus.Pending, Currency = "INR",
                    Subtotal = 100, TaxAmount = 0, DiscountAmount = 0, DeliveryFee = 0, TotalAmount = 100, CreatedAtUtc = now, UpdatedAtUtc = now
                })
                .ToList();
            partnerOrder = orders[1].Id;
            db.Carts.AddRange(carts);
            await db.SaveChangesAsync();
            // Orders are written with the columns they had before the shop migration: the model has gained columns since
            // (orders.Version, doc 28 §20.2) that the earlier schema does not have.
            foreach (var order in orders)
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO `orders` (`Id`, `OrderNumber`, `CustomerId`, `ShopId`, `Status`, `Currency`, `Subtotal`, `TaxAmount`, `DiscountAmount`, `DeliveryFee`, `TotalAmount`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ({order.Id}, {order.OrderNumber}, {order.CustomerId}, {order.ShopId}, {(int)order.Status}, {order.Currency}, {order.Subtotal}, {order.TaxAmount}, {order.DiscountAmount}, {order.DeliveryFee}, {order.TotalAmount}, {order.CreatedAtUtc}, {order.UpdatedAtUtc})");

            foreach (var cart in carts)
                db.CartItems.Add(new CartItemRecord
                {
                    Id = Guid.NewGuid(), CartId = cart.Id, ProductId = products[cart.ShopId!.Value][0].Id, Quantity = 2, UnitPrice = 100,
                    Currency = "INR", CreatedAtUtc = now, UpdatedAtUtc = now
                });
            foreach (var order in orders)
            {
                var product = products[order.ShopId][0];
                db.OrderItems.Add(new OrderItemRecord
                {
                    Id = Guid.NewGuid(), OrderId = order.Id, ProductId = product.Id, ProductNameSnapshot = product.Name, SkuSnapshot = product.Sku,
                    Quantity = 1, UnitPrice = 100, TaxAmount = 0, DiscountAmount = 0, LineTotal = 100, Currency = "INR"
                });
                db.OrderAddresses.Add(new OrderAddressRecord
                {
                    Id = Guid.NewGuid(), OrderId = order.Id, ContactName = "Customer", ContactPhone = "+919811100009", AddressLine1 = "1 Temple Road",
                    City = "Pune", State = "MH", PostalCode = "411001", Country = "IN"
                });
                db.OrderStatusHistory.Add(new OrderStatusHistoryRecord
                {
                    Id = Guid.NewGuid(), OrderId = order.Id, FromStatus = null, ToStatus = OrderStatus.Pending, Actor = "customer", CreatedAtUtc = now
                });
            }
            await db.SaveChangesAsync();
        }

        return new PreMigrationSeed(seedShop, shopA, shopB, ownerA, products[shopA][0].Id, partnerCart, partnerOrder, shopIds);
    }

    private static void AddUser(DharmaDbContext db, Guid id, string phone, bool active, DateTimeOffset now, params Role[] roles)
    {
        db.IdentityUsers.Add(new IdentityUserRecord
        {
            Id = id, PhoneNormalized = phone, PhoneLookupHash = phone, DisplayName = "Migration test", IsActive = active, CreatedAt = now, UpdatedAt = now
        });
        foreach (var role in roles)
            db.IdentityUserRoles.Add(new IdentityUserRoleRecord { UserId = id, RoleId = role.Id, AssignedAt = now });
    }
}
