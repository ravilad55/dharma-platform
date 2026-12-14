using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.Logging;

namespace Dharma.PoojaSamagri.Application;

/// <summary>
/// A catalog administration request was refused. <see cref="Audited"/> refusals (business rules,
/// conflicts, cross-shop attempts) also leave a Denied audit record; input validation and
/// not-found answers do not.
/// </summary>
public sealed class CatalogAdminException(
    string code,
    int status,
    string message,
    bool audited = false,
    IReadOnlyDictionary<string, string[]>? errors = null,
    string? auditReason = null) : Exception(message)
{
    /// <summary>Reason recorded in the audit when it differs from the answer (e.g. a cross-shop attempt answered as 404).</summary>
    public string AuditReason { get; } = auditReason ?? code;
    public string Code { get; } = code;
    public int Status { get; } = status;
    public bool Audited { get; } = audited;
    /// <summary>Field-level messages, keyed by the request's camelCase property name.</summary>
    public IReadOnlyDictionary<string, string[]>? Errors { get; } = errors;
}

/// <summary>Collects field errors and throws one 400 with all of them.</summary>
public sealed class FieldErrors(string code)
{
    private readonly Dictionary<string, List<string>> errors = new(StringComparer.Ordinal);

    public void Add(string field, string message)
    {
        if (!errors.TryGetValue(field, out var list)) errors[field] = list = [];
        list.Add(message);
    }

    public void ThrowIfAny()
    {
        if (errors.Count == 0) return;
        throw new CatalogAdminException(code, 400, "Some fields are invalid.",
            errors: errors.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal));
    }

    /// <summary>Trimmed text: required and at most <paramref name="maxLength"/> characters.</summary>
    public string RequiredText(string field, string? value, int maxLength, string label)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0) Add(field, $"{label} is required.");
        else if (trimmed.Length > maxLength) Add(field, $"{label} must be at most {maxLength} characters.");
        return trimmed;
    }

    /// <summary>Trimmed text or null when blank; at most <paramref name="maxLength"/> characters.</summary>
    public string? OptionalText(string field, string? value, int maxLength, string label)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        if (trimmed.Length > maxLength) Add(field, $"{label} must be at most {maxLength} characters.");
        return trimmed;
    }
}

/// <summary>Validated paging values shared by the catalog administration lists.</summary>
public static class CatalogPaging
{
    public const int MaxPageSize = 100;
    public const int MaxSearchLength = 100;

    public static void Validate(int page, int pageSize, string? search, string code)
    {
        if (page < 1 || pageSize is < 1 or > MaxPageSize || search?.Length > MaxSearchLength)
            throw new CatalogAdminException(code, 400, "Use page >= 1, pageSize between 1 and 100, and a search term of at most 100 characters.");
    }

    /// <summary>A LIKE pattern matching the text anywhere, with the LIKE wildcards escaped (escape character '\').</summary>
    public static string ContainsPattern(string text) =>
        "%" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
}

/// <summary>
/// Runs one catalog write as a single transaction with its audit record:
/// <list type="bullet">
/// <item>the success record is staged in the same transaction as the change, so a rolled-back change
/// never leaves a success record;</item>
/// <item>audited refusals, stale versions (412) and duplicate values (409) are recorded as Denied,
/// and unexpected errors as Failed, outside the rolled-back transaction;</item>
/// <item>a failure to write those records is logged and never hides the original error.</item>
/// </list>
/// </summary>
public sealed partial class AuditedCatalogOperation(
    IAdminAuditTrail auditTrail,
    ITransactionBoundary transactionBoundary,
    TimeProvider clock,
    ILogger<AuditedCatalogOperation> logger)
{
    public TimeProvider Clock => clock;

    public async Task<T> RunAsync<T>(
        AuditActor actor,
        string action,
        string targetType,
        Guid targetId,
        string duplicateCode,
        Func<AuditScope, CancellationToken, Task<T>> body,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        try
        {
            T result = default!;
            await transactionBoundary.ExecuteAsync(async ct =>
            {
                var scope = new AuditScope(this, actor, action, targetType, targetId);
                result = await body(scope, ct);
            }, cancellationToken);
            return result;
        }
        catch (CatalogAdminException exception) when (exception.Audited)
        {
            await WriteOutcomeAsync(actor, action, targetType, targetId, AdminAuditOutcome.Denied, exception.AuditReason);
            throw;
        }
        catch (ConcurrencyConflictException)
        {
            await WriteOutcomeAsync(actor, action, targetType, targetId, AdminAuditOutcome.Denied, "version_mismatch");
            throw new CatalogAdminException("version_mismatch", 412, "This item was changed by someone else. Reload it and try again.");
        }
        catch (DuplicateKeyException)
        {
            await WriteOutcomeAsync(actor, action, targetType, targetId, AdminAuditOutcome.Denied, duplicateCode);
            throw new CatalogAdminException(duplicateCode, 409, "This value is already in use.");
        }
        catch (Exception exception) when (exception is not CatalogAdminException and not OperationCanceledException)
        {
            await WriteOutcomeAsync(actor, action, targetType, targetId, AdminAuditOutcome.Failed, "unexpected_error");
            throw;
        }
    }

    /// <summary>Records a refused attempt that never reached <see cref="RunAsync{T}"/>.</summary>
    public Task RecordDeniedAsync(AuditActor actor, string action, string targetType, Guid targetId, string reason) =>
        WriteOutcomeAsync(actor, action, targetType, targetId, AdminAuditOutcome.Denied, reason);

    private void StageSucceeded(AuditActor actor, string action, string targetType, Guid targetId,
        IReadOnlyDictionary<string, string?>? before, IReadOnlyDictionary<string, string?>? after) =>
        auditTrail.Stage(AdminAuditEntry.Create(actor, action, targetType, targetId.ToString(), AdminAuditOutcome.Succeeded, clock.GetUtcNow(),
            before: before, after: after));

    private async Task WriteOutcomeAsync(AuditActor actor, string action, string targetType, Guid targetId, AdminAuditOutcome outcome, string reason)
    {
        try
        {
            await auditTrail.WriteIndependentlyAsync(
                AdminAuditEntry.Create(actor, action, targetType, targetId.ToString(), outcome, clock.GetUtcNow(), reason),
                CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogAuditWriteFailed(logger, action, outcome.ToString(), exception);
        }
    }

    [LoggerMessage(EventId = 3002, Level = LogLevel.Error, Message = "Could not write the {Outcome} audit record for {Action}.")]
    private static partial void LogAuditWriteFailed(ILogger logger, string action, string outcome, Exception exception);

    /// <summary>The running operation: call <see cref="Succeeded"/> once the change is staged.</summary>
    public sealed class AuditScope
    {
        private readonly AuditedCatalogOperation owner;
        private readonly AuditActor actor;
        private readonly string action;
        private readonly string targetType;
        private readonly Guid targetId;

        internal AuditScope(AuditedCatalogOperation owner, AuditActor actor, string action, string targetType, Guid targetId)
        {
            this.owner = owner;
            this.actor = actor;
            this.action = action;
            this.targetType = targetType;
            this.targetId = targetId;
        }

        public DateTimeOffset Now => owner.Clock.GetUtcNow();

        public void Succeeded(IReadOnlyDictionary<string, string?>? before, IReadOnlyDictionary<string, string?>? after) =>
            owner.StageSucceeded(actor, action, targetType, targetId, before, after);
    }
}
