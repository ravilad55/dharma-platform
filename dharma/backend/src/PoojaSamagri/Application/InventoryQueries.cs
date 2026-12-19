using System.Globalization;
using System.Text.RegularExpressions;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.PoojaSamagri.Application;

/// <summary>
/// The current stock of one product (<c>GET {scope}/inventory/{productId}</c>, doc 28 §10.3). For a product without opening stock
/// (<c>not_configured</c>) the unit, every quantity, the threshold, the time and the version are null, not 0: its stock is unknown.
/// </summary>
/// <param name="ProductId">The product.</param>
/// <param name="ProductName">Its current name.</param>
/// <param name="Sku">Its current SKU.</param>
/// <param name="ShopId">The product's shop.</param>
/// <param name="ShopName">The shop's current name.</param>
/// <param name="OnHand">Units on hand.</param>
/// <param name="Reserved">Units reserved for orders.</param>
/// <param name="Available">On hand minus reserved.</param>
/// <param name="Shortage">Reserved units known to be missing. 0 until the shortage workflow (M4) exists.</param>
/// <param name="Unit"><c>piece</c> or <c>pack</c>.</param>
/// <param name="StockStatus"><c>not_configured</c>, <c>shortage</c>, <c>out_of_stock</c>, <c>low_stock</c> or <c>in_stock</c> (doc 28 §3.4).</param>
/// <param name="LowStockThreshold">Null when no warning is wanted.</param>
/// <param name="TrackingMode"><c>none</c> until batch tracking (step 7) exists.</param>
/// <param name="UpdatedAtUtc">Time of the current version.</param>
/// <param name="Version">The value a stock count sends in <c>If-Match</c>; also the response's ETag.</param>
public sealed record InventoryItemDto(
    Guid ProductId,
    string ProductName,
    string Sku,
    Guid ShopId,
    string ShopName,
    int? OnHand,
    int? Reserved,
    int? Available,
    int? Shortage,
    string? Unit,
    string StockStatus,
    int? LowStockThreshold,
    string TrackingMode,
    DateTimeOffset? UpdatedAtUtc,
    string? Version);

/// <summary>
/// One ledger entry in the history of a product (<c>GET {scope}/inventory/{productId}/movements</c>, doc 28 §10.3 <c>MovementDto</c>).
/// <c>Type</c> is a movement type code, or <c>unknown</c> for a type this version does not know. <c>Actor</c> is <c>admin</c>,
/// <c>partner</c>, <c>customer</c>, <c>system</c> or <c>unknown</c>. <c>ActorName</c> is filled for administrators only, and only when an
/// administrator or a shop owner made the change: <b>no customer is ever named here</b> (doc 28-B §10.4). A shop owner sees an
/// administrator's change as made by "Dharma administrator" (doc 28 §12, D5). <c>OrderId</c> and <c>OrderNumber</c> are null except for the
/// movements of orders. Batches come with step 7.
/// </summary>
public sealed record InventoryMovementHistoryDto(
    Guid Id,
    int Number,
    string Type,
    string? Reason,
    int OnHandBefore,
    int OnHandDelta,
    int OnHandAfter,
    int ReservedDelta,
    int ReservedAfter,
    string? ReferenceNumber,
    string? Note,
    string Actor,
    string? ActorName,
    DateTimeOffset OccurredAtUtc,
    Guid? OrderId,
    string? OrderNumber);

/// <summary>
/// Validated filters of the movement history. <c>type</c>: one or more movement type codes, separated by commas or repeated;
/// <c>from</c> (inclusive) and <c>to</c> (exclusive): ISO 8601 times with <c>Z</c> or an offset; <c>includeReservations</c>: also the
/// movements that only hold or free units of an order (<c>reserved</c>, <c>released</c>), which are left out otherwise and cannot be chosen
/// as a type without it. Dispatches are always included (doc 28-B D4). Newest first. Anything else is <c>400 inventory_query_invalid</c>.
/// </summary>
public sealed partial record InventoryMovementQuery
{
    public const string InvalidCode = "inventory_query_invalid";

    public int Page { get; }
    public int PageSize { get; }
    /// <summary>Empty for every type.</summary>
    public IReadOnlySet<InventoryMovementType> Types { get; }
    public DateTimeOffset? From { get; }
    public DateTimeOffset? To { get; }
    public bool IncludeReservations { get; }
    public int Skip => (Page - 1) * PageSize;

    private InventoryMovementQuery(int page, int pageSize, IReadOnlySet<InventoryMovementType> types, DateTimeOffset? from, DateTimeOffset? to, bool includeReservations)
    {
        Page = page;
        PageSize = pageSize;
        Types = types;
        From = from;
        To = to;
        IncludeReservations = includeReservations;
    }

