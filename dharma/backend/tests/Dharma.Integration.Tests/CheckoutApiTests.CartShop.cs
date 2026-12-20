using System.Net;
using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Application;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Integration.Tests;

/// <summary>Stage C7-A (28-stage-c-checkout-design.md §8.2) over HTTP: an empty cart belongs to no shop.</summary>
public sealed partial class CheckoutApiTests
{
    /// <summary>Order in one shop, then in another, with the same cart.</summary>
    [Theory]
    [InlineData("checkout")]
    [InlineData("remove")]
    [InlineData("clear")]
    public async Task AfterTheCartWasEmptied_TheCustomerOrdersInAnotherShop(string way)
    {
        var customer = await NewCustomerAsync();
        var (first, second) = (await NewProductAsync(10), await NewProductAsync(10));
        var other = await MoveToNewShopAsync(second);
        await FillCartAsync(customer, (first, 1));

        var mixed = await ChangeCartAsync(client, customer, "add", "", first, second);
        Assert.Equal((HttpStatusCode.Conflict, "cart_shop_conflict"), (mixed.Status, mixed.Code));
        AssertNoInternals(mixed);

        if (way == "checkout") Assert.Equal(HttpStatusCode.Created, (await CheckoutAsync(customer, "first-shop")).Status);
        else Assert.Equal(HttpStatusCode.OK, (await ChangeCartAsync(client, customer, way, await LineAsync(customer), first, second)).Status);
        using (var shown = await SendAsync(client, HttpMethod.Get, "/api/v1/cart", customer.Token))
            Assert.Contains("\"shopId\":null,\"shopName\":null", await shown.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var added = await ChangeCartAsync(client, customer, "add", "", first, second);
        Assert.Equal((HttpStatusCode.OK, other), (added.Status, added.Body.GetProperty("shopId").GetGuid()));
        Assert.Equal("cart_shop_conflict", (await ChangeCartAsync(client, customer, "increase", "", first, second)).Code);

        await SqlAsync($"UPDATE `cart_items` SET `Quantity` = 2 WHERE `ProductId` = '{second}'");
        var order = await CheckoutAsync(customer, "second-shop");
        Assert.Equal(HttpStatusCode.Created, order.Status);
        Assert.Equal(other.ToString(), await ScalarAsync($"SELECT `ShopId` FROM `orders` WHERE `Id` = '{order.Body.GetProperty("id").GetGuid()}'"));
        Assert.Equal((way == "checkout" ? 1 : 0, 2), (await ReservedAsync(first), await ReservedAsync(second)));
    }

    /// <summary>Moves the product with its stock history, so that the ledger stays consistent.</summary>
    private async Task<Guid> MoveToNewShopAsync(Guid product)
    {
        var id = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
            var now = DateTimeOffset.UtcNow;
            db.PoojaShops.Add(new PoojaShopRecord { Id = id, Name = $"Shop {id:N}", OperatedBy = ShopOperatedBy.Dharma, IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now });
            await db.SaveChangesAsync();
        }
        await SqlAsync($"UPDATE `products` SET `PoojaShopId` = '{id}' WHERE `Id` = '{product}'");
        await SqlAsync($"UPDATE `inventory_movements` SET `ShopId` = '{id}' WHERE `ProductId` = '{product}'");
        return id;
    }
}
