using System.Globalization;
using System.Text.RegularExpressions;
using Dharma.Order.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Order.Application;

/// <summary>
/// A row of the staff order list. It holds nothing about the customer: contact data are only in <see cref="StaffOrderDto"/>, one order at a time.
/// </summary>
/// <param name="Id">The order.</param>
/// <param name="OrderNumber">Its number.</param>
/// <param name="ShopId">Its shop.</param>
/// <param name="ShopName">The shop's current name.</param>
/// <param name="Status">Its status.</param>
/// <param name="Total">What the customer owes for it. Not a payment.</param>
/// <param name="Currency">Always <c>INR</c>.</param>
/// <param name="ItemCount">Number of order lines (different products), not of units.</param>
/// <param name="CreatedAtUtc">When it was placed.</param>
/// <param name="ConfirmBeforeUtc">When an unconfirmed order loses its stock. Null for any other status, and for orders from before reservations.</param>
public sealed record StaffOrderListItemDto(
    Guid Id,
    string OrderNumber,
    Guid ShopId,
    string ShopName,
    OrderStatus Status,
    decimal Total,
    string Currency,
    int ItemCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ConfirmBeforeUtc);

public sealed record StaffOrderPage(IReadOnlyList<StaffOrderListItemDto> Items, int Page, int PageSize, int TotalCount);

public sealed record StaffOrderStatusCountDto(OrderStatus Status, int Count);

/// <summary>Number of orders per status: every status once, in the order of the life cycle, also those without orders.</summary>
public sealed record StaffOrderSummaryDto(int TotalCount, IReadOnlyList<StaffOrderStatusCountDto> Statuses);

/// <summary>
/// Validated filters of the staff order list and its summary. <c>search</c>: part of the order number; <c>status</c>: one or more status
/// numbers, separated by commas or repeated; <c>from</c> (inclusive) and <c>to</c> (exclusive): ISO 8601 times with <c>Z</c> or an offset,
/// compared with the time the order was placed; <c>shopId</c>: for administrators only. Anything else is <c>400 orders_query_invalid</c>.
/// </summary>
public sealed partial record StaffOrderFilter
{
    public const string InvalidCode = "orders_query_invalid";
    /// <summary>Length of <c>orders.OrderNumber</c>.</summary>
    public const int SearchMaxLength = 32;

    /// <summary>Part of the order number. Only letters, digits and hyphens, so it holds no wildcard.</summary>
    public string? Search { get; }
    /// <summary>Empty for every status.</summary>
    public IReadOnlyList<OrderStatus> Statuses { get; }
    public DateTimeOffset? From { get; }
    public DateTimeOffset? To { get; }
    /// <summary>Only administrators choose a shop. For a shop owner the shop of the route counts, never this.</summary>
    public Guid? ShopId { get; }

    private StaffOrderFilter(string? search, IReadOnlyList<OrderStatus> statuses, DateTimeOffset? from, DateTimeOffset? to, Guid? shopId)
    {
        Search = search;
        Statuses = statuses;
        From = from;
        To = to;
        ShopId = shopId;
    }

    public static StaffOrderFilter Create(string? search = null, IEnumerable<string?>? statuses = null, string? from = null, string? to = null, string? shopId = null)
    {
        // No message repeats what was sent: a search may be anything that somebody has pasted, also a phone number.
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var text = string.IsNullOrWhiteSpace(search) ? null : search.Trim();
        if (text is not null && !OrderNumberPart().IsMatch(text))
            errors["search"] = [$"Enter part of an order number: at most {SearchMaxLength} letters, digits and hyphens."];

        var chosen = new SortedSet<OrderStatus>();
        foreach (var code in (statuses ?? []).SelectMany(value => (value ?? string.Empty).Split(',')).Select(code => code.Trim()).Where(code => code.Length > 0))
        {
            if (int.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && Enum.IsDefined((OrderStatus)number)) chosen.Add((OrderStatus)number);
            else errors["status"] = [$"Unknown order status. Choose from: {string.Join(", ", Enum.GetValues<OrderStatus>().Select(status => $"{(int)status} ({status})"))}."];
        }

        var start = Time(errors, "from", from);
        var end = Time(errors, "to", to);
        if (start >= end) errors["to"] = ["The end must be later than the start."];

        Guid? shop = null;
        if (!string.IsNullOrWhiteSpace(shopId))
        {
            if (Guid.TryParse(shopId.Trim(), out var id)) shop = id;
            else errors["shopId"] = ["Enter a shop id."];
        }

        if (errors.Count > 0) throw new OrderActionException(InvalidCode, 400, "Some fields are invalid.", errors: errors);
        return new StaffOrderFilter(text, chosen.ToArray(), start, end, shop);
    }

