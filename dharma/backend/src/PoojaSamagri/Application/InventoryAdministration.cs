using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.PoojaSamagri.Application;

/// <summary>
/// The first stock of a product. <c>Unit</c> (<c>piece</c> or <c>pack</c>) and <c>Quantity</c> are required; 0 is allowed, but has to be
/// entered. The numbers are decimals so that a fraction arrives here and is refused: an integer field would leave that to the caller.
/// </summary>
public sealed record OpeningStockInput(string? Unit, decimal? Quantity, decimal? LowStockThreshold = null, string? Note = null);

/// <summary>
/// Goods that arrived. <c>Quantity</c> is required and at least 1; a decimal for the same reason as in <see cref="OpeningStockInput"/>.
/// <c>ReferenceNumber</c> is the number of the supplier's bill or delivery note.
/// </summary>
public sealed record StockReceiptInput(decimal? Quantity, string? ReferenceNumber = null, string? Note = null);

/// <summary>
/// A correction of the recorded stock. <c>QuantityChange</c> adds (above 0) or removes units and is never 0. <c>Reason</c> must fit the
/// direction (doc 28 §6.2); <c>other</c> and <c>entry_error</c> need a note.
/// </summary>
public sealed record StockAdjustmentInput(decimal? QuantityChange, string? Reason, string? Note = null);

/// <summary>
/// Units that are no longer usable. <c>Type</c> is <c>damage</c> or <c>wastage</c>, and <c>Reason</c> must fit it (doc 28 §6.2).
/// <c>Quantity</c> is the number of units removed, at least 1.
/// </summary>
public sealed record StockWriteOffInput(string? Type, decimal? Quantity, string? Reason, string? Note = null);

/// <summary>
/// The number of units a person counted on the shelf, in the product's own unit; 0 if the shelf is empty. The system's quantity is never
/// sent: it is read under the row lock. A difference needs a note (doc 28 §6.3).
/// </summary>
public sealed record StockCountInput(decimal? CountedQuantity, string? Note = null);

/// <summary>One ledger entry, as the answer to a stock change. <c>Type</c>, <c>Reason</c> and <c>Actor</c> are lower-case codes.</summary>
public sealed record InventoryMovementDto(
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
    string Actor);

/// <summary>
/// What opening stock saved. Holds only facts that can never change, so a repeated request gets an equal answer, also after later
/// movements. The unit is left out because it can still be corrected; names, SKU and stock status for the same reason.
/// </summary>
/// <param name="ProductId">The product.</param>
/// <param name="ShopId">The shop of the product.</param>
/// <param name="OnHand">Units on hand after the operation.</param>
/// <param name="Reserved">Reserved units after the operation.</param>
/// <param name="Available">On hand minus reserved.</param>
/// <param name="LowStockThreshold">As requested, not as it is now. The request fingerprint contains it, so a repetition has the same one.</param>
/// <param name="UpdatedAtUtc">Time of the operation.</param>
/// <param name="Version">The first version of the inventory record.</param>
/// <param name="Movements">The one movement with the number 1.</param>
public sealed record OpeningStockDto(
    Guid ProductId,
    Guid ShopId,
    int OnHand,
    int Reserved,
    int Available,
    int? LowStockThreshold,
    DateTimeOffset UpdatedAtUtc,
    string Version,
    IReadOnlyList<InventoryMovementDto> Movements);

/// <summary>
/// What a change of configured stock saved. Holds only recorded facts, for the same reason as <see cref="OpeningStockDto"/>.
/// The low-stock threshold is left out too: it is not part of the request and can change later.
/// </summary>
/// <param name="ProductId">The product.</param>
/// <param name="ShopId">The shop of the product.</param>
/// <param name="OnHand">Units on hand after the operation.</param>
/// <param name="Reserved">Reserved units after the operation.</param>
/// <param name="Available">On hand minus reserved.</param>
/// <param name="UpdatedAtUtc">Time of the operation.</param>
/// <param name="Version">The version of the inventory record after the operation.</param>
/// <param name="Movements">What was written to the ledger.</param>
public sealed record StockChangeDto(
    Guid ProductId,
    Guid ShopId,
    int OnHand,
    int Reserved,
    int Available,
    DateTimeOffset UpdatedAtUtc,
    string Version,
    IReadOnlyList<InventoryMovementDto> Movements);

