using Dharma.SharedKernel.Abstractions;

namespace Dharma.Infrastructure.Persistence;

/// <summary>
/// A row of <c>admin_audit_events</c>: one sensitive administrative operation. Append-only:
/// <see cref="DharmaDbContext"/> refuses to update or delete these rows. There are deliberately no
/// foreign keys, so the trail never blocks or cascades with changes to the records it describes.
/// </summary>
public sealed class AdminAuditEventRecord
{
    public Guid Id { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }
    public Guid ActorUserId { get; set; }
    public Guid? ActorSessionId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string TargetType { get; set; } = string.Empty;
    public string TargetId { get; set; } = string.Empty;
    public AdminAuditOutcome Outcome { get; set; }
    public string? Reason { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
    /// <summary>JSON <c>{"before":{…},"after":{…}}</c> with credential values already redacted.</summary>
    public string? Changes { get; set; }
}
