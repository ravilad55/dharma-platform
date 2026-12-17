using System.Data;
using System.Globalization;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Dharma.PoojaSamagri.Application;

/// <summary>One stock-changing request of a signed-in member of staff. Its fields must already have been validated.</summary>
public sealed record InventoryCommand
{
    /// <param name="actor">The signed-in person.</param>
    /// <param name="actorType"><see cref="InventoryActorType.Admin"/> or <see cref="InventoryActorType.Partner"/>, from the route that was authorized.</param>
    /// <param name="shopId">The shop of the route. The administrator routes name no shop: look it up from the product first.</param>
    /// <param name="productId">The product of the route.</param>
    /// <param name="operation">Which operation it is.</param>
    /// <param name="idempotencyKey">The <c>Idempotency-Key</c> header, exactly as received.</param>
    /// <param name="fingerprint">From <see cref="InventoryRequestFingerprint"/>.</param>
    /// <exception cref="CatalogAdminException">400 <c>idempotency_key_invalid</c>: the key is missing or malformed.</exception>
    public InventoryCommand(AuditActor actor, InventoryActorType actorType, Guid shopId, Guid productId,
        InventoryOperation operation, string? idempotencyKey, string fingerprint)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentException.ThrowIfNullOrEmpty(fingerprint);
        if (actorType is not (InventoryActorType.Admin or InventoryActorType.Partner))
            throw new ArgumentOutOfRangeException(nameof(actorType), actorType, "Only administrators and shop owners change stock directly.");
        if (!InventoryRequestKey.IsValidClientKey(idempotencyKey))
            throw new CatalogAdminException("idempotency_key_invalid", 400,
                $"Send an Idempotency-Key header with 1 to {InventoryRequestKey.ClientKeyMaxLength} visible ASCII characters, without spaces and commas.");

        Actor = actor with { CorrelationId = AuditRedaction.Truncate(actor.CorrelationId, InventoryRules.CorrelationIdMaxLength) };
        ActorType = actorType;
        ShopId = shopId;
        ProductId = productId;
        Operation = operation;
        RequestKey = InventoryRequestKey.Of(actor.UserId, operation, idempotencyKey!);
        Fingerprint = fingerprint;
    }

    public AuditActor Actor { get; }
    public InventoryActorType ActorType { get; }
    public Guid ShopId { get; }
    public Guid ProductId { get; }
    public InventoryOperation Operation { get; }
    /// <summary>The stored form of the key, see <see cref="InventoryRequestKey"/>.</summary>
    public string RequestKey { get; }
    public string Fingerprint { get; }

    public string AuditAction => Operation switch
    {
        InventoryOperation.OpeningStock => "inventory.stock.initialize",
        InventoryOperation.Receipt => "inventory.stock.receive",
        InventoryOperation.Adjustment => "inventory.stock.adjust",
        InventoryOperation.WriteOff => "inventory.stock.write_off",
        InventoryOperation.StockCount => "inventory.stock.count",
        _ => throw new InvalidOperationException($"Unknown inventory operation {Operation}.")
    };
}

/// <summary>
/// The saved result of a request. It is built only from what was recorded, so a repeated request gets the same numbers and
/// the same version as the first one, also after later movements.
/// </summary>
public sealed record InventoryResult(InventoryRecording Recording, bool IsReplay)
{
    public int OnHand => Recording.Count?.CountedQuantity ?? Recording.Movement!.OnHandAfter;
    public int Reserved => Recording.Count?.Reserved ?? Recording.Movement!.Reserved;
    /// <summary>Version of the inventory record after the operation. A movement is stamped with the version it creates.</summary>
    public DateTimeOffset VersionUtc => Recording.Count?.ResultVersionUtc ?? Recording.Movement!.OccurredAtUtc;
}

