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
}

/// <summary>
/// What staff do with the stock of a product. Callers must have passed the AdminOnly or PoojaShopOnly policy; whether an owner owns the
/// shop is decided under its row lock. Validates, decides and describes the result. Locks, repetitions, duplicate requests and audit are
/// the business of <see cref="InventoryTransactionRunner"/>, the only way from here to the inventory tables.
/// </summary>
public sealed class InventoryAdministrationService(InventoryTransactionRunner runner, IProductAdminStore products) : IInventoryAdministrationService
{
    private const string InvalidCode = "inventory_invalid";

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
        var command = new InventoryCommand(access.Actor, ActorTypeOf(access), shopId, productId,
            InventoryOperation.Receipt, idempotencyKey, InventoryRequestFingerprint.Receipt(shopId, productId, quantity, referenceNumber, note));

        var result = await runner.RunAsync(command, transaction =>
        {
            var change = Accepted(InventoryStock.Receive(transaction.Balance, quantity), transaction.Balance);
            RequireNote(access, transaction.Shop, change, note);
            transaction.Record(change, referenceNumber: referenceNumber, note: note);
        }, cancellationToken);

        return new StockChangeDto(productId, shopId, result.OnHand, result.Reserved, result.OnHand - result.Reserved,
            result.VersionUtc, EntityVersion.Of(result.VersionUtc), [ToDto(result.Recording.Movement!)]);
    }

    private static InventoryActorType ActorTypeOf(ProductAccess access) => access.IsAdministrator ? InventoryActorType.Admin : InventoryActorType.Partner;

    /// <summary>The change to record, or the answer for the person who cannot make it.</summary>
    private static StockChange Accepted(StockDecision decision, StockBalance? balance)
    {
        switch (decision.Refusal)
        {
            case null:
                return decision.Change!;
            case StockRefusal.NotConfigured:
                throw new CatalogAdminException("inventory_not_configured", 409, "This product has no opening stock yet. Enter the opening stock first.", audited: true);
            case StockRefusal.AboveMaximum:
                // Answered like a quantity that is too large by itself, but audited: the quantity is valid, and the current stock refuses it.
                throw new CatalogAdminException(InvalidCode, 400, "Some fields are invalid.", audited: true, errors: new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["quantity"] = [$"At most {InventoryRules.MaxQuantity} units can be on hand, and {balance!.Value.OnHand} already are."]
                });
            default:
                throw new InvalidOperationException($"No answer for the refusal {decision.Refusal}.");
        }
    }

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
        var quantity = Quantity(errors, input.Quantity, InventoryRules.IsValidOpeningQuantity, minimum: 0, "Quantity is required. Enter 0 if there is no stock yet.");
        var lowStockThreshold = LowStockThreshold(errors, input.LowStockThreshold);
        var note = Note(errors, input.Note);
        errors.ThrowIfAny();
        return (unit, quantity, lowStockThreshold, note);
    }

    private static (int Quantity, string? ReferenceNumber, string? Note) Validate(StockReceiptInput input)
    {
        var errors = new FieldErrors(InvalidCode);
        var quantity = Quantity(errors, input.Quantity, InventoryRules.IsValidUnitCount, minimum: 1, "Quantity is required.");
        // Not checked for contact details: many bill numbers have as many digits as a phone number.
        var referenceNumber = errors.OptionalText("referenceNumber", input.ReferenceNumber, InventoryRules.ReferenceNumberMaxLength, "Reference number");
        var note = Note(errors, input.Note);
        errors.ThrowIfAny();
        return (quantity, referenceNumber, note);
    }

    private static int Quantity(FieldErrors errors, decimal? value, Func<int, bool> isValid, int minimum, string missing)
    {
        var quantity = 0;
        if (value is not { } entered) errors.Add("quantity", missing);
        else if (!IsWhole(entered)) errors.Add("quantity", InventoryRules.WholeNumberMessage);
        else if (!InventoryRules.TryGetWholeQuantity(entered, out quantity) || !isValid(quantity))
            errors.Add("quantity", $"Enter a number from {minimum} to {InventoryRules.MaxQuantity}.");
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

    /// <summary>Decided under the lock, because only the shop row says whether a partner runs the shop.</summary>
    private static void RequireNote(ProductAccess access, LockedShop shop, StockChange change, string? note)
    {
        if (note is not null || !change.RequiresNote(access.IsAdministrator && shop.OperatedBy == ShopOperatedBy.Partner)) return;
        var errors = new FieldErrors(InvalidCode);
        errors.Add("note", "Explain this change in a note. The shop owner can read it.");
        errors.ThrowIfAny();
    }

    private static InventoryMovementDto ToDto(InventoryMovementEntry movement) => new(
        movement.Id, movement.Number, InventoryMovementTypeCodes.Of(movement.Type), movement.ReasonCode,
        movement.OnHandBefore, movement.OnHandDelta, movement.OnHandAfter, ReservedDelta: 0, movement.Reserved,
        movement.ReferenceNumber, movement.Note, InventoryActorTypeCodes.Of(movement.ActorType));
}
