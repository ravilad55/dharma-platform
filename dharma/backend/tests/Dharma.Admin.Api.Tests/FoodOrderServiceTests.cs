using System.Reflection;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// The rules of an order without a database (doc 34): the real services of checkout and order on tables in memory. What only a database can prove, such as locks,
/// rollback and unique indexes, is in <see cref="FoodOrderMySqlTests"/>.
/// </summary>
public sealed class FoodOrderServiceTests
{
    [Fact]
    public async Task AQuote_BecomesOneOrder_WithItsOwnAmountsAndACopyOfEverything()
    {
        var shop = new Shop();
        var quote = await shop.QuoteAsync("delivery");
        var order = await shop.PlaceAsync(quote);

        Assert.Equal((quote.ItemsMinor, quote.AddOnsMinor, quote.DeliveryFeeMinor, quote.TotalMinor), (order.ItemsMinor, order.AddOnsMinor, order.DeliveryFeeMinor, order.TotalMinor));
        Assert.Equal((64010L, 12010L, 3500L, 67510L), (order.ItemsMinor, order.AddOnsMinor, order.DeliveryFeeMinor, order.TotalMinor));
        Assert.Equal(("placed", "cod", "pending", "delivery", Shop.Start), (order.Status, order.PaymentMethod, order.PaymentStatus, order.Fulfilment, order.CreatedAt));
        var line = Assert.Single(order.Items);
        Assert.Equal((shop.Dish.Id, "Thali", "Full", 2, 26000L, 6005L, 32005L, 64010L), (line.ItemId, line.Name, line.SizeName, line.Quantity, line.BasePriceMinor, line.AddOnsMinor, line.UnitPriceMinor, line.LineTotalMinor));
        Assert.Equal([new FoodOrderAddOn("Curd", "Extras", 2, 2005, 4010), new FoodOrderAddOn("Naan", "Bread", 2, 4000, 8000)], line.AddOns);
        Assert.Equal((new FoodOrderContact("Asha", "+919100000099"), new FoodOrderAddress("2 Test Lane", null, "Pune", "MH", "411004", "IN"), (FoodQuotePickup?)null), (order.Contact, order.Address, order.Collection));

        // The quote is used, the cart is empty, and the order names both.
        var stored = Assert.Single(shop.Orders);
        Assert.Equal((quote.QuoteId, quote.CartVersion, (DateTimeOffset?)Shop.Start), ((Guid?)stored.QuoteId, stored.CartVersion, shop.Quote!.ConsumedAt));
        Assert.Equal((0, null, quote.CartVersion + 1), (shop.Cart!.Lines.Count, shop.Cart.OutletId, shop.Cart.Version));
        Assert.Equivalent(order, await shop.Service.FindAsync(Shop.Customer, order.Id, default), strict: true);
        Assert.Null(await shop.Service.FindAsync(Guid.NewGuid(), order.Id, default));
    }

    [Theory]
    [InlineData("cod", "placed")]
    [InlineData("online", "pending_payment")]
    public async Task ThePaymentMethod_DecidesHowTheOrderBegins_AndNoneIsPaid(string method, string status)
    {
        var shop = new Shop();
        var order = await shop.PlaceAsync(await shop.QuoteAsync("takeaway"), method);
        Assert.Equal((method, status, "pending"), (order.PaymentMethod, order.Status, order.PaymentStatus));
        Assert.Equal((0L, 64010L, (FoodOrderAddress?)null), (order.DeliveryFeeMinor, order.TotalMinor, order.Address));
        // The account, because there is no address.
        Assert.Equal(new FoodOrderContact(null, "+919100000001"), order.Contact);
        Assert.Equal(new FoodQuotePickup(new CatalogueAddress("1 Temple Road", "Near the park", "411038"), "Ring at the back door"), order.Collection);
    }

    /// <summary>The reader in memory gives the street on purpose. The order leaves it out all the same.</summary>
    [Fact]
    public async Task TheStreetOfACloudKitchen_IsNotEvenInAnOrder()
    {
        var shop = new Shop();
        shop.Outlet = shop.Outlet with { Kind = OutletKind.CloudKitchen };
        var order = await shop.PlaceAsync(await shop.QuoteAsync("takeaway"));
        Assert.Equal(new FoodQuotePickup(null, "Ring at the back door"), order.Collection);
        Assert.Null(shop.Orders.Single().CollectionAddress);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("COD")]
    [InlineData("Online")]
    [InlineData("card")]
    [InlineData("paid")]
    [InlineData("1")]
    public async Task AnUnknownPaymentMethod_IsRefused(string? method)
    {
        var shop = new Shop();
        await shop.RefusedAsync("payment_method_invalid", 422, await shop.QuoteAsync("takeaway"), method);
    }