/// <summary>One recorded stock count, as the answer to it.</summary>
/// <param name="Id">The count record.</param>
/// <param name="ExpectedQuantity">Units on hand according to the system, read under the row lock.</param>
/// <param name="CountedQuantity">Units counted, which are now on hand.</param>
/// <param name="Difference">Counted minus expected: above 0 adds units, below 0 removes them, 0 changed nothing.</param>
/// <param name="Note">As recorded.</param>
public sealed record StockCountRecordDto(Guid Id, int ExpectedQuantity, int CountedQuantity, int Difference, string? Note);

/// <summary>
/// What a stock count saved. Holds only recorded facts, for the same reason as <see cref="OpeningStockDto"/>. Without a difference
/// <see cref="Movements"/> is empty and the version is the one the count was made against, because nothing changed.
/// </summary>
/// <param name="ProductId">The product.</param>
/// <param name="ShopId">The shop of the product.</param>
/// <param name="OnHand">Units on hand after the count: the counted quantity.</param>
/// <param name="Reserved">Reserved units, which a count never changes.</param>
/// <param name="Available">On hand minus reserved.</param>
/// <param name="UpdatedAtUtc">Time of the version after the count.</param>
/// <param name="Version">The version of the inventory record after the count.</param>
/// <param name="Movements">The one <c>adjustment</c> with the reason <c>stock_count</c>, or none without a difference.</param>
/// <param name="Count">The count record.</param>
public sealed record StockCountDto(
    Guid ProductId,
    Guid ShopId,
    int OnHand,
    int Reserved,
    int Available,
    DateTimeOffset UpdatedAtUtc,
    string Version,
    IReadOnlyList<InventoryMovementDto> Movements,
    StockCountRecordDto Count);

