using Dharma.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>The migration <c>AddPanditProviders</c> on the isolated MySQL test server: what it adds, what it leaves alone and what the database refuses by itself.</summary>
public sealed class PanditProviderSchemaMySqlTests(ITestOutputHelper output)
{
    private const string PreviousMigration = "20261230103638_AddFoodOrderProgress";
    private const string PanditMigration = "20261230182851_AddPanditProviders";
    private const string CreationMigration = "20261231064707_AddPanditCreationRequests";
    private const string Now = "'2026-12-30 10:00:00'";
    private static readonly string[] NewTables = ["pandit_verification_checks", "pandit_verifications", "service_providers"];
    private static readonly Guid Admin = Guid.NewGuid();

    private static string User(Guid id, string phone) => $"INSERT INTO `users` (`Id`, `PhoneNormalized`, `PhoneLookupHash`, `IsActive`, `CreatedAt`, `UpdatedAt`) VALUES ('{id}', '{phone}', '{id:N}', 1, {Now}, {Now})";
    private static string Organization(Guid id) => $"INSERT INTO `partner_organizations` (`Id`, `LegalName`, `DisplayName`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ('{id}', 'Asha Joshi', 'Asha Joshi', {Now}, {Now})";
    private static string Provider(Guid organization) => $"INSERT INTO `service_providers` (`OrganizationId`, `Kind`, `Status`, `CreatedByUserId`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ('{organization}', 'Individual', 'Inactive', '{Admin}', {Now}, {Now})";
    private const string PanditColumns = "`Id`, `DisplayName`, `ExperienceYears`, `City`, `State`, `Languages`, `Rating`, `ReviewCount`, `IsAvailable`, `IsActive`, `CreatedAtUtc`, `UpdatedAtUtc`";
    internal static string OldPandit(Guid id) => $"INSERT INTO `pandits` ({PanditColumns}) VALUES ('{id}', 'Old catalogue', 10, 'Pune', 'Maharashtra', 'Marathi|Hindi', 4.5, 12, 1, 1, {Now}, {Now})";
    private static string Pandit(Guid id, Guid organization) =>
        $"INSERT INTO `pandits` ({PanditColumns}, `OrganizationId`, `VerificationStatus`, `VerificationNumber`) VALUES ('{id}', 'Asha Joshi', 10, 'Pune', 'Maharashtra', 'Marathi', 0, 0, 0, 0, {Now}, {Now}, '{organization}', 'Pending', 1)";
    private static string Step(Guid id, Guid pandit, int number, string? from, string to, string? reason = null, string? note = null) =>
        $"INSERT INTO `pandit_verifications` (`Id`, `PanditId`, `Number`, `FromStatus`, `ToStatus`, `ReasonCode`, `Note`, `DecidedByUserId`, `CreatedAtUtc`) VALUES ('{id}', '{pandit}', {number}, {Text(from)}, {Text(to)}, {Text(reason)}, {Text(note)}, '{Admin}', {Now})";
    private static string Check(Guid step, string code) => $"INSERT INTO `pandit_verification_checks` (`VerificationId`, `CheckCode`, `Passed`) VALUES ('{step}', '{code}', 1)";
    private static string Text(string? value) => value is null ? "NULL" : $"'{value}'";

