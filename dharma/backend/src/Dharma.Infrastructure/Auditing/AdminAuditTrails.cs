using System.Collections.Concurrent;
using System.Text.Json;
using Dharma.Infrastructure.Persistence;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Infrastructure.Auditing;

/// <summary>
/// MySQL audit trail. <see cref="Stage"/> adds the record to the request's own
/// <see cref="DharmaDbContext"/>, so it is committed or rolled back together with the change it
/// describes. <see cref="WriteIndependentlyAsync"/> uses a fresh scope and context, so a denied or
/// failed operation's staged changes can never be saved along with its audit record.
/// </summary>
public sealed class EfAdminAuditTrail(DharmaDbContext dbContext, IServiceScopeFactory scopeFactory) : IAdminAuditTrail
{
    public void Stage(AdminAuditEntry entry) => dbContext.AdminAuditEvents.Add(AdminAuditMapping.ToRecord(entry));

    public async Task WriteIndependentlyAsync(AdminAuditEntry entry, CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var independent = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        independent.AdminAuditEvents.Add(AdminAuditMapping.ToRecord(entry));
        await independent.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>
/// Audit trail for hosts running without MySQL (local development without a database, and the
/// database-free test hosts). Records are kept in memory for the process lifetime.
/// </summary>
public sealed class InMemoryAdminAuditTrail : IAdminAuditTrail
{
    private readonly ConcurrentQueue<AdminAuditEntry> entries = new();

    public IReadOnlyList<AdminAuditEntry> Entries => entries.ToArray();

    public void Stage(AdminAuditEntry entry) => entries.Enqueue(entry);

    public Task WriteIndependentlyAsync(AdminAuditEntry entry, CancellationToken cancellationToken = default)
    {
        entries.Enqueue(entry);
        return Task.CompletedTask;
    }
}

public static class AdminAuditMapping
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static AdminAuditEventRecord ToRecord(AdminAuditEntry entry) => new()
    {
        Id = entry.Id,
        OccurredAtUtc = entry.OccurredAtUtc,
        ActorUserId = entry.Actor.UserId,
        ActorSessionId = entry.Actor.SessionId == Guid.Empty ? null : entry.Actor.SessionId,
        Action = entry.Action,
        TargetType = entry.TargetType,
        TargetId = entry.TargetId,
        Outcome = entry.Outcome,
        Reason = entry.Reason,
        CorrelationId = entry.Actor.CorrelationId,
        Changes = entry.Before is null && entry.After is null
            ? null
            : JsonSerializer.Serialize(new { before = entry.Before, after = entry.After }, JsonOptions)
    };
}
