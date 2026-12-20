using Dharma.Infrastructure.Persistence;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Stage C7-A (28-stage-c-checkout-design.md §8.2): a cart belongs to the shop of its products, and to no shop while it is empty. The real
/// services and stores, with the Redis lock switched off.
/// </summary>
public sealed partial class CheckoutMySqlTests
{
    // ---------------------------------------------------------------- one request after the other

    [Theory(Timeout = TestLimit)]
    [InlineData("remove")]
    [InlineData("clear")]
    [InlineData("checkout")]
    [InlineData("emptied before C7")]
    public async Task AnEmptiedCart_TakesTheShopOfTheNextProduct(string way)
    {
        var (own, foreign, other) = await TwoShopsAsync();
        var buyer = await NewBuyerAsync((own, 2));
        await using var host = NewHost();
        await EmptyAsync(host, buyer, way);
        Assert.Equal(way == "emptied before C7" ? fixture.Shop.ToString() : "none", await ShopOfAsync(buyer));

        Assert.Equal("done", await ChangeAsync(host, buyer, "add", Guid.Empty, foreign));
        Assert.Equal((other.ToString(), $"{foreign}:4"), (await ShopOfAsync(buyer), await CartAsync(buyer)));
        // From here on it is an ordinary cart of the other shop.
        await UnchangedAsync(async () => Assert.Equal("cart_shop_conflict", await ChangeAsync(host, buyer, "add", Guid.Empty, own)));
        // And back again.
        await EmptyAsync(host, buyer, "remove");
        Assert.Equal("done", await ChangeAsync(host, buyer, "add", Guid.Empty, own));
        Assert.Equal(fixture.Shop.ToString(), await ShopOfAsync(buyer));
        Assert.Equal("1", await ScalarAsync($"SELECT COUNT(*) FROM `carts` WHERE `CustomerId` = '{buyer.Id}'"));
    }

    /// <summary>Also if none of the products can be ordered any more: the customer has to remove them first.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACartWithLines_RefusesAnotherShop(bool withdrawn)
    {
        var (own, foreign, _) = await TwoShopsAsync();
        var second = (await NewProductsAsync(10))[0];
        var buyer = await NewBuyerAsync((own, 1), (second, 1));
        if (withdrawn) await SqlAsync($"UPDATE `products` SET `IsActive` = 0 WHERE `Id` IN ('{own}', '{second}')");
        await using var host = NewHost();
        await UnchangedAsync(async () => Assert.Equal("cart_shop_conflict", await ChangeAsync(host, buyer, "add", Guid.Empty, foreign)));
        // One of two lines is gone, which empties nothing.
        Assert.Equal("done", await ChangeAsync(host, buyer, "remove", await LineAsync(buyer), own));
        Assert.Equal(fixture.Shop.ToString(), await ShopOfAsync(buyer));
        await UnchangedAsync(async () => Assert.Equal("cart_shop_conflict", await ChangeAsync(host, buyer, "add", Guid.Empty, foreign)));
    }

    [Fact(Timeout = TestLimit)]
    public async Task EmptyingAnEmptyCart_ChangesNothing()
    {
        var (own, foreign, _) = await TwoShopsAsync();
        var buyer = await NewBuyerAsync((own, 1));
        var line = await LineAsync(buyer);
        await using var host = NewHost();
        Assert.Equal("done", await ChangeAsync(host, buyer, "clear", line, own));
        await UnchangedAsync(async () =>
        {
            Assert.Equal("done", await ChangeAsync(host, buyer, "clear", line, own));
            Assert.Equal("cart_item_not_found", await ChangeAsync(host, buyer, "remove", line, own));
            Assert.Equal("cart_item_not_found", await ChangeAsync(host, buyer, "change", line, own));
            Assert.Equal("cart_empty", await OutcomeAsync(host, buyer, "nothing-there"));
        });
        var shown = await host.CartAsync(carts => carts.GetAsync(buyer.Id));
        Assert.Equal((buyer.Cart, (Guid?)null, 0), (shown.Id, shown.ShopId, shown.Items.Count));
        Assert.Equal("done", await ChangeAsync(host, buyer, "add", Guid.Empty, foreign));
    }

    // ---------------------------------------------------------------- at the same time