    [Fact]
    public async Task ARequestWithoutQuoteOrKey_IsRefusedBeforeAnythingIsRead()
    {
        var shop = new Shop();
        var quote = await shop.QuoteAsync("takeaway");
        var before = shop.Transactions;
        foreach (var key in new[] { null, "", "a b", "a,b", new string('k', 251) }) await shop.RefusedAsync("idempotency_key_invalid", 422, quote, key: key);
        foreach (var none in new Guid?[] { null, Guid.Empty })
            Assert.Equal(("quote_required", 422), await Shop.RefusalAsync(() => shop.Service.PlaceAsync(Shop.Customer, new PlaceFoodOrder(none, "cod"), "k", "c", default)));
        Assert.Equal(before, shop.Transactions);
    }

    [Fact]
    public async Task AQuote_ServesOnlyItsCustomer_OnlyOnce_AndOnlyUntilItExpires()
    {
        var shop = new Shop();
        var quote = await shop.QuoteAsync("delivery");
        // Of somebody else, and unknown.
        Assert.Equal(("food_quote_not_found", 404), await Shop.RefusalAsync(() => shop.Service.PlaceAsync(Guid.NewGuid(), new PlaceFoodOrder(quote.QuoteId, "cod"), "k", "c", default)));
        Assert.Equal(("food_quote_not_found", 404), await Shop.RefusalAsync(() => shop.Service.PlaceAsync(Shop.Customer, new PlaceFoodOrder(Guid.NewGuid(), "cod"), "k", "c", default)));

        shop.Clock.Now = quote.ExpiresAt;
        await shop.RefusedAsync("food_quote_expired", 409, quote);
        shop.Clock.Now = quote.ExpiresAt!.Value.AddTicks(-10);
        await shop.PlaceAsync(quote, key: "first");
        Assert.Equal(("food_quote_used", 409), await Shop.RefusalAsync(() => shop.PlaceAsync(quote, key: "second")));
        Assert.Single(shop.Orders);
    }

    /// <summary>The time can run out while the request waits for a lock.</summary>
    [Fact]
    public async Task AQuoteThatExpiresWhileTheRequestWaits_IsRefused()
    {
        var shop = new Shop();
        var quote = await shop.QuoteAsync("delivery");
        shop.WhenLocked = () => shop.Clock.Now = quote.ExpiresAt;
        await shop.RefusedAsync("food_quote_expired", 409, quote);
    }

    public static TheoryData<string> Changes => ["price", "add-on", "name", "sold out", "hidden", "fee", "minimum", "paused", "deactivated", "unlisted", "no delivery", "pin", "address", "no address", "cart", "tax", "archived"];

    [Theory]
    [MemberData(nameof(Changes))]
    public async Task WhateverHasChangedSinceTheQuote_NeedsANewQuote(string change)
    {
        var shop = new Shop();
        var quote = await shop.QuoteAsync("delivery");
        OutletOperatingState now = shop.Outlet.Operation;
        switch (change)
        {
            case "price": shop.SetDish(full: 25999); break;
            case "add-on": shop.SetDish(naan: 3999); break;
            case "name": shop.SetDish(name: "Thali Special"); break;
            case "sold out": shop.SetDish(soldOut: Shop.Start); break;
            case "hidden": shop.CategoryIsActive = false; break;
            case "fee": shop.Terms = FoodOrderTerms.Create(0, 0, null) with { Cash = shop.Terms.Cash }; break;
            case "minimum": shop.Terms = FoodOrderTerms.Create(64011, 3500, null) with { Cash = shop.Terms.Cash }; break;
            case "paused": shop.Outlet = shop.Outlet with { Operation = now with { Pause = OutletPause.UntilResumed } }; break;
            case "deactivated": shop.Outlet = shop.Outlet with { Operation = now with { Outlet = OutletStatus.Deactivated } }; break;
            case "unlisted": shop.IsListed = false; break;
            case "no delivery": shop.Outlet = shop.Outlet with { Operation = now with { Services = OutletServices.Create(OutletKind.Restaurant, true, true, false) } }; break;
            case "pin": shop.Serves = false; break;
            case "address": shop.Address = shop.Address! with { UpdatedAt = Shop.Start.AddSeconds(1) }; break;
            case "no address": shop.Address = null; break;
            case "cart": shop.Cart = shop.Cart! with { Version = shop.Cart.Version + 1 }; break;
            case "tax": shop.Taxes = new FoodCheckoutMySqlTests.InventedTax(); break;
            case "archived": shop.WhenLocked = () => shop.IsArchived = true; break;
        }
        await shop.RefusedAsync("food_quote_changed", 409, quote);
    }