    /// <summary>An exact moment: a local time without an offset would depend on the server's time zone. The same rule as for stock movements.</summary>
    private static DateTimeOffset? Time(Dictionary<string, string[]> errors, string field, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value.Trim();
        if (ExplicitOffset().IsMatch(text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return parsed.ToUniversalTime();
        errors[field] = ["Enter a date and time with Z or an offset, for example 2026-12-16T00:00:00+05:30."];
        return null;
    }

    [GeneratedRegex(@"\A[A-Za-z0-9-]{1,32}\z", RegexOptions.CultureInvariant)]
    private static partial Regex OrderNumberPart();

    [GeneratedRegex(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}(:[0-9]{2}(\.[0-9]{1,7})?)?(Z|[+-][0-9]{2}:[0-9]{2})\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ExplicitOffset();
}

/// <summary>One page of the staff order list, newest order first, then by id, so that pages never overlap.</summary>
public sealed record StaffOrderListQuery
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;

    public StaffOrderFilter Filter { get; }
    public int Page { get; }
    public int PageSize { get; }
    public int Skip => (Page - 1) * PageSize;

    private StaffOrderListQuery(StaffOrderFilter filter, int page, int pageSize)
    {
        Filter = filter;
        Page = page;
        PageSize = pageSize;
    }

    public static StaffOrderListQuery Create(StaffOrderFilter filter, int page = 1, int pageSize = DefaultPageSize)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (page < 1 || pageSize is < 1 or > MaxPageSize)
            throw new OrderActionException(StaffOrderFilter.InvalidCode, 400, $"Use page >= 1 and pageSize between 1 and {MaxPageSize}.");
        if (!Paging.OffsetFits(page, pageSize))
            throw new OrderActionException(StaffOrderFilter.InvalidCode, 400, Paging.PageTooLargeMessage);
        return new StaffOrderListQuery(filter, page, pageSize);
    }
}

/// <summary>Finds orders for staff. Reads only. One order is read, and changed, through <see cref="IOrderActionService"/>.</summary>
public interface IStaffOrderQueryService
{
    /// <summary>Administrators: every shop, or the one of the filter. Shop owners: only the shop of the route, which must be theirs.</summary>
    Task<StaffOrderPage> ListAsync(OrderActionAccess access, StaffOrderListQuery query, CancellationToken cancellationToken = default);

    /// <summary>The number of orders per status, with the same access and filters as the list. A chosen status is not applied.</summary>
    Task<StaffOrderSummaryDto> SummarizeAsync(OrderActionAccess access, StaffOrderFilter filter, CancellationToken cancellationToken = default);
}

public sealed class StaffOrderQueryService(IStaffOrderReadStore reads) : IStaffOrderQueryService
{
    public async Task<StaffOrderPage> ListAsync(OrderActionAccess access, StaffOrderListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var shopId = await ShopScopeAsync(access, query.Filter, cancellationToken);
        var (items, totalCount) = await reads.ListAsync(query, shopId, cancellationToken);
        return new StaffOrderPage(items, query.Page, query.PageSize, totalCount);
    }

    public async Task<StaffOrderSummaryDto> SummarizeAsync(OrderActionAccess access, StaffOrderFilter filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var counts = await reads.CountByStatusAsync(filter, await ShopScopeAsync(access, filter, cancellationToken), cancellationToken);
        return new StaffOrderSummaryDto(counts.Values.Sum(),
            Enum.GetValues<OrderStatus>().Select(status => new StaffOrderStatusCountDto(status, counts.GetValueOrDefault(status))).ToArray());
    }

    /// <summary>The only shop whose orders may be read, or null for every shop, which only an administrator gets.</summary>
    private async Task<Guid?> ShopScopeAsync(OrderActionAccess access, StaffOrderFilter filter, CancellationToken cancellationToken)
    {
        await OrderActionService.RequireReadAccessAsync(access, reads, cancellationToken);
        return access.ActorType == OrderActorType.Admin ? filter.ShopId : access.RouteShopId ?? throw new InvalidOperationException("A shop owner reads the orders of one shop.");
    }
}
