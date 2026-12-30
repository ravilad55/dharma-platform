using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Restaurant.Application;

/// <inheritdoc cref="IFoodOrderService"/>
/// <remarks>
/// One transaction does everything or nothing (doc 34 §4). It locks the customer's cart first, so the requests of one customer run one after the other and
/// a repetition always finds the order of the first request. Then it locks business, account and outlet, in the order of all partner commands. Every change of a menu, of
/// hours, delivery area, licence or terms needs the outlet, so what is priced here is still true when the order is saved.
/// </remarks>
internal sealed class FoodOrderService(IFoodCartTransactions transactions, IFoodOrderStore orders, IFoodTaxCalculator taxes, TimeProvider clock, FoodOrdering ordering, FoodPaymentGateways gateways) : IFoodOrderService
{
    private readonly FoodCartPricing pricing = new(taxes, clock);

    private sealed record Command(Guid CustomerId, Guid QuoteId, FoodPaymentMethod Method, string Key, string CorrelationId);

    public async Task<FoodOrderView?> FindAsync(Guid customerId, Guid orderId, CancellationToken cancellationToken) =>
        await orders.FindAsync(customerId, orderId, cancellationToken) is { } order ? View(order) : null;

    public async Task<FoodOrderPage> ListAsync(Guid customerId, int page, int pageSize, CancellationToken cancellationToken)
    {
        if (!FoodOrderPage.IsValid(page, pageSize)) throw new ArgumentOutOfRangeException(nameof(page), "The page was not checked.");
        var (found, total) = await orders.ListAsync(customerId, (page - 1) * pageSize, pageSize, cancellationToken);
        return new FoodOrderPage([.. found.Select(order => new FoodOrderSummary(order.Id, order.Reference, FoodCodes.Of(order.Status), FoodCodes.Of(order.PaymentMethod), FoodCodes.Of(order.PaymentStatus),
            order.PaymentNeedsReview, order.CreatedAt, FoodMoney.Currency, order.OutletName, FoodCodes.Of(order.Fulfilment), order.Units, order.TotalMinor) { EndReason = FoodOrderEnd.ForCustomer(order.EndReason) })], page, pageSize, total);
    }

