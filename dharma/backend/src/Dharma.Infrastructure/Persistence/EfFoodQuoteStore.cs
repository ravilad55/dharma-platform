using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

/// <summary>The only class that touches the table of the quotes. It has no lock of its own: the lock on the customer's cart covers it (doc 33 §3).</summary>
internal sealed class EfFoodQuoteStore(DharmaDbContext dbContext) : IFoodQuoteStore
{
    public async Task<StoredFoodQuote?> FindAsync(Guid customerId, CancellationToken cancellationToken) =>
        await dbContext.FoodQuotes.AsNoTracking().SingleOrDefaultAsync(quote => quote.CustomerId == customerId, cancellationToken) is { } row
            ? new StoredFoodQuote(row.QuoteId, row.OutletId, row.CartVersion, row.Fulfilment, row.AddressId, FoodMoney.FromMinorUnits(row.ItemsMinor), FoodMoney.FromMinorUnits(row.DeliveryFeeMinor),
                FoodMoney.FromMinorUnits(row.AddedTaxMinor), FoodMoney.FromMinorUnits(row.TotalMinor), row.PreviousTotalMinor is { } previous ? FoodMoney.FromMinorUnits(previous) : null,
                row.NeedsConfirmation, row.ConfirmedAtUtc, row.Fingerprint, row.CreatedAtUtc, row.ExpiresAtUtc, row.ConsumedAtUtc)
            : null;

    public async Task StageAsync(Guid customerId, StoredFoodQuote quote, CancellationToken cancellationToken)
    {
        var row = await dbContext.FoodQuotes.SingleOrDefaultAsync(row => row.CustomerId == customerId, cancellationToken);
        if (row is null) dbContext.FoodQuotes.Add(row = new FoodQuoteRecord { CustomerId = customerId });
        (row.QuoteId, row.OutletId, row.CartVersion, row.Fulfilment, row.AddressId) = (quote.QuoteId, quote.OutletId, quote.CartVersion, quote.Fulfilment, quote.AddressId);
        (row.ItemsMinor, row.DeliveryFeeMinor, row.AddedTaxMinor) = (quote.Items.MinorUnits, quote.DeliveryFee.MinorUnits, quote.AddedTax.MinorUnits);
        (row.TotalMinor, row.PreviousTotalMinor) = (quote.Total.MinorUnits, quote.PreviousTotal?.MinorUnits);
        (row.NeedsConfirmation, row.ConfirmedAtUtc, row.Fingerprint) = (quote.NeedsConfirmation, quote.ConfirmedAt, quote.Fingerprint);
        (row.CreatedAtUtc, row.ExpiresAtUtc, row.ConsumedAtUtc) = (quote.CreatedAt, quote.ExpiresAt, quote.ConsumedAt);
    }
}

/// <summary>Reads account status and one address, and names only the columns that the checkout decides with.</summary>
internal sealed class EfFoodCustomerReader(DharmaDbContext dbContext) : IFoodCustomerReader
{
    public Task<bool> IsActiveAsync(Guid customerId, CancellationToken cancellationToken) =>
        dbContext.IdentityUsers.AsNoTracking().AnyAsync(user => user.Id == customerId && user.IsActive, cancellationToken);

    public Task<FoodDeliveryAddress?> FindAddressAsync(Guid customerId, Guid addressId, CancellationToken cancellationToken) =>
        dbContext.CustomerAddresses.AsNoTracking().Where(address => address.Id == addressId && address.CustomerId == customerId)
            .Select(address => new FoodDeliveryAddress(address.Id, address.PostalCode, address.Country, address.UpdatedAtUtc)).SingleOrDefaultAsync(cancellationToken);
}