    /// <summary>An address has no lock, so it can change between the check of its PIN code and the copy into the order.</summary>
    [Fact]
    public async Task AnAddressThatChangesAfterItWasChecked_IsNotCopied()
    {
        var shop = new Shop();
        var quote = await shop.QuoteAsync("delivery");
        shop.Destination = shop.Address! with { UpdatedAt = Shop.Start.AddSeconds(1) };
        await shop.RefusedAsync("food_quote_changed", 409, quote);
    }

    /// <summary>What no server value depends on, a client cannot change: the request has no other fields.</summary>
    [Fact]
    public void TheRequest_NamesAQuoteAndAPaymentMethod_AndNoAmount() =>
        Assert.Equal(["PaymentMethod", "QuoteId"], typeof(PlaceFoodOrder).GetProperties().Select(property => property.Name).Order(StringComparer.Ordinal));

    [Fact]
    public async Task ANewPrice_NeedsConsentToExactlyThisQuote()
    {
        var shop = new Shop();
        var old = await shop.QuoteAsync("delivery");
        shop.SetDish(full: 27000);
        var newer = await shop.QuoteAsync("delivery");
        Assert.Equal("needs_confirmation", newer.Status);
        await shop.RefusedAsync("food_quote_not_confirmed", 409, newer);
        // Neither the old quote nor the consent to an older one helps.
        await shop.RefusedAsync("food_quote_not_found", 404, old);
        await shop.Checkout.ConfirmAsync(Shop.Customer, newer.QuoteId!.Value, default);
        shop.SetDish(full: 28000);
        var newest = await shop.QuoteAsync("delivery");
        await shop.RefusedAsync("food_quote_not_found", 404, newer);
        await shop.RefusedAsync("food_quote_not_confirmed", 409, newest);
        await shop.Checkout.ConfirmAsync(Shop.Customer, newest.QuoteId!.Value, default);
        Assert.Equal(2 * (28000 + 6005) + 3500, (await shop.PlaceAsync(newest)).TotalMinor);
    }

    [Fact]
    public async Task ADeactivatedAccount_CannotOrder()
    {
        var shop = new Shop();
        var quote = await shop.QuoteAsync("delivery");
        shop.IsActive = false;
        await shop.RefusedAsync("account_not_eligible", 403, quote);
        // Also if it is deactivated while the request waits. The lock on the account must be enough for that, and so must the read after it.
        var later = new Shop();
        quote = await later.QuoteAsync("delivery");
        later.WhenLocked = () => later.IsActive = false;
        await later.RefusedAsync("account_not_eligible", 403, quote);
        var locked = new Shop { IsActiveUnderTheLock = false };
        await locked.RefusedAsync("account_not_eligible", 403, await locked.QuoteAsync("delivery"));
    }

    [Fact]
    public async Task TheSameRequestAgain_FindsTheSameOrder_AndAnotherOneIsRefused()
    {
        var shop = new Shop();
        var quote = await shop.QuoteAsync("delivery");
        var order = await shop.PlaceAsync(quote, key: "k1");
        // Long after the quote, on an outlet that is gone, and with ordering switched off.
        shop.Clock.Now = Shop.Start.AddDays(400);
        shop.IsListed = false;
        shop.Ordering = new FoodOrdering(false);
        Assert.Equivalent(order, await shop.PlaceAsync(quote, key: "k1"), strict: true);
        Assert.Equal(("idempotency_conflict", 409), await Shop.RefusalAsync(() => shop.PlaceAsync(quote, "online", "k1")));
        Assert.Equal(("idempotency_conflict", 409), await Shop.RefusalAsync(() => shop.Service.PlaceAsync(Shop.Customer, new PlaceFoodOrder(Guid.NewGuid(), "cod"), "k1", "c", default)));
        Assert.Single(shop.Orders);
    }

    [Fact]
    public async Task WhereOrderingIsSwitchedOff_NoOrderIsPlaced()
    {
        var shop = new Shop();
        var quote = await shop.QuoteAsync("delivery");
        shop.Ordering = new FoodOrdering(false);
        await shop.RefusedAsync("food_orders_disabled", 403, quote);
    }

