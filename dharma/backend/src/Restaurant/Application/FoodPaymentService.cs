using System.Security.Cryptography;
using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Restaurant.Application;

/// <inheritdoc cref="IFoodPaymentService"/>
/// <remarks>
/// The provider is never called inside a transaction. First it is asked, then the order is locked and the answer is applied to what is true at that moment (doc 35 §5).
/// Neither the app nor a notification makes an order paid: both only cause the question. So a repeated, delayed, replayed or out-of-order notification can do no harm.
/// </remarks>
internal sealed class FoodPaymentService(
    IFoodCartTransactions transactions, IFoodOrderStore orders, IFoodPaymentStore payments, FoodPaymentGateways gateways, FoodOrdering ordering, TimeProvider clock, IFoodPaymentLog log) : IFoodPaymentService
{
    /// <summary>For one call. The customer waits for it.</summary>
    internal static readonly TimeSpan GatewayTimeout = TimeSpan.FromSeconds(10);
    /// <summary>For everything that a notification causes. Providers want their answer within a few seconds, and stop sending to a server that is too slow. The worker does the rest.</summary>
    internal static readonly TimeSpan NotificationPatience = TimeSpan.FromSeconds(3);
    /// <summary>A customer who presses "check" again and again does not reach the provider each time.</summary>
    internal static readonly TimeSpan ShortestPause = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan CheckWhileOpen = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan CheckWhileUncertain = TimeSpan.FromSeconds(30);
    /// <summary>After so many calls without an answer, the rest of a run is not made to wait for the provider as well.</summary>
    private const int CallsUntilGivenUp = 3;

    /// <summary>How the provider answers during one operation, and until when somebody waits for it, however many questions there are.</summary>
    private sealed class Line(CancellationToken patience)
    {
        public int Unanswered { get; set; }
        public CancellationToken Patience => patience;
    }

    public async Task<FoodPaymentStart?> StartAsync(Guid customerId, Guid orderId, string correlationId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        var correlation = AuditRedaction.Truncate(correlationId, 128);
        if (await orders.FindPaymentAsync(orderId, cancellationToken) is not { } known || known.CustomerId != customerId) return null;
        var (order, attempt) = await transactions.PayAsync((unit, ct) => OpenAsync(orderId, correlation, unit, ct), cancellationToken);
        var gateway = gateways.Find(attempt.Provider) ?? throw Unavailable();

        GatewayCheckout checkout;
        try
        {
            // With the same attempt as before, the provider finds the same payment. So a lost answer or a second tap never gives two.
            checkout = await CallAsync(ct => gateway.CreateAsync(new GatewayPaymentRequest(attempt.Id, order.Reference, attempt.Amount.MinorUnits, FoodMoney.Currency, order.DueAt!.Value), ct), CancellationToken.None, cancellationToken);
        }
        catch (GatewayUnavailableException exception)
        {
            log.GatewayUnavailable(attempt.Provider, attempt.Id, exception);
            throw Uncertain();
        }
        catch (GatewayRefusedException exception)
        {
            log.GatewayUnavailable(attempt.Provider, attempt.Id, exception);
            await transactions.PayAsync((unit, ct) => RefuseAsync(orderId, attempt.Id, correlation, unit, ct), cancellationToken);
            throw Unavailable();
        }
        await transactions.PayAsync((unit, ct) => HandOverAsync(orderId, attempt.Id, checkout.GatewayOrderId, correlation, unit, ct), cancellationToken);
        return new FoodPaymentStart(orderId, attempt.Id, attempt.Provider, checkout.GatewayOrderId, attempt.Amount.MinorUnits, FoodMoney.Currency, order.DueAt!.Value, checkout.ClientFields);
    }

    public async Task<bool> CheckAsync(Guid customerId, Guid orderId, string correlationId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        if (await orders.FindPaymentAsync(orderId, cancellationToken) is not { } order || order.CustomerId != customerId) return false;
        if (order.Method == FoodPaymentMethod.Online)
        {
            using var patience = new CancellationTokenSource(GatewayTimeout, clock);
            await SettleAsync(orderId, FoodPaymentSource.Customer, AuditRedaction.Truncate(correlationId, 128), clock.GetUtcNow() - ShortestPause, new Line(patience.Token), cancellationToken);
        }
        return true;
    }

    public async Task NotifyAsync(string provider, ReadOnlyMemory<byte> body, Func<string, string?> header, string correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        var gateway = gateways.Find(provider) ?? throw new FoodCartException(FoodPaymentErrors.UnknownProvider, 404, "There is no such payment provider.");
        var now = clock.GetUtcNow();
        GatewayNotification notification;
        try { notification = gateway.ReadNotification(body, header, now); }
        catch (GatewaySignatureException)
        {
            log.SignatureRefused(provider);
            throw new FoodCartException(FoodPaymentErrors.InvalidSignature, 400, "The signature is not valid.");
        }

        var correlation = AuditRedaction.Truncate(correlationId, 128);
        var target = await payments.FindAsync(provider, notification.AttemptId, notification.GatewayOrderId, cancellationToken);
        if (target is null) log.NotificationWithoutAttempt(provider, notification.EventId);
        var isNew = await transactions.PayAsync(async (unit, ct) =>
        {
            var order = target is { } found ? await unit.Order.Placed.LockPaymentAsync(found.OrderId, ct) : null;
            if (await unit.Payments.HasNotificationAsync(provider, notification.EventId, ct)) return false;
            unit.Payments.Stage(new FoodPaymentNotification(provider, notification.EventId, AuditRedaction.Truncate(notification.Kind, 60), target?.AttemptId, Convert.ToHexString(SHA256.HashData(body.Span)), notification.OccurredAt, now));
            // From here on the worker cares for it, whatever happens to this request.
            if (order is not null) await unit.Order.Placed.StagePaymentAsync(order with { NextCheckAt = now }, null, correlation, now, ct);
            return true;
        }, cancellationToken);
        if (!isNew || target is not { } attempt) return;

        using var patience = new CancellationTokenSource(NotificationPatience, clock);
        try { await SettleAsync(attempt.OrderId, FoodPaymentSource.Provider, correlation, null, new Line(patience.Token), cancellationToken); }
        // The notification is saved, so the provider need not send it again.
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested) { log.OrderFailed(attempt.OrderId, exception); }
    }

    public async Task<FoodPaymentRun> RunDueAsync(int limit, CancellationToken cancellationToken)
    {
        var (due, failed, line) = (await orders.FindPaymentsDueAsync(clock.GetUtcNow(), limit, cancellationToken), 0, new Line(CancellationToken.None));
        foreach (var orderId in due)
        {
            try { await SettleAsync(orderId, FoodPaymentSource.System, $"food-payments-{Guid.NewGuid():N}", null, line, cancellationToken); }
            // One order must not keep the others waiting.
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                failed++;
                log.OrderFailed(orderId, exception);
            }
        }
        return new FoodPaymentRun(due.Count, failed);
    }

    /// <summary>The open attempt of the order, or a new one.</summary>
    private async Task<(FoodOrderPayment, FoodPaymentAttempt)> OpenAsync(Guid orderId, string correlation, FoodPaymentUnit unit, CancellationToken cancellationToken)
    {
        var order = (await unit.Order.Placed.LockPaymentAsync(orderId, cancellationToken))!;
        var now = EntityVersion.Truncate(clock.GetUtcNow());
        RequirePayable(order, now);
        if (!ordering.IsEnabled) throw new FoodCartException(FoodOrderErrors.Disabled, 403, "Food orders are not available.");
        var attempts = await unit.Payments.ListAsync(orderId, cancellationToken);
        if (attempts is [.., { Status: FoodPaymentStatus.Pending or FoodPaymentStatus.Initiated } open]) return (order, open);
        if (attempts.Count >= FoodPaymentRules.MaxAttempts) throw new FoodCartException(FoodPaymentErrors.TooManyAttempts, 409, "The payment has failed too often. Please place a new order.");
        var gateway = gateways.Active ?? throw Unavailable();
        var attempt = new FoodPaymentAttempt(Guid.NewGuid(), orderId, attempts.Count + 1, gateway.Code, FoodPaymentStatus.Pending, order.Total, null, null, null, null, null, now);
        await unit.Payments.StageAsync(attempt, FoodPaymentSource.Customer, correlation, now, cancellationToken);
        // Also if the provider's answer is lost, somebody will ask.
        await unit.Order.Placed.StagePaymentAsync(order with { NextCheckAt = NextCheck(order, [attempt], now, isCertain: true) }, null, correlation, now, cancellationToken);
        return (order, attempt);
    }

    private async Task<bool> RefuseAsync(Guid orderId, Guid attemptId, string correlation, FoodPaymentUnit unit, CancellationToken cancellationToken)
    {
        var order = (await unit.Order.Placed.LockPaymentAsync(orderId, cancellationToken))!;
        var attempt = (await unit.Payments.ListAsync(orderId, cancellationToken)).Single(attempt => attempt.Id == attemptId);
        if (attempt.Status != FoodPaymentStatus.Pending) return false;
        var now = EntityVersion.Truncate(clock.GetUtcNow());
        await unit.Payments.StageAsync(attempt with { Status = FoodPaymentRules.MoveAttempt(attempt.Status, FoodPaymentStatus.Failed), FailureCode = "refused_by_provider" }, FoodPaymentSource.Customer, correlation, now, cancellationToken);
        if (order.Status == FoodOrderStatus.PendingPayment && order.PaymentStatus != FoodPaymentStatus.Failed)
            await unit.Order.Placed.StagePaymentAsync(order with { PaymentStatus = FoodPaymentRules.Move(order.PaymentStatus, FoodPaymentStatus.Failed) }, null, correlation, now, cancellationToken);
        return true;
    }

    /// <summary>Everything is checked again, because the provider may have taken a while. A customer must not get a checkout for an order that is over.</summary>
    private async Task<bool> HandOverAsync(Guid orderId, Guid attemptId, string gatewayOrderId, string correlation, FoodPaymentUnit unit, CancellationToken cancellationToken)
    {
        var order = (await unit.Order.Placed.LockPaymentAsync(orderId, cancellationToken))!;
        var attempt = (await unit.Payments.ListAsync(orderId, cancellationToken)).Single(attempt => attempt.Id == attemptId);
        var now = EntityVersion.Truncate(clock.GetUtcNow());
        RequirePayable(order, now);
        if (attempt.GatewayOrderId is { } known && known != gatewayOrderId)
        {
            log.ContradictoryAnswer(attempt.Provider, attempt.Id);
            throw Uncertain();
        }
        // It has failed in the meantime. The next request makes a new attempt.
        if (attempt.Status is not (FoodPaymentStatus.Pending or FoodPaymentStatus.Initiated)) throw Uncertain();
        if (attempt.Status == FoodPaymentStatus.Pending)
            await unit.Payments.StageAsync(attempt with { Status = FoodPaymentRules.MoveAttempt(attempt.Status, FoodPaymentStatus.Initiated), GatewayOrderId = gatewayOrderId }, FoodPaymentSource.Customer, correlation, now, cancellationToken);
        if (order.PaymentStatus != FoodPaymentStatus.Initiated)
            await unit.Order.Placed.StagePaymentAsync(order with { PaymentStatus = FoodPaymentRules.Move(order.PaymentStatus, FoodPaymentStatus.Initiated) }, null, correlation, now, cancellationToken);
        return true;
    }

    private static void RequirePayable(FoodOrderPayment order, DateTimeOffset now)
    {
        if (order.Method == FoodPaymentMethod.Online && (order.Status == FoodOrderStatus.Expired || (order.Status == FoodOrderStatus.PendingPayment && FoodPaymentRules.IsOver(order.DueAt!.Value, now))))
            throw new FoodCartException(FoodPaymentErrors.WindowOver, 409, "The time to pay this order is over. Please place a new order.");
        if (order.Status != FoodOrderStatus.PendingPayment) throw new FoodCartException(FoodPaymentErrors.NotPayable, 409, "This order cannot be paid online.");
    }

    /// <summary>Asks the provider about everything that is not settled, and applies the answers in one transaction.</summary>
    /// <param name="orderId">The order.</param>
    /// <param name="source">Who wants to know.</param>
    /// <param name="correlation">Kept with every event.</param>
    /// <param name="unlessAskedSince">Attempts that were asked after this moment are left alone.</param>
    /// <param name="line">Shared by a run.</param>
    /// <param name="cancellationToken">Of the request or of the host.</param>
    private async Task SettleAsync(Guid orderId, FoodPaymentSource source, string correlation, DateTimeOffset? unlessAskedSince, Line line, CancellationToken cancellationToken)
    {
        var answers = new Dictionary<Guid, GatewayPayment>();
        foreach (var attempt in await payments.ListAsync(orderId, cancellationToken))
        {
            if (!FoodPaymentRules.IsUnsettled(attempt.Status) || attempt.CheckedAt > unlessAskedSince) continue;
            if (await AskAsync(attempt, line, cancellationToken) is { } answer) answers[attempt.Id] = answer;
        }
        var reviews = await transactions.PayAsync((unit, ct) => ApplyAsync(orderId, answers, source, correlation, unit, ct), cancellationToken);
        // After the commit, so that nothing is announced that was not saved.
        foreach (var (reference, attemptId, reason) in reviews) log.NeedsReview(reference, attemptId, reason);
    }

    private async Task<GatewayPayment?> AskAsync(FoodPaymentAttempt attempt, Line line, CancellationToken cancellationToken)
    {
        if (gateways.Find(attempt.Provider) is not { } gateway || line.Unanswered >= CallsUntilGivenUp) return null;
        GatewayPayment answer;
        try { answer = await CallAsync(ct => gateway.FetchAsync(attempt.Id, attempt.GatewayOrderId, ct), line.Patience, cancellationToken); }
        catch (GatewayUnavailableException exception)
        {
            line.Unanswered++;
            log.GatewayUnavailable(attempt.Provider, attempt.Id, exception);
            return null;
        }
        line.Unanswered = 0;
        var isUsable = answer.State switch
        {
            GatewayPaymentState.Unknown => attempt.GatewayOrderId is null,
            GatewayPaymentState.Succeeded => IsOfAttempt(answer) && !string.IsNullOrWhiteSpace(answer.GatewayPaymentId) && answer.Currency is { Length: 3 } && answer.AmountMinor > 0,
            GatewayPaymentState.Open or GatewayPaymentState.Failed => IsOfAttempt(answer),
            _ => false
        };
        if (isUsable) return answer;
        log.ContradictoryAnswer(attempt.Provider, attempt.Id);
        return null;

        bool IsOfAttempt(GatewayPayment payment) => !string.IsNullOrWhiteSpace(payment.GatewayOrderId) && (attempt.GatewayOrderId is null || attempt.GatewayOrderId == payment.GatewayOrderId);
    }

    /// <summary>The only place where an order becomes paid, or ends without a payment.</summary>
    private async Task<IReadOnlyList<(string Reference, Guid AttemptId, string Reason)>> ApplyAsync(Guid orderId, Dictionary<Guid, GatewayPayment> answers, FoodPaymentSource source, string correlation, FoodPaymentUnit unit,
        CancellationToken cancellationToken)
    {
        if (await unit.Order.Placed.LockPaymentAsync(orderId, cancellationToken) is not { Method: FoodPaymentMethod.Online, DueAt: { } dueAt } before) return [];
        var (order, reviews) = (before, new List<(string, Guid, string)>());
        // As they are under the lock: another request may have settled one in the meantime.
        var attempts = (await unit.Payments.ListAsync(orderId, cancellationToken)).ToList();
        var now = EntityVersion.Truncate(clock.GetUtcNow());
        string? reason = null;

        for (var index = 0; index < attempts.Count; index++)
        {
            var attempt = attempts[index];
            if (!answers.TryGetValue(attempt.Id, out var answer) || !FoodPaymentRules.IsUnsettled(attempt.Status)) continue;
            var changed = attempt with { CheckedAt = now, GatewayOrderId = attempt.GatewayOrderId ?? answer.GatewayOrderId };
            if (answer.State == GatewayPaymentState.Succeeded)
            {
                var receipt = new FoodPaymentReceipt(answer.GatewayPaymentId!, answer.AmountMinor, answer.Currency!, EntityVersion.Truncate(answer.PaidAt ?? now));
                var review = await JudgeAsync(order, attempt, receipt, dueAt, now, unit, cancellationToken);
                changed = changed with { Status = FoodPaymentRules.MoveAttempt(attempt.Status, FoodPaymentStatus.Succeeded), FailureCode = null, Receipt = receipt, Review = review };
                if (order.Status == FoodOrderStatus.PendingPayment)
                {
                    order = order with { Status = review switch { null => FoodOrderStatus.Placed, FoodPaymentReview.PaidLate => FoodOrderStatus.Expired, _ => FoodOrderStatus.Cancelled } };
                    if (review is null) order = order with { AcceptBefore = now + ordering.AcceptanceTime };
                    reason = review;
                }
                // The money is there, whatever becomes of the order. That is never hidden.
                if (order.PaymentStatus != FoodPaymentStatus.Succeeded && FoodPaymentRules.CanMove(order.PaymentStatus, FoodPaymentStatus.Succeeded)) order = order with { PaymentStatus = FoodPaymentStatus.Succeeded };
                if (review is not null)
                {
                    order = order with { NeedsReview = true };
                    reviews.Add((order.Reference, attempt.Id, review));
                }
            }
            else if (answer.State == GatewayPaymentState.Failed && attempt.Status is FoodPaymentStatus.Pending or FoodPaymentStatus.Initiated)
            {
                changed = changed with { Status = FoodPaymentRules.MoveAttempt(attempt.Status, FoodPaymentStatus.Failed), FailureCode = AuditRedaction.Truncate(answer.FailureCode ?? "failed", 60) };
                if (order.Status == FoodOrderStatus.PendingPayment && index == attempts.Count - 1 && order.PaymentStatus != FoodPaymentStatus.Failed)
                    order = order with { PaymentStatus = FoodPaymentRules.Move(order.PaymentStatus, FoodPaymentStatus.Failed) };
            }
            else if (answer.State == GatewayPaymentState.Open && attempt.Status == FoodPaymentStatus.Pending)
            {
                changed = changed with { Status = FoodPaymentRules.MoveAttempt(attempt.Status, FoodPaymentStatus.Initiated) };
                if (order.Status == FoodOrderStatus.PendingPayment && order.PaymentStatus != FoodPaymentStatus.Initiated) order = order with { PaymentStatus = FoodPaymentRules.Move(order.PaymentStatus, FoodPaymentStatus.Initiated) };
            }
            attempts[index] = changed;
            await unit.Payments.StageAsync(changed, source, correlation, now, cancellationToken);
        }

        var isCertain = attempts.TrueForAll(attempt => !FoodPaymentRules.IsUnsettled(attempt.Status) || answers.ContainsKey(attempt.Id));
        if (order.Status == FoodOrderStatus.PendingPayment && FoodPaymentRules.IsOver(dueAt, now) && (isCertain || FoodPaymentRules.IsOver(dueAt + FoodPaymentRules.LongestUncertainty, now)))
        {
            order = order with { Status = FoodOrderStatus.Expired, PaymentStatus = FoodPaymentRules.Move(order.PaymentStatus, FoodPaymentStatus.Cancelled) };
            reason = FoodOrderEnd.NotPaidInTime;
            for (var index = 0; index < attempts.Count; index++)
            {
                if (attempts[index].Status is not (FoodPaymentStatus.Pending or FoodPaymentStatus.Initiated)) continue;
                attempts[index] = attempts[index] with { Status = FoodPaymentRules.MoveAttempt(attempts[index].Status, FoodPaymentStatus.Cancelled) };
                await unit.Payments.StageAsync(attempts[index], source, correlation, now, cancellationToken);
            }
        }
        order = order with { NextCheckAt = NextCheck(order, attempts, now, isCertain) };
        if (order != before) await unit.Order.Placed.StagePaymentAsync(order, reason, correlation, now, cancellationToken);
        return reviews;
    }

    /// <summary>Null if the money pays exactly this order. Otherwise why somebody must look at it.</summary>
    private static async Task<string?> JudgeAsync(FoodOrderPayment order, FoodPaymentAttempt attempt, FoodPaymentReceipt receipt, DateTimeOffset dueAt, DateTimeOffset now, FoodPaymentUnit unit, CancellationToken cancellationToken)
    {
        if (order.PaymentStatus is FoodPaymentStatus.Succeeded or FoodPaymentStatus.RefundPending or FoodPaymentStatus.Refunded) return FoodPaymentReview.PaidTwice;
        if (receipt.AmountMinor != attempt.Amount.MinorUnits || receipt.Currency != FoodMoney.Currency || attempt.Amount != order.Total) return FoodPaymentReview.WrongAmount;
        if (order.Status != FoodOrderStatus.PendingPayment || receipt.PaidAt >= dueAt || FoodPaymentRules.IsOver(dueAt + FoodPaymentRules.LongestUncertainty, now)) return FoodPaymentReview.PaidLate;

        // The same locks in the same order as when an order is placed, so that nothing can close the outlet at the same moment.
        if (await unit.Order.Partners.LockBusinessAsync(order.BusinessId, forChange: false, cancellationToken) is null) return FoodPaymentReview.OutletUnavailable;
        if (await unit.Order.Members.LockAccountAsync(order.CustomerId, cancellationToken) is not true) return FoodPaymentReview.AccountInactive;
        if (!(await unit.Order.Partners.LockOutletsForAssignmentAsync(order.BusinessId, [order.OutletId], cancellationToken)).Contains(order.OutletId)) return FoodPaymentReview.OutletUnavailable;
        return await FoodCartService.FindListedAsync(unit.Order.Cart, order.OutletId, now, cancellationToken) is { } outlet && OrderAcceptance.Decide(outlet.Operation, order.Fulfilment, now).IsAccepted
            ? null
            : FoodPaymentReview.OutletUnavailable;
    }

    /// <summary>When the worker looks at the order again. Null: everything is known.</summary>
    internal static DateTimeOffset? NextCheck(FoodOrderPayment order, IReadOnlyCollection<FoodPaymentAttempt> attempts, DateTimeOffset now, bool isCertain)
    {
        var dueAt = order.DueAt!.Value;
        if (order.Status != FoodOrderStatus.PendingPayment)
            return attempts.Any(attempt => FoodPaymentRules.IsUnsettled(attempt.Status)) ? FoodPaymentRules.NextLateCheck(dueAt, now) : null;
        var next = !isCertain ? now + CheckWhileUncertain
            : attempts.Any(attempt => attempt.Status is FoodPaymentStatus.Pending or FoodPaymentStatus.Initiated) ? now + CheckWhileOpen
            : dueAt;
        // At the end of the window, but never again at once.
        return next > dueAt && now < dueAt ? dueAt : next;
    }

    /// <summary>A call that takes too long counts as no answer.</summary>
    private async Task<T> CallAsync<T>(Func<CancellationToken, Task<T>> call, CancellationToken patience, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(GatewayTimeout, clock);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, patience, timeout.Token);
        try { return await call(either.Token); }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested) { throw new GatewayUnavailableException("The payment provider did not answer in time.", exception); }
    }

    private static FoodCartException Unavailable() => new(FoodPaymentErrors.Unavailable, 503, "Online payment is not available at the moment.");
    private static FoodCartException Uncertain() => new(FoodPaymentErrors.OutcomeUnknown, 503, "The payment provider did not answer. Please try again in a moment.");
}
