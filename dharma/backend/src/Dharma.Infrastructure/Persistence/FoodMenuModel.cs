using Dharma.Restaurant.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dharma.Infrastructure.Persistence;

/// <summary>The mapping of the menu tables (doc 30). How many records a menu may hold is checked by the module, under the lock on the outlet.</summary>
internal static class FoodMenuModel
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<FoodMenuRecord>(entity =>
        {
            entity.ToTable("food_menus", table =>
            {
                table.HasCheckConstraint("CK_food_menus_status", "CAST(`Status` AS BINARY) IN ('Draft', 'Published')");
                table.HasCheckConstraint("CK_food_menus_version", "`Version` >= 1");
            });
            entity.HasKey(menu => menu.OutletId);
            entity.Property(menu => menu.OutletId).ValueGeneratedNever();
            entity.Property(menu => menu.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            Version(entity.Property(menu => menu.Version));
            entity.HasOne<FoodOutletRecord>().WithOne().HasForeignKey<FoodMenuRecord>(menu => menu.OutletId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FoodMenuCategoryRecord>(entity =>
        {
            entity.ToTable("food_menu_categories", table =>
            {
                table.HasCheckConstraint("CK_food_menu_categories_name", "TRIM(`Name`) <> ''");
                table.HasCheckConstraint("CK_food_menu_categories_order", "`SortOrder` >= 0");
                table.HasCheckConstraint("CK_food_menu_categories_version", "`Version` >= 1");
            });
            entity.HasKey(category => category.Id);
            // The target of the dishes' foreign key.
            entity.HasAlternateKey(category => new { category.Id, category.OutletId });
            entity.Property(category => category.Name).HasMaxLength(100).IsRequired();
            entity.Property(category => category.Description).HasMaxLength(300);
            NameKey(entity.Property(category => category.NameKey), 100);
            Version(entity.Property(category => category.Version));
            entity.HasIndex(category => new { category.OutletId, category.NameKey }).IsUnique();
            entity.HasOne<FoodMenuRecord>().WithMany().HasForeignKey(category => category.OutletId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FoodMenuItemRecord>(entity =>
        {
            entity.ToTable("food_menu_items", table =>
            {
                table.HasCheckConstraint("CK_food_menu_items_name", "TRIM(`Name`) <> ''");
                table.HasCheckConstraint("CK_food_menu_items_dietary", Vegetarian);
                table.HasCheckConstraint("CK_food_menu_items_order", "`SortOrder` >= 0");
                table.HasCheckConstraint("CK_food_menu_items_versions", "`Version` >= 1 AND `AvailabilityVersion` >= 1");
            });
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Name).HasMaxLength(150).IsRequired();
            entity.Property(item => item.Description).HasMaxLength(500);
            entity.Property(item => item.DietaryMark).HasMaxLength(20).IsRequired();
            entity.Property(item => item.ImageKey).HasMaxLength(200);
            NameKey(entity.Property(item => item.NameKey), 150);
            Version(entity.Property(item => item.Version));
            Version(entity.Property(item => item.AvailabilityVersion));
            entity.HasIndex(item => new { item.CategoryId, item.NameKey }).IsUnique();
            entity.HasIndex(item => item.OutletId);
            entity.HasOne<FoodMenuCategoryRecord>().WithMany()
                .HasForeignKey(item => new { item.CategoryId, item.OutletId }).HasPrincipalKey(category => new { category.Id, category.OutletId })
                .HasConstraintName("FK_food_menu_items_food_menu_categories_Category").OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(item => item.DietaryConfirmedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FoodItemVariantRecord>(entity =>
        {
            entity.ToTable("food_item_variants", table =>
            {
                table.HasCheckConstraint("CK_food_item_variants_name", "`Name` IS NULL OR TRIM(`Name`) <> ''");
                table.HasCheckConstraint("CK_food_item_variants_price", $"`PriceMinor` BETWEEN 1 AND {MenuLimits.MaxPriceMinorUnits}");
                table.HasCheckConstraint("CK_food_item_variants_order", "`SortOrder` >= 0");
            });
            entity.HasKey(variant => variant.Id);
            entity.Property(variant => variant.Name).HasMaxLength(50);
            entity.Property(variant => variant.SinglePriceKey).HasComputedColumnSql("IF(`Name` IS NULL AND `DeletedAtUtc` IS NULL, `ItemId`, NULL)", stored: true);
            entity.HasIndex(variant => variant.SinglePriceKey).IsUnique();
            entity.HasIndex(variant => new { variant.ItemId, variant.SortOrder });
            entity.HasOne<FoodMenuItemRecord>().WithMany().HasForeignKey(variant => variant.ItemId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FoodAddOnGroupRecord>(entity =>
        {
            entity.ToTable("food_addon_groups", table =>
            {
                table.HasCheckConstraint("CK_food_addon_groups_name", "TRIM(`Name`) <> ''");
                table.HasCheckConstraint("CK_food_addon_groups_choices",
                    $"`MinChoices` >= 0 AND `MinChoices` <= `MaxChoices` AND `MaxChoices` BETWEEN 1 AND {MenuLimits.AddOnsPerGroup}");
                table.HasCheckConstraint("CK_food_addon_groups_order", "`SortOrder` >= 0");
            });
            entity.HasKey(group => group.Id);
            entity.Property(group => group.Name).HasMaxLength(100).IsRequired();
            entity.HasIndex(group => new { group.ItemId, group.SortOrder });
            entity.HasOne<FoodMenuItemRecord>().WithMany().HasForeignKey(group => group.ItemId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FoodAddOnRecord>(entity =>
        {
            entity.ToTable("food_addons", table =>
            {
                table.HasCheckConstraint("CK_food_addons_name", "TRIM(`Name`) <> ''");
                table.HasCheckConstraint("CK_food_addons_dietary", Vegetarian);
                table.HasCheckConstraint("CK_food_addons_price", $"`PriceMinor` BETWEEN 0 AND {MenuLimits.MaxPriceMinorUnits}");
                table.HasCheckConstraint("CK_food_addons_order", "`SortOrder` >= 0");
            });
            entity.HasKey(addOn => addOn.Id);
            entity.Property(addOn => addOn.Name).HasMaxLength(100).IsRequired();
            entity.Property(addOn => addOn.DietaryMark).HasMaxLength(20).IsRequired();
            entity.HasIndex(addOn => new { addOn.GroupId, addOn.SortOrder });
            entity.HasOne<FoodAddOnGroupRecord>().WithMany().HasForeignKey(addOn => addOn.GroupId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    /// <summary>The only mark there is. Another one needs a decision and a migration.</summary>
    private const string Vegetarian = "CAST(`DietaryMark` AS BINARY) = 'vegetarian'";

    /// <summary>A unique index ignores NULL, so deleted records do not keep their name.</summary>
    private static void NameKey(PropertyBuilder<string?> key, int length) =>
        key.HasMaxLength(length).HasComputedColumnSql("IF(`DeletedAtUtc` IS NULL, `Name`, NULL)", stored: true);

    private static void Version(PropertyBuilder<long> version) => version.HasDefaultValue(1L).IsConcurrencyToken();
}
