using System.Collections.Concurrent;
using System.Globalization;
using Dharma.Order.Application;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Stage C7-B (28-stage-c-checkout-design.md §8.4): a changed price is shown, and nothing is ordered at it before the customer has accepted
/// exactly that price. The real services and stores, with the Redis lock switched off. Every product costs 100 at first.
/// </summary>
public sealed partial class CheckoutMySqlTests
{
    private static readonly decimal[] JumpingPrices = [100m, 999m, 110m, 120m];
    private static readonly decimal[] NeverShown = [100m, 0.01m, 119.99m, 120.001m, 1_000_000m];
    private static readonly decimal?[] NoPrices = [null, 0m, -120m];

    // ---------------------------------------------------------------- one request after the other

    [Theory(Timeout = TestLimit)]
    [InlineData(125.5)]
    [InlineData(79.99)]
    public async Task AChangedPrice_IsShown_AndOrderedOnlyAfterItWasAccepted(double changed)
    {
        var price = (decimal)changed;
        var products = await NewProductsAsync(100, 100);
        var buyer = await NewBuyerAsync((products[0], 3), (products[1], 2));
        var line = await LineOfAsync(buyer, products[0]);
        await using var host = NewHost();
        var before = await ShownAsync(host, buyer);
        Assert.Equal((false, 500m, 500m, 500m), (before.HasPriceChanges, before.Total, before.CurrentSubtotal, before.CurrentTotal));
        Assert.All(before.Items, item => Assert.Equal((false, 100m, 100m, 0m), (item.PriceChanged, item.UnitPrice, item.CurrentUnitPrice, item.UnitPriceDifference)));

        await SetPriceAsync(products[0], price);
        var shown = await ShownAsync(host, buyer);
        var item = shown.Items.Single(item => item.Id == line);
        Assert.Equal((true, 100m, price, price - 100m, 300m, price * 3), (item.PriceChanged, item.UnitPrice, item.CurrentUnitPrice, item.UnitPriceDifference, item.Subtotal, item.CurrentSubtotal));
        Assert.False(shown.Items.Single(other => other.Id != line).PriceChanged);
        Assert.Equal((true, 500m, 500m, price * 3 + 200m, price * 3 + 200m), (shown.HasPriceChanges, shown.Subtotal, shown.Total, shown.CurrentSubtotal, shown.CurrentTotal));
        await UnchangedAsync(() => RefusedAsync(host, buyer, "not-accepted", "cart_price_changed", 409));

        // Changing the quantity is not an agreement to the price, in either direction.
        Assert.Equal("done", await ChangeAsync(host, buyer, "increase", line, products[0]));
        Assert.Equal("done", await ChangeAsync(host, buyer, "change", line, products[0]));
        Assert.Equal((7, 100m, true), Line(await ShownAsync(host, buyer), line));
        await UnchangedAsync(() => RefusedAsync(host, buyer, "not-accepted", "cart_price_changed", 409));

        Assert.Equal("done", await AcceptAsync(host, buyer, line, price));
        var accepted = await ShownAsync(host, buyer);
        Assert.Equal((7, price, false), Line(accepted, line));
        Assert.Equal((false, price * 7 + 200m), (accepted.HasPriceChanges, accepted.Total));
        var order = await host.CreateAsync(buyer.Id, buyer.Address, "accepted");
        Assert.Equal(price * 7 + 200m, order.Total);
        Assert.Equal(Text(price), await ScalarAsync($"SELECT CAST(`UnitPrice` AS CHAR) FROM `order_items` WHERE `OrderId` = '{order.Id}' AND `ProductId` = '{products[0]}'"));
    }

