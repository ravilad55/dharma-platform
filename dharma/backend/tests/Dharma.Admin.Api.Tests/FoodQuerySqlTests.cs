using System.Data;
using System.Data.Common;
using System.Globalization;
using Dharma.Infrastructure.Persistence;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The MySQL statements of the reads that the food APIs added, as the real provider writes them. <b>No database is contacted:</b> the interceptors
/// answer in place of the server. This proves that the queries can be translated and what they select, not how MySQL runs them.
/// </summary>
public sealed class FoodQuerySqlTests
{
    private static readonly Guid[] Ids = [Guid.NewGuid(), Guid.NewGuid()];

    [Fact]
    public async Task TheListOfBusinesses_FiltersCountsSortsAndCutsInTheDatabase()
    {
        var sql = await RunAsync(context => Store(context).ListBusinessesAsync(FoodBusinessQuery.Create("approved", false, 3, 25), default));
        Assert.Equal(2, sql.Length);
        Assert.StartsWith("SELECT COUNT(*)", sql[0], StringComparison.Ordinal);
        Assert.All(sql, statement => Assert.Matches(@"(?s)`food_businesses`.*`ArchivedAtUtc` IS NULL.*`Status` = @", statement));
        Assert.Matches(@"ORDER BY `f`\.`CreatedAtUtc`, `f`\.`OrganizationId`\s+LIMIT @\w+ OFFSET @\w+", sql[1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheOutletsOfABusiness_AreAlwaysLimitedToIt(bool includeArchived)
    {
        var all = Assert.Single(await RunAsync(context => Store(context).ListOutletsAsync(Ids[0], null, includeArchived, default)));
        var some = Assert.Single(await RunAsync(context => Store(context).ListOutletsAsync(Ids[0], Ids, includeArchived, default)));
        Assert.All(new[] { all, some }, statement => Assert.Matches(@"(?s)`food_outlets`.*WHERE .*`OrganizationId` = @", statement));
        Assert.Equal(!includeArchived, some[some.IndexOf("WHERE", StringComparison.Ordinal)..].Contains("`ArchivedAtUtc` IS NULL", StringComparison.Ordinal));
        Assert.Contains("`Id` IN (", some, StringComparison.Ordinal);
        Assert.DoesNotContain("`Id` IN (", all, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OwnBusinesses_AreReadByUserAndActiveMembership()
    {
        var memberships = await RunAsync(context => Members(context).ListActiveMembershipsAsync(Ids[0], default));
        Assert.Matches(@"(?s)`partner_memberships`.*WHERE .*`UserId` = @.*`Status` = ", memberships[0]);
        Assert.Matches(@"(?s)`partner_organizations`.*`Id` IN \(", Assert.Single(await RunAsync(context => Members(context).ListOrganizationsAsync(Ids, default))));
        Assert.Matches(@"(?s)`food_businesses`.*`OrganizationId` IN \(", Assert.Single(await RunAsync(context => Store(context).GetBusinessesAsync(Ids, default))));
    }

    [Fact]
    public void ManagersAndKitchenStaff_MayNotCreateOutlets() =>
        Assert.Equal([FoodMemberRole.Owner], Enum.GetValues<FoodMemberRole>().Where(FoodRolePermissions.MayCreateOutlets));

    private static EfFoodStore Store(DharmaDbContext context) => new(context, new PartnerLockOrder(context));
    private static EfPartnerMembers Members(DharmaDbContext context) => new(context, new PartnerLockOrder(context));

    private static async Task<string[]> RunAsync(Func<DharmaDbContext, Task> read)
    {
        var server = new StandInServer();
        await using var context = new DharmaDbContext(new DbContextOptionsBuilder<DharmaDbContext>()
            .UseMySql("Server=no-server.invalid;Database=none", new MySqlServerVersion(new Version(8, 4, 11)))
            .AddInterceptors(server, new NoConnection()).Options);
        await read(context);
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
