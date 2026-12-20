using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace Dharma.Integration.Tests;

/// <summary>Stage C7-B (28-stage-c-checkout-design.md §8.4) over HTTP: the customer sees a changed price and accepts exactly that price.</summary>
public sealed partial class CheckoutApiTests
{
    private static readonly string[] CartFields = ["currency", "currentSubtotal", "currentTotal", "deliveryCharge", "hasPriceChanges", "id", "itemCount", "items", "serviceCharge", "shopId", "shopName", "subtotal", "total"];
    private static readonly string[] CartLineFields = ["available", "currentSubtotal", "currentUnitPrice", "id", "imageUrl", "name", "priceChanged", "productId", "quantity", "subtotal", "unitPrice", "unitPriceDifference"];

    [Fact]
    public async Task AChangedPrice_IsShownAndAccepted_BeforeItCanBeOrdered()
    {
        var customer = await NewCustomerAsync();
        var product = await NewProductAsync(10);
        await FillCartAsync(customer, (product, 2));
        var line = await LineAsync(customer);
        await SqlAsync($"UPDATE `products` SET `Price` = 120.10 WHERE `Id` = '{product}'");

        using (var response = await SendAsync(client, HttpMethod.Get, "/api/v1/cart", customer.Token))
        {
            var shown = new Reply(response.StatusCode, await response.Content.ReadAsStringAsync(), null, null, null);
            output.WriteLine(shown.Text);
            var item = shown.Body.GetProperty("items")[0];
            Assert.Equal(CartFields, Names(shown.Body));
            Assert.Equal(CartLineFields, Names(item));
            Assert.Equal((true, 200m, 240.2m, 240.2m), (shown.Body.GetProperty("hasPriceChanges").GetBoolean(), shown.Body.GetProperty("total").GetDecimal(), shown.Body.GetProperty("currentSubtotal").GetDecimal(), shown.Body.GetProperty("currentTotal").GetDecimal()));
            Assert.Equal((true, 100m, 120.1m, 20.1m, 200m, 240.2m), (item.GetProperty("priceChanged").GetBoolean(), item.GetProperty("unitPrice").GetDecimal(), item.GetProperty("currentUnitPrice").GetDecimal(),
                item.GetProperty("unitPriceDifference").GetDecimal(), item.GetProperty("subtotal").GetDecimal(), item.GetProperty("currentSubtotal").GetDecimal()));
        }
        await RefusedAsync(() => CheckoutAsync(customer, "price"), 409, "cart_price_changed");

        // JavaScript sends 120.10 as 120.1.
        var accepted = await AcceptAsync(customer.Token, line, "{\"unitPrice\":120.1}");
        Assert.Equal((HttpStatusCode.OK, false, 240.2m), (accepted.Status, accepted.Body.GetProperty("hasPriceChanges").GetBoolean(), accepted.Body.GetProperty("total").GetDecimal()));
        await UnchangedAsync(async () => Assert.Equal(accepted.Text, (await AcceptAsync(customer.Token, line, "{\"unitPrice\":120.1}")).Text));

        // A refused request settled nothing, so the same key may be used for the new price.
        var order = await CheckoutAsync(customer, "price");
        Assert.Equal((HttpStatusCode.Created, 240.2m), (order.Status, order.Body.GetProperty("total").GetDecimal()));

        // The order and its answer stay as they are, whatever is accepted later.
        await FillCartAsync(customer, (product, 1));
        await SqlAsync($"UPDATE `products` SET `Price` = 80 WHERE `Id` = '{product}'");
        Assert.Equal(HttpStatusCode.OK, (await AcceptAsync(customer.Token, await LineAsync(customer), "{\"unitPrice\":80}")).Status);
        var replay = await CheckoutAsync(customer, "price");
        Assert.Equal((order.Status, order.Text, order.Location), (replay.Status, replay.Text, replay.Location));
        Assert.Equal("120.10", await ScalarAsync($"SELECT CAST(`UnitPrice` AS CHAR) FROM `order_items` WHERE `OrderId` = '{order.Body.GetProperty("id").GetGuid()}'"));
    }