    /// <summary>The second request waits for the cart row and then decides on the cart that the first has left, its shop included.</summary>
    [Theory(Timeout = TestLimit)]
    // The cart has one line of its own shop.
    [InlineData(true, "remove", "add foreign", "done", "other")]
    [InlineData(true, "clear", "add foreign", "done", "other")]
    [InlineData(true, "checkout", "add foreign", "done", "other")]
    [InlineData(true, "checkout", "add own", "done", "own")]
    [InlineData(true, "checkout", "remove", "cart_item_not_found", "none")]
    [InlineData(true, "checkout", "clear", "done", "none")]
    [InlineData(true, "remove", "checkout", "cart_empty", "none")]
    [InlineData(true, "clear", "checkout", "cart_empty", "none")]
    [InlineData(true, "add own", "add foreign", "cart_shop_conflict", "own")]
    // The cart is empty.
    [InlineData(false, "add foreign", "add own", "cart_shop_conflict", "other")]
    [InlineData(false, "add own", "add foreign", "cart_shop_conflict", "own")]
    [InlineData(false, "add foreign", "add foreign", "done", "other")]
    [InlineData(false, "add foreign", "clear", "done", "none")]
    [InlineData(false, "add foreign", "checkout", "inventory_not_configured", "other")]
    [InlineData(false, "clear", "add foreign", "done", "other")]
    public async Task TheCartRow_DecidesWhichShopTheCartHas(bool filled, string first, string second, string outcome, string shop)
    {
        var (own, foreign, other) = await TwoShopsAsync();
        var buyer = await NewBuyerAsync((own, 1));
        var line = await LineAsync(buyer);
        await using var one = NewHost();
        await using var two = NewHost();
        if (!filled) await EmptyAsync(one, buyer, "clear");
        Task<string>? waiting = null;
        one.Committing = async (_, _) =>
        {
            waiting = RunAsync(two, second);
            await WaitForLockWaitAsync("carts");
            Assert.False(waiting.IsCompleted);
        };
        Assert.Equal("done", await RunAsync(one, first));
        Assert.Equal(outcome, await waiting!);
        Assert.Single(two.Attempts);
        Assert.Equal(shop switch { "own" => fixture.Shop.ToString(), "other" => other.ToString(), _ => "none" }, await ShopOfAsync(buyer));
        await AssertShopFitsAsync(buyer);

        async Task<string> RunAsync(CheckoutHost host, string step)
        {
            if (step.StartsWith("add", StringComparison.Ordinal)) return await ChangeAsync(host, buyer, "add", line, step == "add own" ? own : foreign);
            if (step != "checkout") return await ChangeAsync(host, buyer, step, line, own);
            var result = await OutcomeAsync(host, buyer, "shop-race");
            return Guid.TryParse(result, out _) ? "done" : result;
        }
    }

    /// <summary>No cart yet, and both requests have seen that. The unique index picks one; the other then finds a cart of the wrong shop.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task TwoFirstAdds_FromDifferentShops_CreateOneCartOfOneShop()
    {
        var (own, foreign, other) = await TwoShopsAsync();
        var buyer = await NewBuyerAsync();
        await RemoveCartAsync(buyer);
        await using var one = NewHost();
        await using var two = NewHost();
        var raced = false;
        one.Executing = async command =>
        {
            if (raced || !command.CommandText.Contains("INSERT INTO `carts`", StringComparison.Ordinal)) return;
            raced = true;
            Assert.Equal("done", await ChangeAsync(two, buyer, "add", Guid.Empty, foreign));
        };
        Assert.Equal("cart_shop_conflict", await ChangeAsync(one, buyer, "add", Guid.Empty, own));
        Assert.True(raced);
        AssertFreshContexts(one, 2);
        Assert.Equal($"{foreign}:4", await CartAsync(buyer));
        Assert.Equal(other.ToString(), await ScalarAsync($"SELECT `ShopId` FROM `carts` WHERE `CustomerId` = '{buyer.Id}'"));
        await AssertShopFitsAsync(buyer);
    }

    /// <summary>Without steering: whatever wins, a cart never mixes shops and never keeps one without lines.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task ManyChangesForTwoShopsAtOnce_NeverMixThem()
    {
        var (own, foreign, _) = await TwoShopsAsync();
        await using var host = NewHost();
        for (var round = 0; round < 6; round++)
        {
            var buyer = await NewBuyerAsync();
            if (round % 2 == 0) await RemoveCartAsync(buyer);
            var results = await Task.WhenAll(Enumerable.Range(0, 24).Select(index => Task.Run(async () => (index % 6) switch
            {
                0 or 3 => await ChangeAsync(host, buyer, "add", Guid.Empty, own),
                1 or 4 => await ChangeAsync(host, buyer, "add", Guid.Empty, foreign),
                2 => await ChangeAsync(host, buyer, "clear", Guid.Empty, own),
                _ => await ChangeAsync(host, buyer, "remove", await LineAsync(buyer), own)
            })));
            output.WriteLine(string.Join(", ", results.GroupBy(result => result).Select(group => $"{group.Count()} {group.Key}").Order(StringComparer.Ordinal)));
            Assert.All(results, result => Assert.True(result is "done" or "cart_shop_conflict" or "cart_item_not_found" or "cart_concurrent", result));
            Assert.Equal("1", await ScalarAsync($"SELECT COUNT(*) FROM `carts` WHERE `CustomerId` = '{buyer.Id}'"));
            await AssertShopFitsAsync(buyer);
        }
    }

    // ---------------------------------------------------------------- faults

