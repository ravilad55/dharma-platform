using Dharma.PoojaSamagri.Application;

namespace Dharma.Unit.Tests;

/// <summary>Validation and parsing of <c>GET api/v1/admin/shops</c> query parameters.</summary>
public sealed class ShopListQueryTests
{
    [Fact]
    public void Defaults_KeepTheOriginalBehaviour_FirstPageOfAllShopsByName()
    {
        var query = ShopListQuery.Create();

        Assert.Equal((1, 20, 0), (query.Page, query.PageSize, query.Skip));
        Assert.Equal(((string?)null, (ShopOperatedBy?)null, ShopStatusFilter.All, (Guid?)null), (query.Search, query.OperatedBy, query.Status, query.OwnerUserId));
        Assert.Equal((ShopSortField.Name, false), (query.SortBy, query.Descending));
    }

    [Fact]
    public void EveryParameter_IsParsed_CaseInsensitively_AndTrimmed()
    {
        var owner = Guid.NewGuid();

        var query = ShopListQuery.Create(3, 50, "  ganesh  ", " Partner ", "INACTIVE", $" {owner} ", "UPDATEDAT", " Desc ");

        Assert.Equal((3, 50, 100), (query.Page, query.PageSize, query.Skip));
        Assert.Equal(("ganesh", (ShopOperatedBy?)ShopOperatedBy.Partner, ShopStatusFilter.Inactive, (Guid?)owner),
            (query.Search, query.OperatedBy, query.Status, query.OwnerUserId));
        Assert.Equal((ShopSortField.UpdatedAt, true), (query.SortBy, query.Descending));
    }

    [Theory]
    [InlineData("dharma", ShopOperatedBy.Dharma)]
    [InlineData("partner", ShopOperatedBy.Partner)]
    public void OperatedBy_AcceptsBothOperatingModels(string value, ShopOperatedBy expected) =>
        Assert.Equal(expected, ShopListQuery.Create(operatedBy: value).OperatedBy);

    [Theory]
    [InlineData("all", ShopStatusFilter.All)]
    [InlineData("active", ShopStatusFilter.Active)]
    [InlineData("inactive", ShopStatusFilter.Inactive)]
    [InlineData("", ShopStatusFilter.All)]
    public void Status_AcceptsAllActiveAndInactive(string value, ShopStatusFilter expected) =>
        Assert.Equal(expected, ShopListQuery.Create(status: value).Status);

    [Theory]
    [InlineData("name", ShopSortField.Name)]
    [InlineData("createdAt", ShopSortField.CreatedAt)]
    [InlineData("updatedAt", ShopSortField.UpdatedAt)]
    public void SortBy_AcceptsTheSupportedFields(string value, ShopSortField expected) =>
        Assert.Equal(expected, ShopListQuery.Create(sortBy: value).SortBy);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void BlankSearchAndFilters_MeanNoFilter(string? blank)
    {
        var query = ShopListQuery.Create(search: blank, operatedBy: blank, status: blank, ownerUserId: blank, sortBy: blank, sortDirection: blank);

        Assert.Equal(((string?)null, (ShopOperatedBy?)null, ShopStatusFilter.All, (Guid?)null, ShopSortField.Name, false),
            (query.Search, query.OperatedBy, query.Status, query.OwnerUserId, query.SortBy, query.Descending));
    }

    [Theory]
    [InlineData(0, 20, "Use page >= 1 and pageSize between 1 and 100.")]
    [InlineData(-1, 20, "Use page >= 1 and pageSize between 1 and 100.")]
    [InlineData(1, 0, "Use page >= 1 and pageSize between 1 and 100.")]
    [InlineData(1, 101, "Use page >= 1 and pageSize between 1 and 100.")]
    [InlineData(int.MaxValue, 100, "Use a smaller page number.")]
    public void InvalidPaging_Is400(int page, int pageSize, string message) =>
        AssertInvalid(() => ShopListQuery.Create(page, pageSize), message);

    [Fact]
    public void TheLargestPageWhoseOffsetFits_IsAccepted()
    {
        var page = int.MaxValue / 100 + 1;

        Assert.Equal((page - 1) * 100, ShopListQuery.Create(page, 100).Skip);
        AssertInvalid(() => ShopListQuery.Create(page + 1, 100), "Use a smaller page number.");
    }

    [Fact]
    public void ASearchLongerThan100Characters_Is400()
    {
        Assert.Equal(100, ShopListQuery.Create(search: new string('a', 100)).Search!.Length);
        AssertInvalid(() => ShopListQuery.Create(search: new string('a', 101)), "Use a search term of at most 100 characters.");
    }

    [Theory]
    [InlineData("platform")]
    [InlineData("0")]
    [InlineData("dharma,partner")]
    public void UnknownOperatedBy_Is400(string value) =>
        AssertInvalid(() => ShopListQuery.Create(operatedBy: value), "Use operatedBy dharma or partner.");

    [Theory]
    [InlineData("enabled")]
    [InlineData("true")]
    public void UnknownStatus_Is400(string value) =>
        AssertInvalid(() => ShopListQuery.Create(status: value), "Use status all, active or inactive.");

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("12345")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public void AnInvalidOwnerId_Is400(string value) =>
        AssertInvalid(() => ShopListQuery.Create(ownerUserId: value), "Use ownerUserId as a user id.");

    [Theory]
    [InlineData("productCount")]
    [InlineData("-name")]
    [InlineData("ownerName")]
    [InlineData("id")]
    public void UnsupportedSortField_Is400(string value) =>
        AssertInvalid(() => ShopListQuery.Create(sortBy: value), "Use sortBy name, createdAt or updatedAt.");

    [Theory]
    [InlineData("descending")]
    [InlineData("up")]
    [InlineData("-1")]
    public void InvalidSortDirection_Is400(string value) =>
        AssertInvalid(() => ShopListQuery.Create(sortDirection: value), "Use sortDirection asc or desc.");

    private static void AssertInvalid(Func<ShopListQuery> create, string message)
    {
        var exception = Assert.Throws<ShopQueryException>(() => create());
        Assert.Equal(("shops_query_invalid", 400, message), (exception.Code, exception.Status, exception.Message));
    }
}
