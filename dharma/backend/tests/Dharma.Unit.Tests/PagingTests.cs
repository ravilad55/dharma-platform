using Dharma.Identity.Application;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Unit.Tests;

/// <summary>
/// Page-number overflow: the rows before a page, (page − 1) × pageSize, must fit in the 32-bit offset
/// the stores skip by. Every paged list query refuses a larger page with its own 400 code and the same
/// detail, after its existing range checks.
/// </summary>
public sealed class PagingTests
{
    /// <summary>The largest page of 100 whose offset fits: (21,474,837 − 1) × 100 = 2,147,483,600.</summary>
    private const int LargestPage = int.MaxValue / 100 + 1;

    /// <summary>Offsets that overflow to −2,147,483,596 (the first page that overflows), wrap to +4, and overflow to −200.</summary>
    public static TheoryData<int> OverflowingPages => new() { LargestPage + 1, 42_949_674, int.MaxValue };

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(1, 100, true)]
    [InlineData(LargestPage, 100, true)]
    [InlineData(LargestPage + 1, 100, false)]
    [InlineData(42_949_674, 100, false)]
    [InlineData(int.MaxValue, 100, false)]
    [InlineData(int.MaxValue, 1, true)] // offset 2,147,483,646
    [InlineData(int.MaxValue, 2, false)]
    [InlineData(1_073_741_824, 2, true)] // offset 2,147,483,646
    [InlineData(1_073_741_825, 2, false)] // offset 2,147,483,648
    public void OffsetFits_ExactlyWhenTheOffsetIsAnInt(int page, int pageSize, bool fits) =>
        Assert.Equal(fits, Paging.OffsetFits(page, pageSize));

    [Theory]
    [MemberData(nameof(OverflowingPages))]
    public void EveryListQuery_RefusesAPageWhoseOffsetOverflows_WithItsOwnCode(int page)
    {
        var products = Assert.Throws<CatalogAdminException>(() => AdminProductQuery.Create(page, 100));
        var categories = Assert.Throws<CatalogAdminException>(() => AdminCategoryQuery.Create(page, 100));
        var users = Assert.Throws<RoleManagementException>(() => AdminUserQuery.Create(page, 100));
        var shops = Assert.Throws<ShopQueryException>(() => ShopListQuery.Create(page, 100));

        Assert.Equal(("products_query_invalid", 400, Paging.PageTooLargeMessage), (products.Code, products.Status, products.Message));
        Assert.Equal(("categories_query_invalid", 400, Paging.PageTooLargeMessage), (categories.Code, categories.Status, categories.Message));
        Assert.Equal(("users_query_invalid", 400, Paging.PageTooLargeMessage), (users.Code, users.Status, users.Message));
        Assert.Equal(("shops_query_invalid", 400, Paging.PageTooLargeMessage), (shops.Code, shops.Status, shops.Message));
        Assert.Equal(Paging.PageTooLargeMessage, ProductQuery.Validate(null, page, 100));
    }

    [Fact]
    public void EveryListQuery_AcceptsTheLargestPageThatFits()
    {
        const int offset = (LargestPage - 1) * 100;

        Assert.Equal(offset, AdminProductQuery.Create(LargestPage, 100).Skip);
        Assert.Equal(offset, AdminCategoryQuery.Create(LargestPage, 100).Skip);
        Assert.Equal(offset, AdminUserQuery.Create(LargestPage, 100).Skip);
        Assert.Equal(offset, ShopListQuery.Create(LargestPage, 100).Skip);
        Assert.Null(ProductQuery.Validate(null, LargestPage, 100));
    }

    [Fact]
    public void RangeErrors_KeepTheirMessages_AndAreReportedFirst()
    {
        Assert.Equal(ProductQuery.InvalidMessage, ProductQuery.Validate(null, 0, 100));
        Assert.Equal(ProductQuery.InvalidMessage, ProductQuery.Validate(null, int.MaxValue, 101));
        Assert.Equal("Use page >= 1, pageSize between 1 and 100, and a search term of at most 100 characters.",
            Assert.Throws<CatalogAdminException>(() => AdminProductQuery.Create(int.MaxValue, 101)).Message);
        Assert.Equal("Use page >= 1, pageSize between 1 and 100, and a search term of at most 100 characters.",
            Assert.Throws<CatalogAdminException>(() => AdminCategoryQuery.Create(int.MaxValue, 0)).Message);
        Assert.Equal("Use page >= 1 and pageSize between 1 and 100.",
            Assert.Throws<RoleManagementException>(() => AdminUserQuery.Create(int.MaxValue, 101)).Message);
        Assert.Equal("Use page >= 1 and pageSize between 1 and 100.",
            Assert.Throws<ShopQueryException>(() => ShopListQuery.Create(int.MaxValue, 0)).Message);
    }
}
