using Dharma.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Xunit.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The migration <c>AddFoodPartnerFoundation</c> (doc 29 §11) on the isolated MySQL test server: seven new tables and nothing else. Every rule of
/// the database is shown with rows that it accepts and rows that it refuses, written with plain SQL so that the database alone decides.
/// </summary>
public sealed class FoodPartnerSchemaMySqlTests(ITestOutputHelper output)
{
    private const string PreviousMigration = "20261222053057_AddAdminPasswordCredentials";
    private const string FoodMigration = "20261226185543_AddFoodPartnerFoundation";
    private const string DownRefusal = "Refused_food_partner_data_exists";
    private static readonly string[] Tables = ["food_businesses", "food_outlet_closures", "food_outlet_hours", "food_outlet_staff", "food_outlets", "partner_memberships", "partner_organizations"];
    private static readonly string[] VerifiedColumns = ["FssaiNumber", "FssaiExpiresOn", "FssaiVerifiedAtUtc", "FssaiVerifiedByUserId"];
    private static readonly string[] SubmittedColumns = ["SubmittedFssaiNumber", "SubmittedFssaiExpiresOn", "FssaiSubmittedAtUtc", "FssaiSubmittedByUserId"];
    private const string New = "(`TABLE_NAME` LIKE 'food\\_%' OR `TABLE_NAME` LIKE 'partner\\_%')";