/// <summary>
/// What an operation sees while the rows are locked. The operation compares <c>If-Match</c>, decides, and calls
/// <see cref="Record"/> once, or throws a <see cref="CatalogAdminException"/> to refuse. It runs again, on a new instance,
/// when the transaction is repeated, so it must not keep state or have effects of its own.
/// </summary>
public sealed class InventoryTransaction
{
    private readonly InventoryCommand command;
    private readonly DateTimeOffset now;

    internal InventoryTransaction(InventoryCommand command, LockedShop shop, LockedInventory? inventory, DateTimeOffset now)
    {
        this.command = command;
        this.now = EntityVersion.Truncate(now);
        Shop = shop;
        Inventory = inventory;
    }

    public LockedShop Shop { get; }
    /// <summary>Null: the product is not configured. Its stock is unknown, not 0.</summary>
    public LockedInventory? Inventory { get; }
    public StockBalance? Balance => Inventory?.Balance;

    internal InventoryBalanceUpdate? Update { get; private set; }
    internal InventoryRecording? Recording { get; private set; }

    /// <summary>
    /// Saves the decision together with the balance, the request key and the audit record. Who, when, shop and product come
    /// from the command, never from the operation. The change is calculated a second time with <see cref="InventoryStock"/> and
    /// must be what the command's operation does to the locked balance, so type, direction, reason and quantity always fit it.
    /// </summary>
    /// <param name="change">The change calculated from <see cref="Balance"/>; null only for a count without a difference.</param>
    /// <param name="configuration">Set exactly when the inventory record does not exist yet.</param>
    /// <param name="countedQuantity">Set exactly for a stock count.</param>
    /// <param name="referenceNumber">Supplier bill or delivery note.</param>
    /// <param name="note">Already validated. Blank is stored as null.</param>
    public void Record(StockChange? change, InventoryConfiguration? configuration = null, int? countedQuantity = null, string? referenceNumber = null, string? note = null)
    {
        var before = Balance ?? default;
        var after = change?.After ?? before;
        Require(Recording is null, "An operation is recorded once.");
        Require((configuration is null) == (Inventory is not null), "The unit is set exactly when the inventory record is created.");
        Require((countedQuantity is not null) == (command.Operation == InventoryOperation.StockCount), "A counted quantity belongs to a stock count, and only to that.");
        Require(change is not null || countedQuantity is not null, "Only a stock count may leave the stock unchanged.");
        Require(change is null || change.Before == before, "The change was not calculated from the locked balance.");
        Require(change is null || change == Recalculate(change), "The type, direction, reason or quantity of the change does not fit the operation.");
        Require(countedQuantity is null || Inventory is not null, "A product is configured before it is counted.");
        Require(countedQuantity is null || countedQuantity == after.OnHand, "A count sets the stock to the counted quantity.");

        var version = Inventory is null ? now : change is null ? Inventory.VersionUtc : EntityVersion.Next(Inventory.VersionUtc, now);
        var storedNote = BlankToNull(note);
        var movement = change is null ? null : new InventoryMovementEntry(
            Guid.NewGuid(), command.ProductId, Shop.Id, (Inventory?.LastMovementNumber ?? 0) + 1, change.Type, change.ReasonCode,
            before.OnHand, after.OnHand, after.Reserved, BlankToNull(referenceNumber), storedNote,
            command.ActorType, command.Actor.UserId, command.RequestKey, command.Fingerprint, command.Actor.CorrelationId, version);
        var count = countedQuantity is not { } counted ? null : new InventoryStockCountEntry(
            Guid.NewGuid(), command.ProductId, Shop.Id, movement?.Id, before.OnHand, counted, after.Reserved, version, storedNote,
            command.ActorType, command.Actor.UserId, command.RequestKey, command.Fingerprint, command.Actor.CorrelationId, movement?.OccurredAtUtc ?? now);

        Update = movement is null ? null : new InventoryBalanceUpdate(command.ProductId, after, movement.Number, version, configuration);
        Recording = new InventoryRecording(movement, count);
    }

