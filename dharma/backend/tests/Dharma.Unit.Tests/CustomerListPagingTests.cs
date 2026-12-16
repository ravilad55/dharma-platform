using Dharma.Order.Application;
using Dharma.Pandit.Application;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Unit.Tests;

/// <summary>
/// Customer order history and Pandit discovery refuse a page whose offset, (page − 1) × pageSize, does
/// not fit in the 32-bit integer their stores skip by. They answer with their existing query error and
/// the detail every other list uses; the largest page that fits is still accepted, and the existing
/// range checks and their messages are unchanged.
/// </summary>
public sealed class CustomerListPagingTests
{
    /// <summary>21,474,837: the largest page whose offset fits at pageSize 100.</summary>
    private const int LargestPageAt100 = int.MaxValue / 100 + 1;

    public static TheoryData<int, int> OverflowingPages => new()
    {
        { int.MaxValue, 100 },        // the offset would overflow to −200
        { LargestPageAt100 + 1, 100 }, // the first page that overflows at pageSize 100
        { 42_949_674, 100 },          // would wrap to +4: rows from the wrong page
        { 1_073_741_825, 2 },         // the first page that overflows at pageSize 2
        { int.MaxValue, 2 }
    };

    public static TheoryData<int, int> LargestPagesThatFit => new()
    {
        { LargestPageAt100, 100 },
        { 1_073_741_824, 2 },
        { int.MaxValue, 1 } // pageSize 1 never overflows
    };

    [Theory]
    [MemberData(nameof(OverflowingPages))]
    public void OrderHistory_RefusesAPageWhoseOffsetDoesNotFit(int page, int pageSize)
    {
        var error = Assert.Throws<OrderHistoryException>(() => OrderHistoryQuery.Create(page, pageSize));

        Assert.Equal(("orders_pagination_invalid", 400, Paging.PageTooLargeMessage), (error.Code, error.Status, error.Message));
    }

    [Theory]
    [MemberData(nameof(LargestPagesThatFit))]
    public void OrderHistory_AcceptsTheLargestPageThatFits(int page, int pageSize)
    {
        var query = OrderHistoryQuery.Create(page, pageSize);

        Assert.Equal((long)(page - 1) * pageSize, query.Skip);
    }

    [Theory]
    [MemberData(nameof(OverflowingPages))]
    public void PanditDiscovery_RefusesAPageWhoseOffsetDoesNotFit(int page, int pageSize)
    {
        var error = Assert.Throws<PanditQueryException>(() => PanditQuery.Create(page: page, pageSize: pageSize));

        Assert.Equal(("pandits_query_invalid", 400, Paging.PageTooLargeMessage), (error.Code, error.Status, error.Message));
    }

    [Theory]
    [MemberData(nameof(LargestPagesThatFit))]
    public void PanditDiscovery_AcceptsTheLargestPageThatFits(int page, int pageSize)
    {
        var query = PanditQuery.Create(page: page, pageSize: pageSize);

        Assert.Equal((long)(page - 1) * pageSize, query.Skip);
    }

    [Fact]
    public void TheExistingRangeChecks_KeepTheirMessages_AndComeFirst()
    {
        // pageSize 0 with an overflowing page is still the range error, not the new one.
        var order = Assert.Throws<OrderHistoryException>(() => OrderHistoryQuery.Create(int.MaxValue, 0));
        var pandit = Assert.Throws<PanditQueryException>(() => PanditQuery.Create(page: int.MaxValue, pageSize: 101));

        Assert.Equal("Use page >= 1 and pageSize between 1 and 100.", order.Message);
        Assert.Equal("Use page >= 1, pageSize between 1 and 100, and filter terms no longer than 100 characters.", pandit.Message);
    }
}