    [Fact]
    public async Task UpDownUp_OnExistingRetailData_AddsSevenTables_AndChangesNoOther()
    {
        await using var database = MigrationDatabase.CreateNew("foodmig");
        await ReservationWorld.CreateAsync(database, PreviousMigration);
        await using var connection = await database.OpenAsync();
        await new SqlProof("Food", output).DatabaseAsync(connection);
        var before = await DatabaseState.CaptureAsync(connection);

        await database.MigrateToAsync(FoodMigration);
        var up = await DatabaseState.CaptureAsync(connection);
        Assert.Equal(Tables, up.Tables.Keys.Except(before.Tables.Keys));
        AssertRetailUnchanged(before, up, "after Up");
        Assert.All(Tables, table => Assert.Equal(0, up.Tables[table].Rows));
        Assert.Empty(await ShopMigrationKit.OrphansAsync(connection));
        await using (var db = database.CreateContext())
        {
            var all = db.Database.GetMigrations().ToList();
            Assert.Equal(PreviousMigration, all[all.IndexOf(FoodMigration) - 1]);
            Assert.Equal(FoodMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
            Assert.False(db.Database.HasPendingModelChanges());
        }

        await database.MigrateToAsync(PreviousMigration);
        ReservationMigrationMySqlTests.AssertSameState(before, await DatabaseState.CaptureAsync(connection), "after Down");
        await database.MigrateToAsync(FoodMigration);
        ReservationMigrationMySqlTests.AssertSameState(up, await DatabaseState.CaptureAsync(connection), "after Up again");
    }

    [Fact]
    public async Task Down_IsRefusedAsSoonAsAnOrganisationExists_AndChangesNothing()
    {
        var proof = new SqlProof("Food", output);
        await using var database = MigrationDatabase.CreateNew("foodmig");
        await database.MigrateToAsync(FoodMigration);
        await using var connection = await database.OpenAsync();
        // The organisation alone is enough. With every table filled, nothing is deleted either.
        await RowsOf.ExecuteAsync(connection, RowsOf.Organization(RowsOf.A));
        await RefusedAsync("one organisation");
        await RowsOf.SeedAsync(connection, withoutA: true);
        await RefusedAsync("all seven tables");

        async Task RefusedAsync(string what)
        {
            var before = await DatabaseState.CaptureAsync(connection);
            var error = ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => database.MigrateToAsync(PreviousMigration)));
            proof.Refused($"Down with {what}", error, MySqlErrors.Check, DownRefusal);
            DatabaseState.AssertSame(before, await DatabaseState.CaptureAsync(connection), "after the refused Down");
        }
    }

    /// <summary>The names and columns, spelled out: a later change must be made here deliberately.</summary>
    [Fact]
    public async Task TheSchema_HasExactlyTheAgreedKeysAndIndexes()
    {
        await using var database = MigrationDatabase.CreateNew("foodmig");
        await database.MigrateToAsync(FoodMigration);
        await using var connection = await database.OpenAsync();

        var indexes = await ShopMigrationKit.RowsAsync(connection,
            "SELECT CONCAT(`TABLE_NAME`, IF(MAX(`NON_UNIQUE`) = 0, ' unique ', ' '), GROUP_CONCAT(`COLUMN_NAME` ORDER BY `SEQ_IN_INDEX`)) FROM information_schema.STATISTICS " +
            $"WHERE `TABLE_SCHEMA` = DATABASE() AND {New} GROUP BY `TABLE_NAME`, `INDEX_NAME` ORDER BY 1");
        string[] expectedIndexes =
        [
            "food_businesses ArchivedByUserId", "food_businesses PreviousOrganizationId", "food_businesses RejectedByUserId", "food_businesses Status,CreatedAtUtc",
            "food_businesses unique OrganizationId",
            "food_outlet_closures OutletId,EndsAtUtc", "food_outlet_closures unique Id",
            "food_outlet_hours unique Id", "food_outlet_hours unique OutletId,DayOfWeek,OpensAt",
            "food_outlet_staff MembershipId,OrganizationId", "food_outlet_staff OutletId,OrganizationId", "food_outlet_staff unique MembershipId,OutletId",
            "food_outlets ArchivedByUserId", "food_outlets FssaiSubmittedAtUtc", "food_outlets FssaiSubmittedByUserId", "food_outlets FssaiVerifiedByUserId",
            "food_outlets OrganizationId,Status,Name", "food_outlets Status,FssaiExpiresOn", "food_outlets Status,PostalCode", "food_outlets unique Id", "food_outlets unique Id,OrganizationId",
            "partner_memberships OrganizationId,Role,Status", "partner_memberships UserId,Status", "partner_memberships unique Id", "partner_memberships unique Id,OrganizationId",
            "partner_memberships unique OrganizationId,UserId",
            "partner_organizations DisplayName", "partner_organizations unique Id"
        ];
        Assert.Equal(expectedIndexes.Order(StringComparer.Ordinal), indexes.Select(row => row[0]).Order(StringComparer.Ordinal));

        var keys = await ShopMigrationKit.RowsAsync(connection,
            "SELECT CONCAT(k.`TABLE_NAME`, '(', GROUP_CONCAT(k.`COLUMN_NAME` ORDER BY k.`ORDINAL_POSITION`), ') ', k.`REFERENCED_TABLE_NAME`, '(', GROUP_CONCAT(k.`REFERENCED_COLUMN_NAME` ORDER BY k.`ORDINAL_POSITION`), ') ', MAX(r.`DELETE_RULE`)) " +
            "FROM information_schema.KEY_COLUMN_USAGE k JOIN information_schema.REFERENTIAL_CONSTRAINTS r ON r.`CONSTRAINT_SCHEMA` = k.`CONSTRAINT_SCHEMA` AND r.`CONSTRAINT_NAME` = k.`CONSTRAINT_NAME` AND r.`TABLE_NAME` = k.`TABLE_NAME` " +
            "WHERE k.`TABLE_SCHEMA` = DATABASE() AND (k.`TABLE_NAME` LIKE 'food\\_%' OR k.`TABLE_NAME` LIKE 'partner\\_%') GROUP BY k.`TABLE_NAME`, k.`CONSTRAINT_NAME`, k.`REFERENCED_TABLE_NAME`");
        string[] expectedKeys =
        [
            "food_businesses(OrganizationId) partner_organizations(Id) RESTRICT", "food_businesses(PreviousOrganizationId) food_businesses(OrganizationId) RESTRICT",
            "food_businesses(RejectedByUserId) users(Id) RESTRICT", "food_businesses(ArchivedByUserId) users(Id) RESTRICT",
            "partner_memberships(OrganizationId) partner_organizations(Id) RESTRICT", "partner_memberships(UserId) users(Id) RESTRICT",
            "food_outlets(OrganizationId) food_businesses(OrganizationId) RESTRICT", "food_outlets(ArchivedByUserId) users(Id) RESTRICT",
            "food_outlets(FssaiSubmittedByUserId) users(Id) RESTRICT", "food_outlets(FssaiVerifiedByUserId) users(Id) RESTRICT",
            "food_outlet_closures(OutletId) food_outlets(Id) RESTRICT", "food_outlet_hours(OutletId) food_outlets(Id) RESTRICT",
            "food_outlet_staff(OutletId,OrganizationId) food_outlets(Id,OrganizationId) RESTRICT",
            "food_outlet_staff(MembershipId,OrganizationId) partner_memberships(Id,OrganizationId) RESTRICT"
        ];
        Assert.Equal(expectedKeys.Order(StringComparer.Ordinal), keys.Select(row => row[0]).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task EveryCheck_AcceptsWhatIsMeant_AndRefusesTheRest()
    {
        await using var database = MigrationDatabase.CreateNew("foodmig");
        await database.MigrateToAsync(FoodMigration);
        await using var connection = await database.OpenAsync();
        await RowsOf.SeedAsync(connection);
        var proof = new SqlProof("Food", output);
        var covered = new HashSet<string>(StringComparer.Ordinal);

        const string at = "'2026-12-01 10:00:00'";
        var by = $"'{RowsOf.Admin}'";
        var rejected = $"`Status` = 'Rejected', `RejectedAtUtc` = {at}, `RejectedByUserId` = {by}, `RejectionReasonCode` = 'not_vegetarian'";
        var archived = $"`ArchivedAtUtc` = {at}, `ArchivedByUserId` = {by}, `ArchiveReasonCode` = 'business_closed'";
        var licence = $"`FssaiNumber` = '10012345678901', `FssaiExpiresOn` = '2027-12-31', `FssaiVerifiedAtUtc` = {at}, `FssaiVerifiedByUserId` = {by}";
        var submitted = $"`SubmittedFssaiNumber` = '10012345678902', `SubmittedFssaiExpiresOn` = '2028-12-31', `FssaiSubmittedAtUtc` = {at}, `FssaiSubmittedByUserId` = {by}";
        var refused = $"`FssaiRefusedAtUtc` = {at}, `FssaiRefusalReasonCode` = 'not_found'";

        await RefuseAsync("partner_organizations", "CK_partner_organizations_version", "`Version` = 0");

        const string members = "partner_memberships";
        await AcceptAsync(members, "`Role` = 'Owner'", "`Role` = 'KitchenStaff'", $"`Status` = 'Revoked', `RevokedAtUtc` = {at}");
        await RefuseAsync(members, "CK_partner_memberships_role", "`Role` = 'Admin'", "`Role` = 'RESTAURANT'", "`Role` = 'owner'", "`Role` = ''", "`Role` = 'Owner '");
        await RefuseAsync(members, "CK_partner_memberships_status", "`Status` = 'Pending'", "`Status` = 'active'");
        await RefuseAsync(members, "CK_partner_memberships_revoked", "`Status` = 'Revoked'", $"`RevokedAtUtc` = {at}");
        await RefuseAsync(members, "CK_partner_memberships_version", "`Version` = 0");

        const string businesses = "food_businesses";
        await AcceptAsync(businesses, "`Status` = 'Approved'", "`Status` = 'Suspended'", rejected, $"{rejected}, `RejectionNote` = 'See mail'",
            $"{rejected}, `RejectionReasonCode` = 'other', `RejectionNote` = 'No kitchen'", archived, $"{archived}, `ArchiveReasonCode` = 'other', `ArchiveNote` = 'Moved'",
            $"{archived}, `Status` = 'Suspended'", $"{rejected}, {archived}", $"`PreviousOrganizationId` = '{RowsOf.B}'");
        await RefuseAsync(businesses, "CK_food_businesses_status", "`Status` = 'Archived'", "`Status` = 'approved'", "`Status` = ''");
        await RefuseAsync(businesses, "CK_food_businesses_previous", "`PreviousOrganizationId` = `OrganizationId`");
        await RefuseAsync(businesses, "CK_food_businesses_rejected", "`Status` = 'Rejected'", rejected.Replace("'Rejected'", "'Approved'", StringComparison.Ordinal));
        await RefuseAsync(businesses, "CK_food_businesses_rejection", $"{rejected}, `RejectedByUserId` = NULL", $"{rejected}, `RejectionReasonCode` = NULL", "`RejectionReasonCode` = 'not_eligible'", $"`RejectedByUserId` = {by}");
        await RefuseAsync(businesses, "CK_food_businesses_rejection_note", $"{rejected}, `RejectionReasonCode` = 'other'", $"{rejected}, `RejectionReasonCode` = 'other', `RejectionNote` = '  '", $"{rejected}, `RejectionNote` = ''", "`RejectionNote` = 'x'");
        await RefuseAsync(businesses, "CK_food_businesses_archive", $"{archived}, `ArchivedByUserId` = NULL", $"{archived}, `ArchiveReasonCode` = NULL", $"{archived}, `ArchivedAtUtc` = NULL");
        await RefuseAsync(businesses, "CK_food_businesses_archive_note", $"{archived}, `ArchiveReasonCode` = 'other'", $"{archived}, `ArchiveReasonCode` = 'other', `ArchiveNote` = ' '", "`ArchiveNote` = 'x'");
        await RefuseAsync(businesses, "CK_food_businesses_archive_status", $"{archived}, `Status` = 'Approved'");
        await RefuseAsync(businesses, "CK_food_businesses_version", "`Version` = 0");

        const string outlets = "food_outlets";
        var active = $"`Status` = 'Active', {licence}, `OffersTakeaway` = 1";
        await AcceptAsync(outlets, "`Kind` = 'CloudKitchen'", "`OffersDineIn` = 1", licence, submitted, refused, $"{licence}, {submitted}", $"{licence}, {refused}", active,
            $"`Status` = 'Deactivated', {licence}", $"`Status` = 'Deactivated', {licence}, {archived}", archived, $"{archived}, `ArchiveReasonCode` = 'other', `ArchiveNote` = 'Moved'",
            $"`PausedAtUtc` = {at}", $"`PausedAtUtc` = {at}, `PausedUntilUtc` = '2026-12-01 10:00:00.000001'", "`Kind` = 'CloudKitchen', `OffersDelivery` = 1");
        await RefuseAsync(outlets, "CK_food_outlets_kind", "`Kind` = 'Dhaba'", "`Kind` = 'restaurant'");
        await RefuseAsync(outlets, "CK_food_outlets_dine_in", "`Kind` = 'CloudKitchen', `OffersDineIn` = 1");
        await RefuseAsync(outlets, "CK_food_outlets_status", $"`Status` = 'Paused', {licence}", $"`Status` = 'active', {licence}");
        await RefuseAsync(outlets, "CK_food_outlets_services", $"`Status` = 'Active', {licence}");
        await RefuseAsync(outlets, "CK_food_outlets_licence_status", "`Status` = 'Active', `OffersTakeaway` = 1", "`Status` = 'Deactivated'");
        await RefuseAsync(outlets, "CK_food_outlets_licence", [.. VerifiedColumns.Select(column => $"{licence}, `{column}` = NULL")]);
        await RefuseAsync(outlets, "CK_food_outlets_licence_submitted", [.. SubmittedColumns.Select(column => $"{submitted}, `{column}` = NULL")]);
        await RefuseAsync(outlets, "CK_food_outlets_licence_numbers", $"{licence}, `FssaiNumber` = '1001234567890'", $"{licence}, `FssaiNumber` = '1001234567890A'", $"{submitted}, `SubmittedFssaiNumber` = ''",
            $"{submitted}, `SubmittedFssaiNumber` = '१००१२३४५६७८९०१'", $"{licence}, `FssaiNumber` = '1001234567890\n'");
        await RefuseAsync(outlets, "CK_food_outlets_licence_refused", $"{refused}, `FssaiRefusedAtUtc` = NULL", $"{refused}, `FssaiRefusalReasonCode` = NULL", $"{refused}, {submitted}");
        await RefuseAsync(outlets, "CK_food_outlets_archive", $"{archived}, `ArchivedByUserId` = NULL", $"{archived}, `ArchiveReasonCode` = NULL", $"{archived}, `ArchivedAtUtc` = NULL");
        await RefuseAsync(outlets, "CK_food_outlets_archive_note", $"{archived}, `ArchiveReasonCode` = 'other'", $"{archived}, `ArchiveNote` = ' '", "`ArchiveNote` = 'x'");
        await RefuseAsync(outlets, "CK_food_outlets_archive_status", $"{active}, {archived}");
        await RefuseAsync(outlets, "CK_food_outlets_pause", $"`PausedUntilUtc` = {at}", $"`PausedAtUtc` = {at}, `PausedUntilUtc` = {at}", $"`PausedAtUtc` = {at}, `PausedUntilUtc` = '2026-12-01 09:00:00'");
        await RefuseAsync(outlets, "CK_food_outlets_versions", "`Version` = 0", "`PauseVersion` = 0");

        const string hours = "food_outlet_hours";
        await AcceptAsync(hours, "`DayOfWeek` = 0", "`DayOfWeek` = 6", "`OpensAt` = '00:00', `ClosesAt` = '00:00'", "`OpensAt` = '22:00', `ClosesAt` = '02:00'", "`ClosesAt` = '00:00'", "`ClosesAt` = '23:59:59.999999'");
        await RefuseAsync(hours, "CK_food_outlet_hours_day", "`DayOfWeek` = 7", "`DayOfWeek` = -1");
        await RefuseAsync(hours, "CK_food_outlet_hours_times", "`ClosesAt` = `OpensAt`", "`ClosesAt` = '24:00:00'", "`OpensAt` = '-01:00:00'", "`OpensAt` = '30:00:00'");

        await AcceptAsync("food_outlet_closures", $"`CancelledAtUtc` = {at}");
        await RefuseAsync("food_outlet_closures", "CK_food_outlet_closures_period", "`EndsAtUtc` = `StartsAtUtc`", "`EndsAtUtc` = '2020-01-01'");

        var all = await ShopMigrationKit.RowsAsync(connection, "SELECT `CONSTRAINT_NAME` FROM information_schema.CHECK_CONSTRAINTS WHERE `CONSTRAINT_SCHEMA` = DATABASE() " +
            "AND (`CONSTRAINT_NAME` LIKE 'CK\\_food\\_%' OR `CONSTRAINT_NAME` LIKE 'CK\\_partner\\_%')");
        Assert.Equal(all.Select(row => row[0]).Order(StringComparer.Ordinal), covered.Order(StringComparer.Ordinal));

        async Task RefuseAsync(string table, string constraint, params string[] changes)
        {
            covered.Add(constraint);
            foreach (var change in changes) await proof.RefusedAsync(connection, RowsOf.Update(table, change), MySqlErrors.Check, $"'{constraint}'");
        }

        async Task AcceptAsync(string table, params string[] changes)
        {
            foreach (var change in changes)
            {
                await RowsOf.ExecuteAsync(connection, "START TRANSACTION");
                await proof.AcceptedAsync(connection, RowsOf.Update(table, change));
                await RowsOf.ExecuteAsync(connection, "ROLLBACK");
            }
        }
    }

    [Fact]
    public async Task EveryKey_RefusesUnknownForeignAndRepeatedRows_AndNothingWithHistoryCanBeDeleted()
    {
        await using var database = MigrationDatabase.CreateNew("foodmig");
        await database.MigrateToAsync(FoodMigration);
        await using var connection = await database.OpenAsync();
        await RowsOf.SeedAsync(connection);
        var proof = new SqlProof("Food", output);
        var unknown = $"'{Guid.NewGuid()}'";
        const string at = "'2026-12-01 10:00:00'";

        // An outlet of another business, claimed for either of the two.
        await proof.RefusedAsync(connection, RowsOf.Staff(RowsOf.ManagerOfA, RowsOf.OutletOfB, RowsOf.A), MySqlErrors.NoReferencedRow, "FK_food_outlet_staff_food_outlets_Outlet");
        await proof.RefusedAsync(connection, RowsOf.Staff(RowsOf.ManagerOfA, RowsOf.OutletOfB, RowsOf.B), MySqlErrors.NoReferencedRow, "FK_food_outlet_staff_partner_memberships_Membership");
        // An outlet cannot move to another business while somebody is assigned to it.
        await proof.RefusedAsync(connection, RowsOf.Update("food_outlets", $"`OrganizationId` = '{RowsOf.B}'"), MySqlErrors.RowIsReferenced, "FK_food_outlet_staff_food_outlets_Outlet");
        await proof.RefusedAsync(connection, RowsOf.Update("partner_memberships", $"`OrganizationId` = '{RowsOf.B}'"), MySqlErrors.RowIsReferenced, "FK_food_outlet_staff_partner_memberships_Membership");

        await proof.RefusedAsync(connection, RowsOf.Member(Guid.NewGuid(), Guid.NewGuid(), RowsOf.Admin, "Owner"), MySqlErrors.NoReferencedRow, "FK_partner_memberships_partner_organizations_OrganizationId");
        await proof.RefusedAsync(connection, RowsOf.Member(Guid.NewGuid(), RowsOf.A, Guid.NewGuid(), "Owner"), MySqlErrors.NoReferencedRow, "FK_partner_memberships_users_UserId");
        await proof.RefusedAsync(connection, RowsOf.Business(Guid.NewGuid()), MySqlErrors.NoReferencedRow, "FK_food_businesses_partner_organizations_OrganizationId");
        await proof.RefusedAsync(connection, RowsOf.Update("food_businesses", $"`PreviousOrganizationId` = {unknown}"), MySqlErrors.NoReferencedRow, "FK_food_businesses_food_businesses_PreviousOrganizationId");
        await proof.RefusedAsync(connection, RowsOf.Update("food_businesses", $"`Status` = 'Rejected', `RejectedAtUtc` = {at}, `RejectionReasonCode` = 'not_eligible', `RejectedByUserId` = {unknown}"), MySqlErrors.NoReferencedRow, "FK_food_businesses_users_RejectedByUserId");
        foreach (var table in new[] { "food_businesses", "food_outlets" })
            await proof.RefusedAsync(connection, RowsOf.Update(table, $"`ArchivedAtUtc` = {at}, `ArchiveReasonCode` = 'withdrawn', `ArchivedByUserId` = {unknown}"), MySqlErrors.NoReferencedRow, $"FK_{table}_users_ArchivedByUserId");
        await proof.RefusedAsync(connection, RowsOf.Update("food_outlets", $"`FssaiNumber` = '10012345678901', `FssaiExpiresOn` = '2027-12-31', `FssaiVerifiedAtUtc` = {at}, `FssaiVerifiedByUserId` = {unknown}"), MySqlErrors.NoReferencedRow, "FK_food_outlets_users_FssaiVerifiedByUserId");
        await proof.RefusedAsync(connection, RowsOf.Update("food_outlets", $"`SubmittedFssaiNumber` = '10012345678901', `SubmittedFssaiExpiresOn` = '2027-12-31', `FssaiSubmittedAtUtc` = {at}, `FssaiSubmittedByUserId` = {unknown}"), MySqlErrors.NoReferencedRow, "FK_food_outlets_users_FssaiSubmittedByUserId");
        await proof.RefusedAsync(connection, RowsOf.Outlet(Guid.NewGuid(), Guid.NewGuid()), MySqlErrors.NoReferencedRow, "FK_food_outlets_food_businesses_OrganizationId");
        await proof.RefusedAsync(connection, RowsOf.Hours(Guid.NewGuid(), 1), MySqlErrors.NoReferencedRow, "FK_food_outlet_hours_food_outlets_OutletId");
        await proof.RefusedAsync(connection, RowsOf.Closure(Guid.NewGuid()), MySqlErrors.NoReferencedRow, "FK_food_outlet_closures_food_outlets_OutletId");

        // A user has one membership in a business, whatever its role or state; in two businesses there may be two.
        await proof.RefusedAsync(connection, RowsOf.Member(Guid.NewGuid(), RowsOf.A, RowsOf.OwnerUser, "Manager"), MySqlErrors.Duplicate, "IX_partner_memberships_OrganizationId_UserId");
        await proof.AcceptedAsync(connection, RowsOf.Member(Guid.NewGuid(), RowsOf.B, RowsOf.OwnerUser, "Manager"));
        await proof.RefusedAsync(connection, RowsOf.Business(RowsOf.A), MySqlErrors.Duplicate, "PRIMARY");
        await proof.RefusedAsync(connection, RowsOf.Staff(RowsOf.ManagerOfA, RowsOf.OutletOfA, RowsOf.A), MySqlErrors.Duplicate, "PRIMARY");
        await proof.RefusedAsync(connection, RowsOf.Hours(RowsOf.OutletOfA, 1), MySqlErrors.Duplicate, "IX_food_outlet_hours_OutletId_DayOfWeek_OpensAt");

        foreach (var (table, column, id) in new[]
                 {
                     ("partner_organizations", "Id", RowsOf.A), ("food_businesses", "OrganizationId", RowsOf.A), ("food_outlets", "Id", RowsOf.OutletOfA),
                     ("partner_memberships", "Id", RowsOf.ManagerOfA), ("users", "Id", RowsOf.OwnerUser)
                 })
            await proof.RefusedAsync(connection, $"DELETE FROM `{table}` WHERE `{column}` = '{id}'", MySqlErrors.RowIsReferenced);
    }

    private static void AssertRetailUnchanged(DatabaseState before, DatabaseState after, string moment)
    {
        var retail = new SortedDictionary<string, TableState>(after.Tables.Where(table => !Tables.Contains(table.Key)).ToDictionary(), StringComparer.Ordinal);
        DatabaseState.AssertSame(before, after with { Tables = retail }, moment, ["__EFMigrationsHistory"]);
    }

    /// <summary>Two businesses, A and B, written with plain SQL. The updates of the tests change the row of A.</summary>
    internal static class RowsOf
    {
        public static readonly Guid Admin = Guid.NewGuid(), OwnerUser = Guid.NewGuid(), ManagerUser = Guid.NewGuid();
        public static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), OutletOfA = Guid.NewGuid(), OutletOfB = Guid.NewGuid(), ManagerOfA = Guid.NewGuid();
        private const string Times = "'2026-11-01', '2026-11-01'";

        public static async Task SeedAsync(MySqlConnection connection, bool withoutA = false)
        {
            foreach (var (user, number) in new[] { (Admin, 1), (OwnerUser, 2), (ManagerUser, 3) })
                await ExecuteAsync(connection, "INSERT INTO `users` (`Id`, `PhoneNormalized`, `PhoneLookupHash`, `IsActive`, `CreatedAt`, `UpdatedAt`) " +
                    $"VALUES ('{user}', '+91711110000{number}', '{user:N}', 1, {Times})");
            if (!withoutA) await ExecuteAsync(connection, Organization(A));
            foreach (var sql in new[]
                     {
                         Organization(B), Business(A), Business(B), Member(Guid.NewGuid(), A, OwnerUser, "Owner"), Member(ManagerOfA, A, ManagerUser, "Manager"),
                         Outlet(OutletOfA, A), Outlet(OutletOfB, B), Staff(ManagerOfA, OutletOfA, A), Hours(OutletOfA, 1), Closure(OutletOfA)
                     })
                await ExecuteAsync(connection, sql);
        }

        public static string Organization(Guid id) =>
            $"INSERT INTO `partner_organizations` (`Id`, `LegalName`, `DisplayName`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ('{id}', 'Annapurna LLP', 'Annapurna', {Times})";
        public static string Business(Guid id) =>
            $"INSERT INTO `food_businesses` (`OrganizationId`, `Status`, `ContactPhone`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ('{id}', 'PendingApproval', '+912012345678', {Times})";
        public static string Member(Guid id, Guid organization, Guid user, string role) =>
            $"INSERT INTO `partner_memberships` (`Id`, `OrganizationId`, `UserId`, `Role`, `Status`, `CreatedAtUtc`, `UpdatedAtUtc`) VALUES ('{id}', '{organization}', '{user}', '{role}', 'Active', {Times})";
        public static string Outlet(Guid id, Guid organization) =>
            "INSERT INTO `food_outlets` (`Id`, `OrganizationId`, `Kind`, `Status`, `Name`, `ContactPhone`, `AddressLine1`, `City`, `State`, `PostalCode`, `Country`, `TimeZoneId`, `CreatedAtUtc`, `UpdatedAtUtc`) " +
            $"VALUES ('{id}', '{organization}', 'Restaurant', 'Draft', 'Kothrud', '+912012345678', '1 Temple Road', 'Pune', 'MH', '411038', 'IN', 'Asia/Kolkata', {Times})";
        public static string Staff(Guid membership, Guid outlet, Guid organization) =>
            $"INSERT INTO `food_outlet_staff` (`MembershipId`, `OutletId`, `OrganizationId`, `AssignedAtUtc`) VALUES ('{membership}', '{outlet}', '{organization}', '2026-11-01')";
        public static string Hours(Guid outlet, int day) =>
            $"INSERT INTO `food_outlet_hours` (`Id`, `OutletId`, `DayOfWeek`, `OpensAt`, `ClosesAt`) VALUES ('{Guid.NewGuid()}', '{outlet}', {day}, '10:00', '22:00')";
        public static string Closure(Guid outlet) =>
            $"INSERT INTO `food_outlet_closures` (`Id`, `OutletId`, `StartsAtUtc`, `EndsAtUtc`, `CreatedAtUtc`) VALUES ('{Guid.NewGuid()}', '{outlet}', '2026-12-24', '2026-12-26', '2026-11-01')";

        public static string Update(string table, string change) => $"UPDATE `{table}` SET {change} WHERE " + table switch
        {
            "partner_organizations" => $"`Id` = '{A}'",
            "food_businesses" => $"`OrganizationId` = '{A}'",
            "partner_memberships" => $"`Id` = '{ManagerOfA}'",
            "food_outlets" => $"`Id` = '{OutletOfA}'",
            _ => $"`OutletId` = '{OutletOfA}'"
        };

        public static async Task ExecuteAsync(MySqlConnection connection, string sql)
        {
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}
