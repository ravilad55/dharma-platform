using System.Text.RegularExpressions;
using FluentAssertions;

namespace Dharma.Architecture.Tests;

/// <summary>
/// The append-only tables are protected twice: by the guard in DharmaDbContext and by the database privileges in the grants
/// script. These tests only read the files, so that the two lists cannot drift apart. What the guard does is tested in
/// AppendOnlyGuardTests (unit tests), and what MySQL does in RuntimeGrantsMySqlTests.
/// </summary>
public sealed class LedgerProtectionTests
{
    private static readonly string[] AppendOnlyTables =
    [
        "admin_audit_events", "auth_audit_events", "inventory_movements", "inventory_stock_counts",
        "inventory_reservations", "order_action_requests", "order_status_history", "order_idempotency_records",
        "food_order_items", "food_order_item_addons", "food_order_contacts", "food_order_events",
        "food_payment_events", "food_payment_notifications",
        "pandit_verifications", "pandit_verification_checks", "pandit_creation_requests", "pooja_events", "pandit_schedule_events",
        "pooja_booking_charges", "pooja_booking_samagri", "pooja_booking_events"
    ];

    [Fact]
    public void TheGrantsScriptProtectsEveryAppendOnlyTableAndTheMigrationHistory()
    {
        var script = File.ReadAllText(Path.Combine(DependencyRulesTests.BackendRoot(), "..", "scripts", "db", "runtime-user-grants.sql"));
        var code = string.Join('\n', script.Split('\n').Where(line => !line.TrimStart().StartsWith("--", StringComparison.Ordinal)));

        // Each list is declared once; granting, revoking and checking all use it.
        ListedIn(code, "v_append_only").Should().BeEquivalentTo(AppendOnlyTables);
        ListedIn(code, "v_history").Should().BeEquivalentTo("__efmigrationshistory");
        foreach (var table in AppendOnlyTables)
            Regex.Matches(code, table).Should().ContainSingle("{0} must not be listed a second time", table);
        code.Should().Contain("SQL SECURITY INVOKER", "calling the procedure must not lend anybody its creator's privileges");
    }

    [Fact]
    public void TheDbContextGuardCoversExactlyTheAppendOnlyTablesOfTheGrantsScript()
    {
        var code = ContextAndFoodOrders();

        var guarded = Regex.Matches(code, @"if \(HasModifiedOrDeleted<(\w+)>\(\)\)").Select(match => match.Groups[1].Value)
            .Select(record => Regex.Match(code, $@"Entity<{record}>\(entity =>\s*\{{[^}}]*?ToTable\(""(\w+)""").Groups[1].Value);

        guarded.Should().BeEquivalentTo(AppendOnlyTables);
    }

    /// <summary>The guard sees only tracked records. Bulk updates and raw SQL go past it, so no source file may use them on these tables.</summary>
    [Fact]
    public void NoSourceFileChangesAnAppendOnlyTablePastTheGuard()
    {
        var source = Path.Combine(DependencyRulesTests.BackendRoot(), "src");
        var context = ContextAndFoodOrders();
        var names = AppendOnlyTables.Select(table => Regex.Match(context, $@"Entity<(\w+)>\(entity =>\s*\{{[^}}]*?ToTable\(""{table}""").Groups[1].Value)
            .SelectMany(record => new[] { record, Regex.Match(context, $@"DbSet<{record}> (\w+)").Groups[1].Value }).ToArray();
        names.Should().HaveCount(2 * AppendOnlyTables.Length).And.NotContain(string.Empty);

        var bulk = new Regex($@"\b(?:{string.Join('|', names)})\b[^;]*\.Execute(?:Update|Delete)(?:Async)?\(");
        var sql = new Regex($@"\b(?:UPDATE|DELETE\s+FROM|REPLACE\s+INTO|TRUNCATE(?:\s+TABLE)?)\s+`?(?:{string.Join('|', AppendOnlyTables)})\b", RegexOptions.IgnoreCase);
        // The patterns find what they are meant to find.
        bulk.IsMatch("db.InventoryStockCounts.Where(count => count.Id == id)\n    .ExecuteDeleteAsync(token);").Should().BeTrue();
        sql.IsMatch("UPDATE `inventory_stock_counts` SET").Should().BeTrue();

        Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(file => File.ReadAllText(file) is var code && (bulk.IsMatch(code) || sql.IsMatch(code)))
            .Should().BeEmpty();
    }

    /// <summary>The mappings of the food orders, of their payments of the Pandit providers, of the Pooja catalogue and of the bookings are in files of their own.</summary>
    private static readonly string[] MappingFiles = ["DharmaDbContext.cs", "FoodOrderRecords.cs", "FoodPaymentRecords.cs", "PanditProviderModel.cs", "PoojaCatalogueModel.cs", "PanditScheduleModel.cs", "PoojaBookingModel.cs"];

    private static string ContextAndFoodOrders() => string.Concat(MappingFiles.Select(file => File.ReadAllText(Path.Combine(DependencyRulesTests.BackendRoot(), "src", "Dharma.Infrastructure", "Persistence", file))));

    private static string[] ListedIn(string code, string variable) =>
        Regex.Matches(code, $@"DECLARE {variable} .* DEFAULT '([^']*)';").Should().ContainSingle().Which.Groups[1].Value.Split(',');
}