public interface IInventoryAdministrationService
{
    /// <summary>
    /// Enters the first stock of a product, which configures its inventory. Possible once per product.
    /// </summary>
    /// <param name="access">An administrator, or a shop owner with the shop of the route.</param>
    /// <param name="productId">The product of the route.</param>
    /// <param name="input">What the person entered.</param>
    /// <param name="idempotencyKey">
    /// The <c>Idempotency-Key</c> header, required. There is no <c>If-Match</c>: the product has no inventory version yet.
    /// </param>
    /// <param name="cancellationToken">Cancels until the commit starts.</param>
    /// <exception cref="CatalogAdminException">
    /// 400 <c>inventory_invalid</c> or <c>idempotency_key_invalid</c>; 404 <c>shop_not_found</c> or <c>product_not_found</c>;
    /// 409 <c>inventory_already_configured</c>, <c>idempotency_conflict</c> or <c>inventory_busy</c>; 503 <c>inventory_outcome_unknown</c>.
    /// </exception>
    Task<OpeningStockDto> OpenStockAsync(ProductAccess access, Guid productId, OpeningStockInput input, string? idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds goods that arrived to the stock of a configured product. Never configures a product: opening stock comes first.
    /// </summary>
    /// <param name="access">An administrator, or a shop owner with the shop of the route.</param>
    /// <param name="productId">The product of the route.</param>
    /// <param name="input">What the person entered.</param>
    /// <param name="idempotencyKey">
    /// The <c>Idempotency-Key</c> header, required. There is no <c>If-Match</c>: two people may each record a delivery, and both are right.
    /// </param>
    /// <param name="cancellationToken">Cancels until the commit starts.</param>
    /// <exception cref="CatalogAdminException">
    /// 400 <c>inventory_invalid</c>, also if too many units would be on hand, or <c>idempotency_key_invalid</c>; 404 <c>shop_not_found</c> or
    /// <c>product_not_found</c>; 409 <c>inventory_not_configured</c>, <c>idempotency_conflict</c> or <c>inventory_busy</c>;
    /// 503 <c>inventory_outcome_unknown</c>.
    /// </exception>
    Task<StockChangeDto> ReceiveStockAsync(ProductAccess access, Guid productId, StockReceiptInput input, string? idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Corrects the recorded stock of a configured product, up or down, with a reason. Never takes the stock below the units reserved
    /// for orders, and never configures a product.
    /// </summary>
    /// <param name="access">An administrator, or a shop owner with the shop of the route.</param>
    /// <param name="productId">The product of the route.</param>
    /// <param name="input">What the person entered.</param>
    /// <param name="idempotencyKey">The <c>Idempotency-Key</c> header, required. There is no <c>If-Match</c>: it adds or removes units (doc 28 §10.1).</param>
    /// <param name="cancellationToken">Cancels until the commit starts.</param>
    /// <exception cref="CatalogAdminException">
    /// 400 <c>inventory_invalid</c>, also if too many units would be on hand, or <c>idempotency_key_invalid</c>; 404 <c>shop_not_found</c> or
    /// <c>product_not_found</c>; 409 <c>inventory_not_configured</c>, <c>quantity_exceeds_stock</c>, <c>idempotency_conflict</c> or
    /// <c>inventory_busy</c>; 503 <c>inventory_outcome_unknown</c>.
    /// </exception>
    Task<StockChangeDto> AdjustStockAsync(ProductAccess access, Guid productId, StockAdjustmentInput input, string? idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes damaged or wasted units from the stock of a configured product. Never removes units reserved for orders.
    /// </summary>
    /// <param name="access">An administrator, or a shop owner with the shop of the route.</param>
    /// <param name="productId">The product of the route.</param>
    /// <param name="input">What the person entered.</param>
    /// <param name="idempotencyKey">The <c>Idempotency-Key</c> header, required. There is no <c>If-Match</c>: it removes units (doc 28 §10.1).</param>
    /// <param name="cancellationToken">Cancels until the commit starts.</param>
    /// <exception cref="CatalogAdminException">
    /// 400 <c>inventory_invalid</c> or <c>idempotency_key_invalid</c>; 404 <c>shop_not_found</c> or <c>product_not_found</c>;
    /// 409 <c>inventory_not_configured</c>, <c>quantity_exceeds_stock</c>, <c>idempotency_conflict</c> or <c>inventory_busy</c>;
    /// 503 <c>inventory_outcome_unknown</c>.
    /// </exception>
    Task<StockChangeDto> WriteOffStockAsync(ProductAccess access, Guid productId, StockWriteOffInput input, string? idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records a physical count of a configured product and sets the stock to it. A difference is reconciled by one <c>adjustment</c> with
    /// the reason <c>stock_count</c>; a count without a difference is recorded too, but changes neither stock nor version. Never counts
    /// below the units reserved for orders.
    /// </summary>
    /// <param name="access">An administrator, or a shop owner with the shop of the route.</param>
    /// <param name="productId">The product of the route.</param>
    /// <param name="input">What the person counted.</param>
    /// <param name="ifMatch">
    /// The <c>If-Match</c> header, required: the version of the stock the person counted against (doc 28 §10.1). Compared after the
    /// request key, so a repeated count gets its first answer even when the stock has changed since.
    /// </param>
    /// <param name="idempotencyKey">The <c>Idempotency-Key</c> header, required.</param>
    /// <param name="cancellationToken">Cancels until the commit starts.</param>
    /// <exception cref="CatalogAdminException">
    /// 400 <c>inventory_invalid</c> or <c>idempotency_key_invalid</c>; 404 <c>shop_not_found</c> or <c>product_not_found</c>;
    /// 409 <c>inventory_not_configured</c>, <c>quantity_exceeds_stock</c>, <c>idempotency_conflict</c> or <c>inventory_busy</c>;
    /// 412 <c>version_mismatch</c>; 428 <c>precondition_required</c>; 503 <c>inventory_outcome_unknown</c>.
    /// </exception>
    Task<StockCountDto> CountStockAsync(ProductAccess access, Guid productId, StockCountInput input, string? ifMatch, string? idempotencyKey, CancellationToken cancellationToken = default);
}

/// <summary>
/// What staff do with the stock of a product. Callers must have passed the AdminOnly or PoojaShopOnly policy; whether an owner owns the
/// shop is decided under its row lock. Validates, decides and describes the result. Locks, repetitions, duplicate requests and audit are
/// the business of <see cref="InventoryTransactionRunner"/>, the only way from here to the inventory tables.
/// </summary>
public sealed class InventoryAdministrationService(InventoryTransactionRunner runner, IProductAdminStore products) : IInventoryAdministrationService
{
    private const string InvalidCode = "inventory_invalid";

    private static readonly IReadOnlySet<string> AnyAdjustmentReason =
        new HashSet<string>(InventoryReasons.ForAdjustment(1).Concat(InventoryReasons.ForAdjustment(-1)), StringComparer.Ordinal);
    private static readonly IReadOnlySet<string> AnyWriteOffReason =
        new HashSet<string>(InventoryReasons.ForWriteOff(InventoryMovementType.Damage).Concat(InventoryReasons.ForWriteOff(InventoryMovementType.Wastage)), StringComparer.Ordinal);

    public async Task<OpeningStockDto> OpenStockAsync(ProductAccess access, Guid productId, OpeningStockInput input, string? idempotencyKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(input);
        // Fingerprint, balance and movement are all made from these values, so they cannot differ from each other.
        var (unit, quantity, lowStockThreshold, note) = Validate(input);
        var shopId = await ShopOfAsync(access, productId, cancellationToken);
        var command = new InventoryCommand(access.Actor, ActorTypeOf(access), shopId, productId,
            InventoryOperation.OpeningStock, idempotencyKey, InventoryRequestFingerprint.OpeningStock(shopId, productId, unit, quantity, lowStockThreshold, note));

        var result = await runner.RunAsync(command, transaction =>
        {
            if (InventoryStock.Open(transaction.Balance, quantity).Change is not { } change)
                throw new CatalogAdminException("inventory_already_configured", 409, "Opening stock was already entered for this product. It can be entered only once.", audited: true);
            RequireNote(access, transaction.Shop, change, note);
            transaction.Record(change, new InventoryConfiguration(unit, lowStockThreshold), note: note);
        }, cancellationToken);

        return new OpeningStockDto(productId, shopId, result.OnHand, result.Reserved, result.OnHand - result.Reserved, lowStockThreshold,
            result.VersionUtc, EntityVersion.Of(result.VersionUtc), [ToDto(result.Recording.Movement!)]);
    }

    public async Task<StockChangeDto> ReceiveStockAsync(ProductAccess access, Guid productId, StockReceiptInput input, string? idempotencyKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(input);
        var (quantity, referenceNumber, note) = Validate(input);
        var shopId = await ShopOfAsync(access, productId, cancellationToken);
        return await ChangeStockAsync(access, productId, shopId, InventoryOperation.Receipt, idempotencyKey,
            InventoryRequestFingerprint.Receipt(shopId, productId, quantity, referenceNumber, note),
            balance => InventoryStock.Receive(balance, quantity), "quantity", referenceNumber, note, cancellationToken);
    }

    public async Task<StockChangeDto> AdjustStockAsync(ProductAccess access, Guid productId, StockAdjustmentInput input, string? idempotencyKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(input);
        var (quantityChange, reason, note) = Validate(input);
        var shopId = await ShopOfAsync(access, productId, cancellationToken);
        return await ChangeStockAsync(access, productId, shopId, InventoryOperation.Adjustment, idempotencyKey,
            InventoryRequestFingerprint.Adjustment(shopId, productId, quantityChange, reason, note),
            balance => InventoryStock.Adjust(balance, quantityChange, reason), "quantityChange", referenceNumber: null, note, cancellationToken);
    }

    public async Task<StockChangeDto> WriteOffStockAsync(ProductAccess access, Guid productId, StockWriteOffInput input, string? idempotencyKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(input);
        var (type, quantity, reason, note) = Validate(input);
        var shopId = await ShopOfAsync(access, productId, cancellationToken);
        return await ChangeStockAsync(access, productId, shopId, InventoryOperation.WriteOff, idempotencyKey,
            InventoryRequestFingerprint.WriteOff(shopId, productId, type, quantity, reason, note),
            balance => InventoryStock.WriteOff(balance, type, quantity, reason), "quantity", referenceNumber: null, note, cancellationToken);
    }

    public async Task<StockCountDto> CountStockAsync(ProductAccess access, Guid productId, StockCountInput input, string? ifMatch, string? idempotencyKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(input);
        CategoryAdministrationService.RequireIfMatch(ifMatch);
        var (counted, note) = Validate(input);
        var shopId = await ShopOfAsync(access, productId, cancellationToken);
        var command = new InventoryCommand(access.Actor, ActorTypeOf(access), shopId, productId,
            InventoryOperation.StockCount, idempotencyKey, InventoryRequestFingerprint.StockCount(shopId, productId, counted, note));

        // The runner has looked up the key before this runs, so a repeated count is answered before its version is compared (doc 28 §13.2).
        var result = await runner.RunAsync(command, transaction =>
        {
            if (transaction.Inventory is not { } inventory) throw NotConfigured();
            if (!EntityVersion.Matches(ifMatch, inventory.VersionUtc))
                throw new CatalogAdminException("version_mismatch", 412, "The stock of this product was changed by someone else. Reload it, count again and try again.", audited: true);
            // Calculated once, from the balance read under the lock; the difference, the movement and the count record all come from it.
            var decision = InventoryStock.Count(inventory.Balance, counted);
            var change = decision.Refusal switch
            {
                null => decision.Change,
                // In step 2 a count below the reserved units is refused; from M4 it opens a shortage instead (doc 28 §6.5).
                StockRefusal.QuantityExceedsStock => throw new CatalogAdminException("quantity_exceeds_stock", 409,
                    $"The counted quantity cannot be lower than the {inventory.Balance.Reserved} units reserved for orders. Check the count, or the orders that hold these units.", audited: true),
                _ => throw new InvalidOperationException($"No answer for the refusal {decision.Refusal}.")
            };
            RequireNote(access, transaction.Shop, change, note);
            transaction.Record(change, countedQuantity: counted, note: note);
        }, cancellationToken);

        var count = result.Recording.Count!;
        return new StockCountDto(count.ProductId, count.ShopId, result.OnHand, result.Reserved, result.OnHand - result.Reserved,
            result.VersionUtc, EntityVersion.Of(result.VersionUtc), result.Recording.Movement is { } movement ? [ToDto(movement)] : [],
            new StockCountRecordDto(count.Id, count.ExpectedQuantity, count.CountedQuantity, count.CountedQuantity - count.ExpectedQuantity, count.Note));
    }

    /// <summary>
    /// Changes the stock of a configured product through the runner. <paramref name="decide"/> is the operation's rule in
    /// <see cref="InventoryStock"/>, applied to the balance read under the lock.
    /// </summary>
    private async Task<StockChangeDto> ChangeStockAsync(ProductAccess access, Guid productId, Guid shopId, InventoryOperation operation, string? idempotencyKey,
        string fingerprint, Func<StockBalance?, StockDecision> decide, string quantityField, string? referenceNumber, string? note, CancellationToken cancellationToken)
    {
        var command = new InventoryCommand(access.Actor, ActorTypeOf(access), shopId, productId, operation, idempotencyKey, fingerprint);

        var result = await runner.RunAsync(command, transaction =>
        {
            var change = Accepted(decide(transaction.Balance), transaction.Balance, quantityField);
            RequireNote(access, transaction.Shop, change, note);
            transaction.Record(change, referenceNumber: referenceNumber, note: note);
        }, cancellationToken);

        return new StockChangeDto(productId, shopId, result.OnHand, result.Reserved, result.OnHand - result.Reserved,
            result.VersionUtc, EntityVersion.Of(result.VersionUtc), [ToDto(result.Recording.Movement!)]);
    }

    private static InventoryActorType ActorTypeOf(ProductAccess access) => access.IsAdministrator ? InventoryActorType.Admin : InventoryActorType.Partner;

    /// <summary>The change to record, or the answer for the person who cannot make it.</summary>
    private static StockChange Accepted(StockDecision decision, StockBalance? balance, string quantityField)
    {
        switch (decision.Refusal)
        {
            case null:
                return decision.Change!;
            case StockRefusal.NotConfigured:
                throw NotConfigured();
            case StockRefusal.AboveMaximum:
                // Answered like a quantity that is too large by itself, but audited: the quantity is valid, and the current stock refuses it.
                throw new CatalogAdminException(InvalidCode, 400, "Some fields are invalid.", audited: true, errors: new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    [quantityField] = [$"At most {InventoryRules.MaxQuantity} units can be on hand, and {balance!.Value.OnHand} already are."]
                });
            case StockRefusal.QuantityExceedsStock:
                // In step 2 units reserved for orders are never removed; the shortage workflow that could take them comes with M4 (doc 28 §6.5, §8).
                var (onHand, reserved, available) = (balance!.Value.OnHand, balance.Value.Reserved, balance.Value.Available);
                throw new CatalogAdminException("quantity_exceeds_stock", 409, reserved == 0
                    ? $"Only {onHand} units are on hand."
                    : $"At most {available} units can be removed: {onHand} are on hand, and {reserved} of them are reserved for orders.", audited: true);
            default:
                throw new InvalidOperationException($"No answer for the refusal {decision.Refusal}.");
        }
    }

    private static CatalogAdminException NotConfigured() =>
        new("inventory_not_configured", 409, "This product has no opening stock yet. Enter the opening stock first.", audited: true);

    /// <summary>
    /// The shop of the route. The administrators' routes name none, so it is read from the product; the transaction checks it again.
    /// </summary>
    private async Task<Guid> ShopOfAsync(ProductAccess access, Guid productId, CancellationToken cancellationToken) =>
        access.OwnerShopId
        ?? (await products.GetProductAsync(productId, cancellationToken))?.ShopId
        ?? throw new CatalogAdminException("product_not_found", 404, "The product was not found.");

    private static (InventoryUnit Unit, int Quantity, int? LowStockThreshold, string? Note) Validate(OpeningStockInput input)
    {
        var errors = new FieldErrors(InvalidCode);
        if (!InventoryUnitCodes.TryParse(input.Unit, out var unit)) errors.Add("unit", "Choose piece or pack.");
        // Missing is not 0: nobody starts with an empty shelf by accident.
        var quantity = Quantity(errors, "quantity", input.Quantity, InventoryRules.IsValidOpeningQuantity, "Quantity is required. Enter 0 if there is no stock yet.", Range(0));
        var lowStockThreshold = LowStockThreshold(errors, input.LowStockThreshold);
        var note = Note(errors, input.Note);
        errors.ThrowIfAny();
        return (unit, quantity, lowStockThreshold, note);
    }

    private static (int Quantity, string? ReferenceNumber, string? Note) Validate(StockReceiptInput input)
    {
        var errors = new FieldErrors(InvalidCode);
        var quantity = Quantity(errors, "quantity", input.Quantity, InventoryRules.IsValidUnitCount, "Quantity is required.", Range(1));
        // Not checked for contact details: many bill numbers have as many digits as a phone number.
        var referenceNumber = errors.OptionalText("referenceNumber", input.ReferenceNumber, InventoryRules.ReferenceNumberMaxLength, "Reference number");
        var note = Note(errors, input.Note);
        errors.ThrowIfAny();
        return (quantity, referenceNumber, note);
    }

    private static (int QuantityChange, string Reason, string? Note) Validate(StockAdjustmentInput input)
    {
        var errors = new FieldErrors(InvalidCode);
        var change = Quantity(errors, "quantityChange", input.QuantityChange, InventoryRules.IsValidAdjustment,
            "Quantity change is required.", $"Enter a number from -{InventoryRules.MaxQuantity} to {InventoryRules.MaxQuantity}, but not 0.");
        // The direction decides which reasons fit. Without a valid change, any adjustment reason is accepted here.
        var reason = Reason(errors, input.Reason, InventoryRules.IsValidAdjustment(change)
            ? InventoryReasons.ForAdjustment(change)
            : AnyAdjustmentReason);
        var note = Note(errors, input.Note);
        errors.ThrowIfAny();
        return (change, reason, note);
    }

    private static (InventoryMovementType Type, int Quantity, string Reason, string? Note) Validate(StockWriteOffInput input)
    {
        var errors = new FieldErrors(InvalidCode);
        var type = WriteOffType(input.Type);
        if (type is null) errors.Add("type", "Choose damage or wastage.");
        var quantity = Quantity(errors, "quantity", input.Quantity, InventoryRules.IsValidUnitCount, "Quantity is required.", Range(1));
        // The type decides which reasons fit. Without a valid type, any write-off reason is accepted here.
        var reason = Reason(errors, input.Reason, type is { } known
            ? InventoryReasons.ForWriteOff(known)
            : AnyWriteOffReason);
        var note = Note(errors, input.Note);
        errors.ThrowIfAny();
        return (type.GetValueOrDefault(), quantity, reason, note);
    }

    private static (int CountedQuantity, string? Note) Validate(StockCountInput input)
    {
        var errors = new FieldErrors(InvalidCode);
        // Missing is not 0: an empty shelf is counted as 0 on purpose.
        var counted = Quantity(errors, "countedQuantity", input.CountedQuantity, InventoryRules.IsValidCountedQuantity, "Counted quantity is required. Enter 0 if the shelf is empty.", Range(0));
        var note = Note(errors, input.Note);
        errors.ThrowIfAny();
        return (counted, note);
    }

    /// <summary><c>damage</c> or <c>wastage</c>, ignoring case and surrounding spaces; the only movement types of a write-off.</summary>
    private static InventoryMovementType? WriteOffType(string? value)
    {
        var code = value?.Trim().ToLowerInvariant();
        foreach (var type in new[] { InventoryMovementType.Damage, InventoryMovementType.Wastage })
            if (code == InventoryMovementTypeCodes.Of(type)) return type;
        return null;
    }

    private static string Reason(FieldErrors errors, string? value, IReadOnlySet<string> allowed)
    {
        if (InventoryReasons.TryParse(value, allowed, out var reason)) return reason;
        var choices = string.Join(", ", allowed.Order(StringComparer.Ordinal));
        errors.Add("reason", string.IsNullOrWhiteSpace(value) ? $"Reason is required. Choose one of: {choices}." : $"This reason does not fit. Choose one of: {choices}.");
        return string.Empty;
    }

    private static string Range(int minimum) => $"Enter a number from {minimum} to {InventoryRules.MaxQuantity}.";

    private static int Quantity(FieldErrors errors, string field, decimal? value, Func<int, bool> isValid, string missing, string range)
    {
        var quantity = 0;
        if (value is not { } entered) errors.Add(field, missing);
        else if (!IsWhole(entered)) errors.Add(field, InventoryRules.WholeNumberMessage);
        else if (!InventoryRules.TryGetWholeQuantity(entered, out quantity) || !isValid(quantity))
        {
            errors.Add(field, range);
            quantity = 0;
        }
        return quantity;
    }

    private static int? LowStockThreshold(FieldErrors errors, decimal? value)
    {
        if (value is not { } entered) return null;
        if (!IsWhole(entered)) errors.Add("lowStockThreshold", InventoryRules.WholeNumberMessage);
        // No upper limit but the column's: a threshold is not a quantity of stock.
        else if (entered is < 0 or > int.MaxValue) errors.Add("lowStockThreshold", $"Enter a number from 0 to {int.MaxValue}, or leave it empty.");
        else return (int)entered;
        return null;
    }

    private static bool IsWhole(decimal value) => value == decimal.Truncate(value);

    /// <summary>Trimmed, or null when blank. It stays in the ledger for good, so it may not carry contact details.</summary>
    private static string? Note(FieldErrors errors, string? value)
    {
        var note = errors.OptionalText("note", value, InventoryRules.NoteMaxLength, "Note");
        if (note is not null && ShopAdministrationService.ContainsContactDetails(note))
            errors.Add("note", $"Leave out phone numbers and email addresses: the note is kept permanently. {ShopRules.PhoneLikeDigitCount} or more digits in a row, even with spaces, hyphens or brackets between them, count as a phone number.");
        return note;
    }

    /// <summary>
    /// Decided under the lock, because only the shop row says whether a partner runs the shop, and only the locked balance whether a count
    /// found a difference. The reasons that need a note are those of <see cref="StockChange.RequiresNote"/>. A count without a difference
    /// (<paramref name="change"/> null) changes nothing, but it is still recorded in the owner's shop, so an administrator explains it too.
    /// </summary>
    private static void RequireNote(ProductAccess access, LockedShop shop, StockChange? change, string? note)
    {
        var byAdministratorInPartnerShop = access.IsAdministrator && shop.OperatedBy == ShopOperatedBy.Partner;
        if (note is not null || !(change?.RequiresNote(byAdministratorInPartnerShop) ?? byAdministratorInPartnerShop)) return;
        var errors = new FieldErrors(InvalidCode);
        errors.Add("note", byAdministratorInPartnerShop
            ? "Explain this change in a note. The shop owner can read it."
            : change!.ReasonCode == InventoryReasons.StockCount
                ? $"Explain the difference in a note: {change.Before.OnHand} units were expected and {change.After.OnHand} were counted."
                : $"Explain this change in a note. The reason {change.ReasonCode} needs one.");
        errors.ThrowIfAny();
    }

    private static InventoryMovementDto ToDto(InventoryMovementEntry movement) => new(
        movement.Id, movement.Number, InventoryMovementTypeCodes.Of(movement.Type), movement.ReasonCode,
        movement.OnHandBefore, movement.OnHandDelta, movement.OnHandAfter, ReservedDelta: 0, movement.Reserved,
        movement.ReferenceNumber, movement.Note, InventoryActorTypeCodes.Of(movement.ActorType));
}