    public async Task<FoodOrderView> PlaceAsync(Guid customerId, PlaceFoodOrder request, string? idempotencyKey, string correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);
        if (!FoodOrderKey.IsValid(idempotencyKey)) throw new FoodCartException(FoodOrderErrors.InvalidKey, 422, "A valid Idempotency-Key is required.");
        if (request.QuoteId is not { } quoteId || quoteId == Guid.Empty) throw new FoodCartException(FoodOrderErrors.QuoteRequired, 422, "Name the quote to order.");
        var method = request.PaymentMethod switch
        {
            "cod" => FoodPaymentMethod.Cod,
            "online" => FoodPaymentMethod.Online,
            _ => throw new FoodCartException(FoodOrderErrors.InvalidPaymentMethod, 422, "Choose cod or online.")
        };
        var command = new Command(customerId, quoteId, method, idempotencyKey!, AuditRedaction.Truncate(correlationId, 128));
        return View(await transactions.OrderAsync((unit, ct) => ExecuteAsync(command, unit, ct), cancellationToken));
    }

    /// <summary>Every refusal is thrown, so the transaction is rolled back, and quote and cart stay as they were.</summary>
    private async Task<StoredFoodOrder> ExecuteAsync(Command command, FoodOrderUnit unit, CancellationToken cancellationToken)
    {
        var cart = await unit.Cart.Store.LockAsync(command.CustomerId, cancellationToken);
        if (await unit.Placed.FindByKeyAsync(command.CustomerId, command.Key, cancellationToken) is { } earlier)
        {
            return earlier.QuoteId == command.QuoteId && earlier.PaymentMethod == command.Method
                ? earlier
                : throw new FoodCartException(FoodOrderErrors.KeyConflict, 409, "The idempotency key was already used for a different request.");
        }
        // After the lookup: a customer whose answer was lost still finds the order.
        if (!ordering.IsEnabled) throw new FoodCartException(FoodOrderErrors.Disabled, 403, "Food orders are not available.");

        // Before the cart is emptied for an order that nobody could pay.
        if (command.Method == FoodPaymentMethod.Online && !gateways.IsAvailable) throw new FoodCartException(FoodPaymentErrors.Unavailable, 409, "Online payment is not available at the moment.");

        var quote = FoodCheckoutService.Require(await unit.Cart.Quotes.FindAsync(command.CustomerId, cancellationToken), command.QuoteId, clock.GetUtcNow());
        if (cart?.OutletId != quote.OutletId || cart.Version != quote.CartVersion) throw FoodCheckoutService.Changed();
        if (quote.NeedsConfirmation && quote.ConfirmedAt is null)
            throw new FoodCartException(FoodOrderErrors.QuoteNotConfirmed, 409, "The price has changed. Please confirm this quote first.");

        var businessId = await LockSellerAsync(command.CustomerId, quote.OutletId, unit, cancellationToken);
        var priced = await PriceAsync(command.CustomerId, quote, unit.Cart, cancellationToken);
        if (!priced.IsWhatWasQuoted(quote) || priced.Total != quote.Total) throw FoodCheckoutService.Changed();
        if (command.Method == FoodPaymentMethod.Cod && FoodCheckoutService.CashObstacle(priced.Terms.Cash, priced.Total) is { } obstacle)
            throw new FoodCartException(obstacle, 409, obstacle == FoodPaymentErrors.CashNotOffered ? "This restaurant or kitchen takes no cash." : "This order is too large for cash.");

        // As exact as the database keeps it. Read after the locks, because the request may have waited for them.
        var now = EntityVersion.Truncate(clock.GetUtcNow());
        FoodCheckoutService.Require(quote, command.QuoteId, now);
        var (contact, address) = await WhoAndWhereAsync(command.CustomerId, priced, unit.Placed, cancellationToken);
        var order = OrderOf(command, businessId, quote, priced, contact, address, now);
        unit.Placed.Stage(order, command.CorrelationId);
        await unit.Cart.Quotes.StageAsync(command.CustomerId, quote with { ConsumedAt = now }, cancellationToken);
        unit.Cart.Store.StageReset(null, now);
        return order;
    }

    /// <summary>Shared locks: orders for the same outlet do not wait for each other, only changes by the partner and by administrators do.</summary>
    private static async Task<Guid> LockSellerAsync(Guid customerId, Guid outletId, FoodOrderUnit unit, CancellationToken cancellationToken)
    {
        // The business of an outlet never changes.
        var businessId = await unit.Partners.FindBusinessOfOutletAsync(outletId, cancellationToken) ?? throw FoodCheckoutService.Changed();
        if (await unit.Partners.LockBusinessAsync(businessId, forChange: false, cancellationToken) is null) throw FoodCheckoutService.Changed();
        if (await unit.Members.LockAccountAsync(customerId, cancellationToken) is not true) throw FoodCartPricing.AccountNotEligible();
        // The same shared lock that an assignment takes. An archived outlet is not among the result.
        return (await unit.Partners.LockOutletsForAssignmentAsync(businessId, [outletId], cancellationToken)).Contains(outletId) ? businessId : throw FoodCheckoutService.Changed();
    }

    private async Task<PricedFoodCart> PriceAsync(Guid customerId, StoredFoodQuote quote, FoodCartUnit unit, CancellationToken cancellationToken)
    {
        try { return await pricing.PriceAsync(unit, customerId, quote.Fulfilment, quote.AddressId, cancellationToken); }
        // The address is gone, for example. A new quote says what it is.
        catch (FoodCartException refusal) when (refusal.Status is 404 or 409) { throw FoodCheckoutService.Changed(); }
    }

    private static async Task<(FoodOrderContact Contact, FoodOrderAddress? Address)> WhoAndWhereAsync(Guid customerId, PricedFoodCart priced, IFoodOrderStore orders, CancellationToken cancellationToken)
    {
        if (priced.Address is not { } quoted) return (await orders.GetAccountContactAsync(customerId, cancellationToken), null);
        // The address has no lock, so it must be the very one that was priced a moment ago.
        if (await orders.FindDestinationAsync(customerId, quoted.Id, cancellationToken) is not { } destination || destination.UpdatedAt != quoted.UpdatedAt || destination.Address.PostalCode != quoted.PostalCode)
            throw FoodCheckoutService.Changed();
        var (contact, address) = (destination.Contact, destination.Address);
        return new[] { contact.Name, contact.Phone, address.Line1, address.City, address.State }.Any(string.IsNullOrWhiteSpace)
            ? throw new FoodCartException(FoodOrderErrors.AddressIncomplete, 422, "The delivery address is incomplete. Please complete it.")
            : (contact, address);
    }

    /// <summary>Everything is copied, so that nothing that happens to the menu, the outlet or the address later can change the order.</summary>
    private StoredFoodOrder OrderOf(Command command, Guid businessId, StoredFoodQuote quote, PricedFoodCart priced, FoodOrderContact contact, FoodOrderAddress? address, DateTimeOffset now)
    {
        var outlet = priced.Outlet!;
        var isTakeaway = priced.Fulfilment == FulfilmentType.Takeaway;
        var variants = priced.Cart.Lines.ToDictionary(line => line.Id, line => line.VariantId);
        var lines = priced.Lines.Select(line => new StoredFoodOrderLine(line.ItemId, line.Name, variants[line.Id], line.SizeName, line.Quantity, FoodMoney.FromMinorUnits(line.BasePriceMinor!.Value),
            [.. line.AddOns.Select(addOn => AddOnOf(addOn, priced.Dishes[line.ItemId]))])).ToArray();
        // The lines are what is delivered, and the quote is what the customer agreed to. They must say the same.
        if (lines.Aggregate(FoodMoney.Zero, (sum, line) => sum + line.Total) != quote.Items) throw new InvalidOperationException("The lines of the order do not add up to its quote.");
        var isCash = command.Method == FoodPaymentMethod.Cod;
        var status = FoodOrderRules.InitialStatus(command.Method);
        return new StoredFoodOrder(Guid.NewGuid(), FoodOrderReference.Create(), command.CustomerId, businessId, quote.OutletId, priced.Cart.OutletName!, outlet.Kind, quote.QuoteId, quote.CartVersion, priced.Fulfilment,
            status, command.Method, FoodPaymentStatus.Pending, lines, quote.Items, priced.AddOns, quote.DeliveryFee, priced.Taxes, quote.Total, contact, address,
            // The street of a cloud kitchen is never shown to customers, not even with an order.
            isTakeaway && outlet.Kind == OutletKind.Restaurant ? outlet.Address : null, isTakeaway ? priced.Terms.CollectionInstructions : null, command.Key, now)
        {
            PaymentDueAt = isCash ? null : now + FoodPaymentRules.Window, ReceivedAt = isCash ? now : null, AcceptBefore = isCash ? now + ordering.AcceptanceTime : null,
            History = [new StoredFoodOrderEvent(1, null, status, FoodOrderActor.Customer(command.CustomerId), null, null, now)]
        };
    }

    private static StoredFoodOrderAddOn AddOnOf(FoodQuoteAddOn addOn, MenuItem dish)
    {
        var group = dish.AddOnGroups.Single(group => group.AddOns.Any(other => other.Id == addOn.Id));
        return new StoredFoodOrderAddOn(addOn.Id, addOn.Name, group.Id, group.Name, FoodMoney.FromMinorUnits(addOn.PriceMinor!.Value));
    }

    private static FoodOrderView View(StoredFoodOrder order)
    {
        var isDelivery = order.Fulfilment == FulfilmentType.Delivery;
        return new FoodOrderView(order.Id, order.Reference, FoodCodes.Of(order.Status), FoodCodes.Of(order.PaymentMethod), FoodCodes.Of(order.PaymentStatus), order.PaymentDueAt, order.PaymentNeedsReview, order.CreatedAt, FoodMoney.Currency,
            new FoodOrderOutlet(order.OutletId, order.OutletName, FoodCodes.Of(order.OutletKind)), FoodCodes.Of(order.Fulfilment), order.Contact, order.Address,
            isDelivery ? null : new FoodQuotePickup(order.CollectionAddress, order.CollectionInstructions),
            [.. order.Lines.Select(line => new FoodOrderLine(line.ItemId, line.Name, line.SizeName,
                [.. line.AddOns.OrderBy(addOn => addOn.Name, StringComparer.Ordinal).ThenBy(addOn => addOn.AddOnId)
                    .Select(addOn => new FoodOrderAddOn(addOn.Name, addOn.GroupName, line.Quantity, addOn.Price.MinorUnits, (addOn.Price * line.Quantity).MinorUnits))],
                line.Quantity, line.BasePrice.MinorUnits, line.AddOnsPrice.MinorUnits, line.UnitPrice.MinorUnits, line.Total.MinorUnits))],
            order.Items.MinorUnits, order.AddOns.MinorUnits, order.DeliveryFee.MinorUnits, order.Taxes, order.Total.MinorUnits)
        {
            EndReason = FoodOrderEnd.ForCustomer(order.EndReason), History = [.. order.History.Select(entry => new FoodOrderMoment(FoodCodes.Of(entry.To), entry.At))]
        };
    }
}
