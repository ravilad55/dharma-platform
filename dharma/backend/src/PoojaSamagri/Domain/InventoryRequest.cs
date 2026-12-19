using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Dharma.PoojaSamagri.Domain;

/// <summary>The staff operations that are protected against duplicates (decision T12).</summary>
public enum InventoryOperation
{
    OpeningStock = 1,
    Receipt = 2,
    Adjustment = 3,
    WriteOff = 4,
    StockCount = 5
}

/// <summary>
/// The stored form of a client's <c>Idempotency-Key</c>. It is a hash of the user, the operation and the key, so that one
/// person's key can never return another person's result. The product is not part of it: the unique index adds it. The
/// user's role is left out on purpose, so a retry through the other route (administrator or shop owner) is still a retry.
/// <para>Stored keys are kept as long as the ledger. Changing the calculation would make old requests look new.</para>
/// </summary>
public static class InventoryRequestKey
{
    public const int ClientKeyMaxLength = 100;
    /// <summary>Keeps clients' keys apart from system keys such as <c>order:{id}:settle</c>.</summary>
    public const string ClientPrefix = "client:";

    /// <summary>1 to 100 visible ASCII characters. Spaces are refused, and commas too: they join repeated headers.</summary>
    public static bool IsValidClientKey(string? clientKey) =>
        clientKey is { Length: >= 1 and <= ClientKeyMaxLength } && clientKey.All(character => character is > ' ' and <= '~' and not ',');

    public static string Of(Guid userId, InventoryOperation operation, string clientKey)
    {
        if (userId == Guid.Empty) throw new ArgumentException("A request belongs to a signed-in user.", nameof(userId));
        if (!IsValidClientKey(clientKey)) throw new ArgumentException("The key was not validated.", nameof(clientKey));
        // Unambiguous: the id has a fixed length, the operation has no separator, and the key comes last.
        return ClientPrefix + InventoryHash.Of($"{userId:N}|{InventoryHash.CodeOf(operation)}|{clientKey}");
    }
}

/// <summary>
/// Tells whether a repeated key came with the same request. Covers what the person entered plus the shop and product of the
/// route, but not <c>If-Match</c>: a retry may carry a newer version. Text is compared as it is stored, trimmed and with
/// blank as absent.
/// <para>
/// Absent values are left out, so a field added later does not change the fingerprint of requests without it. Stored
/// fingerprints are kept as long as the ledger: never rename a field here.
/// </para>
/// </summary>
public static class InventoryRequestFingerprint
{
    public static string OpeningStock(Guid shopId, Guid productId, InventoryUnit unit, int quantity, int? lowStockThreshold, string? note) =>
        Of(InventoryOperation.OpeningStock, shopId, productId,
            ("unit", InventoryUnitCodes.Of(unit)), ("quantity", Number(quantity)), ("lowStockThreshold", Number(lowStockThreshold)), ("note", note));

    public static string Receipt(Guid shopId, Guid productId, int quantity, string? referenceNumber, string? note) =>
        Of(InventoryOperation.Receipt, shopId, productId,
            ("quantity", Number(quantity)), ("referenceNumber", referenceNumber), ("note", note));

    public static string Adjustment(Guid shopId, Guid productId, int quantityChange, string reason, string? note) =>
        Of(InventoryOperation.Adjustment, shopId, productId,
            ("quantityChange", Number(quantityChange)), ("reason", reason), ("note", note));

    public static string WriteOff(Guid shopId, Guid productId, InventoryMovementType type, int quantity, string reason, string? note) =>
        Of(InventoryOperation.WriteOff, shopId, productId,
            ("type", type switch
            {
                InventoryMovementType.Damage => "damage",
                InventoryMovementType.Wastage => "wastage",
                _ => throw new ArgumentOutOfRangeException(nameof(type), type, "A write-off is damage or wastage.")
            }),
            ("quantity", Number(quantity)), ("reason", reason), ("note", note));

    public static string StockCount(Guid shopId, Guid productId, int countedQuantity, string? note) =>
        Of(InventoryOperation.StockCount, shopId, productId, ("countedQuantity", Number(countedQuantity)), ("note", note));

    private static string Of(InventoryOperation operation, Guid shopId, Guid productId, params (string Name, string? Value)[] fields)
    {
        var text = new StringBuilder($"{InventoryHash.CodeOf(operation)}|{shopId:N}|{productId:N}");
        foreach (var (name, value) in fields)
        {
            var trimmed = value?.Trim();
            if (string.IsNullOrEmpty(trimmed)) continue;
            // The length keeps text such as "a|note=1:b" from imitating another field.
            text.Append(CultureInfo.InvariantCulture, $"|{name}={trimmed.Length}:{trimmed}");
        }
        return InventoryHash.Of(text.ToString());
    }

    private static string? Number(int? value) => value?.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// The request keys and fingerprints of the movements of orders (doc 28-B §7.4). Release and dispatch share a key on purpose: an order
/// is settled once. Stored as long as the ledger, so the calculation must never change.
/// </summary>
public static class InventoryOrderRequest
{
    public static string ReserveKey(Guid orderId) => $"order:{orderId:N}:reserve";

    public static string SettleKey(Guid orderId) => $"order:{orderId:N}:settle";

    public static string Fingerprint(InventoryMovementType type, Guid orderId, Guid productId, int quantity)
    {
        var operation = type switch
        {
            InventoryMovementType.Reserved => "reserve",
            InventoryMovementType.Released => "release",
            InventoryMovementType.Dispatched => "dispatch",
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Not a movement of an order.")
        };
        // Unambiguous: the operation has no separator, the ids have a fixed length, and the number comes last.
        return InventoryHash.Of(string.Create(CultureInfo.InvariantCulture, $"{operation}|{orderId:N}|{productId:N}|{quantity}"));
    }
}

internal static class InventoryHash
{
    /// <summary>SHA-256 as 64 lower-case hexadecimal digits.</summary>
    public static string Of(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>Spelled out, so that renaming an enum member cannot change stored hashes.</summary>
    public static string CodeOf(InventoryOperation operation) => operation switch
    {
        InventoryOperation.OpeningStock => "opening_stock",
        InventoryOperation.Receipt => "receipt",
        InventoryOperation.Adjustment => "adjustment",
        InventoryOperation.WriteOff => "write_off",
        InventoryOperation.StockCount => "stock_count",
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "Unknown inventory operation.")
    };
}
