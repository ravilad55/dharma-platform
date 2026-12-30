using System.Data;
using System.Linq.Expressions;
using System.Text.Json;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Dharma.Infrastructure.Persistence;

/// <summary>The food orders for their customer and their payment. What the outlet does with them is in <see cref="EfFoodPartnerOrderStore"/>. A new order is covered by the lock on the customer's cart (doc 34 §4), a payment by the lock on the order (doc 35 §5).</summary>
internal sealed class EfFoodOrderStore(DharmaDbContext dbContext) : IFoodOrderStore
{
    public Task<StoredFoodOrder?> FindAsync(Guid customerId, Guid orderId, CancellationToken cancellationToken) =>
        ReadAsync(order => order.CustomerId == customerId && order.Id == orderId, cancellationToken);

    public Task<StoredFoodOrder?> FindByKeyAsync(Guid customerId, string key, CancellationToken cancellationToken) =>
        ReadAsync(order => order.CustomerId == customerId && order.IdempotencyKey == key, cancellationToken);

    public async Task<(IReadOnlyList<FoodOrderEntry> Orders, int Total)> ListAsync(Guid customerId, int skip, int take, CancellationToken cancellationToken)
    {
        // The unique index of customer and key finds them. One customer has few orders, so sorting them needs no index of its own.
        var mine = dbContext.FoodOrders.AsNoTracking().Where(order => order.CustomerId == customerId);
        var total = await mine.CountAsync(cancellationToken);
        var found = await mine.OrderByDescending(order => order.CreatedAtUtc).ThenByDescending(order => order.Id).Skip(skip).Take(take)
            .Select(order => new FoodOrderEntry(order.Id, order.Reference, order.Status, order.PaymentMethod, order.PaymentStatus, order.PaymentNeedsReview, order.CreatedAtUtc, order.OutletName, order.Fulfilment,
                dbContext.FoodOrderItems.Where(item => item.OrderId == order.Id).Sum(item => item.Quantity), order.TotalMinor) { EndReason = order.EndReason })
            .ToListAsync(cancellationToken);
        return (found, total);
    }

    public Task<FoodOrderDestination?> FindDestinationAsync(Guid customerId, Guid addressId, CancellationToken cancellationToken) =>
        dbContext.CustomerAddresses.AsNoTracking().Where(address => address.Id == addressId && address.CustomerId == customerId)
            .Select(address => new FoodOrderDestination(new FoodOrderContact(address.ContactName, address.ContactPhone),
                new FoodOrderAddress(address.AddressLine1, address.AddressLine2, address.City, address.State, address.PostalCode, address.Country), address.UpdatedAtUtc))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<FoodOrderContact> GetAccountContactAsync(Guid customerId, CancellationToken cancellationToken)
    {
        var account = await dbContext.IdentityUsers.AsNoTracking().Where(user => user.Id == customerId).Select(user => new { user.DisplayName, user.PhoneNormalized }).SingleAsync(cancellationToken);
        return new FoodOrderContact(string.IsNullOrWhiteSpace(account.DisplayName) ? null : account.DisplayName.Trim(), account.PhoneNormalized);
    }

