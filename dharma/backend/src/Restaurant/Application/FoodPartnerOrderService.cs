using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Restaurant.Application;

/// <inheritdoc cref="IFoodPartnerOrderService"/>
/// <remarks>
/// A step runs in one transaction (doc 38 §4): business, membership, account and outlet are locked and checked as for every partner command, then the order. State, event, notice and audit
/// record are saved together or not at all. What an order contains and what it costs is only ever read.
/// </remarks>
internal sealed class FoodPartnerOrderService(
    IFoodTransactions transactions, IFoodStore reads, IPartnerMembers members, IFoodPartnerOrderStore received, IFoodOrderStore orders, TimeProvider clock, IFoodPaymentLog log) : IFoodPartnerOrderService
{
    /// <summary>What a caller may see and do. An administrator sees everything and does nothing.</summary>
    private sealed record Viewer(FoodMemberRole? Role, bool OutletOperates)
    {
        public static Viewer Administrator { get; } = new(null, false);
        public bool IsAdministrator => Role is null;
        public bool SeesCustomers => Role is not { } role || FoodRolePermissions.Allows(role, FoodCapability.ViewOrderCustomers);
        public bool May(FoodOrderStep step) => Role is { } role && FoodRolePermissions.Allows(role, FoodOrderLifecycle.CapabilityFor(step)) && (step != FoodOrderStep.Accept || OutletOperates);
    }

    public async Task<PartnerFoodOrderPage> ListAsync(Guid userId, Guid businessId, FoodOrderQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (await members.FindActiveMemberAsync(businessId, userId, cancellationToken) is not { } member || await reads.GetBusinessAsync(businessId, cancellationToken) is not { Business.Archived: null }) throw FoodBusinessService.NotFound();
        var viewer = new Viewer(FoodMemberService.ToFood(member.Role), false);
        // Whoever must not see how an order is paid cannot find it out by filtering either.
        if (query.Method is not null && !viewer.SeesCustomers) throw FoodException.InvalidField("paymentMethod");
        // An owner reaches every outlet of the business, and the business is part of the filter.
        IReadOnlyCollection<Guid>? outlets = member.Role == PartnerRole.Owner ? null : await reads.GetAssignedOutletsAsync(member.Id, cancellationToken);
        if (query.OutletId is { } wanted)
        {
            if (outlets?.Contains(wanted) == false || await reads.FindBusinessOfOutletAsync(wanted, cancellationToken) != businessId) throw OutletNotFound();
            outlets = [wanted];
        }
        return await PageAsync(FilterOf(businessId, outlets, query), query, viewer, cancellationToken);
    }

    public async Task<PartnerFoodOrderPage> SearchAsync(Guid? businessId, FoodOrderQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return await PageAsync(FilterOf(businessId, query.OutletId is { } outlet ? [outlet] : null, query), query, Viewer.Administrator, cancellationToken);
    }

    public async Task<PartnerFoodOrder> GetAsync(FoodCaller member, Guid outletId, Guid orderId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(member);
        var (_, viewer) = await RequireAsync(member, outletId, cancellationToken);
        return await received.FindAsync(orderId, cancellationToken) is { } order && order.OutletId == outletId ? await ViewAsync(order, viewer, cancellationToken) : throw NotFound();
    }

    public async Task<PartnerFoodOrder?> FindAsync(Guid orderId, CancellationToken cancellationToken) =>
        await received.FindAsync(orderId, cancellationToken) is { } order ? await ViewAsync(order, Viewer.Administrator, cancellationToken) : null;

    public async Task<KitchenBoard> GetKitchenAsync(FoodCaller member, Guid outletId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(member);
        var (outlet, viewer) = await RequireAsync(member, outletId, cancellationToken);
        // What has left the kitchen is on the list of orders, not here.
        FoodOrderStatus[] shown = [.. FoodOrderLifecycle.Open.Where(status => status != FoodOrderStatus.Dispatched)];
        var (found, total) = await received.ListAsync(new FoodOrderFilter(outlet.BusinessId, [outletId], shown, null, null, null, null, null, OldestFirst: true, 0, KitchenBoard.MaxOrders), cancellationToken);
        var lines = await received.GetKitchenLinesAsync([.. found.Select(row => row.Order.OrderId)], cancellationToken);
        var now = clock.GetUtcNow();
        return new KitchenBoard(outletId, outlet.Profile.Name,
            [.. found.Select(row => new KitchenOrder(row.Order.OrderId, row.Order.Reference, FoodCodes.Of(row.Order.Status), FoodCodes.Of(row.Order.Fulfilment), row.Order.ReceivedAt, WaitsUntil(row.Order),
                [.. lines[row.Order.OrderId].Select(line => new PartnerOrderLine(line.Name, line.SizeName, line.Quantity, [.. line.AddOns.Select(addOn => new PartnerOrderAddOn(addOn.Name, addOn.Group))], null, null))],
                row.Units, StepsOf(row.Order, viewer, now), FoodETag.Order(row.Order.Version)))],
            total <= KitchenBoard.MaxOrders, now);
    }

    public async Task<PartnerFoodOrder> TakeStepAsync(FoodCaller member, Guid outletId, Guid orderId, FoodOrderStep orderStep, FoodOrderStepRequest request, string? ifMatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(request);
        if (member.IsAdministrator) throw new FoodException("permission_denied", 403, "Administrators only look at food orders.");
        var expected = FoodETag.Require(ifMatch, 'r');
        var note = FoodInput.OptionalText(request.Note, "note", FoodOrderEnd.NoteMaxLength);
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        var correlation = AuditRedaction.Truncate(member.Actor.CorrelationId, 128);

        var (order, isTooLate) = await transactions.RunAsync(new FoodCommand(member.Actor, $"food.order.{FoodCodes.Of(orderStep)}", FoodCommand.Order, orderId), async (unit, ct) =>
        {
            var capability = FoodOrderLifecycle.CapabilityFor(orderStep);
            var (outlets, _) = await FoodOutletService.LockAsync(unit, member, [outletId], capability, ct);
            var current = await unit.Received.LockAsync(orderId, ct);
            // The same answer for an order of another outlet as for one that never existed.
            if (current is null || current.OutletId != outletId) throw NotFound();
            // Again, because the lock may have been waited for.
            var now = unit.Now;
            if (!FoodOrderEnd.IsValid(orderStep, reason, current.Fulfilment)) throw FoodException.InvalidField("reason");
            if (reason == FoodOrderEnd.Other && note is null) throw FoodException.InvalidField("note");
            if (await IsRepetitionAsync(unit, current, expected, member, orderStep, reason, note, ct)) return (current, false);
            FoodETag.RequireCurrent(expected, current.Version);

            if (FoodOrderLifecycle.IsAnswerOverdue(current.Status, current.AcceptBefore, now))
            {
                // It ends here, also if no worker has seen it yet. The refusal follows after the commit.
                var ended = Expire(current, now);
                await unit.Received.StageAsync(ended, FoodOrderActor.System, ended.EndReason, null, correlation, now, ct);
                return (ended, true);
            }
            if (FoodOrderLifecycle.Next(orderStep, current.Status, current.Fulfilment) is not { } next) throw new FoodException(FoodOrderStepErrors.NotPossible, 409, "This is not possible for the order as it is now. Reload it.");
            if (!FoodOrderLifecycle.PaymentAllows(orderStep, current.Method, current.PaymentStatus)) throw new FoodException(FoodOrderStepErrors.NotPaid, 409, "This order is not paid.");
            // Pauses and closing times only concern new orders, and so does a licence that expires.
            if (orderStep == FoodOrderStep.Accept && !OrderAcceptance.IsDiscoverable(outlets[0].Operation)) throw new FoodException(FoodOrderStepErrors.OutletNotOperating, 409, "This outlet cannot accept orders at the moment. You can reject the order.");

            var changed = current with { Status = next, Version = current.Version + 1 };
            if (FoodOrderLifecycle.IsOver(next)) changed = changed with { EndedAt = now, EndReason = reason, NeedsReview = current.NeedsReview || (next != FoodOrderStatus.Completed && current.Method == FoodPaymentMethod.Online) };
            await unit.Received.StageAsync(changed, FoodOrderActor.Partner(member.Actor.UserId), reason, note, correlation, now, ct);
            unit.Record(current.BusinessId, now, new Dictionary<string, string?> { ["status"] = FoodCodes.Of(current.Status) },
                new Dictionary<string, string?> { ["status"] = FoodCodes.Of(next), ["reference"] = current.Reference, ["reason"] = reason });
            return (changed, false);
        }, cancellationToken);

        if (order.EndReason is { } why && order.Method == FoodPaymentMethod.Online) log.PaidOrderEnded(order.Reference, why);
        return isTooLate
            ? throw new FoodException(FoodOrderStepErrors.TooLate, 409, "The time to accept this order is over. The customer sees in the app that it was not accepted.")
            : await GetAsync(member, outletId, orderId, cancellationToken);
    }

    /// <summary>The end of an order that nobody has accepted in time. Money that was paid for it must be looked at.</summary>
    internal static FoodOrderProgress Expire(FoodOrderProgress order, DateTimeOffset now) => order with
    {
        Status = FoodOrderStatus.Expired, EndedAt = now, EndReason = FoodOrderEnd.NotAcceptedInTime, NeedsReview = order.NeedsReview || order.Method == FoodPaymentMethod.Online, Version = order.Version + 1
    };

    /// <summary>Whether this request has already been carried out, and only its answer was lost. Somebody else's step, or one with another reason, is no repetition.</summary>
    private static async Task<bool> IsRepetitionAsync(FoodUnit unit, FoodOrderProgress current, long expected, FoodCaller member, FoodOrderStep step, string? reason, string? note, CancellationToken cancellationToken)
    {
        if (expected != current.Version - 1) return false;
        var last = await unit.Received.GetLastEventAsync(current.OrderId, cancellationToken);
        return last.Actor == FoodOrderActor.Partner(member.Actor.UserId) && last.To == current.Status && last.From is { } from && FoodOrderLifecycle.Next(step, from, current.Fulfilment) == current.Status
            && last.Reason == reason && last.Note == note;
    }

    /// <summary>The outlet for reading, and what the caller is in it.</summary>
    private async Task<(FoodOutletDetails Outlet, Viewer Viewer)> RequireAsync(FoodCaller caller, Guid outletId, CancellationToken cancellationToken)
    {
        var outlet = await reads.GetOutletAsync(outletId, clock.GetUtcNow(), cancellationToken);
        if (outlet is null || outlet.Operation.Archived is not null || (await reads.GetBusinessAsync(outlet.BusinessId, cancellationToken))?.Business.Archived is not null) throw OutletNotFound();
        if (await members.FindActiveMemberAsync(outlet.BusinessId, caller.Actor.UserId, cancellationToken) is not { } member) throw OutletNotFound();
        var role = FoodMemberService.ToFood(member.Role);
        var membership = FoodMembership.Create(member.UserId, member.OrganizationId, role, member.IsActive, member.Role == PartnerRole.Owner ? null : await reads.GetAssignedOutletsAsync(member.Id, cancellationToken));
        return FoodAccess.Check(caller.Actor.UserId, [membership], new OutletRef(outlet.BusinessId, outletId), FoodCapability.ViewOrders) switch
        {
            FoodAccessResult.Granted => (outlet, new Viewer(role, OrderAcceptance.IsDiscoverable(outlet.Operation))),
            FoodAccessResult.PermissionDenied => throw new FoodException("permission_denied", 403, "Your role does not allow this.", audited: false),
            _ => throw OutletNotFound()
        };
    }

    private static FoodOrderFilter FilterOf(Guid? businessId, IReadOnlyCollection<Guid>? outlets, FoodOrderQuery query) => new(businessId, outlets, query.Statuses, query.Fulfilment, query.Method, query.Reference, query.From, query.To,
        // Work that is waiting: whoever has waited longest comes first.
        OldestFirst: query.Statuses.Count > 0 && query.Statuses.All(FoodOrderLifecycle.Open.Contains), (query.Page - 1) * query.PageSize, query.PageSize);

    private async Task<PartnerFoodOrderPage> PageAsync(FoodOrderFilter filter, FoodOrderQuery query, Viewer viewer, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        // Without an outlet there is nothing to ask the database.
        if (filter.Outlets is { Count: 0 }) return new PartnerFoodOrderPage([], new Dictionary<string, int>(), query.Page, query.PageSize, 0, now);
        var counts = await received.CountAsync(filter, cancellationToken);
        var (found, total) = await received.ListAsync(filter, cancellationToken);
        return new PartnerFoodOrderPage(
            [.. found.Select(row =>
            {
                var order = row.Order;
                return new PartnerFoodOrderSummary(order.OrderId, order.Reference, order.BusinessId, order.OutletId, row.OutletName, FoodCodes.Of(order.Status), FoodCodes.Of(order.Fulfilment), order.ReceivedAt, WaitsUntil(order), order.EndedAt,
                    viewer.SeesCustomers ? order.EndReason : null, row.Units, viewer is { IsAdministrator: false, SeesCustomers: true } && CustomerIsVisible(order, now) ? row.CustomerName : null,
                    viewer.SeesCustomers ? FoodCodes.Of(order.Method) : null, viewer.SeesCustomers ? FoodCodes.Of(order.PaymentStatus) : null, viewer.SeesCustomers ? order.NeedsReview : null, viewer.SeesCustomers ? row.TotalMinor : null);
            })],
            counts.ToDictionary(count => FoodCodes.Of(count.Key), count => count.Value), query.Page, query.PageSize, total, now);
    }

    private async Task<PartnerFoodOrder> ViewAsync(FoodOrderProgress order, Viewer viewer, CancellationToken cancellationToken)
    {
        var stored = await orders.FindAsync(order.CustomerId, order.OrderId, cancellationToken) ?? throw NotFound();
        var (now, sees) = (clock.GetUtcNow(), viewer.SeesCustomers);
        return new PartnerFoodOrder(order.OrderId, order.Reference, order.BusinessId, order.OutletId, stored.OutletName, FoodCodes.Of(order.Status), FoodCodes.Of(order.Fulfilment), order.ReceivedAt, WaitsUntil(order), order.EndedAt,
            sees ? order.EndReason : null,
            [.. stored.Lines.Select(line => new PartnerOrderLine(line.Name, line.SizeName, line.Quantity,
                [.. line.AddOns.OrderBy(addOn => addOn.GroupName, StringComparer.Ordinal).ThenBy(addOn => addOn.Name, StringComparer.Ordinal).Select(addOn => new PartnerOrderAddOn(addOn.Name, addOn.GroupName))],
                sees ? line.UnitPrice.MinorUnits : null, sees ? line.Total.MinorUnits : null))],
            stored.Lines.Sum(line => line.Quantity),
            sees && CustomerIsVisible(order, now) ? new PartnerOrderCustomer(stored.Contact.Name, stored.Contact.Phone, stored.Address) : null,
            sees ? new PartnerOrderPayment(FoodCodes.Of(order.Method), FoodCodes.Of(order.PaymentStatus), order.NeedsReview, stored.Items.MinorUnits, stored.DeliveryFee.MinorUnits, stored.Taxes, stored.Total.MinorUnits) : null,
            stored.CollectionInstructions,
            [.. stored.History.Select(entry => new PartnerOrderEvent(FoodCodes.Of(entry.To), entry.At, ActorOf(entry.Actor), viewer.IsAdministrator ? entry.Actor.UserId : null, sees ? entry.Reason : null, sees ? entry.Note : null))],
            StepsOf(order, viewer, now), now, FoodETag.Order(order.Version));
    }

    private static string ActorOf(FoodOrderActor actor) => actor.Type switch
    {
        FoodOrderActor.CustomerType => "customer",
        FoodOrderActor.PartnerType => "partner",
        _ => "system"
    };

    private static DateTimeOffset? WaitsUntil(FoodOrderProgress order) => FoodOrderLifecycle.IsWaitingForAnswer(order.Status) ? order.AcceptBefore : null;

    private static bool CustomerIsVisible(FoodOrderProgress order, DateTimeOffset now) => order.EndedAt is not { } end || now < end + FoodOrderLifecycle.CustomerVisibleAfterEnd;

    private static string[] StepsOf(FoodOrderProgress order, Viewer viewer, DateTimeOffset now) => FoodOrderLifecycle.IsAnswerOverdue(order.Status, order.AcceptBefore, now)
        ? []
        : [.. Enum.GetValues<FoodOrderStep>().Where(step => viewer.May(step) && FoodOrderLifecycle.Next(step, order.Status, order.Fulfilment) is not null && FoodOrderLifecycle.PaymentAllows(step, order.Method, order.PaymentStatus)).Select(FoodCodes.Of)];

    private static FoodException NotFound() => new(FoodOrderStepErrors.NotFound, 404, "The order was not found.", audited: false);
    private static FoodException OutletNotFound() => new("outlet_not_found", 404, "The outlet was not found.", audited: false);
}

