using Dharma.Pandit.Domain;

namespace Dharma.Pandit.Application;

/// <summary>What an administrator looks for among the Pandits.</summary>
public sealed record PanditSearch
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;
    public const int MaxSearchLength = 100;
    /// <summary>Far beyond any real page, and small enough that the offset stays a number that MySQL accepts.</summary>
    public const int MaxPage = 1_000_000;

    private PanditSearch(string? search, ProviderStatus? provider, VerificationStatus? verification, int page, int pageSize) =>
        (Search, Provider, Verification, Page, PageSize) = (search, provider, verification, page, pageSize);

    /// <summary>In display name, city and state. The legal name is not searched.</summary>
    public string? Search { get; }
    public ProviderStatus? Provider { get; }
    public VerificationStatus? Verification { get; }
    public int Page { get; }
    public int PageSize { get; }

    public static PanditSearch Create(string? search, string? providerStatus, string? verificationStatus, int page = 1, int pageSize = DefaultPageSize)
    {
        var text = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        if (text is { Length: > MaxSearchLength } || (text?.Any(char.IsControl) ?? false)) throw PanditException.InvalidField("search");
        if (page is < 1 or > MaxPage) throw PanditException.InvalidField("page");
        if (pageSize is < 1 or > MaxPageSize) throw PanditException.InvalidField("pageSize");
        return new PanditSearch(text, Status<ProviderStatus>(providerStatus, PanditCodes.Of, "providerStatus"), Status<VerificationStatus>(verificationStatus, PanditCodes.Of, "verificationStatus"), page, pageSize);
    }

    private static T? Status<T>(string? code, Func<T, string> codeOf, string field) where T : struct, Enum =>
        string.IsNullOrEmpty(code) ? null : PanditCodes.Find(code, codeOf) ?? throw PanditException.InvalidField(field);
}

/// <param name="Details">The stored state.</param>
/// <param name="Missing">See <see cref="PanditReadiness"/>.</param>
public sealed record PanditListItem(PanditDetails Details, IReadOnlyList<string> Missing);

public sealed record PanditSearchPage(IReadOnlyList<PanditListItem> Items, int Page, int PageSize, int TotalCount);