    private static async Task ExecuteAsync(MySqlConnection connection, params string[] statements)
    {
        foreach (var sql in statements)
        {
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task UpDownUp_OnExistingData_AddsThreeTablesAndSixColumns_AndChangesNoOtherTableAndNoOldPandit()
    {
        await using var database = MigrationDatabase.CreateNew("panditmig");
        await ReservationWorld.CreateAsync(database, PreviousMigration);
        await using var connection = await database.OpenAsync();
        await new SqlProof("Pandit", output).DatabaseAsync(connection);
        var (old, service) = (Guid.NewGuid(), Guid.NewGuid());
        await ExecuteAsync(connection, OldPandit(old),
            $"INSERT INTO `pandit_services` (`Id`, `PanditId`, `Name`, `DurationMinutes`, `Price`, `Currency`, `IsActive`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ('{service}', '{old}', 'Satyanarayan', 120, 2100, 'INR', 1, {Now}, {Now})",
            $"INSERT INTO `booking_slots` (`Id`, `PanditId`, `ServiceId`, `StartAtUtc`, `EndAtUtc`, `Status`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES (UUID(), '{old}', '{service}', '2027-01-10 04:00:00', '2027-01-10 06:00:00', 1, {Now}, {Now})");
        var before = await DatabaseState.CaptureAsync(connection);
        var oldRow = await ShopMigrationKit.RowsAsync(connection, $"SELECT {PanditColumns}, `ImageUrl`, `ShortDescription` FROM `pandits`");

        await database.MigrateToAsync(PanditMigration);
        var up = await DatabaseState.CaptureAsync(connection);
        Assert.Equal(NewTables, up.Tables.Keys.Except(before.Tables.Keys));
        Assert.All(NewTables, table => Assert.Equal(0, up.Tables[table].Rows));
        // Food, shop, orders, identity, services and slots: the same definition and the same rows.
        var others = new SortedDictionary<string, TableState>(up.Tables.Where(table => !NewTables.Contains(table.Key)).ToDictionary(), StringComparer.Ordinal);
        DatabaseState.AssertSame(before, up with { Tables = others }, "after Up", ["pandits", "__EFMigrationsHistory"]);
        Assert.Equal(oldRow, await ShopMigrationKit.RowsAsync(connection, $"SELECT {PanditColumns}, `ImageUrl`, `ShortDescription` FROM `pandits`"));
        Assert.Equal("1", await ShopMigrationKit.ScalarAsync(connection,
            "SELECT COUNT(*) FROM `pandits` WHERE `OrganizationId` IS NULL AND `VerificationStatus` IS NULL AND `VerificationNumber` = 0 AND `VerifiedAtUtc` IS NULL AND `VerifiedByUserId` IS NULL AND `Version` = 1"));
        Assert.Empty(await ShopMigrationKit.OrphansAsync(connection));

        await database.MigrateToAsync(PreviousMigration);
        ReservationMigrationMySqlTests.AssertSameState(before, await DatabaseState.CaptureAsync(connection), "after Down");
        await database.MigrateToAsync(PanditMigration);
        ReservationMigrationMySqlTests.AssertSameState(up, await DatabaseState.CaptureAsync(connection), "after Up again");
    }

    [Fact]
    public async Task TheCreationKeys_UpDownUp_AddOneTableAndNothingElse()
    {
        await using var database = MigrationDatabase.CreateNew("panditmig");
        await ReservationWorld.CreateAsync(database, PreviousMigration);
        await database.MigrateToAsync(PanditMigration);
        await using var connection = await database.OpenAsync();
        var (organization, pandit) = (Guid.NewGuid(), Guid.NewGuid());
        await ExecuteAsync(connection, User(Admin, "+917222200001"), Organization(organization), Provider(organization), Pandit(pandit, organization), OldPandit(Guid.NewGuid()));
        var before = await DatabaseState.CaptureAsync(connection);

        await database.MigrateToAsync(CreationMigration);
        var up = await DatabaseState.CaptureAsync(connection);
        Assert.Equal(["pandit_creation_requests"], up.Tables.Keys.Except(before.Tables.Keys));
        var others = new SortedDictionary<string, TableState>(up.Tables.Where(table => table.Key != "pandit_creation_requests").ToDictionary(), StringComparer.Ordinal);
        DatabaseState.AssertSame(before, up with { Tables = others }, "after Up", ["__EFMigrationsHistory"]);
        // That the model agrees with the latest migration is checked where that one is tested (PoojaCatalogueSchemaMySqlTests).
        await using (var db = database.CreateContext())
            Assert.Equal([PanditMigration, CreationMigration], Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.GetMigrations(db.Database).SkipWhile(migration => migration != PanditMigration).Take(2));

        await database.MigrateToAsync(PanditMigration);
        ReservationMigrationMySqlTests.AssertSameState(before, await DatabaseState.CaptureAsync(connection), "after Down");
        await database.MigrateToAsync(CreationMigration);
        ReservationMigrationMySqlTests.AssertSameState(up, await DatabaseState.CaptureAsync(connection), "after Up again");

        // One key, one Pandit, and nobody deletes what a key points to.
        static string Key(string key, Guid pandit, Guid user) => $"INSERT INTO `pandit_creation_requests` (`RequestKey`, `RequestFingerprint`, `PanditId`, `CreatedByUserId`, `CreatedAtUtc`) VALUES ('{key}', 'f', '{pandit}', '{user}', {Now})";
        var proof = new SqlProof("Pandit keys", output);
        await proof.AcceptedAsync(connection, Key("client:a", pandit, Admin));
        await proof.RefusedAsync(connection, Key("client:a", pandit, Admin), MySqlErrors.Duplicate);
        await proof.RefusedAsync(connection, Key("client:b", pandit, Admin), MySqlErrors.Duplicate);
        foreach (var sql in new[] { Key("client:c", Guid.NewGuid(), Admin), Key("client:c", pandit, Guid.NewGuid()) }) await proof.RefusedAsync(connection, sql, MySqlErrors.NoReferencedRow);
        await proof.RefusedAsync(connection, $"DELETE FROM `pandits` WHERE `Id` = '{pandit}'", MySqlErrors.RowIsReferenced);

        // With a key in use the migration cannot be taken back.
        var used = await DatabaseState.CaptureAsync(connection);
        var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => database.MigrateToAsync(PanditMigration)));
        proof.Refused("Down with one key", error, MySqlErrors.Check, "Refused_pandit_creation_requests_exist");
        DatabaseState.AssertSame(used, await DatabaseState.CaptureAsync(connection), "after the refused Down");
    }

