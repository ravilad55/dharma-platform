using System.Data;
using System.Data.Common;
using System.Globalization;
using Dharma.Infrastructure.Persistence;
using Dharma.Order.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The MySQL statements of the staff order reads, as the real provider writes them. <b>No database is contacted:</b> the interceptors answer in
/// place of the server. This proves that the queries can be translated and what they select, not how MySQL runs them.
/// </summary>
public sealed class StaffOrderSqlTests
{
    private static readonly Guid Shop = Guid.NewGuid();

    [Fact]
    public async Task TheList_FiltersCountsSortsAndCutsInTheDatabase_AndReadsNoCustomerData()
    {
        var filter = StaffOrderFilter.Create("DRM-1", ["1,2"], "2026-12-10T00:00:00Z", "2026-12-20T00:00:00Z");
        var sql = await RunAsync(store => store.ListAsync(StaffOrderListQuery.Create(filter, 3, 25), Shop, default));
        Assert.Equal(3, sql.Length);
        foreach (var statement in sql[..2])
        {
            Assert.Matches(@"`ShopId` = @", statement);
            Assert.Matches(@"`OrderNumber` LIKE @", statement);
            Assert.Matches(@"`Status` IN \(1, 2\)", statement);
            Assert.Matches(@"`CreatedAtUtc` >= @", statement);
            Assert.Matches(@"`CreatedAtUtc` < @", statement);
        }
        Assert.StartsWith("SELECT COUNT(*)", sql[0], StringComparison.Ordinal);
        Assert.Matches(@"ORDER BY `o`\.`CreatedAtUtc` DESC, `o`\.`Id` DESC\s+LIMIT @\w+ OFFSET @\w+", sql[1]);
        Assert.Contains("GROUP BY", sql[2], StringComparison.Ordinal);
        Assert.All(sql, statement => Assert.DoesNotMatch("order_addresses|users|CustomerId", statement));
        Assert.All(sql, statement => Assert.StartsWith("SELECT ", statement, StringComparison.Ordinal));
    }

    [Fact]
    public async Task WithoutFilters_EveryOrderIsRead()
    {
        var sql = await RunAsync(store => store.ListAsync(StaffOrderListQuery.Create(StaffOrderFilter.Create()), null, default));
        Assert.All(sql[..2], statement => Assert.DoesNotContain("WHERE", statement, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheSummary_IsOneGroupedStatement_WithoutTheStatusOfTheList()
    {
        var sql = Assert.Single(await RunAsync(store => store.CountByStatusAsync(StaffOrderFilter.Create("DRM", ["1"]), Shop, default)));
        Assert.Matches(@"(?s)COUNT\(\*\).*`ShopId` = @.*`OrderNumber` LIKE @.*GROUP BY `o`\.`Status`", sql);
        Assert.DoesNotMatch(@"`Status` (?:=|IN)", sql);
    }

    [Fact]
    public async Task ForAnOrderOfAnotherShop_NothingElseIsRead()
    {
        // The stand-in finds no order in this shop. Contact data would need another statement.
        var sql = Assert.Single(await RunAsync(store => store.GetAsync(Guid.NewGuid(), Shop, default)));
        Assert.Matches(@"(?s)WHERE .*`ShopId` = @.*`Id` = @", sql);
    }

    private static async Task<string[]> RunAsync(Func<EfStaffOrderReadStore, Task> read)
    {
        var server = new StandInServer();
        await using var context = new DharmaDbContext(new DbContextOptionsBuilder<DharmaDbContext>()
            .UseMySql("Server=no-server.invalid;Database=none", new MySqlServerVersion(new Version(8, 4, 11)))
            .AddInterceptors(server, new NoConnection()).Options);
        await read(new EfStaffOrderReadStore(context));
        return [.. server.Statements];
    }

    private sealed class StandInServer : DbCommandInterceptor
    {
        public List<string> Statements { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Statements.Add(command.CommandText);
            var table = new DataTable { Locale = CultureInfo.InvariantCulture };
            table.Columns.Add("value", typeof(int));
            // Many matches for the count, so that the page is read too; no rows for anything else.
            if (command.CommandText.StartsWith("SELECT COUNT(*)", StringComparison.Ordinal)) table.Rows.Add(1000);
            return ValueTask.FromResult(InterceptionResult<DbDataReader>.SuppressWithResult(table.CreateDataReader()));
        }
    }

    private sealed class NoConnection : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(InterceptionResult.Suppress());
    }
}
