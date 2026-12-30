using System.Data;
using System.Text.Json;
using Dharma.Infrastructure.Persistence;
using Dharma.Restaurant.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Dharma.Infrastructure.Messaging;

/// <inheritdoc cref="IFoodNoticeDispatcher"/>
/// <remarks>
/// It works on the outbox. A notice is claimed for a while in a short transaction, then sent without one. So several servers never send the same notice at the same time, and a server that stops
/// in between leaves it for a later attempt. A notice can be sent twice, never silently lost before its last attempt.
/// </remarks>
internal sealed partial class FoodNoticeDispatcher(IServiceScopeFactory scopes, IEnumerable<IFoodNoticeChannel> channels, TimeProvider clock, ILogger<FoodNoticeDispatcher> logger) : IFoodNoticeDispatcher
{
    /// <summary>After each failed attempt. There is one attempt more than there are pauses.</summary>
    internal static readonly TimeSpan[] Pauses = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(30)];
    /// <summary>Nobody wants to hear about an order from yesterday, for example when a channel is connected for the first time.</summary>
    internal static readonly TimeSpan UsefulFor = TimeSpan.FromHours(2);
    private static readonly TimeSpan Claim = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private static readonly TransactionSettings Settings = new(IsolationLevel.ReadCommitted, LockWaitSeconds: 5);

    private readonly IFoodNoticeChannel? channel = channels.SingleOrDefault();

    public async Task<FoodNoticeRun> RunAsync(int limit, CancellationToken cancellationToken)
    {
        if (channel is null) return new FoodNoticeRun(0, 0, 0);
        var (handedOver, failed) = (0, 0);
        var (claimed, outdated) = await ClaimAsync(limit, cancellationToken);
        foreach (var (notice, attempt) in claimed)
        {
            string? error = null;
            try
            {
                using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                patience.CancelAfter(Patience);
                await channel.SendAsync(notice, patience.Token);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Only the type: the message comes from an adapter and could repeat what was sent.
                error = exception.GetType().Name;
                LogFailed(logger, notice.Id, notice.Type, attempt, error);
            }
            await FinishAsync(notice.Id, attempt, error, cancellationToken);
            if (error is null) handedOver++;
            else failed++;
        }
        return new FoodNoticeRun(handedOver, failed, outdated);
    }

    private async Task<(List<(FoodNotice Notice, int Attempt)> Claimed, int Outdated)> ClaimAsync(int limit, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        var (claimed, outdated) = (new List<(FoodNotice, int)>(), 0);
        await scope.ServiceProvider.GetRequiredService<ITransactionBoundary>().ExecuteAsync(async ct =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            const string types = FoodNotice.TypePrefix + "%";
            var rows = await dbContext.Outbox.FromSql(
                $"SELECT * FROM `outbox_messages` WHERE `NextAttemptAtUtc` <= {now} AND `EventType` LIKE {types} ORDER BY `NextAttemptAtUtc` LIMIT {limit} FOR UPDATE SKIP LOCKED").ToListAsync(ct);
            foreach (var row in rows)
            {
                if (now - row.OccurredAt > UsefulFor)
                {
                    (row.NextAttemptAtUtc, row.LastError) = (null, "outdated");
                    outdated++;
                    continue;
                }
                (row.Attempts, row.NextAttemptAtUtc) = (row.Attempts + 1, now + Claim);
                claimed.Add((JsonSerializer.Deserialize<FoodNotice>(row.Payload)!, row.Attempts));
            }
        }, Settings, cancellationToken);
        return (claimed, outdated);
    }

    /// <summary>Only if the notice is still ours: after the time of the claim, somebody else may have taken it.</summary>
    private async Task FinishAsync(Guid id, int attempt, string? error, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        var now = clock.GetUtcNow();
        DateTimeOffset? next = error is null || attempt > Pauses.Length ? null : now + Pauses[attempt - 1];
        DateTimeOffset? published = error is null ? now : null;
        await dbContext.Outbox.Where(row => row.Id == id && row.Attempts == attempt)
            .ExecuteUpdateAsync(row => row.SetProperty(message => message.PublishedAt, published).SetProperty(message => message.NextAttemptAtUtc, next).SetProperty(message => message.LastError, error), cancellationToken);
    }

    [LoggerMessage(EventId = 3341, Level = LogLevel.Warning, Message = "Notice {NoticeId} ({Type}) was not handed over in attempt {Attempt} ({ErrorType}).")]
    private static partial void LogFailed(ILogger logger, Guid noticeId, string type, int attempt, string errorType);
}
