using System.Globalization;

namespace Dharma.SharedKernel.Abstractions;

/// <summary>
/// The row changed since it was read: its concurrency token no longer matched when the change was
/// saved. Raised by the transaction boundary so application code does not depend on EF Core.
/// </summary>
public sealed class ConcurrencyConflictException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>A unique index rejected the change (for example a duplicate name or SKU).</summary>
public sealed class DuplicateKeyException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>The transaction lost against another one, by a deadlock or a lock timeout, and was rolled back. Repeating it is safe.</summary>
public sealed class LockConflictException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>
/// The commit was sent, but the database did not confirm it. The change may or may not have been saved, so this must never
/// be treated as a rollback.
/// </summary>
public sealed class CommitOutcomeUnknownException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>
/// Optimistic concurrency based on a row's existing <c>UpdatedAtUtc</c> column, which is the EF Core
/// concurrency token. Every write sets it to a value strictly later than the one it replaces, at
/// microsecond precision so that it round-trips through MySQL <c>datetime(6)</c> unchanged. Clients
/// receive it as an opaque version (ETag) and must send it back in <c>If-Match</c>.
/// </summary>
public static class EntityVersion
{
    private const string Prefix = "v1-";
    private const long TicksPerMicrosecond = TimeSpan.TicksPerMillisecond / 1000;

    public static string Of(DateTimeOffset updatedAtUtc) =>
        Prefix + updatedAtUtc.UtcTicks.ToString(CultureInfo.InvariantCulture);

    /// <summary>The timestamp for the next write: now, but never earlier than one microsecond after the current value.</summary>
    public static DateTimeOffset Next(DateTimeOffset current, DateTimeOffset now)
    {
        var candidate = Truncate(now);
        var minimum = Truncate(current).AddTicks(TicksPerMicrosecond);
        return candidate >= minimum ? candidate : minimum;
    }

    /// <summary>UTC, truncated to whole microseconds (the precision MySQL stores).</summary>
    public static DateTimeOffset Truncate(DateTimeOffset value)
    {
        var ticks = value.UtcTicks;
        return new DateTimeOffset(ticks - ticks % TicksPerMicrosecond, TimeSpan.Zero);
    }

    /// <summary>The version inside an <c>If-Match</c> value: quotes and a weak <c>W/</c> prefix removed.</summary>
    public static string? FromIfMatch(string? ifMatch)
    {
        if (string.IsNullOrWhiteSpace(ifMatch)) return null;
        var trimmed = ifMatch.Trim();
        if (trimmed.StartsWith("W/", StringComparison.Ordinal)) trimmed = trimmed[2..];
        return trimmed.Trim('"');
    }

    public static bool Matches(string? ifMatch, DateTimeOffset updatedAtUtc) =>
        string.Equals(FromIfMatch(ifMatch), Of(updatedAtUtc), StringComparison.Ordinal);
}

/// <summary>
/// How many pooja shops a user owns. Lets the Identity module refuse to remove POOJA_SHOP from a
/// current owner without depending on the PoojaSamagri module.
/// </summary>
public interface IShopOwnershipQuery
{
    Task<int> CountShopsOwnedByAsync(Guid userId, CancellationToken cancellationToken = default);
}
