using Dharma.SharedKernel.Abstractions;

namespace Dharma.PoojaSamagri.Application;

public sealed record ProductCategoryDto(Guid Id, string Name, string? Description, int SortOrder);
public sealed record ProductSummaryDto(
    Guid Id,
    string Name,
    string? ShortDescription,
    decimal Price,
    string Currency,
    string? ImageUrl,
    ProductCategoryDto Category,
    bool IsAvailable,
    string ShopName);
public sealed record ProductDetailsDto(
    Guid Id,
    string Name,
    string? Description,
    decimal Price,
    string Currency,
    string? ImageUrl,
    ProductCategoryDto Category,
    bool IsAvailable,
    string ShopName);
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);
public sealed record ProductQuery(Guid? CategoryId, string? Search, int Page = 1, int PageSize = 20)
{
    public const string InvalidMessage = "Use page >= 1, pageSize between 1 and 100, and a search term no longer than 100 characters.";

    /// <summary>The validation message when the paging or search input is invalid; otherwise null.</summary>
    public static string? Validate(string? search, int page, int pageSize) =>
        page < 1 || pageSize is < 1 or > 100 || search?.Length > 100 ? InvalidMessage
        : !Paging.OffsetFits(page, pageSize) ? Paging.PageTooLargeMessage
        : null;
}

public interface ICatalogQueryService
{
    Task<IReadOnlyList<ProductCategoryDto>> GetCategoriesAsync(CancellationToken cancellationToken = default);
    Task<PagedResult<ProductSummaryDto>> GetProductsAsync(ProductQuery query, CancellationToken cancellationToken = default);
    Task<ProductDetailsDto?> GetProductAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>The stored image value of a product customers can see; null when hidden, missing or without image.</summary>
    Task<string?> GetVisibleProductImageKeyAsync(Guid id, CancellationToken cancellationToken = default);
}