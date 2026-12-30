using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Restaurant.Application;

/// <inheritdoc cref="IFoodCheckoutService"/>
/// <remarks>
/// Like a change of the cart, it has two steps. First everything is read as of one moment and priced; then the cart is locked, and the quote is saved only if the
/// cart is still the same. Menu and outlet can change in between, which harms nothing: a quote promises nothing, and an order prices everything again and
/// compares the fingerprint (doc 33 §6).
/// </remarks>
internal sealed class FoodCheckoutService(IFoodCartTransactions transactions, IFoodTaxCalculator taxes, TimeProvider clock, FoodPaymentGateways gateways) : IFoodCheckoutService
{
    private const int MaxAttempts = 3;

    private readonly FoodCartPricing pricing = new(taxes, clock);

    public async Task<FoodQuoteView> QuoteAsync(Guid customerId, FoodQuoteRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var fulfilment = request.Fulfilment switch
        {
            "delivery" => FulfilmentType.Delivery,
            "takeaway" => FulfilmentType.Takeaway,
            _ => throw new FoodCartException(FoodCheckoutErrors.InvalidFulfilment, 422, "Choose delivery or takeaway.")
        };
        var addressId = fulfilment == FulfilmentType.Delivery ? request.AddressId : null;
        if (fulfilment == FulfilmentType.Delivery && addressId is null) throw new FoodCartException(FoodCheckoutErrors.AddressRequired, 422, "Choose a delivery address.");

        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var priced = await transactions.ReadAsync((unit, ct) => pricing.PriceAsync(unit, customerId, fulfilment, addressId, ct), cancellationToken);
            if (priced.Blockers.Count > 0) return View(priced, null);
            var saved = await transactions.CheckoutAsync(async (carts, quotes, ct) =>
            {
                var cart = await carts.LockAsync(customerId, ct);
                // As exact as the database keeps it, so that the first answer and every later one say the same.
                var now = EntityVersion.Truncate(clock.GetUtcNow());
                if (cart is null || cart.Version != priced.Cart.Version || FoodCartLimits.IsExpired(cart.LastActivityAt, now)) return null;
                var quote = QuoteOf(priced, await quotes.FindAsync(customerId, ct), now);
                await quotes.StageAsync(customerId, quote, ct);
                return quote;
            }, cancellationToken);
            if (saved is not null) return View(priced, saved);
        }
        throw FoodCartService.Busy();
    }

    public async Task<FoodQuoteView> ConfirmAsync(Guid customerId, Guid quoteId, CancellationToken cancellationToken)
    {
        var priced = await transactions.ReadAsync(async (unit, ct) =>
        {
            var quote = Require(await unit.Quotes.FindAsync(customerId, ct), quoteId, clock.GetUtcNow());
            PricedFoodCart present;
            try { present = await pricing.PriceAsync(unit, customerId, quote.Fulfilment, quote.AddressId, ct); }
            // The cart is empty or the address is gone, for example. A new quote says what it is.
            catch (FoodCartException refusal) when (refusal.Status is 404 or 409) { throw Changed(); }
            return present.IsWhatWasQuoted(quote) ? present : throw Changed();
        }, cancellationToken);
        var confirmed = await transactions.CheckoutAsync(async (carts, quotes, ct) =>
        {
            var cart = await carts.LockAsync(customerId, ct);
            var now = clock.GetUtcNow();
            var quote = Require(await quotes.FindAsync(customerId, ct), quoteId, now);
            if (cart?.Version != quote.CartVersion) throw Changed();
            if (quote.ConfirmedAt is not null || !quote.NeedsConfirmation) return quote;
            quote = quote with { ConfirmedAt = now };
            await quotes.StageAsync(customerId, quote, ct);
            return quote;
        }, cancellationToken);
        return View(priced, confirmed);
    }

    /// <summary>The current quote of the customer, not used and not expired.</summary>
    internal static StoredFoodQuote Require(StoredFoodQuote? quote, Guid quoteId, DateTimeOffset now)
    {
        if (quote is null || quote.QuoteId != quoteId) throw new FoodCartException(FoodCheckoutErrors.QuoteNotFound, 404, "This quote is not the current one. Please check the new one.");
        // Its cart is gone as well, so this is only the clearer answer.
        if (quote.ConsumedAt is not null) throw new FoodCartException(FoodCheckoutErrors.QuoteUsed, 409, "An order was already placed with this quote.");
        return FoodQuoteRules.IsExpired(quote.ExpiresAt, now)
            ? throw new FoodCartException(FoodCheckoutErrors.QuoteExpired, 409, "This quote has expired. Please check the new one.")
            : quote;
    }

    internal static FoodCartException Changed() => new(FoodCheckoutErrors.QuoteChanged, 409, "Something has changed since this quote was made. Please check the new one.");

    /// <summary>Quote and order ask the same question. Null if the outlet takes cash for this total.</summary>
    internal static string? CashObstacle(FoodCashTerms cash, FoodMoney total) => !cash.IsEnabled ? FoodPaymentErrors.CashNotOffered : cash.Allows(total) ? null : FoodPaymentErrors.CashLimitExceeded;

    /// <summary>A quote that says the same as the last one keeps the consent, and also the need for it.</summary>
    private static StoredFoodQuote QuoteOf(PricedFoodCart priced, StoredFoodQuote? last, DateTimeOffset now)
    {
        var fingerprint = priced.Fingerprint();
        var isSame = last?.Fingerprint == fingerprint;
        var isComparable = last is not null && last.CartVersion == priced.Cart.Version && last.Fulfilment == priced.Fulfilment && last.AddressId == priced.Address?.Id;
        var previousTotal = isSame ? last!.PreviousTotal : isComparable && last!.Total != priced.Total ? last.Total : (FoodMoney?)null;
        return new StoredFoodQuote(Guid.NewGuid(), priced.Cart.OutletId!.Value, priced.Cart.Version, priced.Fulfilment, priced.Address?.Id, priced.Items, priced.DeliveryFee, priced.AddedTax,
            priced.Total, previousTotal, priced.HasNewPrice || previousTotal is not null, isSame ? last!.ConfirmedAt : null, fingerprint, now, FoodQuoteRules.ExpiryOf(now, priced.Cart.LastActivityAt), ConsumedAt: null);
    }

    private FoodQuoteView View(PricedFoodCart priced, StoredFoodQuote? quote)
    {
        var isDelivery = priced.Fulfilment == FulfilmentType.Delivery;
        var warnings = new List<string>();
        if (priced.HasNewPrice) warnings.Add(FoodQuoteWarnings.PriceChanged);
        if (quote?.PreviousTotal is not null) warnings.Add(FoodQuoteWarnings.TotalChanged);
        var cash = priced.Terms.Cash;
        var cashProblem = CashObstacle(cash, priced.Total);
        return new FoodQuoteView(quote?.QuoteId,
            quote is null ? FoodQuoteStatus.Blocked : quote.NeedsConfirmation && quote.ConfirmedAt is null ? FoodQuoteStatus.NeedsConfirmation : FoodQuoteStatus.Ready,
            quote?.ExpiresAt, priced.Cart.Version, FoodMoney.Currency,
            new FoodQuoteOutlet(priced.Cart.OutletId!.Value, priced.Cart.OutletName!, priced.Outlet is { } outlet ? FoodCodes.Of(outlet.Kind) : null), isDelivery ? "delivery" : "takeaway",
            priced.Address is { } address ? new FoodQuoteAddress(address.Id, address.PostalCode) : null,
            isDelivery || priced.Outlet is null ? null : new FoodQuotePickup(priced.Outlet.Address, priced.Terms.CollectionInstructions),
            priced.Lines, priced.Items.MinorUnits, priced.AddOns.MinorUnits, priced.DeliveryFee.MinorUnits, priced.Taxes, quote?.Total.MinorUnits, quote?.PreviousTotal?.MinorUnits,
            isDelivery ? priced.Terms.MinimumOrder.MinorUnits : 0,
            new FoodQuotePayment(cashProblem is null, cashProblem, cash.IsEnabled ? cash.Maximum?.MinorUnits : null, gateways.IsAvailable), priced.Blockers, warnings);
    }
}
