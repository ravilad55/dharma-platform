using System.Data.Common;
using System.Diagnostics;
using System.Net;
using Dharma.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace Dharma.Integration.Tests;

/// <summary>
/// Stage C4 (28-stage-c-checkout-design.md §8.3): a cart change and a checkout at the same time, over HTTP. The Redis lock of the first one has
/// expired, so that only the cart row decides. The first request is held before its commit until MySQL reports that the second one waits.
/// </summary>
public sealed partial class CheckoutApiTests
{
    private const string CartItems = "/api/v1/cart/items";

    [Theory]
    [InlineData("add", 200, null)]
    [InlineData("increase", 200, null)]
    [InlineData("change", 404, "cart_item_not_found")]
    [InlineData("remove", 404, "cart_item_not_found")]
    [InlineData("clear", 200, null)]
    public async Task ACartChangeThatWaitsForCheckout_ReadsTheEmptiedCart_AndNeverAnswers500(string change, int status, string? code)
    {
        var customer = await NewCustomerAsync();
        var (ordered, other) = (await NewProductAsync(10), await NewProductAsync(10));
        await FillCartAsync(customer, (ordered, 2));
        var line = await LineAsync(customer);
        var pause = new PausedCommit();
        await using var host = WithInterceptor(pause);
        using var http = host.CreateClient();
        Task<Reply>? waiting = null;
        pause.Once = async () =>
        {
            await ExpireRedisLockAsync(customer);
            waiting = ChangeCartAsync(http, customer, change, line, ordered, other);
            await WaitForCartLockAsync();
            Assert.False(waiting.IsCompleted);
        };

        var order = await CheckoutAsync(customer, "cart-race", http: http);
        Assert.Equal(HttpStatusCode.Created, order.Status);
        var reply = await waiting!;
        output.WriteLine($"{(int)reply.Status} {reply.Text}");

        Assert.Equal(status, (int)reply.Status);
        if (code is not null) AssertCartProblem(reply, code, $"{CartItems}/{line}");
        // The order has what was in the cart before; the cart has only what came afterwards.
        Assert.Equal($"{ordered}:2", await ScalarAsync($"SELECT GROUP_CONCAT(`ProductId`, ':', `Quantity`) FROM `order_items` WHERE `OrderId` = '{order.Body.GetProperty("id").GetGuid()}'"));
        Assert.Equal((2, 0), (await ReservedAsync(ordered), await ReservedAsync(other)));
        Assert.Equal(change switch { "add" => $"{other}:4", "increase" => $"{ordered}:4", _ => "" }, await CartLinesAsync(customer));
    }

    [Theory]
    [InlineData("add", 2, 4)]
    [InlineData("increase", 6, 0)]
    [InlineData("change", 7, 0)]
    [InlineData("remove", 0, 0)]
    [InlineData("clear", 0, 0)]
    public async Task ACheckoutThatWaitsForACartChange_OrdersTheChangedCart(string change, int orderedUnits, int otherUnits)
    {
        var customer = await NewCustomerAsync();
        var (ordered, other) = (await NewProductAsync(10), await NewProductAsync(10));
        await FillCartAsync(customer, (ordered, 2));
        var line = await LineAsync(customer);
        var pause = new PausedCommit();
        await using var host = WithInterceptor(pause);
        using var http = host.CreateClient();
        Task<Reply>? waiting = null;
        pause.Once = async () =>
        {
            await ExpireRedisLockAsync(customer);
            waiting = CheckoutAsync(customer, "change-first", http: http);
            await WaitForCartLockAsync();
            Assert.False(waiting.IsCompleted);
        };

        var changed = await ChangeCartAsync(http, customer, change, line, ordered, other);
        Assert.Equal(HttpStatusCode.OK, changed.Status);
        var reply = await waiting!;

        if (orderedUnits == 0) AssertProblem(reply, 409, "cart_empty");
        else Assert.Equal(HttpStatusCode.Created, reply.Status);
        Assert.Equal(orderedUnits == 0 ? "0" : "1", await ScalarAsync($"SELECT COUNT(*) FROM `orders` WHERE `CustomerId` = '{customer.Id}'"));
        Assert.Equal((orderedUnits, otherUnits), (await ReservedAsync(ordered), await ReservedAsync(other)));
        Assert.Equal("", await CartLinesAsync(customer));
    }

