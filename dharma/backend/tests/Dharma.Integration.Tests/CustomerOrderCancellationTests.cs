using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dharma.Infrastructure.Persistence;
using Dharma.Order.Domain;
using Dharma.PoojaSamagri.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Integration.Tests;

/// <summary>
/// The customer's cancellation (doc 28 §20, Phase 6 stage A, B1 and B4) through the real customer host and the isolated MySQL server: only
/// the customer's own order, only while it is <c>Pending</c>, with <c>Idempotency-Key</c>, and a repetition answers the same.
/// </summary>
public sealed class CustomerOrderCancellationTests(RedisMySqlWebApplicationFactory factory) : IClassFixture<RedisMySqlWebApplicationFactory>
{
    private readonly HttpClient client = factory.CreateClient();
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly string[] AnswerFields = ["action", "changed", "fromStatus", "occurredAtUtc", "orderId", "orderNumber", "shopId", "status", "version"];

    [Fact]
    public async Task Customer_CancelsTheirPendingOrder_Once_AndARepetitionAnswersTheSame()
    {
        var setup = await CreateOrderAsync("+919876543351", "cancel-own");

        var first = await CancelAsync(setup.OrderId, "cancel-own-1");
        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.Equal(AnswerFields, first.Body.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(("cancel", 1, 7, true, "o2"), (first.Body.GetProperty("action").GetString(), first.Body.GetProperty("fromStatus").GetInt32(),
            first.Body.GetProperty("status").GetInt32(), first.Body.GetProperty("changed").GetBoolean(), first.Body.GetProperty("version").GetString()));
        Assert.Equal("\"o2\"", first.ETag);

        var again = await CancelAsync(setup.OrderId, "cancel-own-1");
        Assert.Equal((HttpStatusCode.OK, first.Body.GetRawText(), first.ETag), (again.Status, again.Body.GetRawText(), again.ETag));

        // Another key on a cancelled order changes nothing, and says so.
        var other = await CancelAsync(setup.OrderId, "cancel-own-2");
        Assert.Equal((HttpStatusCode.OK, false, "o2"), (other.Status, other.Body.GetProperty("changed").GetBoolean(), other.Body.GetProperty("version").GetString()));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
        var order = await db.Orders.AsNoTracking().SingleAsync(row => row.Id == setup.OrderId);
        Assert.Equal((OrderStatus.Cancelled, 2L), (order.Status, order.Version));
        var history = await db.OrderStatusHistory.AsNoTracking().Where(row => row.OrderId == setup.OrderId).OrderBy(row => row.CreatedAtUtc).ToListAsync();
        Assert.Equal(2, history.Count);
        Assert.Equal((OrderStatus.Pending, OrderStatus.Cancelled, "customer", "customer_request"), (history[1].FromStatus, history[1].ToStatus, history[1].Actor, history[1].Reason));
        var actions = await db.OrderActionRequests.AsNoTracking().Where(row => row.OrderId == setup.OrderId).ToListAsync();
        Assert.Equal(2, actions.Count);
        Assert.All(actions, action => Assert.Equal(("Customer", setup.CustomerId), (action.ActorType, action.ActorUserId)));
        // Customers are not audited (doc 28 §10.4); the status history records the cancellation.
        Assert.Empty(await db.AdminAuditEvents.AsNoTracking().Where(row => row.TargetId == setup.OrderId.ToString()).ToListAsync());
    }

    [Fact]
    public async Task Customer_CannotCancelAfterConfirmation_NorAnotherCustomersOrder_NorWithoutAKey()
    {
        var setup = await CreateOrderAsync("+919876543352", "cancel-confirmed");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            // Confirmed by the shop, as the Admin API would; the customer API has no confirmation.
            var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
            await db.Orders.Where(row => row.Id == setup.OrderId).ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, OrderStatus.Confirmed).SetProperty(row => row.Version, 2L));
        }

        var missingKey = await CancelAsync(setup.OrderId, null);
        Assert.Equal((HttpStatusCode.BadRequest, "idempotency_key_invalid"), (missingKey.Status, Code(missingKey)));
        var confirmed = await CancelAsync(setup.OrderId, "cancel-confirmed-1");
        Assert.Equal((HttpStatusCode.Conflict, "order_state_conflict"), (confirmed.Status, Code(confirmed)));

        var stranger = await CreateOrderAsync("+919876543353", "cancel-stranger");
        Authorize(setup.AccessToken);
        var foreign = await CancelAsync(stranger.OrderId, "cancel-foreign-1");
        Assert.Equal((HttpStatusCode.NotFound, "order_not_found"), (foreign.Status, Code(foreign)));

        await using var check = factory.Services.CreateAsyncScope();
        var context = check.ServiceProvider.GetRequiredService<DharmaDbContext>();
        Assert.Equal(OrderStatus.Confirmed, (await context.Orders.AsNoTracking().SingleAsync(row => row.Id == setup.OrderId)).Status);
        Assert.Equal(OrderStatus.Pending, (await context.Orders.AsNoTracking().SingleAsync(row => row.Id == stranger.OrderId)).Status);
        Assert.Empty(await context.OrderActionRequests.AsNoTracking().Where(row => row.OrderId == setup.OrderId || row.OrderId == stranger.OrderId).ToListAsync());

        client.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(HttpStatusCode.Unauthorized, (await CancelAsync(setup.OrderId, "cancel-anonymous-1")).Status);
    }

    /// <summary>Phase 6 stage B (28-B §8.2): the customer API releases the reserved units together with the cancellation, once.</summary>
    [Fact]
    public async Task Customer_CancelsAnOrderWithReservedStock_AndTheUnitsAreFreeAgain()
    {
        var setup = await CreateOrderAsync("+919876543354", "cancel-reserved");
        Guid product;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            // Reserved as checkout will do in stage C.
            var db = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
            var order = await db.Orders.SingleAsync(row => row.Id == setup.OrderId);
            var line = await db.OrderItems.AsNoTracking().SingleAsync(row => row.OrderId == setup.OrderId);
            product = line.ProductId;
            var now = DateTimeOffset.UtcNow;
            order.ReservationExpiresAtUtc = now.AddHours(2);
            db.InventoryItems.Add(new InventoryItemRecord { ProductId = product, OnHandQuantity = 5, ReservedQuantity = line.Quantity, Unit = InventoryUnit.Piece, LastMovementNumber = 2, CreatedAtUtc = now, UpdatedAtUtc = now });
            db.InventoryReservations.Add(new InventoryReservationRecord { OrderItemId = line.Id, OrderId = order.Id, ProductId = product, Quantity = line.Quantity, CreatedAtUtc = now });
            db.InventoryMovements.AddRange(
                new InventoryMovementRecord
                {
                    Id = Guid.NewGuid(), ProductId = product, ShopId = order.ShopId, MovementNumber = 1, Type = InventoryMovementType.OpeningStock, OnHandDelta = 5, OnHandAfter = 5,
                    ActorType = InventoryActorType.System, RequestKey = "seed", RequestLine = 1, RequestFingerprint = "f", CorrelationId = "seed", OccurredAtUtc = now
                },
                new InventoryMovementRecord
                {
                    Id = Guid.NewGuid(), ProductId = product, ShopId = order.ShopId, MovementNumber = 2, Type = InventoryMovementType.Reserved, OnHandBefore = 5, OnHandAfter = 5, ReservedDelta = line.Quantity,
                    ReservedAfter = line.Quantity, ActorType = InventoryActorType.System, RequestKey = $"order:{order.Id:N}:reserve", RequestLine = 1, RequestFingerprint = "f", CorrelationId = "seed",
                    OccurredAtUtc = now, OrderId = order.Id, OrderQuantity = line.Quantity
                });
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(setup.OrderId, "cancel-reserved-1")).Status);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(setup.OrderId, "cancel-reserved-1")).Status);

        await using var check = factory.Services.CreateAsyncScope();
        var context = check.ServiceProvider.GetRequiredService<DharmaDbContext>();
        var item = await context.InventoryItems.AsNoTracking().SingleAsync(row => row.ProductId == product);
        Assert.Equal((5, 0, 3), (item.OnHandQuantity, item.ReservedQuantity, item.LastMovementNumber));
        var released = await context.InventoryMovements.AsNoTracking().SingleAsync(row => row.OrderId == setup.OrderId && row.Type == InventoryMovementType.Released);
        Assert.Equal((InventoryActorType.Customer, (Guid?)setup.CustomerId, "order_cancelled"), (released.ActorType, released.ActorUserId, released.ReasonCode));
        Assert.Null((await context.Orders.AsNoTracking().SingleAsync(row => row.Id == setup.OrderId)).ReservationExpiresAtUtc);
    }

    private static string? Code(Reply reply) => reply.Body.GetProperty("code").GetString();

    private sealed record Reply(HttpStatusCode Status, JsonElement Body, string? ETag);

    private async Task<Reply> CancelAsync(Guid orderId, string? key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/orders/{orderId}/cancel");
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        var body = text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
        return new Reply(response.StatusCode, body, response.Headers.ETag?.ToString());
    }

    private void Authorize(string token) => client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

    private async Task<(Guid CustomerId, Guid OrderId, string AccessToken)> CreateOrderAsync(string phone, string deviceId)
    {
        var session = await Authenticate(phone, deviceId);
        var addressResponse = await client.PostAsJsonAsync("/api/v1/addresses", AddressRequest());
        var address = await addressResponse.Content.ReadFromJsonAsync<IdResponse>(JsonOptions);
        await factory.Services.SeedDevelopmentCatalogAsync();
        var products = await client.GetFromJsonAsync<PagedProducts>("/api/v1/products?page=1&pageSize=1", JsonOptions);
        var cart = await client.PostAsJsonAsync("/api/v1/cart/items", new { productId = products!.Items[0].Id, quantity = 1 });
        Assert.Equal(HttpStatusCode.OK, cart.StatusCode);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/orders") { Content = JsonContent.Create(new { addressId = address!.Id }) };
        request.Headers.Add("Idempotency-Key", $"{deviceId}-order");
        using var created = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return (session.User.Id, (await created.Content.ReadFromJsonAsync<IdResponse>(JsonOptions))!.Id, session.AccessToken);
    }

    private async Task<SessionResponse> Authenticate(string phone, string deviceId)
    {
        var request = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = phone, deviceId });
        var challenge = await request.Content.ReadFromJsonAsync<OtpResponse>(JsonOptions);
        Assert.True(factory.TryGetOtp(phone, out var otp));
        var verify = await client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { challengeId = challenge!.ChallengeId, phoneNumber = phone, otp, deviceId });
        var session = await verify.Content.ReadFromJsonAsync<SessionResponse>(JsonOptions);
        Authorize(session!.AccessToken);
        return session;
    }

    private static object AddressRequest() => new { label = "Home", contactName = "Ravi Sharma", contactPhone = "+919876543210", addressLine1 = "Flat 101", addressLine2 = (string?)null, city = "Thane", state = "Maharashtra", postalCode = "400601", country = "IN", latitude = 19.2183m, longitude = 72.9781m, isDefault = true };
    private sealed record OtpResponse(Guid ChallengeId);
    private sealed record CustomerResponse(Guid Id);
    private sealed record SessionResponse(CustomerResponse User, string AccessToken);
    private sealed record IdResponse(Guid Id);
    private sealed record ProductResponse(Guid Id);
    private sealed record PagedProducts(IReadOnlyList<ProductResponse> Items);
}