    [Fact]
    public async Task Down_IsRefusedAsSoonAsAProviderExists_AndChangesNothing()
    {
        await using var database = MigrationDatabase.CreateNew("panditmig");
        await database.MigrateToAsync(PanditMigration);
        await using var connection = await database.OpenAsync();
        var organization = Guid.NewGuid();
        await ExecuteAsync(connection, User(Admin, "+917222200001"), Organization(organization), Provider(organization));
        var before = await DatabaseState.CaptureAsync(connection);
        var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => database.MigrateToAsync(PreviousMigration)));
        new SqlProof("Pandit", output).Refused("Down with one provider", error, MySqlErrors.Check, "Refused_pandit_provider_data_exists");
        DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after the refused Down");
    }

    /// <summary>The invented catalogue of Development is still written after the migration, twice without repetition, and becomes no real Pandit.</summary>
    [Fact]
    public async Task TheSampleDataOfDevelopment_IsStillWritten_AsTheOldCatalogue()
    {
        await using var database = MigrationDatabase.CreateNew("panditmig");
        await database.MigrateToAsync(PanditMigration);
        await using var services = new ServiceCollection().AddScoped(_ => database.CreateContext()).BuildServiceProvider();
        for (var repeat = 0; repeat < 2; repeat++) await services.SeedDevelopmentPanditsAsync();
        await using var connection = await database.OpenAsync();
        Assert.Equal("8|8|1", await ShopMigrationKit.ScalarAsync(connection,
            "SELECT CONCAT_WS('|', COUNT(*), SUM(`OrganizationId` IS NULL AND `VerificationStatus` IS NULL AND `VerificationNumber` = 0 AND `Version` = 1), (SELECT COUNT(*) > 0 FROM `booking_slots`)) FROM `pandits`"));
    }

    [Fact]
    public async Task TheDatabaseItself_RefusesWhatContradictsTheRules_AndKeepsTheHistory()
    {
        await using var database = MigrationDatabase.CreateNew("panditmig");
        await database.MigrateToAsync(PanditMigration);
        await using var connection = await database.OpenAsync();
        var proof = new SqlProof("Pandit", output);
        var (a, b, c, pandit, old, first) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await ExecuteAsync(connection, User(Admin, "+917222200001"), Organization(a), Organization(b), Organization(c), Provider(a), Provider(b), Pandit(pandit, a), OldPandit(old), Step(first, pandit, 1, null, "Pending"));
        var covered = new HashSet<string>(StringComparer.Ordinal);

        // ---- uniqueness and references ----
        await proof.RefusedAsync(connection, Provider(a), MySqlErrors.Duplicate);
        await proof.RefusedAsync(connection, Provider(Guid.NewGuid()), MySqlErrors.NoReferencedRow, "FK_service_providers_partner_organizations_OrganizationId");
        await proof.RefusedAsync(connection, Provider(c).Replace(Admin.ToString(), Guid.NewGuid().ToString(), StringComparison.Ordinal), MySqlErrors.NoReferencedRow, "FK_service_providers_users_CreatedByUserId");
        await proof.RefusedAsync(connection, Pandit(Guid.NewGuid(), a), MySqlErrors.Duplicate, "IX_pandits_OrganizationId");
        await proof.RefusedAsync(connection, Pandit(Guid.NewGuid(), c), MySqlErrors.NoReferencedRow, "FK_pandits_service_providers_OrganizationId");
        await proof.RefusedAsync(connection, Step(Guid.NewGuid(), pandit, 1, null, "Pending"), MySqlErrors.Duplicate, "IX_pandit_verifications_PanditId_Number");
        await proof.RefusedAsync(connection, Step(Guid.NewGuid(), Guid.NewGuid(), 1, null, "Pending"), MySqlErrors.NoReferencedRow, "FK_pandit_verifications_pandits_PanditId");
        await proof.RefusedAsync(connection, Check(Guid.NewGuid(), "identity_seen"), MySqlErrors.NoReferencedRow);
        // The old catalogue may have any number of rows without a provider.
        await proof.AcceptedAsync(connection, OldPandit(Guid.NewGuid()));

        // ---- nothing that the history needs can be deleted ----
        await proof.AcceptedAsync(connection, Check(first, "identity_seen"));
        await proof.RefusedAsync(connection, $"DELETE FROM `pandit_verifications` WHERE `Id` = '{first}'", MySqlErrors.RowIsReferenced);
        await proof.RefusedAsync(connection, $"DELETE FROM `pandits` WHERE `Id` = '{pandit}'", MySqlErrors.RowIsReferenced);
        await proof.RefusedAsync(connection, $"DELETE FROM `service_providers` WHERE `OrganizationId` = '{a}'", MySqlErrors.RowIsReferenced);
        await proof.RefusedAsync(connection, $"DELETE FROM `partner_organizations` WHERE `Id` = '{a}'", MySqlErrors.RowIsReferenced);
        await proof.RefusedAsync(connection, $"DELETE FROM `users` WHERE `Id` = '{Admin}'", MySqlErrors.RowIsReferenced);
        Assert.Empty(await ShopMigrationKit.RowsAsync(connection,
            "SELECT `CONSTRAINT_NAME` FROM information_schema.REFERENTIAL_CONSTRAINTS WHERE `CONSTRAINT_SCHEMA` = DATABASE() AND (`TABLE_NAME` LIKE 'pandit%' OR `TABLE_NAME` = 'service_providers') AND `DELETE_RULE` <> 'RESTRICT'"));

        // ---- checks ----
        var verified = $"`VerificationStatus` = 'Verified', `VerifiedAtUtc` = {Now}, `VerifiedByUserId` = '{Admin}'";
        await AcceptAsync("pandits", verified, "`VerificationStatus` = 'Revoked'", "`VerificationStatus` = 'Rejected', `VerificationNumber` = 2");
        await RefuseAsync("pandits", "CK_pandits_provider", "`VerificationStatus` = NULL", "`VerificationNumber` = 0", "`OrganizationId` = NULL", "`VerificationNumber` = -1");
        await RefuseAsync("pandits", "CK_pandits_verification_status", "`VerificationStatus` = 'verified'", "`VerificationStatus` = 'Certified'");
        await RefuseAsync("pandits", "CK_pandits_verified", "`VerificationStatus` = 'Verified'", $"`VerifiedAtUtc` = {Now}", $"`VerificationStatus` = 'Verified', `VerifiedAtUtc` = {Now}", $"`VerifiedByUserId` = '{Admin}'");
        await RefuseAsync("pandits", "CK_pandits_not_public", "`IsActive` = 1", $"{verified}, `IsActive` = 1");
        await RefuseAsync("pandits", "CK_pandits_version", "`Version` = 0");
        await proof.RefusedAsync(connection, $"UPDATE `pandits` SET `VerificationStatus` = 'Pending' WHERE `Id` = '{old}'", MySqlErrors.Check, "CK_pandits_provider");

        var ended = $"`DeactivatedAtUtc` = {Now}, `DeactivatedByUserId` = '{Admin}', `DeactivationReasonCode` = 'quality_concern'";
        await AcceptAsync("service_providers", "`Status` = 'Active'", ended, $"{ended}, `DeactivationReasonCode` = 'other', `DeactivationNote` = 'x'");
        await RefuseAsync("service_providers", "CK_service_providers_kind", "`Kind` = 'Organisation'", "`Kind` = 'individual'");
        await RefuseAsync("service_providers", "CK_service_providers_status", "`Status` = 'Suspended'", "`Status` = 'active'");
        await RefuseAsync("service_providers", "CK_service_providers_active", $"`Status` = 'Active', {ended}");
        await RefuseAsync("service_providers", "CK_service_providers_deactivation", $"`DeactivatedAtUtc` = {Now}", $"{ended}, `DeactivatedByUserId` = NULL", "`DeactivationReasonCode` = 'quality_concern'");
        await RefuseAsync("service_providers", "CK_service_providers_deactivation_note", $"{ended}, `DeactivationReasonCode` = 'other'", $"{ended}, `DeactivationNote` = ' '", "`DeactivationNote` = 'x'");
        await RefuseAsync("service_providers", "CK_service_providers_version", "`Version` = 0");

        string[] statuses = ["Pending", "Verified", "Rejected", "Revoked"];
        (string, string)[] allowed = [("Pending", "Verified"), ("Pending", "Rejected"), ("Verified", "Revoked"), ("Rejected", "Pending"), ("Revoked", "Pending")];
        foreach (var from in statuses)
            foreach (var to in statuses)
            {
                var sql = Step(Guid.NewGuid(), pandit, 2, from, to, to is "Rejected" or "Revoked" ? "quality_concern" : null);
                if (!allowed.Contains((from, to))) await RefuseRowAsync(sql, "CK_pandit_verifications_step");
                else
                {
                    await proof.AcceptedAsync(connection, sql);
                    await proof.AcceptedAsync(connection, "DELETE FROM `pandit_verifications` WHERE `Number` = 2");
                }
            }
        await RefuseRowAsync(Step(Guid.NewGuid(), pandit, 0, null, "Pending"), "CK_pandit_verifications_number");
        await RefuseRowAsync(Step(Guid.NewGuid(), pandit, 2, null, "Pending"), "CK_pandit_verifications_number");
        await RefuseRowAsync(Step(Guid.NewGuid(), pandit, 2, "Pending", "Rejected"), "CK_pandit_verifications_reason");
        await RefuseRowAsync(Step(Guid.NewGuid(), pandit, 2, "Pending", "Verified", "other", "x"), "CK_pandit_verifications_reason");
        await RefuseRowAsync(Step(Guid.NewGuid(), pandit, 2, "Pending", "Rejected", "other"), "CK_pandit_verifications_note");
        await RefuseRowAsync(Step(Guid.NewGuid(), pandit, 2, "Pending", "Verified", null, "  "), "CK_pandit_verifications_note");
        await RefuseRowAsync(Check(first, "aadhaar_number"), "CK_pandit_verification_checks_code");

        var all = await ShopMigrationKit.RowsAsync(connection, "SELECT `CONSTRAINT_NAME` FROM information_schema.CHECK_CONSTRAINTS WHERE `CONSTRAINT_SCHEMA` = DATABASE() AND (`CONSTRAINT_NAME` LIKE 'CK_pandit%' OR `CONSTRAINT_NAME` LIKE 'CK_service_providers%')");
        Assert.Equal(all.Select(row => row[0]).Order(StringComparer.Ordinal), covered.Order(StringComparer.Ordinal));

        string Update(string table, string change) => $"UPDATE `{table}` SET {change} WHERE `OrganizationId` = '{a}'";
        async Task AcceptAsync(string table, params string[] changes)
        {
            foreach (var change in changes)
            {
                await ExecuteAsync(connection, "START TRANSACTION");
                await proof.AcceptedAsync(connection, Update(table, change));
                await ExecuteAsync(connection, "ROLLBACK");
            }
        }
        async Task RefuseAsync(string table, string constraint, params string[] changes)
        {
            foreach (var change in changes) await RefuseRowAsync(Update(table, change), constraint);
        }
        async Task RefuseRowAsync(string sql, string constraint)
        {
            covered.Add(constraint);
            await proof.RefusedAsync(connection, sql, MySqlErrors.Check, constraint);
        }
    }
}