    [Theory]
    [InlineData("", "+919100000099", "2 Test Lane", "Pune", "MH")]
    [InlineData("Asha", " ", "2 Test Lane", "Pune", "MH")]
    [InlineData("Asha", "+919100000099", "", "Pune", "MH")]
    [InlineData("Asha", "+919100000099", "2 Test Lane", " ", "MH")]
    [InlineData("Asha", "+919100000099", "2 Test Lane", "Pune", "")]
    public async Task AnAddressThatNobodyCouldDeliverTo_IsRefused(string name, string phone, string line, string city, string state)
    {
        var shop = new Shop();
        var quote = await shop.QuoteAsync("delivery");
        shop.Address = shop.Address! with { Contact = new FoodOrderContact(name, phone), Address = new FoodOrderAddress(line, null, city, state, "411004", "IN") };
        await shop.RefusedAsync("address_incomplete", 422, quote);
    }

    /// <summary>One customer, one cart and one outlet. A refused transaction leaves everything as it was.</summary>
    private sealed class Shop : IFoodCartTransactions, IFoodCartStore, IFoodQuoteStore, IFoodCustomerReader, IFoodOutletReader, IFoodOrderStore, IFoodTaxCalculator
    {
        public static readonly DateTimeOffset Start = CatalogueInMemory.Noon;
        public static readonly Guid Customer = Guid.NewGuid();
        private static readonly Guid Category = Guid.NewGuid(), AddressId = Guid.NewGuid(), Business = Guid.NewGuid();
        private readonly Guid full = Guid.NewGuid(), naan = Guid.NewGuid(), curd = Guid.NewGuid(), bread = Guid.NewGuid(), extras = Guid.NewGuid(), item = Guid.NewGuid();

        public Shop()
        {
            var outlets = new CatalogueInMemory();
            outlets.Add("Annapurna Kothrud");
            Outlet = outlets.Outlets[0];
            Dish = null!;
            SetDish();
            Cart = new StoredFoodCart(Outlet.Id, Outlet.Name, 3, Start,
                [new StoredFoodCartLine(Guid.NewGuid(), item, "Thali", full, "Full", [new FoodCartAddOn(curd, "Curd"), new FoodCartAddOn(naan, "Naan")], 2, FoodMoney.FromMinorUnits(32005))]);
        }

        public FoodClock Clock { get; } = new() { Now = Start };
        public FoodOrdering Ordering { get; set; } = new(true);
        public IFoodTaxCalculator Taxes { get; set; } = new TaxesIncludedInPrices();
        public CatalogueOutletSource Outlet { get; set; }
        public FoodOrderTerms Terms { get; set; } = FoodOrderTerms.Create(0, 3500, "Ring at the back door") with { Cash = FoodCashTerms.Create(true, null) };
        public FoodPaymentGateways Gateways { get; set; } = new([new TestPaymentGateway()]);
        public MenuItem Dish { get; private set; }
        public FoodOrderDestination? Address { get; set; } = new(new FoodOrderContact("Asha", "+919100000099"), new FoodOrderAddress("2 Test Lane", null, "Pune", "MH", "411004", "IN"), Start);
        /// <summary>What the last read of the address finds, if it is not the same.</summary>
        public FoodOrderDestination? Destination { get; set; }
        public bool IsListed { get; set; } = true;
        public bool IsArchived { get; set; }
        public bool IsActive { get; set; } = true;
        public bool IsActiveUnderTheLock { get; init; } = true;
        public bool Serves { get; set; } = true;
        public bool CategoryIsActive { get; set; } = true;
        /// <summary>What happens while the order waits for the lock on the business.</summary>
        public Action? WhenLocked { get; set; }
        public StoredFoodCart? Cart { get; set; }
        public StoredFoodQuote? Quote { get; private set; }
        public List<StoredFoodOrder> Orders { get; } = [];
        public int Transactions { get; private set; }

        public FoodCheckoutService Checkout => new(this, this, Clock, Gateways);
        public FoodOrderService Service => new(this, this, this, Clock, Ordering, Gateways);

        public Task<FoodQuoteView> QuoteAsync(string fulfilment) => Checkout.QuoteAsync(Customer, new FoodQuoteRequest(fulfilment, fulfilment == "delivery" ? AddressId : null), default);
        public Task<FoodOrderView> PlaceAsync(FoodQuoteView quote, string? method = "cod", string? key = "key") => Service.PlaceAsync(Customer, new PlaceFoodOrder(quote.QuoteId, method), key, "correlation", default);

