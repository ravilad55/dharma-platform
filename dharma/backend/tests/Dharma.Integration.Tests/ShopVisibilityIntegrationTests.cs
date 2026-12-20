using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dharma.Identity.Domain;
using Dharma.Infrastructure.Persistence;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Dharma.Integration.Tests;

/// <summary>
/// Phase 1.5 Step 6: what customers see when an administrator suspends, reactivates or transfers a
/// shop. The customer API runs against its own database on the isolated MySQL server; the shop
/// commands run through <see cref="IShopAdministrationService"/> on the same database, exactly the
/// code the admin API calls. Product images of an inactive shop are covered with a stored image by
/// <see cref="CustomerProductImageTests"/>. The cart tests cover R1: the cart marks an item as
/// available only while add, update and checkout would accept its product.
/// </summary>
public sealed class ShopVisibilityIntegrationTests(RedisMySqlWebApplicationFactory factory, ITestOutputHelper output) : IClassFixture<RedisMySqlWebApplicationFactory>
{
    private const string Device = "step6-visibility";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly string[] OnlyTheShopAndItsAudit = ["admin_audit_events", "pooja_shops"];
    // Static: xUnit creates a new instance for every test, while the database is shared by the class.
    private static int sequence;
    private readonly HttpClient anonymous = factory.CreateClient();
    private readonly AuditActor admin = new(Guid.NewGuid(), Guid.NewGuid(), $"step6-{Guid.NewGuid():N}");

