using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Dharma.Restaurant.Domain;

namespace Dharma.Restaurant.Application;

/// <summary>A cart, checked and priced at one moment.</summary>
/// <param name="Cart">As it was read.</param>
/// <param name="Outlet">Null if customers cannot find it now.</param>
/// <param name="Fulfilment">Delivery or takeaway.</param>
/// <param name="Address">For delivery only.</param>
/// <param name="Terms">Of the outlet.</param>
/// <param name="Dishes">Those of the cart that the menu shows, by id.</param>
/// <param name="Lines">In the order of the cart.</param>
/// <param name="Items">All lines without a problem.</param>
/// <param name="AddOns">The share of the add-ons in it.</param>
/// <param name="DeliveryFee">Zero for takeaway.</param>
/// <param name="Taxes">By the approved model.</param>
/// <param name="Blockers">Empty if it can be ordered.</param>
internal sealed record PricedFoodCart(
    StoredFoodCart Cart, CatalogueOutletSource? Outlet, FulfilmentType Fulfilment, FoodDeliveryAddress? Address, FoodOrderTerms Terms, IReadOnlyDictionary<Guid, MenuItem> Dishes,
    IReadOnlyList<FoodQuoteLine> Lines, FoodMoney Items, FoodMoney AddOns, FoodMoney DeliveryFee, FoodTaxes Taxes, IReadOnlyList<string> Blockers)
{
    public FoodMoney AddedTax => FoodMoney.FromMinorUnits(Taxes.AddedMinor);
    public FoodMoney Total => Items + DeliveryFee + AddedTax;
    public bool HasNewPrice => Lines.Any(line => line.PreviousUnitPriceMinor is not null);

    /// <summary>Whether everything is as the customer saw it in the quote.</summary>
    public bool IsWhatWasQuoted(StoredFoodQuote quote) => Blockers.Count == 0 && Cart.Version == quote.CartVersion && Fingerprint() == quote.Fingerprint;

    /// <summary>Names count too: a dish that was renamed is not what the customer agreed to. The price at which it was added does not.</summary>
    public string Fingerprint()
    {
        var text = new StringBuilder();
        void Add(params object?[] values)
        {
            // With its length, so that no two different contents give the same text.
            foreach (var value in values)
            {
                var part = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                text.Append(CultureInfo.InvariantCulture, $"{part.Length}:{part};");
            }
        }
        Add("v1", Cart.OutletId, Fulfilment, Address?.Id, Address?.PostalCode, Address?.UpdatedAt.UtcTicks);
        foreach (var line in Lines.OrderBy(line => line.Id))
        {
            Add(line.Id, line.ItemId, line.Name, line.SizeName, line.Quantity, line.BasePriceMinor, line.AddOns.Count);
            foreach (var addOn in line.AddOns.OrderBy(addOn => addOn.Id)) Add(addOn.Id, addOn.Name, addOn.PriceMinor);
        }
        Add(Items.MinorUnits, DeliveryFee.MinorUnits, Taxes.Mode, Taxes.AddedMinor);
        foreach (var component in Taxes.Components) Add(component.Name, component.AmountMinor, component.IsIncluded);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}

/// <summary>The only place that decides what a food cart costs and whether it can be ordered. The quote and the order both use it, so they cannot disagree.</summary>
internal sealed class FoodCartPricing(IFoodTaxCalculator taxes, TimeProvider clock)
{
    /// <exception cref="FoodCartException">There is nothing to price: no active account, no cart, an expired one, or an unknown address.</exception>
    public async Task<PricedFoodCart> PriceAsync(FoodCartUnit unit, Guid customerId, FulfilmentType fulfilment, Guid? addressId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (!await unit.Customers.IsActiveAsync(customerId, cancellationToken)) throw AccountNotEligible();
        if (await unit.Store.FindAsync(customerId, cancellationToken) is not { OutletId: { } outletId } cart)
            throw new FoodCartException(FoodCheckoutErrors.CartEmpty, 409, "Your food cart is empty.");
        if (FoodCartLimits.IsExpired(cart.LastActivityAt, now)) throw FoodCartService.Conflict(cart, now);
        var address = addressId is { } id
            ? await unit.Customers.FindAddressAsync(customerId, id, cancellationToken) ?? throw new FoodCartException(FoodCheckoutErrors.AddressNotFound, 404, "The address was not found.")
            : null;

        var outlet = await FoodCartService.FindListedAsync(unit, outletId, now, cancellationToken);
        var terms = await unit.Outlets.FindTermsInTransactionAsync(outletId, cancellationToken);
        var dishes = outlet is null ? [] : await FoodCartService.DishesAsync(unit, outletId, cart.Lines.Select(line => line.ItemId), cancellationToken);
        var lines = new List<FoodQuoteLine>(cart.Lines.Count);
        foreach (var line in cart.Lines) lines.Add(LineOf(line, dishes.GetValueOrDefault(line.ItemId)));
        var items = FoodMoney.FromMinorUnits(lines.Sum(line => line.LineTotalMinor ?? 0));
        var fee = fulfilment == FulfilmentType.Delivery ? terms.DeliveryFee : FoodMoney.Zero;

        var blockers = new List<string>();
        if ((outlet is null ? FoodCheckoutBlockers.OutletUnavailable : FoodCheckoutBlockers.Of(OrderAcceptance.Decide(outlet.Operation, fulfilment, now).Reason)) is { } obstacle) blockers.Add(obstacle);
        if (address is not null)
        {
            if (address.Country != "IN" || !DeliveryArea.IsPostalCode(address.PostalCode)) blockers.Add(FoodCheckoutBlockers.AddressInvalid);
            // An outlet without delivery has no use for the question.
            else if (!blockers.Contains(FoodCheckoutBlockers.FulfilmentNotOffered) && !(await unit.Outlets.ReadServingAsync(address.PostalCode, cancellationToken)).Contains(outletId))
                blockers.Add(FoodCheckoutBlockers.PinNotServed);
        }
        if (lines.Exists(line => line.Problem is not null)) blockers.Add(FoodCheckoutBlockers.ItemsUnavailable);
        else if (fulfilment == FulfilmentType.Delivery && items < terms.MinimumOrder) blockers.Add(FoodCheckoutBlockers.MinimumNotReached);

        return new PricedFoodCart(cart, outlet, fulfilment, address, terms, dishes, lines, items, FoodMoney.FromMinorUnits(lines.Sum(line => line.AddOnsMinor * line.Quantity ?? 0)), fee,
            taxes.Calculate(new FoodTaxBase(outletId, fulfilment, items, fee)), blockers);
    }

    internal static FoodCartException AccountNotEligible() => new(FoodCheckoutErrors.AccountNotEligible, 403, "This account cannot order.");

    private static FoodQuoteLine LineOf(StoredFoodCartLine line, MenuItem? dish)
    {
        var selection = DishSelection.OfVariant(dish, line.VariantId, line.AddOnIds);
        if (selection.Problem is { } problem)
            return new FoodQuoteLine(line.Id, line.ItemId, line.ItemName, line.VariantName, [.. line.AddOns.Select(addOn => new FoodQuoteAddOn(addOn.Id, addOn.Name, null))], line.Quantity, problem,
                null, null, null, null, null);
        var prices = dish!.AddOnGroups.SelectMany(group => group.AddOns).ToDictionary(addOn => addOn.Id, addOn => addOn.Price.MinorUnits);
        var (unitPrice, basePrice) = (selection.UnitPrice, selection.Variant!.Price);
        return new FoodQuoteLine(line.Id, line.ItemId, line.ItemName, line.VariantName, [.. line.AddOns.Select(addOn => new FoodQuoteAddOn(addOn.Id, addOn.Name, prices[addOn.Id]))], line.Quantity, null,
            basePrice.MinorUnits, (unitPrice - basePrice).MinorUnits, unitPrice.MinorUnits, unitPrice == line.AddedPrice ? null : line.AddedPrice.MinorUnits, (unitPrice * line.Quantity).MinorUnits);
    }
}