    /// <summary>The existing code of a busy cart, after three attempts of five seconds each. Afterwards the same request succeeds.</summary>
    [Fact]
    public async Task WhenTheCartStaysLocked_AChangeAnswers409_AndSucceedsLater()
    {
        var customer = await NewCustomerAsync();
        var product = await NewProductAsync(10);
        await FillCartAsync(customer, (product, 2));
        var line = await LineAsync(customer);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
            await using var holder = await db.Database.BeginTransactionAsync();
            var id = customer.Id.ToString();
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM `carts` WHERE `CustomerId` = {id} FOR UPDATE");
            await UnchangedAsync(async () => AssertCartProblem(await ChangeCartAsync(client, customer, "change", line, product, product), "cart_concurrent", $"{CartItems}/{line}", 409));
            await holder.RollbackAsync();
        }
        Assert.Equal(HttpStatusCode.OK, (await ChangeCartAsync(client, customer, "change", line, product, product)).Status);
        Assert.Equal($"{product}:7", await CartLinesAsync(customer));
    }

    private static async Task<Reply> ChangeCartAsync(HttpClient http, Customer customer, string change, string line, Guid ordered, Guid other)
    {
        using var response = change switch
        {
            "add" or "increase" => await SendAsync(http, HttpMethod.Post, CartItems, customer.Token, body: new { productId = change == "add" ? other : ordered, quantity = 4 }),
            "change" => await SendAsync(http, HttpMethod.Put, $"{CartItems}/{line}", customer.Token, body: new { quantity = 7 }),
            "remove" => await SendAsync(http, HttpMethod.Delete, $"{CartItems}/{line}", customer.Token),
            _ => await SendAsync(http, HttpMethod.Delete, "/api/v1/cart", customer.Token)
        };
        return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync(), response.Content.Headers.ContentType?.MediaType, null, null);
    }

    private void AssertCartProblem(Reply reply, string code, string path, int status = 404)
    {
        output.WriteLine($"{(int)reply.Status} {reply.Text}");
        Assert.Equal((status, "application/problem+json", code), ((int)reply.Status, reply.MediaType, reply.Code));
        Assert.Equal(ProblemFields, Names(reply.Body));
        Assert.Equal(("Cart request is invalid", path), (reply.Body.GetProperty("title").GetString(), reply.Body.GetProperty("instance").GetString()));
        AssertNoInternals(reply);
    }

    private async Task<string> LineAsync(Customer customer) =>
        (await ScalarAsync($"SELECT i.`Id` FROM `cart_items` i JOIN `carts` c ON c.`Id` = i.`CartId` WHERE c.`CustomerId` = '{customer.Id}'"))!;

    /// <summary>Product and quantity of every line.</summary>
    private async Task<string> CartLinesAsync(Customer customer) =>
        (await ScalarAsync($"SELECT COALESCE(GROUP_CONCAT(i.`ProductId`, ':', i.`Quantity`), '') FROM `cart_items` i JOIN `carts` c ON c.`Id` = i.`CartId` WHERE c.`CustomerId` = '{customer.Id}'"))!;

    /// <summary>What Redis does after ten seconds.</summary>
    private async Task ExpireRedisLockAsync(Customer customer) =>
        Assert.True(await factory.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase().KeyDeleteAsync($"cart:customer:{customer.Id}"));

    private async Task WaitForCartLockAsync()
    {
        for (var watch = Stopwatch.StartNew(); watch.Elapsed < TimeSpan.FromSeconds(20); await Task.Delay(10))
            if (await ScalarAsync("SELECT COUNT(*) FROM performance_schema.data_locks WHERE `OBJECT_SCHEMA` = DATABASE() AND `OBJECT_NAME` IN ('carts', 'cart_items') AND `LOCK_STATUS` = 'WAITING'") != "0") return;
        throw new TimeoutException("Nothing waited for the cart.");
    }

    private WebApplicationFactory<Program> WithInterceptor(IInterceptor interceptor) => With(services =>
    {
        var options = services.Single(service => service.ServiceType == typeof(DbContextOptions<DharmaDbContext>));
        services.Remove(options);
        services.Add(new ServiceDescriptor(options.ServiceType, provider => new DbContextOptionsBuilder<DharmaDbContext>((DbContextOptions<DharmaDbContext>)options.ImplementationFactory!(provider)).AddInterceptors(interceptor).Options, options.Lifetime));
    });

    /// <summary>Runs once, before the next commit: every change has been sent, and every lock is held.</summary>
    private sealed class PausedCommit : DbTransactionInterceptor
    {
        public Func<Task>? Once { get; set; }

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (Once is not { } act) return result;
            Once = null;
            await act();
            return result;
        }
    }
}