    /// <summary>
    /// What the command's operation makes of the same quantity and reason, or null if it does not allow them. The rules stay in
    /// <see cref="InventoryStock"/> and <see cref="InventoryReasons"/>; nothing is repeated here.
    /// </summary>
    private StockChange? Recalculate(StockChange change)
    {
        var (delta, reason) = (change.OnHandDelta, change.ReasonCode ?? string.Empty);
        try
        {
            return (command.Operation switch
            {
                InventoryOperation.OpeningStock => InventoryStock.Open(Balance, delta),
                InventoryOperation.Receipt => InventoryStock.Receive(Balance, delta),
                InventoryOperation.Adjustment => InventoryStock.Adjust(Balance, delta, reason),
                InventoryOperation.WriteOff => InventoryStock.WriteOff(Balance, change.Type, -delta, reason),
                InventoryOperation.StockCount => InventoryStock.Count(Balance, change.After.OnHand),
                _ => throw new InvalidOperationException($"Unknown inventory operation {command.Operation}.")
            }).Change;
        }
        // The domain rules throw for a quantity, type or reason that the operation never has.
        catch (ArgumentException) { return null; }
    }

    private static string? BlankToNull(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }
}

/// <summary>
/// Runs one staff operation on the stock of one product (decisions T4 and T12):
/// <list type="bullet">
/// <item>One <c>READ COMMITTED</c> transaction locks the shop (shared) and then the inventory record, checks access, looks up
/// the request key, and saves balance, movement, count and success audit together.</item>
/// <item>A repeated request returns what the first one saved and writes nothing.</item>
/// <item>Deadlocks, lock timeouts, duplicate keys and unconfirmed commits are repeated, at most <see cref="MaxAttempts"/>
/// attempts in total. Every attempt has its own dependency-injection scope, and so its own database context.</item>
/// <item>An unconfirmed commit is never treated as a failure. Only finding or not finding the request key under the row lock
/// settles it; if that is not possible, the answer is 503 <c>inventory_outcome_unknown</c>.</item>
/// <item>Refusals are audited as Denied and failures as Failed, after the rollback and in their own transaction. If that
/// audit cannot be written it is logged, and the caller still gets the original answer.</item>
/// </list>
/// </summary>
public sealed partial class InventoryTransactionRunner(IServiceScopeFactory scopes, TimeProvider clock, ILogger<InventoryTransactionRunner> logger)
{
    public const string TargetType = "inventory";
    public const int MaxAttempts = 3;
    public static readonly TransactionSettings Settings = new(IsolationLevel.ReadCommitted, LockWaitSeconds: 5);

    /// <summary>
    /// Does not say whether anything was saved: this call saved nothing, but an earlier one with the same key may have, and its
    /// answer may have been lost. Only the same key finds that out; a new key would apply the change a second time.
    /// </summary>
    public const string InventoryBusyMessage = "This stock is being changed by someone else right now. Send the same request again with the same Idempotency-Key.";

