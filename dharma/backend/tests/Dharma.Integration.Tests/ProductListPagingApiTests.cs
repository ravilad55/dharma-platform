using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dharma.Infrastructure.Persistence;

namespace Dharma.Integration.Tests;

/// <summary>
/// The customer product list (<c>GET api/v1/products</c>) refuses a page whose offset,
/// (page − 1) × pageSize, does not fit in a 32-bit integer, and answers the largest page that fits
/// with an empty page. The development catalog has five visible products, so a wrapped offset of
/// four would show a row.
/// </summary>
public sealed class ProductListPagingApiTests(RedisMySqlWebApplicationFactory factory) : IClassFixture<RedisMySqlWebApplicationFactory>
{
    private readonly HttpClient client = factory.CreateClient();

    [Theory]
    [InlineData(int.MaxValue)] // offset overflows to −200
    [InlineData(21_474_838)] // the first page that overflows, to −2,147,483,596
    [InlineData(42_949_674)] // wraps to +4
    public async Task APageWhoseOffsetOverflows_Is400_WithTheQueryError(int page)
    {
        await factory.Services.SeedDevelopmentCatalogAsync();

        var response = await client.GetAsync($"/api/v1/products?page={page}&pageSize=100");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["Use a smaller page number."], problem.GetProperty("errors").GetProperty("query").EnumerateArray().Select(error => error.GetString()));
    }

    [Fact]
    public async Task TheLargestPageThatFits_IsAnEmptyPage()
    {
        await factory.Services.SeedDevelopmentCatalogAsync();

        var page = await client.GetFromJsonAsync<JsonElement>($"/api/v1/products?page={int.MaxValue / 100 + 1}&pageSize=100");

        Assert.Equal(0, page.GetProperty("items").GetArrayLength());
        Assert.True(page.GetProperty("totalCount").GetInt32() >= 5);
    }
}
