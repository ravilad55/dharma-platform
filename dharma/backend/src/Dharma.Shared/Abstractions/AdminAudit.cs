using System.Text.RegularExpressions;

namespace Dharma.SharedKernel.Abstractions;

/// <summary>Result of an audited administrative operation.</summary>
public enum AdminAuditOutcome
{
    /// <summary>The change was committed. Recorded in the same transaction as the change.</summary>
    Succeeded,
    /// <summary>A business or authorization rule refused the operation; nothing was changed.</summary>
    Denied,
    /// <summary>The operation failed unexpectedly and was rolled back; nothing was changed.</summary>
    Failed
}

/// <summary>Who performed an administrative operation, and the request it belongs to.</summary>
public sealed record AuditActor(Guid UserId, Guid SessionId, string CorrelationId)
{
    /// <summary>
    /// Actor id of operator commands that run outside the API with deployment credentials (for
    /// example <c>bootstrap-admin</c>). It is not a user account.
    /// </summary>
    public static readonly Guid SystemOperatorId = Guid.Parse("00000000-0000-0000-0000-00000000005e");

    /// <summary>An operator command run outside the API, with a fresh correlation id.</summary>
    public static AuditActor SystemOperator() => new(SystemOperatorId, Guid.Empty, Guid.NewGuid().ToString("N"));
}

/// <summary>
/// One administrative audit record. Use <see cref="Create"/>: it validates the identifiers and
/// redacts anything that looks like a credential from the before/after values, so callers cannot
/// accidentally store passwords, OTPs, tokens or secrets.
/// </summary>
public sealed partial record AdminAuditEntry
{
    public const int MaxCodeLength = 100;

    public Guid Id { get; } = Guid.NewGuid();
    public required DateTimeOffset OccurredAtUtc { get; init; }
    public required AuditActor Actor { get; init; }
    /// <summary>Dotted lower-case action code, e.g. <c>identity.role.assign</c>.</summary>
    public required string Action { get; init; }
    public required string TargetType { get; init; }
    public required string TargetId { get; init; }
    public required AdminAuditOutcome Outcome { get; init; }
    /// <summary>Machine-readable reason code for a denial or failure, e.g. <c>last_admin</c>.</summary>
    public string? Reason { get; init; }
    public IReadOnlyDictionary<string, string?>? Before { get; init; }
    public IReadOnlyDictionary<string, string?>? After { get; init; }

    public static AdminAuditEntry Create(
        AuditActor actor,
        string action,
        string targetType,
        string targetId,
        AdminAuditOutcome outcome,
        DateTimeOffset occurredAtUtc,
        string? reason = null,
        IReadOnlyDictionary<string, string?>? before = null,
        IReadOnlyDictionary<string, string?>? after = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (actor.UserId == Guid.Empty) throw new ArgumentException("An audited operation needs an authenticated actor.", nameof(actor));
        if (!ActionPattern().IsMatch(action)) throw new ArgumentException("Use a dotted lower-case action code.", nameof(action));
        if (!CodePattern().IsMatch(targetType)) throw new ArgumentException("Use a lower-case target type code.", nameof(targetType));
        if (string.IsNullOrWhiteSpace(targetId) || targetId.Length > MaxCodeLength) throw new ArgumentException("A target id of at most 100 characters is required.", nameof(targetId));
        if (reason is not null && !CodePattern().IsMatch(reason)) throw new ArgumentException("Use a lower-case reason code, not free text.", nameof(reason));
        if (!Enum.IsDefined(outcome)) throw new ArgumentOutOfRangeException(nameof(outcome));

        return new AdminAuditEntry
        {
            OccurredAtUtc = occurredAtUtc.ToUniversalTime(),
            Actor = actor with { CorrelationId = AuditRedaction.Truncate(actor.CorrelationId, 128) },
            Action = action,
            TargetType = targetType,
            TargetId = AuditRedaction.RedactValue(targetId) ?? "[REDACTED]",
            Outcome = outcome,
            Reason = reason,
            Before = AuditRedaction.Sanitize(before),
            After = AuditRedaction.Sanitize(after)
        };
    }

    [GeneratedRegex("^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*){1,4}$")]
    private static partial Regex ActionPattern();

    [GeneratedRegex("^[a-z][a-z0-9_]{0,99}$")]
    private static partial Regex CodePattern();
}

/// <summary>
/// Removes credential material from audit values. A value is replaced with <see cref="Redacted"/>
/// when its key names a credential (password, OTP, token, secret, key, …) or when the value itself
/// looks like one (a JWT, a bearer header, or a long base64/hex string such as a refresh token or a
/// hash). GUIDs are kept because they identify records, not credentials.
/// </summary>
public static partial class AuditRedaction
{
    public const string Redacted = "[REDACTED]";
    public const int MaxEntries = 32;
    public const int MaxKeyLength = 64;
    public const int MaxValueLength = 500;

    private static readonly string[] SensitiveKeyParts =
    [
        "password", "passcode", "otp", "token", "secret", "authorization", "apikey", "signingkey",
        "privatekey", "credential", "cookie", "cvv", "cardnumber", "codehash", "tokenhash", "pepper", "salt"
    ];

    public static IReadOnlyDictionary<string, string?>? Sanitize(IReadOnlyDictionary<string, string?>? values)
    {
        if (values is null) return null;
        if (values.Count > MaxEntries) throw new ArgumentException($"An audit record holds at most {MaxEntries} values.", nameof(values));

        var sanitized = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in values)
        {
            if (string.IsNullOrWhiteSpace(key) || key.Length > MaxKeyLength) throw new ArgumentException("Audit keys must be 1–64 characters.", nameof(values));
            sanitized[key] = IsSensitiveKey(key) ? Redacted : RedactValue(value);
        }
        return sanitized;
    }

    public static bool IsSensitiveKey(string key)
    {
        var normalized = new string(key.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        return SensitiveKeyParts.Any(part => normalized.Contains(part, StringComparison.Ordinal));
    }

    public static string? RedactValue(string? value)
    {
        if (value is null) return null;
        if (Guid.TryParse(value, out _)) return value;
        if (BearerPattern().IsMatch(value) || JwtPattern().IsMatch(value) || LongOpaquePattern().IsMatch(value)) return Redacted;
        return Truncate(value, MaxValueLength);
    }

    public static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    [GeneratedRegex("(?i)\\bbearer\\s+\\S+")]
    private static partial Regex BearerPattern();

    [GeneratedRegex("eyJ[A-Za-z0-9_-]{5,}\\.[A-Za-z0-9_-]{5,}")]
    private static partial Regex JwtPattern();

    // 32+ characters with no separators: refresh tokens (base64), SHA-256 hex hashes, API keys.
    [GeneratedRegex("[A-Za-z0-9+/=_]{32,}")]
    private static partial Regex LongOpaquePattern();
}

/// <summary>
/// Writes administrative audit records. Implementations never update or delete a record.
/// </summary>
public interface IAdminAuditTrail
{
    /// <summary>
    /// Adds a record to the current unit of work. It is persisted only if the surrounding
    /// transaction commits, so a rolled-back change never leaves a success record behind.
    /// </summary>
    void Stage(AdminAuditEntry entry);

    /// <summary>
    /// Writes a record immediately in its own transaction, for an operation that was denied or
    /// failed and therefore did not commit anything.
    /// </summary>
    Task WriteIndependentlyAsync(AdminAuditEntry entry, CancellationToken cancellationToken = default);
}
