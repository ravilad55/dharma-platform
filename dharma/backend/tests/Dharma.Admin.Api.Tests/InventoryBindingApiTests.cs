using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Dharma.Admin.Api.Controllers;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.PoojaSamagri.Application;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// How the inventory endpoints read their requests, through the real admin host: routing, authentication, policies, content negotiation,
/// <see cref="InventoryJsonInputFormatter"/>, model binding and <see cref="InventoryBindingErrorsAttribute"/>. The two inventory services
/// are replaced by stubs that record what reached them, so no database is needed; the operations themselves are tested elsewhere. Also
/// shows that another controller keeps the framework's own JSON handling.
/// </summary>
public sealed class InventoryBindingApiTests : IClassFixture<AdminApiFactory>
{
    private const string Receipts = "/api/v1/admin/inventory/0f8fad5b-d9cb-469f-a165-70867728950e/receipts";
    private const string Movements = "/api/v1/admin/inventory/0f8fad5b-d9cb-469f-a165-70867728950e/movements";
    private readonly WebApplicationFactory<Program> host;
    private readonly RecordingInventory inventory = new();

    public InventoryBindingApiTests(AdminApiFactory factory) =>
        host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IInventoryAdministrationService>(inventory);
            services.AddSingleton<IInventoryQueryService>(inventory);
        }));

    public static TheoryData<string, string, string> WrongValues => new()
    {
        // Quantities must be JSON numbers (B8), not text, booleans, objects or arrays.
        { """{ "quantity": "5" }""", "quantity", "Enter a whole number of pieces or packs." },
        { """{ "quantity": "abc" }""", "quantity", "Enter a whole number of pieces or packs." },
        { """{ "quantity": true }""", "quantity", "Enter a whole number of pieces or packs." },
        { """{ "quantity": { "value": 5 } }""", "quantity", "Enter a whole number of pieces or packs." },
        { """{ "quantity": [5] }""", "quantity", "Enter a whole number of pieces or packs." },
        // Numbers that do not fit a decimal.
        { """{ "quantity": 1e400 }""", "quantity", "Enter a whole number of pieces or packs." },
        { """{ "quantity": -1e400 }""", "quantity", "Enter a whole number of pieces or packs." },
        { """{ "quantity": 79228162514264337593543950336 }""", "quantity", "Enter a whole number of pieces or packs." },
        // Texts must be JSON strings.
        { """{ "quantity": 5, "note": 42 }""", "note", InventoryJsonInputFormatter.TextMessage },
        { """{ "quantity": 5, "referenceNumber": false }""", "referenceNumber", InventoryJsonInputFormatter.TextMessage },
        // Case of the name is ignored, as by the framework; the error has the contract's name.
        { """{ "QUANTITY": "x" }""", "quantity", "Enter a whole number of pieces or packs." }
    };

    [Theory]
    [MemberData(nameof(WrongValues))]
    public async Task AValueOfTheWrongKind_IsAnErrorOfItsField_AndNeverReachesTheOperation(string json, string field, string message)
    {
        var reply = await PostAsync(Receipts, json);

        AssertInventoryProblem(reply, "inventory_invalid");
        Assert.Equal([field], ErrorFields(reply));
        Assert.Equal(message, reply.Body.GetProperty("errors").GetProperty(field)[0].GetString());
        Assert.Empty(inventory.Receipts);
    }

    [Fact]
    public async Task EveryWrongField_IsNamed_InOneAnswer()
    {
        var reply = await PostAsync("/api/v1/admin/inventory/0f8fad5b-d9cb-469f-a165-70867728950e/write-offs",
            """{ "type": 1, "quantity": "2", "reason": [], "note": {} }""");

        AssertInventoryProblem(reply, "inventory_invalid");
        Assert.Equal(["note", "quantity", "reason", "type"], ErrorFields(reply));
    }

    [Theory]
    [InlineData("""{ "quantity": """, InventoryJsonInputFormatter.NotJsonMessage)]
    [InlineData("""{ "quantity": 5, }""", InventoryJsonInputFormatter.NotJsonMessage)]
    [InlineData("""{ quantity: 5 }""", InventoryJsonInputFormatter.NotJsonMessage)]
    [InlineData("""{ "quantity": 5 } extra""", InventoryJsonInputFormatter.NotJsonMessage)]
    [InlineData("""{ "quantity": 5 """, InventoryJsonInputFormatter.NotJsonMessage)]
    [InlineData("not json", InventoryJsonInputFormatter.NotJsonMessage)]
    [InlineData("[]", InventoryJsonInputFormatter.NotObjectMessage)]
    [InlineData("[{ \"quantity\": 5 }]", InventoryJsonInputFormatter.NotObjectMessage)]
    [InlineData("5", InventoryJsonInputFormatter.NotObjectMessage)]
    [InlineData("\"quantity\"", InventoryJsonInputFormatter.NotObjectMessage)]
    [InlineData("null", InventoryJsonInputFormatter.NotObjectMessage)]
    public async Task ABodyThatIsNotAJsonObject_IsAnErrorOfTheBody_WhereverTheReaderStopped(string json, string message)
    {
        var reply = await PostAsync(Receipts, json);

        AssertInventoryProblem(reply, "inventory_invalid");
        Assert.Equal(["body"], ErrorFields(reply));
        Assert.Equal(message, reply.Body.GetProperty("errors").GetProperty("body")[0].GetString());
        Assert.Empty(inventory.Receipts);
    }

    [Fact]
    public async Task ABodyAboveTheLimit_IsRefusedUnread()
    {
        var reply = await PostAsync(Receipts, $$"""{ "quantity": 5, "note": "{{new string('n', InventoryJsonInputFormatter.MaxBodyBytes)}}" }""");

        AssertInventoryProblem(reply, "inventory_invalid");
        Assert.Equal(InventoryJsonInputFormatter.TooLargeMessage, reply.Body.GetProperty("errors").GetProperty("body")[0].GetString());
        Assert.Empty(inventory.Receipts);
    }

    [Fact]
    public async Task MissingFieldsAndNulls_ArriveAbsent_SoThatTheOperationNamesTheRequiredOnes()
    {
        foreach (var json in new[] { "", "{}", """{ "quantity": null, "note": null }""", """{ "unknown": 1, "shopId": "0f8fad5b-d9cb-469f-a165-70867728950e" }""" })
        {
            var reply = await PostAsync(Receipts, json);
            Assert.True(reply.Status == HttpStatusCode.OK, $"{json}: {reply}");
        }
        Assert.All(inventory.Receipts, input => Assert.Equal(new StockReceiptInput(null, null, null), input));
        Assert.Equal(4, inventory.Receipts.Count);
    }

    [Fact]
    public async Task ValidValues_ArriveUnchanged_FractionsIncluded_SoThatTheOperationRefusesThemInsteadOfTheFramework()
    {
        var reply = await PostAsync(Receipts, """{ "Quantity": 1, "quantity": 2.5, "referenceNumber": " INV-1 ", "note": "Restock" }""");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        // The last occurrence of a name wins, as with the framework's reader.
        Assert.Equal(new StockReceiptInput(2.5m, " INV-1 ", "Restock"), Assert.Single(inventory.Receipts));
    }

    [Fact]
    public async Task AnotherMediaType_IsStill415_AsForEveryOtherEndpoint()
    {
        var reply = await PostAsync(Receipts, """{ "quantity": 5 }""", "text/plain");

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, reply.Status);
        Assert.Empty(inventory.Receipts);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(Receipts, """{ "quantity": 5 }""", "application/merge-patch+json")).Status);
    }

    [Theory]
    [InlineData("page=abc", "page")]
    [InlineData("pageSize=1.5", "pageSize")]
    [InlineData("includeReservations=maybe", "includeReservations")]
    public async Task AQueryValueTheFrameworkCannotConvert_Is400InventoryQueryInvalid_WithTheParameterNamed_AndNoFrameworkText(string query, string field)
    {
        var reply = await SendAsync(HttpMethod.Get, $"{Movements}?{query}", null, null);

        AssertInventoryProblem(reply, "inventory_query_invalid");
        Assert.Equal([field], ErrorFields(reply));
        Assert.Equal(InventoryBindingErrorsAttribute.WrongFormatMessage, reply.Body.GetProperty("errors").GetProperty(field)[0].GetString());
        Assert.Equal(0, inventory.MovementQueries);
    }

    [Fact]
    public async Task MovementQuery_DefaultsToFirstPageOf20_WithoutReservations()
    {
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, Movements, null, null)).Status);

        var query = Assert.Single(inventory.Queries);
        Assert.Equal((1, 20, false, 0, (DateTimeOffset?)null, (DateTimeOffset?)null), (query.Page, query.PageSize, query.IncludeReservations, query.Types.Count, query.From, query.To));
    }

    [Fact]
    public async Task OtherControllers_KeepTheFrameworksJsonHandling_AndTheCatalogTitle()
    {
        var token = await TokenAsync();
        var malformed = await SendAsync(HttpMethod.Post, "/api/v1/admin/products", "{ \"name\": ", "application/json", token);
        Assert.Equal((HttpStatusCode.BadRequest, "application/problem+json"), (malformed.Status, malformed.ContentType));
        Assert.False(malformed.Body.TryGetProperty("code", out _));
        Assert.Contains(malformed.Body.GetProperty("errors").EnumerateObject(), error => error.Name.StartsWith('$'));

        var wrongType = await SendAsync(HttpMethod.Post, "/api/v1/admin/products", """{ "name": "Lamp", "price": true }""", "application/json", token);
        Assert.Equal(HttpStatusCode.BadRequest, wrongType.Status);
        Assert.False(wrongType.Body.TryGetProperty("code", out _));
        Assert.True(wrongType.Body.GetProperty("errors").TryGetProperty("$.price", out _));
        // Where the mistake is, but not which .NET type was expected (C6).
        var noObject = await SendAsync(HttpMethod.Post, "/api/v1/admin/products", "[]", "application/json", token);
        Assert.Equal(noObject.CorrelationId, noObject.Text("traceId")); // written by the framework, with our id (stage C7)
        Assert.Equal(HttpStatusCode.BadRequest, noObject.Status);
        foreach (var body in new[] { malformed.Body.GetRawText(), wrongType.Body.GetRawText(), noObject.Body.GetRawText() })
            Assert.False(body.Contains("System.", StringComparison.Ordinal) || body.Contains("Dharma.", StringComparison.Ordinal), body);

        var missing = await SendAsync(HttpMethod.Get, $"/api/v1/admin/products/{Guid.NewGuid()}", null, null, token);
        Assert.Equal(("product_not_found", "Catalog request could not be completed"), (missing.Code, missing.Text("title")));
    }

    [Fact]
    public void TheFormatterReadsExactlyTheFiveInventoryRequests()
    {
        Assert.Equal(
            new[] { nameof(AdjustmentRequest), nameof(OpeningStockRequest), nameof(ReceiptRequest), nameof(StockCountRequest), nameof(WriteOffRequest) },
            InventoryJsonInputFormatter.RequestTypes.Select(type => type.Name).Order(StringComparer.Ordinal));
    }

    // ---- helpers ----

    private static void AssertInventoryProblem(ApiReply reply, string code)
    {
        Assert.True(reply.Status == HttpStatusCode.BadRequest && reply.Code == code, $"expected 400 {code}, got {reply}");
        Assert.Equal("application/problem+json", reply.ContentType);
        Assert.Equal(("Inventory request could not be completed", "Some fields are invalid.", 400), (reply.Text("title"), reply.Text("detail"), reply.Body.GetProperty("status").GetInt32()));
        Assert.Equal($"https://api.dharma.local/problems/{code}", reply.Text("type"));
        Assert.Equal(reply.CorrelationId, reply.Text("traceId"));
        var errors = reply.Body.GetProperty("errors").ToString();
        Assert.DoesNotContain("System.", errors, StringComparison.Ordinal);
        Assert.DoesNotContain("Path:", errors, StringComparison.Ordinal);
        Assert.DoesNotContain("$", errors, StringComparison.Ordinal);
    }

    private static string[] ErrorFields(ApiReply reply) =>
        reply.Body.GetProperty("errors").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();

    private async Task<ApiReply> PostAsync(string url, string json, string mediaType = "application/json") =>
        await SendAsync(HttpMethod.Post, url, json, mediaType);

    private async Task<ApiReply> SendAsync(HttpMethod method, string url, string? content, string? mediaType, string? token = null)
    {
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(method, url);
        if (content is not null) request.Content = new StringContent(content, Encoding.UTF8, mediaType!);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token ?? await TokenAsync());
        request.Headers.TryAddWithoutValidation("Idempotency-Key", Guid.NewGuid().ToString("N"));
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        var type = response.Content.Headers.ContentType?.MediaType;
        var body = text.Length > 0 && type?.EndsWith("json", StringComparison.Ordinal) == true ? JsonDocument.Parse(text).RootElement.Clone() : default;
        return new ApiReply(response.StatusCode, body, response.Headers.ETag?.ToString(),
            response.Headers.TryGetValues("X-Correlation-ID", out var ids) ? ids.Single() : string.Empty, type);
    }

    /// <summary>An active administrator with a live session in this host's own (in-memory) identity store.</summary>
    private async Task<string> TokenAsync()
    {
        var identity = host.Services.GetRequiredService<IIdentityStore>();
        var user = new User { Phone = new PhoneNumber($"+91945{Random.Shared.Next(0, 9_999_999):D7}"), DisplayName = "Binding" };
        await identity.SaveUserAsync(user, default);
        await identity.SaveRoleAsync(Role.Admin, default);
        await identity.SaveUserRoleAsync(new UserRole { UserId = user.Id, RoleId = Role.Admin.Id }, default);
        var session = new Session { UserId = user.Id, ExpiresAt = DateTimeOffset.UtcNow.AddDays(1) };
        await identity.SaveSessionAsync(session, default);
        return AdminApiFactory.MintAccessToken(user, session, AuthPolicyOptions.AdminAudience, RoleCodes.Admin);
    }

    /// <summary>Records what the endpoints pass on, and answers with fixed results.</summary>
    private sealed class RecordingInventory : IInventoryAdministrationService, IInventoryQueryService
    {
        private static readonly StockChangeDto Change = new(Guid.Empty, Guid.Empty, 1, 0, 1, DateTimeOffset.UnixEpoch, "v1-1", []);

        public ConcurrentQueue<StockReceiptInput> Receipts { get; } = new();
        public ConcurrentQueue<InventoryMovementQuery> Queries { get; } = new();
        public int MovementQueries => Queries.Count;

        public Task<StockChangeDto> ReceiveStockAsync(ProductAccess access, Guid productId, StockReceiptInput input, string? idempotencyKey, CancellationToken cancellationToken = default)
        {
            Receipts.Enqueue(input);
            return Task.FromResult(Change);
        }

        public Task<OpeningStockDto> OpenStockAsync(ProductAccess access, Guid productId, OpeningStockInput input, string? idempotencyKey, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<StockChangeDto> AdjustStockAsync(ProductAccess access, Guid productId, StockAdjustmentInput input, string? idempotencyKey, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<StockChangeDto> WriteOffStockAsync(ProductAccess access, Guid productId, StockWriteOffInput input, string? idempotencyKey, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<StockCountDto> CountStockAsync(ProductAccess access, Guid productId, StockCountInput input, string? ifMatch, string? idempotencyKey, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<InventoryItemDto> GetAsync(ProductAccess access, Guid productId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<PagedResult<InventoryMovementHistoryDto>> ListMovementsAsync(ProductAccess access, Guid productId, InventoryMovementQuery query, CancellationToken cancellationToken = default)
        {
            Queries.Enqueue(query);
            return Task.FromResult(new PagedResult<InventoryMovementHistoryDto>([], query.Page, query.PageSize, 0));
        }
    }
}
