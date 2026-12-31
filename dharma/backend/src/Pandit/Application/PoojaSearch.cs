using Dharma.Pandit.Domain;

namespace Dharma.Pandit.Application;

/// <summary>What an administrator looks for in the catalogue.</summary>
public sealed record PoojaSearch
{
    /// <summary>In the name and the short description of the latest revision.</summary>
    public string? Search { get; private init; }
    public Guid? CategoryId { get; private init; }
    /// <summary>Poojas whose latest revision stands here, except archived ones.</summary>
    public PoojaRevisionStatus? Revision { get; private init; }
    public PoojaPublication? Publication { get; private init; }
    public int Page { get; private init; }
    public int PageSize { get; private init; }

    /// <param name="search">Free text.</param>
    /// <param name="categoryId">One category.</param>
    /// <param name="status"><c>draft</c>, <c>pending_approval</c>, <c>rejected</c>, <c>approved</c>, <c>published</c>, <c>unpublished</c> or <c>archived</c>.</param>
    /// <param name="page">From 1 on.</param>
    /// <param name="pageSize">1 to 100.</param>
    public static PoojaSearch Create(string? search, Guid? categoryId, string? status, int page = 1, int pageSize = PanditSearch.DefaultPageSize)
    {
        var text = PoojaPaging.Check(search, page, pageSize);
        PoojaRevisionStatus? revision = null;
        PoojaPublication? publication = null;
        if (!string.IsNullOrEmpty(status))
        {
            revision = PanditCodes.Find<PoojaRevisionStatus>(status, PoojaCodes.Of);
            publication = PanditCodes.Find<PoojaPublication>(status, PoojaCodes.Of);
            // Every other state has a word of its own.
            if (revision is null or PoojaRevisionStatus.Released && publication is null or PoojaPublication.NeverPublished) throw PoojaErrors.InvalidField("status");
        }
        return new PoojaSearch { Search = text, CategoryId = categoryId, Revision = revision, Publication = publication, Page = page, PageSize = pageSize };
    }
}

/// <summary>What a customer looks for.</summary>
public sealed record PublishedPoojaQuery
{
    public string? Search { get; private init; }
    public Guid? CategoryId { get; private init; }
    public int Page { get; private init; }
    public int PageSize { get; private init; }

    public static PublishedPoojaQuery Create(string? search, Guid? categoryId, int page = 1, int pageSize = PanditSearch.DefaultPageSize) =>
        new() { Search = PoojaPaging.Check(search, page, pageSize), CategoryId = categoryId, Page = page, PageSize = pageSize };
}

internal static class PoojaPaging
{
    public static string? Check(string? search, int page, int pageSize)
    {
        var text = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        if (text is { Length: > PanditSearch.MaxSearchLength } || (text?.Any(char.IsControl) ?? false)) throw PoojaErrors.InvalidField("search");
        if (page is < 1 or > PanditSearch.MaxPage) throw PoojaErrors.InvalidField("page");
        if (pageSize is < 1 or > PanditSearch.MaxPageSize) throw PoojaErrors.InvalidField("pageSize");
        return text;
    }
}

/// <summary>Refusals of the catalogue. They use the exception of this module, so that both share one runner of transactions.</summary>
internal static class PoojaErrors
{
    public static PanditException InvalidField(string field) => new("pooja_request_invalid", 400, $"The field {field} is missing or invalid.", audited: false, field: field);
    public static PanditException NotFound() => new("pooja_not_found", 404, "The Pooja was not found.", audited: false);
    public static PanditException CategoryNotFound() => new("pooja_category_not_found", 404, "The category was not found.", audited: false);
}