    /// <summary>Lines and shop change together or not at all, whichever statement fails.</summary>
    [Theory(Timeout = TestLimit)]
    [InlineData("remove", "carts", "UPDATE")]
    [InlineData("remove", "cart_items", "DELETE")]
    [InlineData("clear", "carts", "UPDATE")]
    [InlineData("checkout", "carts", "UPDATE")]
    [InlineData("checkout", "cart_items", "DELETE")]
    [InlineData("add foreign", "carts", "UPDATE")]
    [InlineData("add foreign", "cart_items", "INSERT")]
    public async Task AFailedChange_LeavesLinesAndShopAsTheyWere(string step, string table, string statement)
    {
        var (own, foreign, _) = await TwoShopsAsync();
        var buyer = await NewBuyerAsync((own, 1));
        await using var host = NewHost();
        if (step == "add foreign") await EmptyAsync(host, buyer, "clear");
        await SqlAsync($"CREATE TRIGGER `c7_fault` AFTER {statement} ON `{table}` FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'deliberate fault'");
        try
        {
            await UnchangedAsync(async () =>
                Assert.Equal(1644, ShopMigrationKit.MySqlErrorOf(await Assert.ThrowsAnyAsync<Exception>(StepAsync)).Number));
        }
        finally { await SqlAsync("DROP TRIGGER `c7_fault`"); }
        await AssertShopFitsAsync(buyer);
        await StepAsync();
        await AssertShopFitsAsync(buyer);

        Task StepAsync() => step == "add foreign" ? ChangeAsync(host, buyer, "add", Guid.Empty, foreign) : EmptyAsync(host, buyer, step);
    }

    /// <summary>The confirmation of the order is lost. Its repetition finds the order by its key, although the cart has no shop any more.</summary>
    [Fact(Timeout = TestLimit)]
    public async Task AnUnconfirmedCheckout_IsSettled_AlthoughTheCartLostItsShop()
    {
        var (own, foreign, other) = await TwoShopsAsync();
        var buyer = await NewBuyerAsync((own, 1));
        await using var host = NewHost();
        host.Committed = number => { if (number == 1) throw new IOException("The confirmation was lost."); };
        var order = await host.CreateAsync(buyer.Id, buyer.Address, "lost");
        host.Committed = null;
        Assert.Equal("none", await ShopOfAsync(buyer));
        Assert.Equal("done", await ChangeAsync(host, buyer, "add", Guid.Empty, foreign));
        // A late repetition of the same request: the same order, and the new cart stays.
        Assert.Equal(order, await host.CreateAsync(buyer.Id, buyer.Address, "lost"));
        Assert.Equal((other.ToString(), $"{foreign}:4"), (await ShopOfAsync(buyer), await CartAsync(buyer)));
        await AssertOrdersAsync(buyer, 1);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>A product with stock in the shop of these tests, and one without stock in a new shop.</summary>
    private async Task<(Guid Own, Guid Foreign, Guid OtherShop)> TwoShopsAsync()
    {
        var own = (await NewProductsAsync(1000))[0];
        var foreign = (await NewProductsAsync((int?)null))[0];
        var owner = (await NewBuyerAsync()).Id;
        await using var db = fixture.Database.CreateContext();
        var shop = new PoojaShopRecord { Id = Guid.NewGuid(), OwnerUserId = owner, Name = "Other shop", IsActive = true, CreatedAtUtc = Earlier, UpdatedAtUtc = Earlier };
        db.PoojaShops.Add(shop);
        await db.SaveChangesAsync();
        await SqlAsync($"UPDATE `products` SET `PoojaShopId` = '{shop.Id}' WHERE `Id` = '{foreign}'");
        return (own, foreign, shop.Id);
    }

    private async Task EmptyAsync(CheckoutHost host, Buyer buyer, string way)
    {
        if (way == "checkout") await host.CreateAsync(buyer.Id, buyer.Address, Guid.NewGuid().ToString("N"));
        else if (way == "emptied before C7") await SqlAsync($"DELETE FROM `cart_items` WHERE `CartId` = '{buyer.Cart}'");
        else Assert.Equal("done", await ChangeAsync(host, buyer, way, await LineAsync(buyer), Guid.Empty));
        Assert.Equal("", await CartAsync(buyer));
    }

    private Task<string> ShopOfAsync(Buyer buyer) => ScalarAsync($"SELECT COALESCE(`ShopId`, 'none') FROM `carts` WHERE `Id` = '{buyer.Cart}'");

    /// <summary>The customer's cart has the shop of all its products, and none if it is empty.</summary>
    private async Task AssertShopFitsAsync(Buyer buyer)
    {
        var rows = await RowsAsync("SELECT COALESCE(c.`ShopId`, 'none'), COALESCE(p.`PoojaShopId`, 'none') FROM `carts` c LEFT JOIN `cart_items` i ON i.`CartId` = c.`Id` " +
            $"LEFT JOIN `products` p ON p.`Id` = i.`ProductId` WHERE c.`CustomerId` = '{buyer.Id}'");
        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.Equal(row[1], row[0]));
    }
}
