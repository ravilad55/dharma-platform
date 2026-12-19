using System.Data;
using Dharma.Order.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Dharma.Order.Application;

/// <param name="PageSize">How many candidates are read at a time.</param>
/// <param name="MaxOrdersPerRun">The most candidates of one run, for each of the two queries.</param>
public sealed record ReservationExpiryLimits(int PageSize, int MaxOrdersPerRun);

/// <summary>What one run did.</summary>
/// <param name="CorrelationId">Also stored in the action and the stock ledger of every order it closed.</param>
/// <param name="Candidates">The orders it looked at.</param>
/// <param name="Closed">Orders it cancelled, with their stock released.</param>
/// <param name="Skipped">Orders that were no longer to be closed, or that someone else held (<paramref name="Locked"/>). Nothing was changed.</param>
/// <param name="Locked">The skipped orders that another transaction held. The next run looks at them again.</param>
/// <param name="Failed">Orders that could not be closed. The next run tries again.</param>
/// <param name="OldestOverdueAtUtc">The earliest deadline of an order that is still to be closed after the run.</param>
/// <param name="Error">Why the run could not be finished; null if it was. Orders that failed one by one do not stop a run.</param>
public sealed record ReservationExpiryRun(string CorrelationId, int Candidates, int Closed, int Skipped, IReadOnlyCollection<Guid> Locked, IReadOnlyCollection<Guid> Failed,
    DateTimeOffset? OldestOverdueAtUtc, Exception? Error)
{
    public bool Completed => Error is null;
}

/// <summary>Closes pending orders that were not confirmed in time, or whose shop is inactive, and releases their stock (doc 28-B §9).</summary>
public interface IReservationExpiryService
{
    /// <summary>One pass over the candidates. Throws only for invalid limits and when <paramref name="cancellationToken"/> is cancelled.</summary>
    Task<ReservationExpiryRun> RunAsync(ReservationExpiryLimits limits, CancellationToken cancellationToken = default);
}

/// <param name="OrderId">An order that looked as if it had to be closed. Only the check under the locks decides.</param>
/// <param name="DeadlineAtUtc">Its deadline; with the id, the position in the list.</param>
public sealed record ReservationExpiryCandidate(Guid OrderId, DateTimeOffset DeadlineAtUtc);

/// <summary>Finds the candidates. No locks, no writes. Both lists are ordered by deadline and id; orders without a deadline are never in them.</summary>
public interface IReservationExpiryStore
{
    /// <summary>Pending orders whose deadline is <paramref name="now"/> or earlier.</summary>
    Task<IReadOnlyList<ReservationExpiryCandidate>> FindDueAsync(DateTimeOffset now, ReservationExpiryCandidate? after, int limit, CancellationToken cancellationToken);

    /// <summary>Pending orders of inactive shops whose deadline is later than <paramref name="now"/>, so that no order is in both lists.</summary>
    Task<IReadOnlyList<ReservationExpiryCandidate>> FindOfInactiveShopsAsync(DateTimeOffset now, ReservationExpiryCandidate? after, int limit, CancellationToken cancellationToken);

    /// <summary>The earliest deadline of a pending order that is <paramref name="now"/> or earlier.</summary>
    Task<DateTimeOffset?> FindOldestDueAsync(DateTimeOffset now, CancellationToken cancellationToken);
}

/// <summary>
/// Every order gets a dependency-injection scope and a <c>READ COMMITTED</c> transaction of its own: shop (shared), order (exclusive, skipped
/// if someone holds it), then the inventory records, as for every order action. What was read before the locks counts for nothing.
/// Deadlocks and lock timeouts are repeated within the limit of the order actions, <see cref="OrderActionService.MaxAttempts"/>. Any other error
/// is logged and left for the next run, so one order never stops the others.
/// <para>
/// Several instances may run at the same time. The order lock and the check under it let only one of them close an order; the unique keys
/// of the action and of the stock ledger are the last safeguard.
/// </para>
/// </summary>
public sealed partial class ReservationExpiryService(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ReservationExpiryService> logger) : IReservationExpiryService
{
    public const string CorrelationPrefix = "reservation-expiry:";

    private enum Outcome { Closed, Skipped, Locked }

    private sealed class Tally
    {
        public int Candidates, Closed, Skipped;
        public readonly List<Guid> Locked = [];
        public readonly List<Guid> Failed = [];
    }

    private delegate Task<IReadOnlyList<ReservationExpiryCandidate>> Query(IReservationExpiryStore store, ReservationExpiryCandidate? after, int limit);