    private static readonly Dictionary<string, InventoryMovementType> TypesByCode =
        Enum.GetValues<InventoryMovementType>().ToDictionary(InventoryMovementTypeCodes.Of, StringComparer.OrdinalIgnoreCase);

    public static InventoryMovementQuery Create(int page = 1, int pageSize = 20, IEnumerable<string?>? types = null, string? from = null, string? to = null, bool includeReservations = false)
    {
        CatalogPaging.Validate(page, pageSize, search: null, InvalidCode);
        var errors = new FieldErrors(InvalidCode);
        var parsedTypes = new HashSet<InventoryMovementType>();
        var unknownType = false;
        foreach (var code in (types ?? []).SelectMany(value => (value ?? string.Empty).Split(',')).Select(code => code.Trim()).Where(code => code.Length > 0))
        {
            if (TypesByCode.TryGetValue(code, out var type)) parsedTypes.Add(type);
            else unknownType = true;
        }
        if (unknownType) errors.Add("type", $"Unknown movement type. Choose from: {string.Join(", ", TypesByCode.Values.Select(InventoryMovementTypeCodes.Of))}.");
        // An empty list would look as if nothing had been reserved (doc 28-B F5).
        if (!includeReservations && parsedTypes.Any(InventoryMovementTypeCodes.IsReservationOnly))
            errors.Add("type", "The types reserved and released need includeReservations=true.");
        var fromTime = Time(errors, "from", from);
        var toTime = Time(errors, "to", to);
        if (fromTime is { } start && toTime is { } end && start >= end) errors.Add("to", "The end must be later than the start.");
        errors.ThrowIfAny();
        return new InventoryMovementQuery(page, pageSize, parsedTypes, fromTime, toTime, includeReservations);
    }