        public static async Task<(string, int)> RefusalAsync(Func<Task> call)
        {
            var refusal = await Assert.ThrowsAsync<FoodCartException>(call);
            return (refusal.Code, refusal.Status);
        }

        /// <summary>Refused, and nothing was saved.</summary>
        public async Task RefusedAsync(string code, int status, FoodQuoteView quote, string? method = "cod", string? key = "key")
        {
            var (cart, before, orders) = (Cart, Quote, Orders.Count);
            Assert.Equal((code, status), await RefusalAsync(() => PlaceAsync(quote, method, key)));
            Assert.Equal((cart, before, orders), (Cart, Quote, Orders.Count));
        }

        public void SetDish(string name = "Thali", long full = 26000, long naan = 4000, DateTimeOffset? soldOut = null)
        {
            Dish = MenuItem.Create(item, Category, name, null, VegetarianDeclaration.Confirm(true, Guid.NewGuid(), Start),
                [new MenuVariant(this.full, "Full", FoodMoney.FromMinorUnits(full), soldOut), new MenuVariant(Guid.NewGuid(), "Half", FoodMoney.FromMinorUnits(15050))],
                [new MenuAddOnGroup(bread, "Bread", 1, 1, [new MenuAddOn(this.naan, "Naan", FoodMoney.FromMinorUnits(naan))]), new MenuAddOnGroup(extras, "Extras", 0, 1, [new MenuAddOn(curd, "Curd", FoodMoney.FromMinorUnits(2005))])]);
            // The cart shows the present names, like the real one.
            if (Cart is not null) Cart = Cart with { Lines = [Cart.Lines[0] with { ItemName = name }] };
        }

        private FoodCartUnit Unit => new(this, this, Stand.Of<IFoodMenuStore>(new()
        {
            ["GetCategoriesAsync"] = _ => Task.FromResult<IReadOnlyList<FoodMenuCategory>>([new FoodMenuCategory(Category, "Main", null, CategoryIsActive, 0, 1)]),
            ["FindItemsAsync"] = _ => Task.FromResult<IReadOnlyList<FoodMenuItem>>([new FoodMenuItem(Dish, 0, 1, 1)])
        }), this, this);

        private async Task<T> RunAsync<T>(Func<Task<T>> work)
        {
            Transactions++;
            var (cart, quote, orders) = (Cart, Quote, Orders.Count);
            try { return await work(); }
            catch
            {
                (Cart, Quote) = (cart, quote);
                Orders.RemoveRange(orders, Orders.Count - orders);
                throw;
            }
        }