    public async Task<ReservationExpiryRun> RunAsync(ReservationExpiryLimits limits, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentOutOfRangeException.ThrowIfLessThan(limits.PageSize, 1, nameof(limits));
        ArgumentOutOfRangeException.ThrowIfLessThan(limits.MaxOrdersPerRun, 1, nameof(limits));
        var correlationId = $"{CorrelationPrefix}{Guid.NewGuid():N}";
        var tally = new Tally();
        DateTimeOffset? oldest = null;
        Exception? error = null;
        try
        {
            var start = Now();
            await CloseAllAsync((store, after, limit) => store.FindDueAsync(start, after, limit, cancellationToken), limits, correlationId, tally, cancellationToken);
            await CloseAllAsync((store, after, limit) => store.FindOfInactiveShopsAsync(start, after, limit, cancellationToken), limits, correlationId, tally, cancellationToken);
            oldest = await ReadAsync(store => store.FindOldestDueAsync(Now(), cancellationToken));
        }
        catch (Exception exception) when (cancellationToken.IsCancellationRequested)
        {
            // Closing an order ends with a commit or a rollback, so nothing is half done. Drivers report a cancelled command in different ways.
            LogStopped(logger, correlationId, tally.Candidates, tally.Closed, tally.Skipped, tally.Failed.Count, exception is OperationCanceledException ? null : exception);
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        catch (Exception exception)
        {
            error = exception;
            LogNotFinished(logger, correlationId, tally.Candidates, tally.Closed, tally.Skipped, tally.Failed.Count, exception);
        }
        if (error is null) LogFinished(logger, correlationId, tally.Candidates, tally.Closed, tally.Skipped, tally.Failed.Count);
        return new ReservationExpiryRun(correlationId, tally.Candidates, tally.Closed, tally.Skipped, tally.Locked, tally.Failed, oldest, error);
    }

    private async Task CloseAllAsync(Query query, ReservationExpiryLimits limits, string correlationId, Tally tally, CancellationToken cancellationToken)
    {
        ReservationExpiryCandidate? after = null;
        for (var left = limits.MaxOrdersPerRun; left > 0;)
        {
            var limit = Math.Min(limits.PageSize, left);
            var from = after;
            var page = await ReadAsync(store => query(store, from, limit));
            foreach (var candidate in page)
            {
                cancellationToken.ThrowIfCancellationRequested();
                tally.Candidates++;
                await CloseOneAsync(candidate.OrderId, correlationId, tally, cancellationToken);
            }
            if (page.Count < limit) return;
            left -= page.Count;
            // By position, not by offset: orders that stay behind, whatever the reason, are passed and cannot hold up the next page.
            after = page[^1];
        }
    }

    private async Task CloseOneAsync(Guid orderId, string correlationId, Tally tally, CancellationToken cancellationToken)
    {
        try
        {
            switch (await CloseAsync(orderId, correlationId, cancellationToken))
            {
                case Outcome.Closed:
                    tally.Closed++;
                    break;
                case Outcome.Locked:
                    tally.Skipped++;
                    tally.Locked.Add(orderId);
                    break;
                default:
                    tally.Skipped++;
                    break;
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            tally.Failed.Add(orderId);
            LogOrderFailed(logger, orderId, correlationId, exception);
        }
    }

    private async Task<Outcome> CloseAsync(Guid orderId, string correlationId, CancellationToken cancellationToken)
    {
        // True from an unconfirmed commit until a later attempt has read the order under its lock, as for the order actions.
        var outcomeUnknown = false;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await AttemptAsync(orderId, correlationId, outcomeUnknown, () => outcomeUnknown = false, cancellationToken);
            }
            catch (Exception exception) when ((exception is CommitOutcomeUnknownException || outcomeUnknown) && attempt < OrderActionService.MaxAttempts)
            {
                outcomeUnknown = true;
                // Also during a shutdown: first find out what happened to this order.
                cancellationToken = CancellationToken.None;
                LogRepeating(logger, orderId, correlationId, attempt, exception);
            }
            catch (Exception exception) when (exception is LockConflictException or DuplicateKeyException && attempt < OrderActionService.MaxAttempts)
            {
                LogRepeating(logger, orderId, correlationId, attempt, exception);
            }
        }
    }

    private async Task<Outcome> AttemptAsync(Guid orderId, string correlationId, bool settling, Action settled, CancellationToken cancellationToken)
    {
        var scope = scopes.CreateAsyncScope();
        try
        {
            var boundary = scope.ServiceProvider.GetRequiredService<ITransactionBoundary>();
            var store = scope.ServiceProvider.GetRequiredService<IOrderActionStore>();
            var stock = scope.ServiceProvider.GetRequiredService<IOrderInventory>();
            var outcome = Outcome.Skipped;
            await boundary.ExecuteAsync(async ct => outcome = await DecideAsync(orderId, correlationId, settling, settled, store, stock, ct), OrderActionService.Settings, cancellationToken);
            return outcome;
        }
        finally
        {
            try { await scope.DisposeAsync(); }
            catch (Exception exception) { LogCleanUpFailed(logger, exception); }
        }
    }