    /// <summary>An exact moment: a local time without an offset would depend on the server's time zone.</summary>
    private static DateTimeOffset? Time(FieldErrors errors, string field, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value.Trim();
        if (ExplicitOffset().IsMatch(text)
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return parsed.ToUniversalTime();
        errors.Add(field, "Enter a date and time with Z or an offset, for example 2026-12-16T00:00:00+05:30.");
        return null;
    }

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?(Z|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ExplicitOffset();
}

/// <summary>A product with its shop and, if configured, its inventory record, as <see cref="IInventoryReadStore"/> reads it.</summary>
public sealed record InventoryItemView(
    Guid ProductId,
    string ProductName,
    string Sku,
    Guid ShopId,
    string ShopName,
    InventoryRecordView? Inventory);

/// <summary>The stored balance of a configured product.</summary>
public sealed record InventoryRecordView(int OnHand, int Reserved, InventoryUnit Unit, int? LowStockThreshold, DateTimeOffset VersionUtc);

/// <summary>
/// A stored movement. <c>Type</c> and <c>ActorType</c> are null when this version does not know the stored value. <c>ActorName</c> is read
/// only when it was asked for, and only for staff.
/// </summary>
public sealed record InventoryMovementView(
    Guid Id,
    int Number,
    InventoryMovementType? Type,
    string? Reason,
    int OnHandBefore,
    int OnHandDelta,
    int OnHandAfter,
    int ReservedDelta,
    int ReservedAfter,
    string? ReferenceNumber,
    string? Note,
    InventoryActorType? ActorType,
    string? ActorName,
    DateTimeOffset OccurredAtUtc,
    Guid? OrderId = null,
    string? OrderNumber = null);

/// <summary>Reads inventory for the staff endpoints. Never writes, never locks: a read sees the last committed state.</summary>
public interface IInventoryReadStore
{
    /// <summary>One query: the product, its shop and its inventory record if there is one. Null if the product does not exist.</summary>
    Task<InventoryItemView?> GetItemAsync(Guid productId, CancellationToken cancellationToken = default);

    /// <summary>
    /// One page of the product's movements, newest first (by movement number, which is unique per product), with the total. A bounded
    /// number of queries whatever the page size. Reserved and released units are left out, also from the total, unless the query includes
    /// them. <paramref name="includeActorNames"/> joins the users once for the whole page; a customer's name is never read.
    /// </summary>
    Task<PagedResult<InventoryMovementView>> ListMovementsAsync(Guid productId, InventoryMovementQuery query, bool includeActorNames, CancellationToken cancellationToken = default);
}

public interface IInventoryQueryService
{
    /// <summary>The current stock of a product, also of one without opening stock.</summary>
    /// <param name="access">An administrator (any shop), or a shop owner with the shop of the route.</param>
    /// <param name="productId">The product of the route.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="CatalogAdminException">404 <c>shop_not_found</c> (an owner's route names a shop they do not own) or <c>product_not_found</c>. Not audited.</exception>
    Task<InventoryItemDto> GetAsync(ProductAccess access, Guid productId, CancellationToken cancellationToken = default);

    /// <summary>The ledger of a product, newest first. Empty for a product without opening stock.</summary>
    /// <exception cref="CatalogAdminException">404 as for <see cref="GetAsync"/>. Not audited.</exception>
    Task<PagedResult<InventoryMovementHistoryDto>> ListMovementsAsync(ProductAccess access, Guid productId, InventoryMovementQuery query, CancellationToken cancellationToken = default);
}

/// <summary>
/// The inventory reads of the staff endpoints. Access is decided here: an owner's route shop must be theirs, and the product must belong to
/// it; either refusal is a plain 404, so other shops cannot be probed. Reads are not audited and take no locks (doc 28 §12).
/// </summary>
public sealed class InventoryQueryService(IInventoryReadStore store, IShopStore shops) : IInventoryQueryService
{
    public async Task<InventoryItemDto> GetAsync(ProductAccess access, Guid productId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        var item = await VisibleItemAsync(access, productId, cancellationToken);
        if (item.Inventory is not { } inventory)
            return new InventoryItemDto(item.ProductId, item.ProductName, item.Sku, item.ShopId, item.ShopName,
                null, null, null, null, null, StockStatusCodes.NotConfigured, null, TrackingModes.None, null, null);

        const int shortage = 0; // No shortage cases before M4 (doc 28 §8).
        var available = inventory.OnHand - inventory.Reserved;
        return new InventoryItemDto(item.ProductId, item.ProductName, item.Sku, item.ShopId, item.ShopName,
            inventory.OnHand, inventory.Reserved, available, shortage, InventoryUnitCodes.Of(inventory.Unit),
            StockStatusCodes.Of(shortage, available, inventory.LowStockThreshold), inventory.LowStockThreshold, TrackingModes.None,
            inventory.VersionUtc, EntityVersion.Of(inventory.VersionUtc));
    }

    public async Task<PagedResult<InventoryMovementHistoryDto>> ListMovementsAsync(ProductAccess access, Guid productId, InventoryMovementQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(query);
        await VisibleItemAsync(access, productId, cancellationToken);
        // The administrator's identity is shown only to administrators (D5); owners never get a name, not even their own. Nobody gets a
        // customer's: the store does not read it, and it would not pass here either.
        var page = await store.ListMovementsAsync(productId, query, includeActorNames: access.IsAdministrator, cancellationToken);
        return new PagedResult<InventoryMovementHistoryDto>(page.Items.Select(movement => new InventoryMovementHistoryDto(
                movement.Id, movement.Number, movement.Type is { } type ? InventoryMovementTypeCodes.Of(type) : InventoryMovementTypeCodes.Unknown, movement.Reason,
                movement.OnHandBefore, movement.OnHandDelta, movement.OnHandAfter, movement.ReservedDelta, movement.ReservedAfter,
                movement.ReferenceNumber, movement.Note, movement.ActorType is { } actor ? InventoryActorTypeCodes.Of(actor) : InventoryActorTypeCodes.Unknown,
                access.IsAdministrator && InventoryActorTypeCodes.MayBeNamed(movement.ActorType) ? movement.ActorName : null, movement.OccurredAtUtc,
                movement.OrderId, movement.OrderNumber)).ToArray(),
            query.Page, query.PageSize, page.TotalCount);
    }

    /// <summary>The product if the caller may see it; otherwise the same 404 as for a missing one.</summary>
    private async Task<InventoryItemView> VisibleItemAsync(ProductAccess access, Guid productId, CancellationToken cancellationToken)
    {
        if (access.OwnerShopId is { } shopId)
        {
            var shop = await shops.GetShopAsync(shopId, cancellationToken);
            // Dharma-operated shops have no owner, so no owner passes here (doc 28 §12).
            if (shop?.OwnerUserId is not { } owner || owner != access.Actor.UserId || owner == Guid.Empty)
                throw new CatalogAdminException("shop_not_found", 404, "The shop was not found.");
        }
        var item = await store.GetItemAsync(productId, cancellationToken);
        if (item is null || (access.OwnerShopId is { } ownShop && item.ShopId != ownShop))
            throw new CatalogAdminException("product_not_found", 404, "The product was not found.");
        return item;
    }
}

/// <summary>Stock status codes, calculated and never stored; the first matching rule applies (doc 28 §3.4).</summary>
public static class StockStatusCodes
{
    public const string NotConfigured = "not_configured";
    public const string Shortage = "shortage";
    public const string OutOfStock = "out_of_stock";
    public const string LowStock = "low_stock";
    public const string InStock = "in_stock";

    public static string Of(int shortage, int available, int? lowStockThreshold) =>
        shortage > 0 ? Shortage
        : available <= 0 ? OutOfStock
        : lowStockThreshold is { } threshold && available <= threshold ? LowStock
        : InStock;
}

/// <summary>Batch tracking modes. Only <c>none</c> exists until step 7.</summary>
public static class TrackingModes
{
    public const string None = "none";
}