    public void Stage(StoredFoodOrder order, string correlationId)
    {
        var row = new FoodOrderRecord
        {
            Id = order.Id, Reference = order.Reference, CustomerId = order.CustomerId, BusinessId = order.BusinessId, OutletId = order.OutletId, OutletName = order.OutletName, OutletKind = order.OutletKind,
            QuoteId = order.QuoteId, CartVersion = order.CartVersion, Fulfilment = order.Fulfilment, Status = order.Status, PaymentMethod = order.PaymentMethod, PaymentStatus = order.PaymentStatus,
            ItemsMinor = order.Items.MinorUnits, AddOnsMinor = order.AddOns.MinorUnits, DeliveryFeeMinor = order.DeliveryFee.MinorUnits, TaxMode = order.Taxes.Mode, AddedTaxMinor = order.Taxes.AddedMinor,
            TaxComponents = order.Taxes.Components.Count == 0 ? null : JsonSerializer.Serialize(order.Taxes.Components), TotalMinor = order.Total.MinorUnits,
            CollectionLine1 = order.CollectionAddress?.Line1, CollectionLine2 = order.CollectionAddress?.Line2, CollectionPostalCode = order.CollectionAddress?.PostalCode,
            CollectionInstructions = order.CollectionInstructions, IdempotencyKey = order.IdempotencyKey, PaymentDueAtUtc = order.PaymentDueAt, NextPaymentCheckAtUtc = order.PaymentDueAt, Version = 1, CreatedAtUtc = order.CreatedAt, UpdatedAtUtc = order.CreatedAt,
            ReceivedAtUtc = order.ReceivedAt, AcceptBeforeUtc = order.AcceptBefore
        };
        dbContext.FoodOrders.Add(row);
        dbContext.FoodOrderContacts.Add(new FoodOrderContactRecord
        {
            OrderId = order.Id, ContactName = order.Contact.Name, ContactPhone = order.Contact.Phone, AddressLine1 = order.Address?.Line1, AddressLine2 = order.Address?.Line2, City = order.Address?.City,
            State = order.Address?.State, PostalCode = order.Address?.PostalCode, Country = order.Address?.Country
        });
        for (var index = 0; index < order.Lines.Count; index++)
        {
            var line = order.Lines[index];
            var item = new FoodOrderItemRecord
            {
                Id = Guid.NewGuid(), OrderId = order.Id, Position = index + 1, ItemId = line.ItemId, ItemName = line.Name, VariantId = line.VariantId, SizeName = line.SizeName, Quantity = line.Quantity,
                BasePriceMinor = line.BasePrice.MinorUnits, AddOnsMinor = line.AddOnsPrice.MinorUnits, UnitPriceMinor = line.UnitPrice.MinorUnits, LineTotalMinor = line.Total.MinorUnits
            };
            dbContext.FoodOrderItems.Add(item);
            dbContext.FoodOrderItemAddOns.AddRange(line.AddOns.Select(addOn => new FoodOrderItemAddOnRecord
            {
                OrderItemId = item.Id, AddOnId = addOn.AddOnId, AddOnName = addOn.Name, GroupId = addOn.GroupId, GroupName = addOn.GroupName, Quantity = line.Quantity,
                PriceMinor = addOn.Price.MinorUnits, TotalMinor = (addOn.Price * line.Quantity).MinorUnits
            }));
        }
        dbContext.StageFoodOrderEvent(row, order.History.Single(), correlationId);
    }

    public async Task<FoodOrderPayment?> FindPaymentAsync(Guid orderId, CancellationToken cancellationToken) =>
        await dbContext.FoodOrders.AsNoTracking().SingleOrDefaultAsync(order => order.Id == orderId, cancellationToken) is { } row ? PaymentOf(row) : null;