        public Task<T> ReadAsync<T>(Func<FoodCartUnit, CancellationToken, Task<T>> work, CancellationToken cancellationToken) => work(Unit, cancellationToken);
        public Task ChangeAsync(Func<IFoodCartStore, CancellationToken, Task> work, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<T> CheckoutAsync<T>(Func<IFoodCartStore, IFoodQuoteStore, CancellationToken, Task<T>> work, CancellationToken cancellationToken) => RunAsync(() => work(this, this, cancellationToken));
        public Task<T> OrderAsync<T>(Func<FoodOrderUnit, CancellationToken, Task<T>> work, CancellationToken cancellationToken) => RunAsync(() => work(new FoodOrderUnit(Unit,
            Stand.Of<IFoodStore>(new()
            {
                ["FindBusinessOfOutletAsync"] = _ => Task.FromResult<Guid?>(Business),
                ["LockBusinessAsync"] = arguments =>
                {
                    Assert.Equal((Business, false), ((Guid)arguments[0]!, (bool)arguments[1]!));
                    WhenLocked?.Invoke();
                    return Task.FromResult<FoodBusinessDetails?>(new FoodBusinessDetails(null!, null!, 1));
                },
                ["LockOutletsForAssignmentAsync"] = _ => Task.FromResult<IReadOnlyCollection<Guid>>(IsArchived ? [] : [Outlet.Id])
            }),
            Stand.Of<IPartnerMembers>(new() { ["LockAccountAsync"] = _ => Task.FromResult<bool?>(IsActive && IsActiveUnderTheLock) }), this, Stand.Of<IFoodPartnerOrderStore>([])), cancellationToken));

        public Task<T> PayAsync<T>(Func<FoodPaymentUnit, CancellationToken, Task<T>> work, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<FoodOrderPayment?> FindPaymentAsync(Guid orderId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<Guid>> FindPaymentsDueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<FoodOrderPayment?> LockPaymentAsync(Guid orderId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task StagePaymentAsync(FoodOrderPayment order, string? reason, string correlationId, DateTimeOffset now, CancellationToken cancellationToken) => throw new NotSupportedException();

        Task<StoredFoodCart?> IFoodCartStore.FindAsync(Guid customerId, CancellationToken cancellationToken) => Task.FromResult(customerId == Customer ? Cart : null);
        public Task<StoredFoodCart?> LockAsync(Guid customerId, CancellationToken cancellationToken) => Task.FromResult(customerId == Customer ? Cart : null);
        public void StageNewCart(Guid customerId, Guid outletId, DateTimeOffset now) => throw new NotSupportedException();
        public void StageLine(Guid itemId, Guid variantId, IReadOnlyCollection<Guid> addOnIds, int quantity, FoodMoney unitPrice, DateTimeOffset now) => throw new NotSupportedException();
        public void StageQuantity(Guid lineId, int quantity, DateTimeOffset now) => throw new NotSupportedException();
        public void StageRemoval(Guid lineId, DateTimeOffset now) => throw new NotSupportedException();
        public void StageReset(Guid? outletId, DateTimeOffset now) => Cart = Cart! with { OutletId = outletId, OutletName = null, Lines = [], Version = Cart.Version + 1, LastActivityAt = now };

        Task<StoredFoodQuote?> IFoodQuoteStore.FindAsync(Guid customerId, CancellationToken cancellationToken) => Task.FromResult(customerId == Customer ? Quote : null);
        public Task StageAsync(Guid customerId, StoredFoodQuote quote, CancellationToken cancellationToken) { Quote = quote; return Task.CompletedTask; }

        public Task<bool> IsActiveAsync(Guid customerId, CancellationToken cancellationToken) => Task.FromResult(IsActive);
        public Task<FoodDeliveryAddress?> FindAddressAsync(Guid customerId, Guid addressId, CancellationToken cancellationToken) =>
            Task.FromResult(Address is { } found && addressId == AddressId ? new FoodDeliveryAddress(AddressId, found.Address.PostalCode, found.Address.Country, found.UpdatedAt) : null);

        public Task<CatalogueOutletSource?> FindInTransactionAsync(Guid outletId, CancellationToken cancellationToken) => Task.FromResult(IsListed ? Outlet : null);
        public Task<FoodOrderTerms> FindTermsInTransactionAsync(Guid outletId, CancellationToken cancellationToken) => Task.FromResult(Terms);
        public Task<IReadOnlySet<Guid>> ReadServingAsync(string postalCode, CancellationToken cancellationToken) => Task.FromResult<IReadOnlySet<Guid>>(Serves ? new HashSet<Guid> { Outlet.Id } : []);

        Task<StoredFoodOrder?> IFoodOrderStore.FindAsync(Guid customerId, Guid orderId, CancellationToken cancellationToken) => Task.FromResult(Orders.SingleOrDefault(order => order.CustomerId == customerId && order.Id == orderId));
        public Task<StoredFoodOrder?> FindByKeyAsync(Guid customerId, string key, CancellationToken cancellationToken) => Task.FromResult(Orders.SingleOrDefault(order => order.CustomerId == customerId && order.IdempotencyKey == key));
        public Task<(IReadOnlyList<FoodOrderEntry> Orders, int Total)> ListAsync(Guid customerId, int skip, int take, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<FoodOrderDestination?> FindDestinationAsync(Guid customerId, Guid addressId, CancellationToken cancellationToken) => Task.FromResult(Destination ?? Address);
        public Task<FoodOrderContact> GetAccountContactAsync(Guid customerId, CancellationToken cancellationToken) => Task.FromResult(new FoodOrderContact(null, "+919100000001"));
        public void Stage(StoredFoodOrder order, string correlationId) => Orders.Add(order);

        public FoodTaxes Calculate(FoodTaxBase taxable) => Taxes.Calculate(taxable);
    }

    /// <summary>An interface of which only the named methods may be called.</summary>
    public class Stand : DispatchProxy
    {
        private Dictionary<string, Func<object?[], object>> methods = [];

        public static T Of<T>(Dictionary<string, Func<object?[], object>> methods) where T : class
        {
            var proxy = Create<T, Stand>();
            ((Stand)(object)proxy).methods = methods;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            methods.TryGetValue(targetMethod!.Name, out var method) ? method(args!) : throw new NotSupportedException($"An order does not call {targetMethod.Name}.");
    }
}
