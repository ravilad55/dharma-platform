using Dharma.PoojaSamagri.Application;
using Dharma.Order.Application;
using Dharma.Order.Domain;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

/// <summary>Reads carts and never changes them. Changes go through <see cref="EfCartChangeStore"/> and checkout, which lock the cart row first.</summary>
public sealed class EfCartStore(DharmaDbContext dbContext) : ICartStore, IOrderCartRevalidationStore
{
    public async Task<CartDto> ReadAsync(Guid customerId, CancellationToken cancellationToken)
    {
        var cart = await dbContext.Carts.AsNoTracking().SingleOrDefaultAsync(x => x.CustomerId == customerId, cancellationToken);
        if (cart is null) return new CartDto(Guid.Empty, null, null, "INR", [], 0m, 0m, 0m, 0m, 0, false, 0m, 0m);
        // Available means what add, update (GetProductAsync) and checkout (GetAsync) accept; keep the three rules the same.
        // The shop is read with the lines, so that a cart with lines is never shown without its shop.
        var rows = await (from item in dbContext.CartItems.AsNoTracking()
                          join owner in dbContext.Carts.AsNoTracking() on item.CartId equals owner.Id
                          join product in dbContext.Products.AsNoTracking() on item.ProductId equals product.Id
                          join category in dbContext.ProductCategories.AsNoTracking() on product.CategoryId equals category.Id
                          join shop in dbContext.PoojaShops.AsNoTracking() on product.PoojaShopId equals shop.Id
                          where item.CartId == cart.Id
                          select new
                          {
                              item.Id, item.ProductId, ProductName = product.Name, product.ImageUrl, item.Quantity, item.UnitPrice, CurrentUnitPrice = product.Price, CartShopId = owner.ShopId, ShopName = shop.Name,
                              IsAvailable = product.IsActive && product.IsAvailable && product.ApprovalStatus == ProductApprovalStatus.Approved && category.IsActive && shop.IsActive
                          })
            .ToListAsync(cancellationToken);
        var items = rows.Select(row => new CartItemDto(row.Id, row.ProductId, row.ProductName, ProductImageKeys.CustomerUrl(row.ProductId, row.ImageUrl), row.Quantity, row.UnitPrice, row.UnitPrice * row.Quantity, row.IsAvailable,
            row.CurrentUnitPrice != row.UnitPrice, row.CurrentUnitPrice, row.CurrentUnitPrice - row.UnitPrice, row.CurrentUnitPrice * row.Quantity)).ToArray();
        var (subtotal, currentSubtotal) = (items.Sum(item => item.Subtotal), items.Sum(item => item.CurrentSubtotal));
        return new CartDto(cart.Id, rows.FirstOrDefault()?.CartShopId, rows.FirstOrDefault()?.ShopName, cart.Currency, items, subtotal, 0m, 0m, subtotal, items.Sum(item => item.Quantity),
            items.Any(item => item.PriceChanged), currentSubtotal, currentSubtotal);
    }

    public Task<CartProductData?> GetProductAsync(Guid productId, CancellationToken cancellationToken) => dbContext.Products.AsNoTracking().Where(x => x.Id == productId)
        .Select(x => new CartProductData(x.Id, x.PoojaShopId, x.Shop.Name, x.Name, x.ImageUrl, x.Price, x.Currency, x.IsActive && x.IsAvailable && x.ApprovalStatus == Dharma.PoojaSamagri.Application.ProductApprovalStatus.Approved && x.Category.IsActive && x.Shop.IsActive))
        .SingleOrDefaultAsync(cancellationToken);

    public Task<bool> CartExistsAsync(Guid customerId, CancellationToken cancellationToken) => dbContext.Carts.AnyAsync(x => x.CustomerId == customerId, cancellationToken);

    public async Task<CartRevalidationData?> GetAsync(Guid customerId, CancellationToken cancellationToken = default)
    {
        var cart = await dbContext.Carts.AsNoTracking().SingleOrDefaultAsync(item => item.CustomerId == customerId, cancellationToken);
        if (cart is null) return null;
        var rows = await (from cartItem in dbContext.CartItems.AsNoTracking()
                          join product in dbContext.Products.AsNoTracking() on cartItem.ProductId equals product.Id into products
                          from product in products.DefaultIfEmpty()
                          join category in dbContext.ProductCategories.AsNoTracking() on product.CategoryId equals category.Id into categories
                          from category in categories.DefaultIfEmpty()
                          join shop in dbContext.PoojaShops.AsNoTracking() on product.PoojaShopId equals shop.Id into shops
                          from shop in shops.DefaultIfEmpty()
                          where cartItem.CartId == cart.Id
                          select new { cartItem.Id, cartItem.ProductId, cartItem.Quantity, cartItem.UnitPrice, cartItem.Currency, Product = product, Category = category, Shop = shop })
            .ToListAsync(cancellationToken);
        var items = rows.Select(row => new CartRevalidationItemData(
            row.Id,
            row.ProductId,
            row.Quantity,
            row.UnitPrice,
            row.Currency,
            row.Product is null || row.Category is null || row.Shop is null
                ? null
                : new RevalidationProductData(row.Product.PoojaShopId, new OrderProductSnapshotData(row.Product.Id, row.Product.Name, row.Product.Sku, row.Product.Price, 0m, 0m, row.Product.Currency), row.Product.IsActive && row.Product.IsAvailable && row.Product.ApprovalStatus == Dharma.PoojaSamagri.Application.ProductApprovalStatus.Approved && row.Category.IsActive && row.Shop.IsActive)))
            .ToArray();
        return new CartRevalidationData(cart.Id, cart.CustomerId, cart.ShopId ?? Guid.Empty, cart.Currency, items);
    }
}