/// <inheritdoc cref="IFoodOrderExpiry"/>
internal sealed class FoodOrderExpiry(IFoodCartTransactions transactions, IFoodPartnerOrderStore received, TimeProvider clock, IFoodPaymentLog log) : IFoodOrderExpiry
{
    public async Task<FoodOrderExpiryRun> RunAsync(int limit, CancellationToken cancellationToken)
    {
        var (ended, failed) = (0, 0);
        foreach (var orderId in await received.FindOverdueAsync(clock.GetUtcNow(), limit, cancellationToken))
        {
            try
            {
                if (await transactions.OrderAsync((unit, ct) => ExpireAsync(unit, orderId, ct), cancellationToken) is not { } order) continue;
                ended++;
                if (order.Method == FoodPaymentMethod.Online) log.PaidOrderEnded(order.Reference, order.EndReason!);
            }
            // One order must not keep the others waiting.
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                failed++;
                log.ExpiryFailed(orderId, exception);
            }
        }
        return new FoodOrderExpiryRun(ended, failed);
    }

    /// <summary>Null if somebody was faster.</summary>
    private async Task<FoodOrderProgress?> ExpireAsync(FoodOrderUnit unit, Guid orderId, CancellationToken cancellationToken)
    {
        var order = await unit.Received.LockAsync(orderId, cancellationToken);
        var now = EntityVersion.Truncate(clock.GetUtcNow());
        if (order is null || !FoodOrderLifecycle.IsAnswerOverdue(order.Status, order.AcceptBefore, now)) return null;
        var ended = FoodPartnerOrderService.Expire(order, now);
        await unit.Received.StageAsync(ended, FoodOrderActor.System, ended.EndReason, null, $"food-orders-{Guid.NewGuid():N}", now, cancellationToken);
        return ended;
    }
}