    [Theory]
    [InlineData(ShopOperatedByCodes.Partner)]
    [InlineData(ShopOperatedByCodes.Dharma)]
    public async Task DeactivatingAShop_HidesItsProducts_BlocksCartChangesAndCheckout_KeepsTheCart_AndReactivationRestoresAll(string operatedBy)
    {
        var tag = Guid.NewGuid().ToString("N")[..10];
        var category = await SeedCategoryAsync(tag);
        var shop = await CreateLiveShopAsync(operatedBy, $"Visibility {tag}");
        var productA = await SeedProductAsync(shop.Id, category, $"Diya {tag} A");
        var productB = await SeedProductAsync(shop.Id, category, $"Diya {tag} B");
        var otherShop = await CreateLiveShopAsync(ShopOperatedByCodes.Dharma, $"Unaffected {tag}");
        var control = await SeedProductAsync(otherShop.Id, category, $"Diya {tag} control");

        var customer = await SignInAsync();
        var addressId = await CreateAddressAsync(customer.Client);
        var added = await SendAsync(customer.Client, HttpMethod.Post, "/api/v1/cart/items", new { productId = productA, quantity = 2 });
        Assert.Equal(HttpStatusCode.OK, added.Status);
        var itemId = added.Body.GetProperty("items")[0].GetProperty("id").GetGuid();
        Assert.Equal(Sorted(productA, productB, control), await CatalogAsync(tag));

        // Suspended: its products disappear from the catalog, the other shop's product stays.
        var suspended = await ShopCommandAsync(shops => shops.DeactivateAsync(admin, shop.Id, new ShopDeactivationInput("temporarily_closed"), Quote(shop.Version)));
        Assert.False(suspended.IsActive);
        var cartWhileClosed = await CartStateAsync(customer.Id);
        Assert.Equal(Sorted(control), await CatalogAsync(tag));
        foreach (var product in new[] { productA, productB })
            Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(anonymous, HttpMethod.Get, $"/api/v1/products/{product}")).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(anonymous, HttpMethod.Get, $"/api/v1/products/{control}")).Status);

        // Nothing from it can be added, changed or ordered; the cart is kept as it was and no order exists.
        AssertProblem(await SendAsync(customer.Client, HttpMethod.Post, "/api/v1/cart/items", new { productId = productB, quantity = 1 }), 422, "product_unavailable");
        AssertProblem(await SendAsync(customer.Client, HttpMethod.Put, $"/api/v1/cart/items/{itemId}", new { quantity = 3 }), 422, "product_unavailable");
        AssertProblem(await CheckoutAsync(customer.Client, addressId, $"s6-{tag}-closed"), 409, "product_unavailable");
        Assert.Equal(0, await QueryAsync(db => db.Orders.CountAsync(order => order.CustomerId == customer.Id)));
        Assert.Equal(cartWhileClosed, await CartStateAsync(customer.Id));
        var shownCart = await SendAsync(customer.Client, HttpMethod.Get, "/api/v1/cart");
        Assert.Equal(HttpStatusCode.OK, shownCart.Status);
        var shownItem = Assert.Single(shownCart.Body.GetProperty("items").EnumerateArray());
        Assert.Equal((itemId, 2, false), (shownItem.GetProperty("id").GetGuid(), shownItem.GetProperty("quantity").GetInt32(), shownItem.GetProperty("available").GetBoolean()));

        // Reactivated: visible again, and the same cart can be changed and checked out.
        var reopened = await ShopCommandAsync(shops => shops.ActivateAsync(admin, shop.Id, Quote(suspended.Version)));
        Assert.True(reopened.IsActive);
        Assert.Equal(Sorted(productA, productB, control), await CatalogAsync(tag));
        foreach (var product in new[] { productA, productB })
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(anonymous, HttpMethod.Get, $"/api/v1/products/{product}")).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(customer.Client, HttpMethod.Put, $"/api/v1/cart/items/{itemId}", new { quantity = 3 })).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(customer.Client, HttpMethod.Post, "/api/v1/cart/items", new { productId = productB, quantity = 1 })).Status);
        var placed = await CheckoutAsync(customer.Client, addressId, $"s6-{tag}-open");
        Assert.True(placed.Status == HttpStatusCode.Created, $"checkout after reactivation: {(int)placed.Status} {placed.Body}");
        var order = await QueryAsync(db => db.Orders.AsNoTracking().SingleAsync(row => row.CustomerId == customer.Id));
        Assert.Equal(shop.Id, order.ShopId);
        Assert.Equal(2, await QueryAsync(db => db.OrderItems.CountAsync(item => item.OrderId == order.Id)));
    }

    [Fact]
    public async Task TransfersAndConversions_KeepProductsCartsAndOrdersOnTheSameShop_KeepTheStorefrontOpen_AndChangeNoOtherRow()
    {
        var tag = Guid.NewGuid().ToString("N")[..10];
        var (firstOwner, secondOwner) = (await SeedOwnerAsync(), await SeedOwnerAsync());
        var category = await SeedCategoryAsync(tag);
        var shop = await CreateLiveShopAsync(ShopOperatedByCodes.Partner, $"Transfer {tag}", firstOwner);
        var product = await SeedProductAsync(shop.Id, category, $"Lamp {tag}");

        // One customer has the product in the cart; another has already ordered it.
        var shopper = await SignInAsync();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(shopper.Client, HttpMethod.Post, "/api/v1/cart/items", new { productId = product, quantity = 1 })).Status);
        var buyer = await SignInAsync();
        var buyerAddress = await CreateAddressAsync(buyer.Client);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(buyer.Client, HttpMethod.Post, "/api/v1/cart/items", new { productId = product, quantity = 2 })).Status);
        var placed = await CheckoutAsync(buyer.Client, buyerAddress, $"s6-{tag}-before");
        Assert.Equal(HttpStatusCode.Created, placed.Status);
        var historicalOrder = placed.Body.GetProperty("id").GetGuid();

        var before = await TableChecksumsAsync();
        output.WriteLine($"Fingerprinted {before.Count} tables: {string.Join(", ", before.Keys)}");
        var paymentTables = before.Keys.Where(table => table.Contains("payment", StringComparison.OrdinalIgnoreCase)).ToList();
        output.WriteLine(paymentTables.Count == 0
            ? "No payment tables exist in this schema (the Payment module is not implemented)."
            : $"Payment tables (fingerprinted with the rest): {string.Join(", ", paymentTables)}");

        var version = shop.Version;
        foreach (var (operatedBy, owner, change) in new (string OperatedBy, Guid? Owner, string Change)[]
        {
            (ShopOperatedByCodes.Partner, secondOwner, "partner_transfer"),
            (ShopOperatedByCodes.Dharma, null, "partner_to_dharma"),
            (ShopOperatedByCodes.Partner, firstOwner, "dharma_to_partner")
        })
        {
            var changed = await ShopCommandAsync(shops => shops.ChangeOwnershipAsync(admin, shop.Id, new ShopOwnershipInput(operatedBy, owner), Quote(version)));
            version = changed.Version;
            Assert.Equal((shop.Id, shop.Name, shop.CreatedAtUtc, operatedBy, owner, true),
                (changed.Id, changed.Name, changed.CreatedAtUtc, changed.OperatedBy, changed.OwnerUserId, changed.IsActive));

            // Only the shop row and its audit trail changed: every product, cart, order (and any payment)
            // row is exactly as before, and customers keep seeing and buying from the shop.
            var after = await TableChecksumsAsync();
            Assert.Equal(before, after);
            Assert.Equal(Sorted(product), await CatalogAsync(tag));
            output.WriteLine($"{change}: {after.Count} other tables unchanged; product still listed");
        }

        Assert.Equal(shop.Id, await QueryAsync(db => db.Products.Where(row => row.Id == product).Select(row => row.PoojaShopId).SingleAsync()));
        Assert.Equal(shop.Id, await QueryAsync(db => db.Carts.Where(row => row.CustomerId == shopper.Id).Select(row => row.ShopId).SingleAsync()));
        Assert.Equal(shop.Id, await QueryAsync(db => db.Orders.Where(row => row.Id == historicalOrder).Select(row => row.ShopId).SingleAsync()));
        var trail = await QueryAsync(db => db.AdminAuditEvents.AsNoTracking()
            .Where(e => e.TargetId == shop.Id.ToString() && e.Action == ShopAdministrationService.OwnershipAction).OrderBy(e => e.OccurredAtUtc).ToListAsync());
        Assert.Equal(3, trail.Count);
        Assert.All(trail, record => Assert.Equal(AdminAuditOutcome.Succeeded, record.Outcome));

        // The cart filled before the transfers checks out into an order of the very same shop.
        var shopperAddress = await CreateAddressAsync(shopper.Client);
        var later = await CheckoutAsync(shopper.Client, shopperAddress, $"s6-{tag}-after");
        Assert.True(later.Status == HttpStatusCode.Created, $"checkout after the transfers: {(int)later.Status} {later.Body}");
        Assert.Equal(shop.Id, await QueryAsync(db => db.Orders.Where(row => row.CustomerId == shopper.Id).Select(row => row.ShopId).SingleAsync()));
    }

    // ---- cart availability (R1) ----

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public async Task CartItem_IsAvailable_OnlyWhenBothTheProductAndItsShopAreActive(bool productActive, bool shopActive, bool expected)
    {
        var (customer, shop, product, _) = await CustomerWithCartItemAsync();

        if (!productActive) await UpdateProductAsync(product, row => row.IsActive = false);
        if (!shopActive) await DeactivateAsync(shop);

        Assert.Equal(new Dictionary<Guid, bool> { [product] = expected }, await CartAvailabilityAsync(customer.Client));
        await AssertCartAgreesWithCheckoutAsync(customer, expected);
    }

    [Theory]
    [InlineData("unavailable")]
    [InlineData("pending_review")]
    [InlineData("rejected")]
    [InlineData("inactive_category")]
    public async Task CartItem_IsUnavailable_ForEveryOtherReasonCheckoutRefusesTheProduct(string reason)
    {
        var (customer, _, product, category) = await CustomerWithCartItemAsync();
        Assert.True((await CartAvailabilityAsync(customer.Client))[product]);

        if (reason == "inactive_category")
            await ExecuteAsync(async db =>
            {
                (await db.ProductCategories.SingleAsync(row => row.Id == category)).IsActive = false;
                await db.SaveChangesAsync();
            });
        else
            await UpdateProductAsync(product, row =>
            {
                if (reason == "unavailable") row.IsAvailable = false;
                else row.ApprovalStatus = reason == "rejected" ? ProductApprovalStatus.Rejected : ProductApprovalStatus.PendingReview;
            });

        Assert.False((await CartAvailabilityAsync(customer.Client))[product]);
        await AssertCartAgreesWithCheckoutAsync(customer, expected: false);
    }

    [Fact]
    public async Task ReactivatingAShop_RestoresOnlyItsActiveProducts_AndTheCartIsKeptThroughout()
    {
        var (customer, shop, kept, category) = await CustomerWithCartItemAsync();
        var withdrawn = await SeedProductAsync(shop.Id, category, $"Withdrawn {Guid.NewGuid():N}");
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(customer.Client, HttpMethod.Post, "/api/v1/cart/items", new { productId = withdrawn, quantity = 3 })).Status);
        var addressId = await CreateAddressAsync(customer.Client);
        var stored = await CartStateAsync(customer.Id);
        var shownOpen = await SendAsync(customer.Client, HttpMethod.Get, "/api/v1/cart");

        var suspended = await DeactivateAsync(shop);
        var shownClosed = await SendAsync(customer.Client, HttpMethod.Get, "/api/v1/cart");
        Assert.Equal(HttpStatusCode.OK, shownClosed.Status);
        Assert.Equal(new Dictionary<Guid, bool> { [kept] = false, [withdrawn] = false }, Availability(shownClosed));
        // "available" is the only thing that changes in the response: same items, prices and totals.
        Assert.Equal(shownOpen.Body.GetRawText().Replace("\"available\":true", "\"available\":false", StringComparison.Ordinal), shownClosed.Body.GetRawText());

        var refused = await CheckoutAsync(customer.Client, addressId, $"r1-{shop.Id:N}-closed");
        AssertProblem(refused, 409, "product_unavailable");
        Assert.Equal(0, await QueryAsync(db => db.Orders.CountAsync(order => order.CustomerId == customer.Id)));
        Assert.Equal(stored, await CartStateAsync(customer.Id));

        // One product is withdrawn while the shop is closed; reopening the shop must not bring it back.
        await UpdateProductAsync(withdrawn, row => row.IsActive = false);
        await ShopCommandAsync(shops => shops.ActivateAsync(admin, shop.Id, Quote(suspended.Version)));
        Assert.Equal(new Dictionary<Guid, bool> { [kept] = true, [withdrawn] = false }, await CartAvailabilityAsync(customer.Client));
        AssertProblem(await CheckoutAsync(customer.Client, addressId, $"r1-{shop.Id:N}-withdrawn"), 409, "product_unavailable");
        Assert.Equal(0, await QueryAsync(db => db.Orders.CountAsync(order => order.CustomerId == customer.Id)));
        Assert.Equal(stored, await CartStateAsync(customer.Id));

        // The customer removes it, and the rest can be ordered.
        var withdrawnItem = shownClosed.Body.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("productId").GetGuid() == withdrawn).GetProperty("id").GetGuid();
        var afterRemoval = await SendAsync(customer.Client, HttpMethod.Delete, $"/api/v1/cart/items/{withdrawnItem}");
        Assert.Equal(new Dictionary<Guid, bool> { [kept] = true }, Availability(afterRemoval));
        Assert.Equal(HttpStatusCode.Created, (await CheckoutAsync(customer.Client, addressId, $"r1-{shop.Id:N}-open")).Status);
    }

    [Fact]
    public async Task ItemsOfDifferentShops_AreJudgedByTheirOwnShop()
    {
        var (customer, firstShop, first, category) = await CustomerWithCartItemAsync();
        var secondShop = await CreateLiveShopAsync(ShopOperatedByCodes.Dharma, $"Second {Guid.NewGuid():N}");
        var second = await SeedProductAsync(secondShop.Id, category, $"Second {Guid.NewGuid():N}");

        // The API keeps a cart to one shop, so the second shop's item is written to the database directly.
        AssertProblem(await SendAsync(customer.Client, HttpMethod.Post, "/api/v1/cart/items", new { productId = second, quantity = 1 }), 409, "cart_shop_conflict");
        await AddCartItemRowsAsync(customer.Id, second);
        Assert.Equal(new Dictionary<Guid, bool> { [first] = true, [second] = true }, await CartAvailabilityAsync(customer.Client));

        var firstClosed = await DeactivateAsync(firstShop);
        Assert.Equal(new Dictionary<Guid, bool> { [first] = false, [second] = true }, await CartAvailabilityAsync(customer.Client));

        await DeactivateAsync(secondShop);
        Assert.Equal(new Dictionary<Guid, bool> { [first] = false, [second] = false }, await CartAvailabilityAsync(customer.Client));

        await ShopCommandAsync(shops => shops.ActivateAsync(admin, firstShop.Id, Quote(firstClosed.Version)));
        Assert.Equal(new Dictionary<Guid, bool> { [first] = true, [second] = false }, await CartAvailabilityAsync(customer.Client));
    }

    [Fact]
    public async Task ACartWithUnavailableItems_IsStillOnlyItsOwnersCart()
    {
        var (owner, shop, product, _) = await CustomerWithCartItemAsync();
        var (other, _, otherProduct, _) = await CustomerWithCartItemAsync();
        await DeactivateAsync(shop);
        var stored = await CartStateAsync(owner.Id);
        var itemId = await QueryAsync(db => db.CartItems.Where(row => row.ProductId == product).Select(row => row.Id).SingleAsync());

        Assert.Equal(new Dictionary<Guid, bool> { [product] = false }, await CartAvailabilityAsync(owner.Client));
        Assert.Equal(new Dictionary<Guid, bool> { [otherProduct] = true }, await CartAvailabilityAsync(other.Client));
        AssertProblem(await SendAsync(other.Client, HttpMethod.Put, $"/api/v1/cart/items/{itemId}", new { quantity = 9 }), 404, "cart_item_not_found");
        AssertProblem(await SendAsync(other.Client, HttpMethod.Delete, $"/api/v1/cart/items/{itemId}"), 404, "cart_item_not_found");
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(anonymous, HttpMethod.Get, "/api/v1/cart")).Status);
        Assert.Equal(stored, await CartStateAsync(owner.Id));
    }

    [Fact]
    public async Task ReadingACart_TakesTwoStatements_HoweverManyItemsItHas()
    {
        var (customer, shop, _, category) = await CustomerWithCartItemAsync();
        var small = await CaptureCartReadAsync(customer.Id);

        var more = new List<Guid>();
        for (var i = 0; i < 24; i++) more.Add(await SeedProductAsync(shop.Id, category, $"Bulk {i} {Guid.NewGuid():N}"));
        await AddCartItemRowsAsync(customer.Id, [.. more]);
        var large = await CaptureCartReadAsync(customer.Id);

        Assert.Equal((1, 25), (small.Items, large.Items));
        Assert.Equal(2, small.Statements.Count);
        Assert.Equal(small.Statements, large.Statements);
        output.WriteLine(large.Statements[1]);
        output.WriteLine(large.Plan);
    }

    /// <summary>A signed-in customer with one product of a new, live shop in the cart.</summary>
    private async Task<(Customer Customer, AdminShopDetailDto Shop, Guid Product, Guid Category)> CustomerWithCartItemAsync()
    {
        var tag = Guid.NewGuid().ToString("N")[..10];
        var category = await SeedCategoryAsync(tag);
        var shop = await CreateLiveShopAsync(ShopOperatedByCodes.Dharma, $"Cart {tag}");
        var product = await SeedProductAsync(shop.Id, category, $"Cart item {tag}");
        var customer = await SignInAsync();
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(customer.Client, HttpMethod.Post, "/api/v1/cart/items", new { productId = product, quantity = 2 })).Status);
        return (customer, shop, product, category);
    }

    private Task<AdminShopDetailDto> DeactivateAsync(AdminShopDetailDto shop) =>
        ShopCommandAsync(shops => shops.DeactivateAsync(admin, shop.Id, new ShopDeactivationInput("temporarily_closed"), Quote(shop.Version)));

    private Task UpdateProductAsync(Guid productId, Action<ProductRecord> change) => ExecuteAsync(async db =>
    {
        change(await db.Products.SingleAsync(row => row.Id == productId));
        await db.SaveChangesAsync();
    });

    private Task AddCartItemRowsAsync(Guid customerId, params Guid[] products) => ExecuteAsync(async db =>
    {
        var cartId = await db.Carts.Where(row => row.CustomerId == customerId).Select(row => row.Id).SingleAsync();
        var now = DateTimeOffset.UtcNow;
        db.CartItems.AddRange(products.Select(product => new CartItemRecord
        {
            Id = Guid.NewGuid(), CartId = cartId, ProductId = product, Quantity = 1, UnitPrice = 99.00m, Currency = "INR", CreatedAtUtc = now, UpdatedAtUtc = now
        }));
        await db.SaveChangesAsync();
    });

    private static async Task<Dictionary<Guid, bool>> CartAvailabilityAsync(HttpClient client) =>
        Availability(await SendAsync(client, HttpMethod.Get, "/api/v1/cart"));

    private static Dictionary<Guid, bool> Availability(Reply cart)
    {
        Assert.Equal(HttpStatusCode.OK, cart.Status);
        return cart.Body.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("productId").GetGuid(), item => item.GetProperty("available").GetBoolean());
    }

    /// <summary>An available cart can be ordered; any other is refused, kept as it was, and creates no order.</summary>
    private async Task AssertCartAgreesWithCheckoutAsync(Customer customer, bool expected)
    {
        var addressId = await CreateAddressAsync(customer.Client);
        var stored = await CartStateAsync(customer.Id);
        var reply = await CheckoutAsync(customer.Client, addressId, $"r1-{Guid.NewGuid():N}");
        if (expected) Assert.Equal(HttpStatusCode.Created, reply.Status);
        else
        {
            AssertProblem(reply, 409, "product_unavailable");
            Assert.Equal(stored, await CartStateAsync(customer.Id));
        }
        Assert.Equal(expected ? 1 : 0, await QueryAsync(db => db.Orders.CountAsync(order => order.CustomerId == customer.Id)));
    }

    /// <summary>Reads the cart through the real store and returns the SQL it sent, with the plan of the item query.</summary>
    private async Task<(int Items, List<string> Statements, string Plan)> CaptureCartReadAsync(Guid customerId)
    {
        var capture = new CommandCapture();
        var connectionString = await QueryAsync(db => Task.FromResult(db.Database.GetConnectionString()!));
        await using var db = new DharmaDbContext(new DbContextOptionsBuilder<DharmaDbContext>()
            .UseMySql(connectionString, ServerVersion.AutoDetect(connectionString)).AddInterceptors(capture).Options);
        var cart = await new EfCartStore(db).ReadAsync(customerId, CancellationToken.None);
        var statements = capture.Statements.ToList();

        await db.Database.OpenConnectionAsync();
        await using var explain = db.Database.GetDbConnection().CreateCommand();
        explain.CommandText = "EXPLAIN FORMAT=TREE " + statements[^1];
        foreach (var (name, value) in capture.LastParameters)
        {
            var parameter = explain.CreateParameter();
            (parameter.ParameterName, parameter.Value) = (name, value);
            explain.Parameters.Add(parameter);
        }
        return (cart.Items.Count, statements, (string)(await explain.ExecuteScalarAsync())!);
    }

    private sealed class CommandCapture : DbCommandInterceptor
    {
        public List<string> Statements { get; } = [];
        public List<(string Name, object? Value)> LastParameters { get; private set; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Statements.Add(command.CommandText);
            LastParameters = command.Parameters.Cast<DbParameter>().Select(parameter => (parameter.ParameterName, parameter.Value)).ToList();
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    // ---- shops and catalog ----

    private async Task<AdminShopDetailDto> CreateLiveShopAsync(string operatedBy, string name, Guid? owner = null)
    {
        if (operatedBy == ShopOperatedByCodes.Partner) owner ??= await SeedOwnerAsync();
        var created = await ShopCommandAsync(shops => shops.CreateAsync(admin, new CreateShopInput(name, operatedBy, owner)));
        return await ShopCommandAsync(shops => shops.ActivateAsync(admin, created.Id, Quote(created.Version)));
    }

    private async Task<AdminShopDetailDto> ShopCommandAsync(Func<IShopAdministrationService, Task<AdminShopDetailDto>> command)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await command(scope.ServiceProvider.GetRequiredService<IShopAdministrationService>());
    }

    private async Task<Guid> SeedOwnerAsync()
    {
        var id = Guid.NewGuid();
        var phone = NextPhone();
        await ExecuteAsync(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var role in new[] { Role.Admin, Role.PoojaShop, Role.Customer })
            {
                if (!await db.IdentityRoles.AnyAsync(r => r.Code == role.Code))
                    db.IdentityRoles.Add(new IdentityRoleRecord { Id = role.Id, Code = role.Code, Description = role.Description });
            }
            db.IdentityUsers.Add(new IdentityUserRecord { Id = id, PhoneNormalized = phone, PhoneLookupHash = phone, DisplayName = "Step 6 owner", IsActive = true, CreatedAt = now, UpdatedAt = now });
            await db.SaveChangesAsync();
            var roleId = (await db.IdentityRoles.SingleAsync(r => r.Code == RoleCodes.PoojaShop)).Id;
            db.IdentityUserRoles.Add(new IdentityUserRoleRecord { UserId = id, RoleId = roleId, AssignedAt = now });
            await db.SaveChangesAsync();
        });
        return id;
    }

    private async Task<Guid> SeedCategoryAsync(string tag)
    {
        var id = Guid.NewGuid();
        await ExecuteAsync(db =>
        {
            var now = EntityVersion.Truncate(DateTimeOffset.UtcNow);
            db.ProductCategories.Add(new ProductCategoryRecord { Id = id, Name = $"Lamps {tag}", SortOrder = 1, IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now });
            return db.SaveChangesAsync();
        });
        return id;
    }

    private async Task<Guid> SeedProductAsync(Guid shopId, Guid categoryId, string name)
    {
        var id = Guid.NewGuid();
        await ExecuteAsync(db =>
        {
            var now = EntityVersion.Truncate(DateTimeOffset.UtcNow);
            db.Products.Add(new ProductRecord
            {
                Id = id, PoojaShopId = shopId, CategoryId = categoryId, Name = name, Sku = $"S6-{id:N}"[..20], Price = 99.00m, Currency = "INR",
                IsActive = true, IsAvailable = true, ApprovalStatus = ProductApprovalStatus.Approved, CreatedAtUtc = now, UpdatedAtUtc = now
            });
            return db.SaveChangesAsync();
        });
        await OpeningStock.EnterAsync(factory.Services, id);
        return id;
    }

    /// <summary>The ids of the catalog products whose name contains <paramref name="tag"/>, as an anonymous visitor sees them.</summary>
    private async Task<List<Guid>> CatalogAsync(string tag)
    {
        var reply = await SendAsync(anonymous, HttpMethod.Get, $"/api/v1/products?search={tag}&pageSize=100");
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        return reply.Body.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).Order().ToList();
    }

    // ---- customers ----

    private sealed record Customer(Guid Id, HttpClient Client);

    private async Task<Customer> SignInAsync()
    {
        var phone = NextPhone();
        var client = factory.CreateClient();
        using var request = await client.PostAsJsonAsync("/api/v1/auth/request-otp", new { phoneNumber = phone, deviceId = Device });
        var challenge = await request.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        Assert.True(factory.TryGetOtp(phone, out var otp));
        using var verify = await client.PostAsJsonAsync("/api/v1/auth/verify-otp", new { challengeId = challenge.GetProperty("challengeId").GetGuid(), phoneNumber = phone, otp, deviceId = Device });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        var session = await verify.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", session.GetProperty("accessToken").GetString());
        return new Customer(session.GetProperty("user").GetProperty("id").GetGuid(), client);
    }

    private static async Task<Guid> CreateAddressAsync(HttpClient client)
    {
        var reply = await SendAsync(client, HttpMethod.Post, "/api/v1/addresses", new
        {
            label = "Home", contactName = "Step Six", contactPhone = "+919876543210", addressLine1 = "Flat 101", addressLine2 = (string?)null,
            city = "Thane", state = "Maharashtra", postalCode = "400601", country = "IN", latitude = 19.2183m, longitude = 72.9781m, isDefault = true
        });
        Assert.True(reply.Status is HttpStatusCode.OK or HttpStatusCode.Created, $"address: {(int)reply.Status} {reply.Body}");
        return reply.Body.GetProperty("id").GetGuid();
    }

    private static Task<Reply> CheckoutAsync(HttpClient client, Guid addressId, string idempotencyKey) =>
        SendAsync(client, HttpMethod.Post, "/api/v1/orders", new { addressId }, idempotencyKey);

    /// <summary>The customer's cart and its items, every column that a cart change would touch.</summary>
    private Task<string> CartStateAsync(Guid customerId) => QueryAsync(async db =>
    {
        var cart = await db.Carts.AsNoTracking().SingleAsync(row => row.CustomerId == customerId);
        var items = await db.CartItems.AsNoTracking().Where(row => row.CartId == cart.Id).OrderBy(row => row.Id).ToListAsync();
        return string.Join(" | ", items.Select(item => $"{item.Id} {item.ProductId} x{item.Quantity} @{item.UnitPrice} {item.UpdatedAtUtc:O}")
            .Prepend($"{cart.Id} shop {cart.ShopId} status {cart.Status} {cart.UpdatedAtUtc:O}"));
    });

    private static string NextPhone() => $"+91978{Interlocked.Increment(ref sequence):D7}";

    // ---- HTTP ----

    private sealed record Reply(HttpStatusCode Status, JsonElement Body)
    {
        public string? Code => Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private static async Task<Reply> SendAsync(HttpClient client, HttpMethod method, string url, object? body = null, string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null) request.Content = JsonContent.Create(body, options: JsonOptions);
        if (idempotencyKey is not null) request.Headers.Add("Idempotency-Key", idempotencyKey);
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        var parsed = default(JsonElement);
        if (text.Length > 0 && response.Content.Headers.ContentType?.MediaType?.EndsWith("json", StringComparison.Ordinal) == true)
        {
            using var document = JsonDocument.Parse(text);
            parsed = document.RootElement.Clone();
        }
        return new Reply(response.StatusCode, parsed);
    }

    private static void AssertProblem(Reply reply, int status, string code) =>
        Assert.True((int)reply.Status == status && reply.Code == code, $"expected {status} {code}, got {(int)reply.Status} {reply.Body}");

    private static string Quote(string version) => $"\"{version}\"";

    private static List<Guid> Sorted(params Guid[] ids) => ids.Order().ToList();

    // ---- database ----

    /// <summary>
    /// Row count and <c>CHECKSUM TABLE … EXTENDED</c> of every table of this test database except the
    /// shop table and the audit trail, which shop commands are expected to change.
    /// </summary>
    private async Task<SortedDictionary<string, string>> TableChecksumsAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var connection = scope.ServiceProvider.GetRequiredService<DharmaDbContext>().Database.GetDbConnection();
        await connection.OpenAsync();
        var tables = new List<string>();
        await using (var list = connection.CreateCommand())
        {
            list.CommandText = "SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() AND TABLE_TYPE = 'BASE TABLE'";
            await using var reader = await list.ExecuteReaderAsync();
            while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
        }
        var checksums = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var table in tables.Where(table => !OnlyTheShopAndItsAudit.Contains(table, StringComparer.Ordinal)))
        {
            await using var count = connection.CreateCommand();
            count.CommandText = $"SELECT COUNT(*) FROM `{table}`";
            var rows = Convert.ToInt64(await count.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
            await using var checksum = connection.CreateCommand();
            checksum.CommandText = $"CHECKSUM TABLE `{table}` EXTENDED";
            await using var reader = await checksum.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            checksums[table] = $"{rows} rows, checksum {reader.GetValue(1)}";
        }
        return checksums;
    }

    private async Task<T> QueryAsync<T>(Func<DharmaDbContext, Task<T>> query)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<DharmaDbContext>());
    }

    private async Task ExecuteAsync(Func<DharmaDbContext, Task> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<DharmaDbContext>());
    }
}
