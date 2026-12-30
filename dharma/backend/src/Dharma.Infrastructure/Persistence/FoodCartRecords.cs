using Dharma.Restaurant.Domain;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

// The food cart of doc 32. It shares nothing with the tables `carts` and `cart_items` of Pooja Samagri.

/// <summary>One per customer. The row stays when the cart is emptied, so that its version never goes back.</summary>
internal sealed class FoodCartRecord
{
    public Guid Id { get; set; }
    public Guid CustomerId { get; set; }
    /// <summary>Null while the cart is empty.</summary>
    public Guid? OutletId { get; set; }
    public long Version { get; set; }
    /// <summary>The last change by the customer. The cart expires 30 minutes later.</summary>
    public DateTimeOffset LastActivityAtUtc { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

internal sealed class FoodCartItemRecord
{
    public Guid Id { get; set; }
    public Guid CartId { get; set; }
    public Guid ItemId { get; set; }
    /// <summary>The size, or the single price of the dish.</summary>
    public Guid VariantId { get; set; }
    /// <summary>Made of the variant and the add-ons, so that the same choice cannot be in a cart twice.</summary>
    public string ChoiceKey { get; set; } = string.Empty;
    public int Quantity { get; set; }
    /// <summary>Paise with add-ons, from the menu at the moment when the line was added. Only to tell that a price has changed; nothing is charged by it.</summary>
    public long AddedUnitPriceMinor { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

internal sealed class FoodCartItemAddOnRecord
{
    public Guid CartItemId { get; set; }
    public Guid AddOnId { get; set; }
}

internal static class FoodCartModel
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<FoodCartRecord>(entity =>
        {
            entity.ToTable("food_carts", table => table.HasCheckConstraint("CK_food_carts_version", "`Version` >= 1"));
            entity.HasKey(cart => cart.Id);
            entity.Property(cart => cart.Version).HasDefaultValue(1L).IsConcurrencyToken();
            entity.HasIndex(cart => cart.CustomerId).IsUnique();
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(cart => cart.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<FoodOutletRecord>().WithMany().HasForeignKey(cart => cart.OutletId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FoodCartItemRecord>(entity =>
        {
            entity.ToTable("food_cart_items", table =>
            {
                table.HasCheckConstraint("CK_food_cart_items_quantity", $"`Quantity` BETWEEN 1 AND {FoodCartLimits.QuantityPerLine}");
                table.HasCheckConstraint("CK_food_cart_items_price", "`AddedUnitPriceMinor` >= 1");
            });
            entity.HasKey(line => line.Id);
            entity.Property(line => line.ChoiceKey).HasColumnType("char(64)").IsRequired();
            entity.HasIndex(line => new { line.CartId, line.ChoiceKey }).IsUnique();
            entity.HasOne<FoodCartRecord>().WithMany().HasForeignKey(line => line.CartId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<FoodMenuItemRecord>().WithMany().HasForeignKey(line => line.ItemId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<FoodItemVariantRecord>().WithMany().HasForeignKey(line => line.VariantId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FoodCartItemAddOnRecord>(entity =>
        {
            entity.ToTable("food_cart_item_addons");
            entity.HasKey(choice => new { choice.CartItemId, choice.AddOnId });
            entity.HasOne<FoodCartItemRecord>().WithMany().HasForeignKey(choice => choice.CartItemId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<FoodAddOnRecord>().WithMany().HasForeignKey(choice => choice.AddOnId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