    private async Task<Outcome> DecideAsync(Guid orderId, string correlationId, bool settling, Action settled, IOrderActionStore store, IOrderInventory stock, CancellationToken cancellationToken)
    {
        if (await store.GetOrderShopAsync(orderId, cancellationToken) is not { } shopId) return Outcome.Skipped;
        // Held until the commit: a reactivation waits, so shop status and cancellation cannot overlap (doc 28-B §8.5).
        var shop = await store.LockShopAsync(shopId, cancellationToken) ?? throw new InvalidOperationException($"The shop of order {orderId} does not exist.");
        // After an unconfirmed commit, wait: whoever holds the order may be that very transaction, and skipping would leave its outcome open.
        var order = settling ? await store.LockOrderAsync(orderId, cancellationToken) : await store.TryLockOrderAsync(orderId, cancellationToken);
        if (order is null) return Outcome.Locked;
        settled();
        if (settling && order.Status == OrderStatus.Cancelled && await WasClosedByAsync(correlationId, orderId, store, cancellationToken)) return Outcome.Closed;

        if (OrderExpiry.CauseOf(order, shop, Now()) is not { } cause) return Outcome.Skipped;
        // Contradictory records throw. An order with a deadline but nothing reserved is no such case, but no service creates one either.
        if (await stock.GetStateAsync(orderId, cancellationToken) is var state and not OrderStockState.Held)
        {
            LogNotHeld(logger, orderId, state, correlationId);
            return Outcome.Skipped;
        }
        await OrderExpiry.CloseAsync(order, cause, Now(), correlationId, store, stock, cancellationToken);
        return Outcome.Closed;
    }

    private static async Task<bool> WasClosedByAsync(string correlationId, Guid orderId, IOrderActionStore store, CancellationToken cancellationToken)
    {
        var action = await store.FindActionAsync(orderId, OrderActionRequestKey.SystemExpire, cancellationToken)
            ?? await store.FindActionAsync(orderId, OrderActionRequestKey.SystemShopInactive, cancellationToken);
        return action?.CorrelationId == correlationId;
    }

    private async Task<T> ReadAsync<T>(Func<IReservationExpiryStore, Task<T>> read)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<IReservationExpiryStore>());
    }

    /// <summary>As precise as the stored deadline.</summary>
    private DateTimeOffset Now() => EntityVersion.Truncate(clock.GetUtcNow());

    [LoggerMessage(EventId = 3211, Level = LogLevel.Information, Message = "Reservation expiry finished: {Candidates} candidates, {Closed} closed, {Skipped} skipped, {Failed} failed. Correlation id: {CorrelationId}.")]
    private static partial void LogFinished(ILogger logger, string correlationId, int candidates, int closed, int skipped, int failed);

    [LoggerMessage(EventId = 3212, Level = LogLevel.Error, Message = "Reservation expiry could not be finished and continues with the next run: {Candidates} candidates, {Closed} closed, {Skipped} skipped, {Failed} failed. Correlation id: {CorrelationId}.")]
    private static partial void LogNotFinished(ILogger logger, string correlationId, int candidates, int closed, int skipped, int failed, Exception exception);

    [LoggerMessage(EventId = 3213, Level = LogLevel.Information, Message = "Reservation expiry stopped because the host is shutting down: {Candidates} candidates, {Closed} closed, {Skipped} skipped, {Failed} failed. Correlation id: {CorrelationId}.")]
    private static partial void LogStopped(ILogger logger, string correlationId, int candidates, int closed, int skipped, int failed, Exception? exception);

    [LoggerMessage(EventId = 3214, Level = LogLevel.Error, Message = "Order {OrderId} was not closed, or closing it was not confirmed. The next run looks at it again. Correlation id: {CorrelationId}.")]
    private static partial void LogOrderFailed(ILogger logger, Guid orderId, string correlationId, Exception exception);

    [LoggerMessage(EventId = 3215, Level = LogLevel.Warning, Message = "Attempt {Attempt} to close order {OrderId} did not complete and is repeated. Correlation id: {CorrelationId}.")]
    private static partial void LogRepeating(ILogger logger, Guid orderId, string correlationId, int attempt, Exception exception);

    [LoggerMessage(EventId = 3216, Level = LogLevel.Warning, Message = "Order {OrderId} is to be closed, but its stock is {State} instead of held. It was not changed. Correlation id: {CorrelationId}.")]
    private static partial void LogNotHeld(ILogger logger, Guid orderId, OrderStockState state, string correlationId);

    [LoggerMessage(EventId = 3217, Level = LogLevel.Warning, Message = "Closing the scope of an order expiry failed. The result is not affected.")]
    private static partial void LogCleanUpFailed(ILogger logger, Exception exception);
}