/// <summary>What a runtime account can do with the tables of Pandit providers after scripts/db/runtime-user-grants.sql, and what it cannot.</summary>
[Collection(RuntimeGrantsTestGroup.Name)]
public sealed class PanditProviderGrantsMySqlTests(RuntimeGrantsFixture fixture, ITestOutputHelper output) : IClassFixture<RuntimeGrantsFixture>, IAsyncLifetime
{
    public async Task InitializeAsync() => fixture.Root = await fixture.OpenRootAsync();

    public async Task DisposeAsync() => await fixture.Root.DisposeAsync();

    [Fact]
    public async Task TheRuntimeAccount_WritesProviders_ButOnlyAddsToTheHistory()
    {
        await using var account = await fixture.CreateAccountAsync();
        await fixture.CallAsync(account);
        await using var app = await account.OpenAsync();
        var proof = new SqlProof("Pandit grants", output);
        var (organization, pandit, step, user) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), fixture.Seeded.PartnerOwnerId);
        const string now = "UTC_TIMESTAMP(6)";
        await proof.AcceptedAsync(app, "START TRANSACTION", 0);
        await proof.AcceptedAsync(app, $"INSERT INTO `partner_organizations` (`Id`, `LegalName`, `DisplayName`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ('{organization}', 'A', 'A', {now}, {now})");
        await proof.AcceptedAsync(app, $"INSERT INTO `service_providers` (`OrganizationId`, `Kind`, `Status`, `CreatedByUserId`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ('{organization}', 'Individual', 'Inactive', '{user}', {now}, {now})");
        await proof.AcceptedAsync(app, "INSERT INTO `pandits` (`Id`, `DisplayName`, `ExperienceYears`, `City`, `State`, `Languages`, `Rating`, `ReviewCount`, `IsAvailable`, `IsActive`, `CreatedAtUtc`, `UpdatedAtUtc`, `OrganizationId`, `VerificationStatus`, `VerificationNumber`) " +
            $"VALUES ('{pandit}', 'A', 1, 'Pune', 'MH', 'Marathi', 0, 0, 0, 0, {now}, {now}, '{organization}', 'Pending', 1)");
        await proof.AcceptedAsync(app, $"INSERT INTO `pandit_verifications` (`Id`, `PanditId`, `Number`, `ToStatus`, `DecidedByUserId`, `CreatedAtUtc`) VALUES ('{step}', '{pandit}', 1, 'Pending', '{user}', {now})");
        await proof.AcceptedAsync(app, $"INSERT INTO `pandit_verification_checks` (`VerificationId`, `CheckCode`, `Passed`) VALUES ('{step}', 'identity_seen', 1)");
        await proof.AcceptedAsync(app, $"INSERT INTO `pandit_creation_requests` (`RequestKey`, `RequestFingerprint`, `PanditId`, `CreatedByUserId`, `CreatedAtUtc`) VALUES ('client:k', 'f', '{pandit}', '{user}', {now})");
        foreach (var table in new[] { "service_providers", "pandits" }) Assert.Single(await ShopMigrationKit.RowsAsync(app, $"SELECT 1 FROM `{table}` WHERE `OrganizationId` = '{organization}' FOR UPDATE"));
        await proof.AcceptedAsync(app, $"UPDATE `service_providers` SET `Version` = 2 WHERE `OrganizationId` = '{organization}'");
        await proof.AcceptedAsync(app, $"UPDATE `pandits` SET `Version` = 2 WHERE `Id` = '{pandit}'");
        foreach (var sql in new[]
                 {
                     "UPDATE `pandit_verifications` SET `Note` = 'x'", "DELETE FROM `pandit_verifications`", "UPDATE `pandit_verification_checks` SET `Passed` = 0", "DELETE FROM `pandit_verification_checks`",
                     "UPDATE `pandit_creation_requests` SET `RequestFingerprint` = 'x'", "DELETE FROM `pandit_creation_requests`",
                     "TRUNCATE TABLE `pandit_verifications`", "ALTER TABLE `service_providers` ADD COLUMN `x` int", "DROP TABLE `pandit_verification_checks`"
                 })
            await proof.RefusedAsync(app, sql, MySqlErrors.NoPrivilege);
        await proof.AcceptedAsync(app, "ROLLBACK", 0);
    }
}