    [Theory]
    [InlineData("{\"unitPrice\":100}", 409, "cart_price_changed")]
    [InlineData("{\"unitPrice\":119.99}", 409, "cart_price_changed")]
    [InlineData("{\"unitPrice\":0}", 422, "invalid_price")]
    [InlineData("{\"unitPrice\":-120}", 422, "invalid_price")]
    [InlineData("{\"unitPrice\":null}", 422, "invalid_price")]
    [InlineData("{}", 422, "invalid_price")]
    [InlineData("{\"unitPrice\":\"much\"}", 400, null)]
    [InlineData("{\"unitPrice\":1e400}", 400, null)]
    [InlineData("{\"unitPrice\":", 400, null)]
    [InlineData("null", 400, null)]
    [InlineData("", 400, null)]
    public async Task AStaleOrMalformedAcceptance_IsRefusedSafely(string body, int status, string? code)
    {
        var customer = await NewCustomerAsync();
        var product = await NewProductAsync(10);
        await FillCartAsync(customer, (product, 2));
        var line = await LineAsync(customer);
        await SqlAsync($"UPDATE `products` SET `Price` = 120 WHERE `Id` = '{product}'");
        Reply? reply = null;
        await UnchangedAsync(async () => reply = await AcceptAsync(customer.Token, line, body));
        output.WriteLine($"{(int)reply!.Status} {reply.Text}");
        Assert.Equal((status, "application/problem+json"), ((int)reply.Status, reply.MediaType));
        if (code is not null) AssertCartProblem(reply, code, $"{CartItems}/{line}/accepted-price", status);
        AssertNoInternals(reply);
        Assert.DoesNotContain("AcceptCartPrice", reply.Text, StringComparison.Ordinal);
        Assert.Equal((false, "c7-price"), (string.IsNullOrEmpty(reply.CorrelationId), reply.CorrelationId));
        Assert.Equal(reply.CorrelationId, reply.Body.GetProperty("traceId").GetString());
    }

    /// <summary>A line is found only in the cart of the customer who asks. The answer does not say whether it exists elsewhere.</summary>
    [Fact]
    public async Task AnotherCustomer_CannotAcceptOrChangeAnything()
    {
        var (owner, stranger) = (await NewCustomerAsync(), await NewCustomerAsync());
        var product = await NewProductAsync(10);
        await FillCartAsync(owner, (product, 2));
        await FillCartAsync(stranger, (product, 1));
        var line = await LineAsync(owner);
        await SqlAsync($"UPDATE `products` SET `Price` = 120 WHERE `Id` = '{product}'");
        await UnchangedAsync(async () =>
        {
            var foreign = await AcceptAsync(stranger.Token, line, "{\"unitPrice\":120}");
            AssertCartProblem(foreign, "cart_item_not_found", $"{CartItems}/{line}/accepted-price");
            var missing = await AcceptAsync(stranger.Token, Guid.Empty.ToString(), "{\"unitPrice\":120}");
            Assert.Equal(foreign.Text.Replace(line, "", StringComparison.Ordinal), missing.Text.Replace(Guid.Empty.ToString(), "", StringComparison.Ordinal));
            Assert.Equal(HttpStatusCode.NotFound, (await ChangeCartAsync(client, stranger, "change", line, product, product)).Status);
            Assert.Equal(HttpStatusCode.NotFound, (await ChangeCartAsync(client, stranger, "remove", line, product, product)).Status);
            Assert.Equal(HttpStatusCode.Unauthorized, (await AcceptAsync(null, line, "{\"unitPrice\":120}")).Status);
        });
        Assert.Equal(HttpStatusCode.OK, (await AcceptAsync(owner.Token, line, "{\"unitPrice\":120}")).Status);
    }

    private async Task<Reply> AcceptAsync(string? token, string line, string body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{CartItems}/{line}/accepted-price") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("X-Correlation-ID", "c7-price");
        using var response = await client.SendAsync(request);
        return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync(), response.Content.Headers.ContentType?.MediaType, null, response.Headers.TryGetValues("X-Correlation-ID", out var ids) ? ids.Single() : null);
    }
}