    /// <param name="command">The validated request.</param>
    /// <param name="decide">
    /// Decides and records, see <see cref="InventoryTransaction"/>. Not called for a repeated request. Synchronous on purpose:
    /// nothing slow may happen while the rows are locked.
    /// </param>
    /// <param name="cancellationToken">Cancels the operation until its commit starts. Afterwards the outcome is always established first.</param>
    public async Task<InventoryResult> RunAsync(InventoryCommand command, Action<InventoryTransaction> decide, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(decide);

        // True from an unconfirmed commit until a later attempt has looked up the request key under the row lock.
        var outcomeUnknown = false;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await AttemptAsync(command, decide, () => outcomeUnknown = false, cancellationToken);
            }
            catch (Exception exception) when (exception is CommitOutcomeUnknownException || outcomeUnknown)
            {
                // Also any other error before the key was looked up: it says nothing about the earlier commit. A refusal at
                // that point (the shop has changed hands) would be refused again, so it is not repeated.
                outcomeUnknown = true;
                cancellationToken = CancellationToken.None;
                if (attempt == MaxAttempts || exception is CatalogAdminException)
                {
                    LogOutcomeUnknown(logger, command.AuditAction, command.ProductId, command.RequestKey, attempt, exception);
                    throw new CatalogAdminException("inventory_outcome_unknown", 503,
                        "The database did not confirm whether the change was saved. Send the same request again with the same Idempotency-Key.");
                }
                LogRepeating(logger, command.AuditAction, command.ProductId, attempt, exception);
            }
            catch (CatalogAdminException refusal)
            {
                if (refusal.Audited) await WriteOutcomeAsync(command, AdminAuditOutcome.Denied, refusal.AuditReason);
                throw;
            }
            catch (Exception exception) when (exception is LockConflictException or DuplicateKeyException && attempt < MaxAttempts)
            {
                LogRepeating(logger, command.AuditAction, command.ProductId, attempt, exception);
            }
            catch (LockConflictException)
            {
                await WriteOutcomeAsync(command, AdminAuditOutcome.Failed, "inventory_busy");
                throw new CatalogAdminException("inventory_busy", 409, InventoryBusyMessage);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await WriteOutcomeAsync(command, AdminAuditOutcome.Failed, "unexpected_error");
                throw;
            }
        }
    }

    private async Task<InventoryResult> AttemptAsync(InventoryCommand command, Action<InventoryTransaction> decide, Action keyLookedUp, CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        try
        {
            var boundary = scope.ServiceProvider.GetRequiredService<ITransactionBoundary>();
            var store = scope.ServiceProvider.GetRequiredService<IInventoryStore>();
            var audit = scope.ServiceProvider.GetRequiredService<IAdminAuditTrail>();
            InventoryResult? result = null;
            await boundary.ExecuteAsync(async ct => result = await ExecuteAsync(command, decide, keyLookedUp, store, audit, ct), Settings, cancellationToken);
            return result!;
        }
        finally
        {
            // The result is decided by now; an error while closing a broken connection must not replace it.
            try { await scope.DisposeAsync(); }
            catch (Exception exception) { LogCleanUpFailed(logger, exception); }
        }
    }

    private async Task<InventoryResult> ExecuteAsync(InventoryCommand command, Action<InventoryTransaction> decide, Action keyLookedUp,
        IInventoryStore store, IAdminAuditTrail audit, CancellationToken cancellationToken)
    {
        // The lock order is shop, then inventory record, in every operation. Inserting a movement locks its shop too.
        var shop = RequireAccess(command, await store.LockShopAsync(command.ShopId, cancellationToken));
        RequireProductOfShop(command, await store.GetProductShopAsync(command.ProductId, cancellationToken));
        var inventory = await store.LockInventoryAsync(command.ProductId, cancellationToken);

        var earlier = await store.FindRecordingAsync(command.ProductId, command.Operation, command.RequestKey, cancellationToken);
        // An unconfirmed commit held its locks until it was saved or rolled back, so this lookup has settled it.
        keyLookedUp();
        if (earlier is not null)
        {
            var fingerprint = earlier.Count?.RequestFingerprint ?? earlier.Movement!.RequestFingerprint;
            if (!string.Equals(fingerprint, command.Fingerprint, StringComparison.Ordinal))
                throw new CatalogAdminException("idempotency_conflict", 409, "This Idempotency-Key was already used for a different request.", audited: true);
            return new InventoryResult(earlier, IsReplay: true);
        }

        var transaction = new InventoryTransaction(command, shop, inventory, clock.GetUtcNow());
        decide(transaction);
        var recording = transaction.Recording ?? throw new InvalidOperationException("The operation neither recorded its result nor refused.");
        var result = new InventoryResult(recording, IsReplay: false);
        audit.Stage(AdminAuditEntry.Create(command.Actor, command.AuditAction, TargetType, command.ProductId.ToString(), AdminAuditOutcome.Succeeded, clock.GetUtcNow(),
            reason: recording.Movement?.ReasonCode,
            before: inventory is null ? null : AuditValues(command, inventory.Balance.OnHand, inventory.Balance.Reserved, inventory.LastMovementNumber),
            after: AuditValues(command, result.OnHand, result.Reserved, recording.Movement?.Number ?? inventory!.LastMovementNumber)));
        // Last, because the store accepts the changes only together with their audit record.
        store.Stage(transaction.Update, recording);
        return result;
    }

    /// <summary>Administrators reach every shop, owners only their own. Another owner's shop is answered like a missing one, but recorded.</summary>
    private static LockedShop RequireAccess(InventoryCommand command, LockedShop? shop)
    {
        if (shop is null) throw new CatalogAdminException("shop_not_found", 404, "The shop was not found.");
        if (command.ActorType == InventoryActorType.Partner && shop.OwnerUserId != command.Actor.UserId)
            throw new CatalogAdminException("shop_not_found", 404, "The shop was not found.", audited: true, auditReason: "shop_not_owned");
        return shop;
    }

    private static void RequireProductOfShop(InventoryCommand command, Guid? shopId)
    {
        if (shopId == command.ShopId) return;
        // An owner who names a product of another shop is recorded, as in product administration.
        throw new CatalogAdminException("product_not_found", 404, "The product was not found.",
            audited: shopId is not null && command.ActorType == InventoryActorType.Partner, auditReason: "shop_not_owned");
    }

    private static Dictionary<string, string?> AuditValues(InventoryCommand command, int onHand, int reserved, int movementNumber) => new()
    {
        ["shopId"] = command.ShopId.ToString(),
        ["onHand"] = onHand.ToString(CultureInfo.InvariantCulture),
        ["reserved"] = reserved.ToString(CultureInfo.InvariantCulture),
        ["movementNumber"] = movementNumber.ToString(CultureInfo.InvariantCulture)
    };

    /// <summary>Only for attempts that certainly saved nothing. An unknown outcome is logged instead, because either record could be false.</summary>
    private async Task WriteOutcomeAsync(InventoryCommand command, AdminAuditOutcome outcome, string reason)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IAdminAuditTrail>().WriteIndependentlyAsync(
                AdminAuditEntry.Create(command.Actor, command.AuditAction, TargetType, command.ProductId.ToString(), outcome, clock.GetUtcNow(), reason),
                CancellationToken.None);
        }
        catch (Exception exception)
        {
            LogAuditWriteFailed(logger, outcome, command.AuditAction, command.ProductId, reason, exception);
        }
    }

    [LoggerMessage(EventId = 3101, Level = LogLevel.Warning, Message = "Attempt {Attempt} of {Action} for product {ProductId} did not complete and is repeated.")]
    private static partial void LogRepeating(ILogger logger, string action, Guid productId, int attempt, Exception exception);

    [LoggerMessage(EventId = 3102, Level = LogLevel.Error, Message = "It is unknown whether {Action} for product {ProductId} was saved, after {Attempt} attempts. Request key: {RequestKey}.")]
    private static partial void LogOutcomeUnknown(ILogger logger, string action, Guid productId, string requestKey, int attempt, Exception exception);

    [LoggerMessage(EventId = 3103, Level = LogLevel.Error, Message = "Could not write the {Outcome} audit record for {Action} on product {ProductId} ({Reason}).")]
    private static partial void LogAuditWriteFailed(ILogger logger, AdminAuditOutcome outcome, string action, Guid productId, string reason, Exception exception);

    [LoggerMessage(EventId = 3104, Level = LogLevel.Warning, Message = "Closing the scope of an inventory transaction failed. The result of the operation is not affected.")]
    private static partial void LogCleanUpFailed(ILogger logger, Exception exception);
}