    public async Task<IReadOnlyList<Guid>> FindPaymentsDueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken) =>
        await dbContext.FoodOrders.AsNoTracking().Where(order => order.NextPaymentCheckAtUtc <= now).OrderBy(order => order.NextPaymentCheckAtUtc).ThenBy(order => order.Id).Take(limit).Select(order => order.Id)
            .ToListAsync(cancellationToken);

    public async Task<FoodOrderPayment?> LockPaymentAsync(Guid orderId, CancellationToken cancellationToken)
    {
        // The same two rules as for the cart: later reads must see what the lock has waited for.
        if (dbContext.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("A food order is locked only inside a READ COMMITTED transaction.");
        if (dbContext.ChangeTracker.Entries().Any()) throw new InvalidOperationException("The food order must be the first thing that a transaction reads.");
        return await dbContext.FoodOrders.FromSql($"SELECT * FROM `food_orders` WHERE `Id` = {orderId} FOR UPDATE").ToListAsync(cancellationToken) is [var row] ? PaymentOf(row) : null;
    }

    public async Task StagePaymentAsync(FoodOrderPayment order, string? reason, string correlationId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var row = dbContext.FoodOrders.Local.SingleOrDefault(row => row.Id == order.OrderId) ?? throw new InvalidOperationException("The food order must be locked first.");
        var from = row.Status;
        if ((from, row.PaymentStatus) != (order.Status, order.PaymentStatus)) (row.Version, row.UpdatedAtUtc) = (row.Version + 1, now);
        (row.Status, row.PaymentStatus, row.NextPaymentCheckAtUtc, row.PaymentNeedsReview) = (order.Status, order.PaymentStatus, order.NextCheckAt, order.NeedsReview);
        if (from == order.Status) return;
        if (order.AcceptBefore is { } acceptBefore) (row.ReceivedAtUtc, row.AcceptBeforeUtc) = (now, acceptBefore);
        if (FoodOrderLifecycle.IsOver(order.Status)) (row.EndedAtUtc, row.EndReason) = (now, reason);
        // Always the system: neither a customer nor a provider can change an order, they only make the server ask.
        await dbContext.StageFoodOrderEventAsync(row, from, FoodOrderActor.System, reason, null, correlationId, now, cancellationToken);
    }

    private static FoodOrderPayment PaymentOf(FoodOrderRecord row) => new(row.Id, row.Reference, row.CustomerId, row.BusinessId, row.OutletId, row.Fulfilment, row.PaymentMethod,
        FoodMoney.FromMinorUnits(row.TotalMinor, row.Currency), row.PaymentDueAtUtc, row.Status, row.PaymentStatus, row.NextPaymentCheckAtUtc, row.PaymentNeedsReview);

    /// <summary>From the tables of the order only. Menu, outlet and address are never asked again.</summary>
    private async Task<StoredFoodOrder?> ReadAsync(Expression<Func<FoodOrderRecord, bool>> which, CancellationToken cancellationToken)
    {
        if (await dbContext.FoodOrders.AsNoTracking().SingleOrDefaultAsync(which, cancellationToken) is not { } row) return null;
        var contact = await dbContext.FoodOrderContacts.AsNoTracking().SingleAsync(contact => contact.OrderId == row.Id, cancellationToken);
        var items = await dbContext.FoodOrderItems.AsNoTracking().Where(item => item.OrderId == row.Id).OrderBy(item => item.Position).ToListAsync(cancellationToken);
        var addOns = (await (from addOn in dbContext.FoodOrderItemAddOns.AsNoTracking()
                             join item in dbContext.FoodOrderItems on addOn.OrderItemId equals item.Id
                             where item.OrderId == row.Id
                             select addOn).ToListAsync(cancellationToken)).ToLookup(addOn => addOn.OrderItemId);
        var history = await dbContext.FoodOrderEvents.AsNoTracking().Where(entry => entry.OrderId == row.Id).OrderBy(entry => entry.Sequence).ToListAsync(cancellationToken);
        return new StoredFoodOrder(row.Id, row.Reference, row.CustomerId, row.BusinessId, row.OutletId, row.OutletName, row.OutletKind, row.QuoteId, row.CartVersion, row.Fulfilment, row.Status, row.PaymentMethod,
            row.PaymentStatus,
            [.. items.Select(item => new StoredFoodOrderLine(item.ItemId, item.ItemName, item.VariantId, item.SizeName, item.Quantity, FoodMoney.FromMinorUnits(item.BasePriceMinor),
                [.. addOns[item.Id].Select(addOn => new StoredFoodOrderAddOn(addOn.AddOnId, addOn.AddOnName, addOn.GroupId, addOn.GroupName, FoodMoney.FromMinorUnits(addOn.PriceMinor)))]))],
            FoodMoney.FromMinorUnits(row.ItemsMinor, row.Currency), FoodMoney.FromMinorUnits(row.AddOnsMinor), FoodMoney.FromMinorUnits(row.DeliveryFeeMinor),
            new FoodTaxes(row.TaxMode, row.AddedTaxMinor, row.TaxComponents is null ? [] : JsonSerializer.Deserialize<FoodTaxComponent[]>(row.TaxComponents)!), FoodMoney.FromMinorUnits(row.TotalMinor),
            new FoodOrderContact(contact.ContactName, contact.ContactPhone),
            contact.AddressLine1 is null ? null : new FoodOrderAddress(contact.AddressLine1, contact.AddressLine2, contact.City!, contact.State!, contact.PostalCode!, contact.Country!),
            row.CollectionLine1 is null ? null : new CatalogueAddress(row.CollectionLine1, row.CollectionLine2, row.CollectionPostalCode!), row.CollectionInstructions, row.IdempotencyKey, row.CreatedAtUtc)
        {
            PaymentDueAt = row.PaymentDueAtUtc, PaymentNeedsReview = row.PaymentNeedsReview, ReceivedAt = row.ReceivedAtUtc, AcceptBefore = row.AcceptBeforeUtc, EndedAt = row.EndedAtUtc, EndReason = row.EndReason,
            Version = row.Version, History = [.. history.Select(FoodOrderModel.EventOf)]
        };
    }
}