    /// <summary>Only the price in the catalogue can be accepted: neither the old one nor one that the client makes up.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task AnyOtherPrice_IsRefused_AndChangesNothing()
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 1));
        var line = await LineAsync(buyer);
        await SetPriceAsync(product, 120);
        await using var host = NewHost();
        await UnchangedAsync(async () =>
        {
            foreach (var price in NeverShown) Assert.Equal("cart_price_changed", await AcceptAsync(host, buyer, line, price));
            foreach (var price in NoPrices) Assert.Equal("invalid_price", await AcceptAsync(host, buyer, line, price));
            Assert.Equal("cart_item_not_found", await AcceptAsync(host, buyer, Guid.NewGuid(), 120));
            Assert.Equal("cart_item_not_found", await AcceptAsync(host, await NewBuyerAsync(), line, 120)); // somebody else's line
            await SqlAsync($"UPDATE `products` SET `IsActive` = 0 WHERE `Id` = '{product}'");
            Assert.Equal("product_unavailable", await AcceptAsync(host, buyer, line, 120));
            await SqlAsync($"UPDATE `products` SET `IsActive` = 1 WHERE `Id` = '{product}'");
        }, "cart_items", "orders");
        Assert.Equal("done", await AcceptAsync(host, buyer, line, 120));
        // The same request again, for example after a lost answer.
        await UnchangedAsync(async () => Assert.Equal("done", await AcceptAsync(host, buyer, line, 120)));
    }

    [Fact(Timeout = TestLimit)]
    public async Task EveryFurtherChange_NeedsItsOwnAcceptance()
    {
        var products = await NewProductsAsync(10, 10);
        var buyer = await NewBuyerAsync((products[0], 1), (products[1], 1));
        var (one, two) = (await LineOfAsync(buyer, products[0]), await LineOfAsync(buyer, products[1]));
        await using var host = NewHost();
        await SetPriceAsync(products[0], 120);
        await SetPriceAsync(products[1], 120);
        Assert.Equal("done", await AcceptAsync(host, buyer, one, 120));
        await RefusedAsync(host, buyer, "one-of-two", "cart_price_changed", 409);
        Assert.Equal("done", await AcceptAsync(host, buyer, two, 120));

        await SetPriceAsync(products[0], 130);
        await RefusedAsync(host, buyer, "changed-again", "cart_price_changed", 409);
        Assert.Equal("cart_price_changed", await AcceptAsync(host, buyer, one, 120));
        // Back at the price that was accepted, there is nothing to agree to.
        await SetPriceAsync(products[0], 120);
        Assert.False((await ShownAsync(host, buyer)).HasPriceChanges);
        Assert.Equal(240m, (await host.CreateAsync(buyer.Id, buyer.Address, "back")).Total);
    }

    /// <summary>What was ordered keeps its price and its answer, whatever the customer accepts afterwards.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task AnOrder_KeepsItsPrice_WhenALaterPriceIsAccepted()
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 2));
        await using var host = NewHost();
        var order = await host.CreateAsync(buyer.Id, buyer.Address, "first");
        Assert.Equal("done", await ChangeAsync(host, buyer, "add", Guid.Empty, product));
        await SetPriceAsync(product, 120);
        await UnchangedAsync(async () =>
        {
            Assert.Equal("done", await AcceptAsync(host, buyer, await LineAsync(buyer), 120));
            Assert.Equal(order, await host.CreateAsync(buyer.Id, buyer.Address, "first"));
        }, "orders", "order_items", "order_idempotency_records", "inventory_reservations", "inventory_movements");
        Assert.Equal(200m, order.Total);
        Assert.Equal((4, 120m, false), Line(await ShownAsync(host, buyer), await LineAsync(buyer)));
    }

    // ---------------------------------------------------------------- at the same time

    /// <summary>The second request waits for the cart row. The price in the catalogue is 120, the accepted one 100.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData("accept", "change", "done", "7 at 120.00")]
    [InlineData("change", "accept", "done", "7 at 120.00")]
    [InlineData("accept", "increase", "done", "6 at 120.00")]
    [InlineData("increase", "accept", "done", "6 at 120.00")]
    [InlineData("accept", "accept", "done", "2 at 120.00")]
    [InlineData("accept", "remove", "done", "")]
    [InlineData("remove", "accept", "cart_item_not_found", "")]
    [InlineData("clear", "accept", "cart_item_not_found", "")]
    [InlineData("accept", "checkout", "ordered at 120.00", "")]
    public async Task AnAcceptance_AndAnotherChange_RunOneAfterTheOther(string first, string second, string outcome, string left)
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 2));
        var line = await LineAsync(buyer);
        await SetPriceAsync(product, 120);
        await using var one = NewHost();
        await using var two = NewHost();
        Task<string>? waiting = null;
        one.Committing = async (_, _) =>
        {
            waiting = second == "checkout" ? OrderedAtAsync(two, buyer, "after-acceptance") : ChangeAsync(two, buyer, second, line, product);
            await WaitForLockWaitAsync("carts");
            Assert.False(waiting.IsCompleted);
        };
        Assert.Equal("done", await ChangeAsync(one, buyer, first, line, product));
        Assert.Equal(outcome, await waiting!);
        Assert.Single(two.Attempts);
        Assert.Equal(left, await ScalarAsync($"SELECT COALESCE(GROUP_CONCAT(`Quantity`, ' at ', `UnitPrice`), '') FROM `cart_items` WHERE `CartId` = '{buyer.Cart}'"));
    }

    /// <summary>Checkout was first, and refuses. The acceptance that waited for it does not change that, but the next checkout succeeds.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task AnAcceptanceDuringCheckout_CountsForTheNextOne()
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 2));
        var line = await LineAsync(buyer);
        await SetPriceAsync(product, 120);
        await using var ordering = NewHost();
        await using var accepting = NewHost();
        Task<string>? waiting = null;
        ordering.Executing = async command =>
        {
            if (waiting is not null || !command.CommandText.Contains("FROM `pooja_shops`", StringComparison.Ordinal)) return;
            waiting = AcceptAsync(accepting, buyer, line, 120);
            await WaitForLockWaitAsync("carts");
        };
        await RefusedAsync(ordering, buyer, "too-early", "cart_price_changed", 409);
        Assert.Equal("done", await waiting!);
        Assert.Equal("ordered at 120.00", await OrderedAtAsync(ordering, buyer, "too-early"));
    }

    /// <summary>The price changes while the customer's request waits, twice. What the request was about is compared with the last price.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData("accept", "cart_price_changed")]
    [InlineData("checkout", "cart_price_changed")]
    public async Task APriceChangedDuringTheWait_IsNeverTakenOver(string request, string outcome)
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 2));
        var line = await LineAsync(buyer);
        if (request == "accept") await SetPriceAsync(product, 120);
        await using var host = NewHost();
        await using var other = await fixture.Database.OpenAsync();
        await using var transaction = await other.BeginTransactionAsync();
        await ShopMigrationKit.ExecuteAsync(other, transaction, $"SELECT 1 FROM `carts` WHERE `Id` = '{buyer.Cart}' FOR UPDATE");
        var waiting = request == "accept" ? AcceptAsync(host, buyer, line, 120) : OrderedAtAsync(host, buyer, "waits");
        await WaitForLockWaitAsync("carts");
        await Task.WhenAll(SetPriceAsync(product, 125), SetPriceAsync(product, 130));
        await transaction.CommitAsync();
        Assert.Equal(outcome, await waiting);
        Assert.Equal((2, 100m, true), Line(await ShownAsync(host, buyer), line));
        await AssertOrdersAsync(buyer, 0);
    }

    /// <summary>The price changes after it was compared and before the commit. The customer gets what they agreed to, not the newer price.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task APriceChangedAfterTheComparison_IsNeverTakenOver()
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 2));
        var line = await LineAsync(buyer);
        await SetPriceAsync(product, 120);
        await using var host = NewHost();
        host.Committing = (_, _) => SetPriceAsync(product, 130);
        Assert.Equal("done", await AcceptAsync(host, buyer, line, 120));
        host.Committing = null;
        Assert.Equal((2, 120m, true), Line(await ShownAsync(host, buyer), line));
        await RefusedAsync(host, buyer, "newer", "cart_price_changed", 409);

        Assert.Equal("done", await AcceptAsync(host, buyer, line, 130));
        // The line of the new order refers to the product, so MySQL lets a price change wait until the order is saved.
        Task? waiting = null;
        host.Committing = async (_, _) =>
        {
            waiting = SetPriceAsync(product, 140);
            await WaitForLockWaitAsync("products");
        };
        Assert.Equal("ordered at 130.00", await OrderedAtAsync(host, buyer, "newer"));
        await waiting!;
    }

    /// <summary>
    /// Without steering: the price jumps between four values, the customer accepts only three of them and orders all the time. No order ever
    /// has the fourth price, and every order has a price that was accepted or, for a new line, the price of that moment.
    /// </summary>
    [Fact(Timeout = TestLimit)]
    public async Task ManyPriceChangesAndCheckoutsAtOnce_NeverChargeAnUnacceptedPrice()
    {
        var product = (await NewProductsAsync(1000))[0];
        await using var host = NewHost();
        var buyers = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => NewBuyerAsync((product, 1))));
        var lines = await Task.WhenAll(buyers.Select(LineAsync));
        var results = new ConcurrentBag<string>();
        using var stop = new CancellationTokenSource();
        var prices = Enumerable.Range(0, 2).Select(writer => Task.Run(async () =>
        {
            for (var step = writer; !stop.IsCancellationRequested; step++) await SetPriceAsync(product, JumpingPrices[step % 4]);
        })).ToArray();
        // No line is added here, so a price can only come from the start or from an acceptance.
        await Task.WhenAll(buyers.Select((buyer, index) => Task.Run(async () =>
        {
            for (var step = 0; step < 60; step++)
            {
                var accepted = await AcceptAsync(host, buyer, lines[index], 100 + 10 * (step % 3));
                var ordered = await OrderedAtAsync(host, buyer, $"storm-{index}-{step}");
                results.Add($"accept {accepted}");
                results.Add($"order {ordered}");
                if (ordered.StartsWith("ordered", StringComparison.Ordinal)) break;
            }
        })));
        await stop.CancelAsync();
        await Task.WhenAll(prices);
        output.WriteLine(string.Join(", ", results.GroupBy(result => result).Select(group => $"{group.Count()} {group.Key}").Order(StringComparer.Ordinal)));
        Assert.All(results, result => Assert.True(result is "accept done" or "accept cart_price_changed" or "order cart_price_changed" or "order ordered at 100.00" or "order ordered at 110.00" or "order ordered at 120.00", result));
        Assert.Contains("accept cart_price_changed", results);
        Assert.Contains(results, result => result.StartsWith("order ordered", StringComparison.Ordinal));
        // The amounts of every order fit the price of its line.
        Assert.Equal("0", await ScalarAsync($"SELECT COUNT(*) FROM `order_items` i JOIN `orders` o ON o.`Id` = i.`OrderId` WHERE i.`ProductId` = '{product}' AND (i.`UnitPrice` = 999 OR o.`TotalAmount` <> i.`UnitPrice` * i.`Quantity`)"));
    }

    // ---------------------------------------------------------------- faults

    [Fact(Timeout = TestLimit)]
    public async Task AFailedAcceptance_LeavesThePriceAsItWas()
    {
        var product = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((product, 2));
        var line = await LineAsync(buyer);
        await SetPriceAsync(product, 120);
        await using var host = NewHost();
        await SqlAsync("CREATE TRIGGER `c7_fault` AFTER UPDATE ON `cart_items` FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'deliberate fault'");
        try { await UnchangedAsync(async () => Assert.Equal(1644, ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(() => AcceptAsync(host, buyer, line, 120))).Number)); }
        finally { await SqlAsync("DROP TRIGGER `c7_fault`"); }
        await UnchangedAsync(() => RefusedAsync(host, buyer, "failed", "cart_price_changed", 409));

        // Saved, but the confirmation is lost. Sending it again is harmless.
        host.Committed = _ => throw new IOException("The confirmation was lost.");
        await Assert.ThrowsAsync<CommitOutcomeUnknownException>(() => AcceptAsync(host, buyer, line, 120));
        host.Committed = null;
        await UnchangedAsync(async () => Assert.Equal("done", await AcceptAsync(host, buyer, line, 120)));
        Assert.Equal("ordered at 120.00", await OrderedAtAsync(host, buyer, "failed"));
    }

    /// <summary>A checkout that fails for another reason, after the price was accepted, forgets nothing.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task AFailedCheckout_KeepsTheAcceptedPrice()
    {
        var product = (await NewProductsAsync(1))[0];
        var buyer = await NewBuyerAsync((product, 2));
        var line = await LineAsync(buyer);
        await SetPriceAsync(product, 120);
        await using var host = NewHost();
        Assert.Equal("done", await AcceptAsync(host, buyer, line, 120));
        await UnchangedAsync(() => RefusedAsync(host, buyer, "stock", "insufficient_stock", 409));
        Assert.Equal((2, 120m, false), Line(await ShownAsync(host, buyer), line));
    }

    // ---------------------------------------------------------------- helpers

    private static string Text(decimal price) => price.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>As staff do it: one statement on the product, without touching any cart.</summary>
    private Task SetPriceAsync(Guid product, decimal price) => SqlAsync($"UPDATE `products` SET `Price` = {Text(price)} WHERE `Id` = '{product}'");

    private static Task<CartDto> ShownAsync(CheckoutHost host, Buyer buyer) => host.CartAsync(carts => carts.GetAsync(buyer.Id));

    private static (int Quantity, decimal Accepted, bool Changed) Line(CartDto cart, Guid line)
    {
        var item = cart.Items.Single(item => item.Id == line);
        return (item.Quantity, item.UnitPrice, item.PriceChanged);
    }

    private static async Task<string> AcceptAsync(CheckoutHost host, Buyer buyer, Guid line, decimal? price)
    {
        try
        {
            await host.CartAsync(carts => carts.AcceptPriceAsync(buyer.Id, line, new AcceptCartPriceRequest(price)));
            return "done";
        }
        catch (CartException refusal) { return refusal.Code; }
    }

    /// <summary>The unit price in the new order, or the code of the refusal.</summary>
    private async Task<string> OrderedAtAsync(CheckoutHost host, Buyer buyer, string key)
    {
        var result = await OutcomeAsync(host, buyer, key);
        return Guid.TryParse(result, out _) ? $"ordered at {await ScalarAsync($"SELECT `UnitPrice` FROM `order_items` WHERE `OrderId` = '{result}'")}" : result;
    }

    private async Task<Guid> LineOfAsync(Buyer buyer, Guid product) =>
        Guid.Parse(await ScalarAsync($"SELECT `Id` FROM `cart_items` WHERE `CartId` = '{buyer.Cart}' AND `ProductId` = '{product}'"));

    /// <summary>For steps that also write elsewhere: only these tables stay as they are.</summary>
    private async Task UnchangedAsync(Func<Task> action, params string[] tables)
    {
        var before = await ReadAsync();
        await action();
        Assert.Equal(before, await ReadAsync());

        async Task<string[]> ReadAsync() => [.. await Task.WhenAll(tables.Select(async table => (await RowsAsync($"CHECKSUM TABLE `{table}` EXTENDED"))[0][1]))];
    }
}
