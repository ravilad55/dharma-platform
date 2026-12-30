using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Dharma.Infrastructure.Persistence;

// The food orders of doc 34. They share nothing with `orders` and the other order tables of Pooja Samagri.

/// <summary>One order. After the insert only the two states, the times and the reason that belong to them, what the payment worker needs, the version and the time of change can be saved; everything else is a copy from the moment of the order.</summary>
internal sealed class FoodOrderRecord
{
    public Guid Id { get; set; }
    public string Reference { get; set; } = string.Empty;
    public Guid CustomerId { get; set; }
    public Guid BusinessId { get; set; }
    public Guid OutletId { get; set; }
    public string OutletName { get; set; } = string.Empty;
    public OutletKind OutletKind { get; set; }
    /// <summary>Unique: one quote gives at most one order. Quotes are replaced, so there is no foreign key.</summary>
    public Guid QuoteId { get; set; }
    /// <summary>With the customer it names the cart, because a customer has one cart and its version never goes back.</summary>
    public long CartVersion { get; set; }
    public FulfilmentType Fulfilment { get; set; }
    public FoodOrderStatus Status { get; set; }
    public FoodPaymentMethod PaymentMethod { get; set; }
    public FoodPaymentStatus PaymentStatus { get; set; }
    public string Currency { get; set; } = FoodMoney.Currency;
    public long ItemsMinor { get; set; }
    public long AddOnsMinor { get; set; }
    public long DeliveryFeeMinor { get; set; }
    public string TaxMode { get; set; } = string.Empty;
    public long AddedTaxMinor { get; set; }
    /// <summary>A JSON list, or null if the tax model names no components.</summary>
    public string? TaxComponents { get; set; }
    public long TotalMinor { get; set; }
    /// <summary>For takeaway from a restaurant. A check constraint refuses it for a cloud kitchen.</summary>
    public string? CollectionLine1 { get; set; }
    public string? CollectionLine2 { get; set; }
    public string? CollectionPostalCode { get; set; }
    public string? CollectionInstructions { get; set; }
    /// <summary>Kept as long as the order, so a repetition never gives a second one.</summary>
    public string IdempotencyKey { get; set; } = string.Empty;
    /// <summary>Until when an online order must be paid. Null for cash.</summary>
    public DateTimeOffset? PaymentDueAtUtc { get; set; }
    /// <summary>When the payment worker looks at the order. Null: never again.</summary>
    public DateTimeOffset? NextPaymentCheckAtUtc { get; set; }
    /// <summary>Money has arrived that does not simply pay this order. The attempt says why.</summary>
    public bool PaymentNeedsReview { get; set; }
    /// <summary>When it reached the outlet (doc 38 §4). Null while it waits for its payment.</summary>
    public DateTimeOffset? ReceivedAtUtc { get; set; }
    /// <summary>Until when the outlet must accept it.</summary>
    public DateTimeOffset? AcceptBeforeUtc { get; set; }
    public DateTimeOffset? EndedAtUtc { get; set; }
    /// <summary>A code. Null for an order that is open or completed.</summary>
    public string? EndReason { get; set; }
    public long Version { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>Who receives an order, and where. Personal data are only here, so that lists of orders need not read them.</summary>
internal sealed class FoodOrderContactRecord
{
    public Guid OrderId { get; set; }
    public string? ContactName { get; set; }
    public string ContactPhone { get; set; } = string.Empty;
    public string? AddressLine1 { get; set; }
    public string? AddressLine2 { get; set; }
    public string? City { get; set; }
    public string? State { get; set; }
    public string? PostalCode { get; set; }
    public string? Country { get; set; }
}

/// <summary>The ids of dish and size are references without a foreign key: an order must not depend on the menu.</summary>
internal sealed class FoodOrderItemRecord
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public int Position { get; set; }
    public Guid ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public Guid VariantId { get; set; }
    /// <summary>Null for a single price.</summary>
    public string? SizeName { get; set; }
    public int Quantity { get; set; }
    public long BasePriceMinor { get; set; }
    public long AddOnsMinor { get; set; }
    public long UnitPriceMinor { get; set; }
    public long LineTotalMinor { get; set; }
}

internal sealed class FoodOrderItemAddOnRecord
{
    public Guid OrderItemId { get; set; }
    public Guid AddOnId { get; set; }
    public string AddOnName { get; set; } = string.Empty;
    public Guid GroupId { get; set; }
    public string GroupName { get; set; } = string.Empty;
    /// <summary>Units: one for each unit of the dish.</summary>
    public int Quantity { get; set; }
    public long PriceMinor { get; set; }
    public long TotalMinor { get; set; }
}

/// <summary>What happened to an order, one row after the other.</summary>
internal sealed class FoodOrderEventRecord
{
    public Guid OrderId { get; set; }
    public int Sequence { get; set; }
    /// <summary>Null for the first one.</summary>
    public FoodOrderStatus? FromStatus { get; set; }
    public FoodOrderStatus ToStatus { get; set; }
    public string ActorType { get; set; } = string.Empty;
    public Guid? ActorUserId { get; set; }
    public string? Reason { get; set; }
    /// <summary>From a member of the outlet. Never for customers.</summary>
    public string? Note { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
}

internal static class FoodOrderModel
{
    /// <summary>For the outlet to accept or reject.</summary>
    public static readonly FoodOrderStatus Waiting = FoodOrderRules.InitialStatus(FoodPaymentMethod.Cod);
    private const string Statuses = "('PendingPayment', 'Placed', 'Expired', 'Cancelled', 'Accepted', 'Rejected', 'Preparing', 'ReadyForPickup', 'ReadyForDispatch', 'Dispatched', 'Completed')";

    /// <summary>What may be saved after the insert. EF refuses to save a change of any other column of an order.</summary>
    private static readonly string[] Changeable = [nameof(FoodOrderRecord.Status), nameof(FoodOrderRecord.PaymentStatus), nameof(FoodOrderRecord.NextPaymentCheckAtUtc), nameof(FoodOrderRecord.PaymentNeedsReview),
        nameof(FoodOrderRecord.ReceivedAtUtc), nameof(FoodOrderRecord.AcceptBeforeUtc), nameof(FoodOrderRecord.EndedAtUtc), nameof(FoodOrderRecord.EndReason),
        nameof(FoodOrderRecord.Version), nameof(FoodOrderRecord.UpdatedAtUtc)];

    public static StoredFoodOrderEvent EventOf(FoodOrderEventRecord row) =>
        new(row.Sequence, row.FromStatus, row.ToStatus, new FoodOrderActor(row.ActorType, row.ActorUserId), row.Reason, row.Note, row.CreatedAtUtc);

    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<FoodOrderRecord>(entity =>
        {
            entity.ToTable("food_orders", table =>
            {
                table.HasCheckConstraint("CK_food_orders_codes", "CAST(`OutletKind` AS BINARY) IN ('Restaurant', 'CloudKitchen') AND CAST(`Fulfilment` AS BINARY) IN ('Takeaway', 'Delivery') " +
                    $"AND CAST(`Status` AS BINARY) IN {Statuses} AND CAST(`PaymentMethod` AS BINARY) IN ('Cod', 'Online')");
                // Cash is never paid in advance, and an online order is ready for the outlet only with the money. All other combinations are impossible.
                table.HasCheckConstraint("CK_food_orders_payment", "(CAST(`PaymentMethod` AS BINARY) = 'Cod' AND CAST(`Status` AS BINARY) <> 'PendingPayment' AND CAST(`PaymentStatus` AS BINARY) = 'Pending') OR (CAST(`PaymentMethod` AS BINARY) = 'Online' AND (" +
                    "(CAST(`Status` AS BINARY) = 'PendingPayment' AND CAST(`PaymentStatus` AS BINARY) IN ('Pending', 'Initiated', 'Failed')) OR " +
                    "(CAST(`Status` AS BINARY) <> 'PendingPayment' AND CAST(`PaymentStatus` AS BINARY) IN ('Succeeded', 'RefundPending', 'Refunded')) OR " +
                    "(CAST(`Status` AS BINARY) = 'Expired' AND `ReceivedAtUtc` IS NULL AND CAST(`PaymentStatus` AS BINARY) = 'Cancelled')))");
                // An outlet has an order exactly if there is a time to accept it. Only an online order can end before that.
                table.HasCheckConstraint("CK_food_orders_received", "(`ReceivedAtUtc` IS NULL) = (`AcceptBeforeUtc` IS NULL) AND (`ReceivedAtUtc` IS NULL OR `ReceivedAtUtc` < `AcceptBeforeUtc`) AND " +
                    "((`ReceivedAtUtc` IS NULL AND CAST(`PaymentMethod` AS BINARY) = 'Online' AND CAST(`Status` AS BINARY) IN ('PendingPayment', 'Expired', 'Cancelled')) OR (`ReceivedAtUtc` IS NOT NULL AND CAST(`Status` AS BINARY) <> 'PendingPayment'))");
                table.HasCheckConstraint("CK_food_orders_end", "(`EndedAtUtc` IS NOT NULL) = (CAST(`Status` AS BINARY) IN ('Rejected', 'Expired', 'Cancelled', 'Completed')) AND " +
                    "(`EndReason` IS NOT NULL) = (CAST(`Status` AS BINARY) IN ('Rejected', 'Expired', 'Cancelled'))");
                table.HasCheckConstraint("CK_food_orders_way", "(CAST(`Fulfilment` AS BINARY) = 'Takeaway' OR CAST(`Status` AS BINARY) <> 'ReadyForPickup') AND " +
                    "(CAST(`Fulfilment` AS BINARY) = 'Delivery' OR CAST(`Status` AS BINARY) NOT IN ('ReadyForDispatch', 'Dispatched'))");
                table.HasCheckConstraint("CK_food_orders_payment_time", "(CAST(`PaymentMethod` AS BINARY) = 'Online') = (`PaymentDueAtUtc` IS NOT NULL) AND (CAST(`PaymentMethod` AS BINARY) = 'Online' OR (`NextPaymentCheckAtUtc` IS NULL AND NOT `PaymentNeedsReview`)) " +
                    "AND (CAST(`Status` AS BINARY) <> 'PendingPayment' OR `NextPaymentCheckAtUtc` IS NOT NULL)");
                table.HasCheckConstraint("CK_food_orders_amounts", "`ItemsMinor` >= 1 AND `AddOnsMinor` >= 0 AND `AddOnsMinor` < `ItemsMinor` AND `DeliveryFeeMinor` >= 0 AND `AddedTaxMinor` >= 0 " +
                    "AND `TotalMinor` = `ItemsMinor` + `DeliveryFeeMinor` + `AddedTaxMinor` AND (CAST(`Fulfilment` AS BINARY) = 'Delivery' OR `DeliveryFeeMinor` = 0) AND CAST(`Currency` AS BINARY) = 'INR'");
                table.HasCheckConstraint("CK_food_orders_collection", "(CAST(`Fulfilment` AS BINARY) = 'Takeaway' OR (`CollectionLine1` IS NULL AND `CollectionInstructions` IS NULL)) " +
                    "AND (CAST(`OutletKind` AS BINARY) = 'Restaurant' OR `CollectionLine1` IS NULL) AND (`CollectionLine1` IS NULL) = (`CollectionPostalCode` IS NULL) AND (`CollectionLine1` IS NOT NULL OR `CollectionLine2` IS NULL)");
                table.HasCheckConstraint("CK_food_orders_version", "`Version` >= 1");
            });
            entity.HasKey(order => order.Id);
            entity.Property(order => order.Id).ValueGeneratedNever();
            entity.Property(order => order.Reference).HasMaxLength(20).IsRequired();
            entity.Property(order => order.OutletName).HasMaxLength(200).IsRequired();
            entity.Property(order => order.OutletKind).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(order => order.Fulfilment).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(order => order.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(order => order.PaymentMethod).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(order => order.PaymentStatus).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(order => order.Currency).HasColumnType("char(3)").IsRequired();
            entity.Property(order => order.TaxMode).HasMaxLength(50).IsRequired();
            entity.Property(order => order.TaxComponents).HasColumnType("json");
            entity.Property(order => order.CollectionLine1).HasMaxLength(300);
            entity.Property(order => order.CollectionLine2).HasMaxLength(300);
            entity.Property(order => order.CollectionPostalCode).HasMaxLength(20);
            entity.Property(order => order.CollectionInstructions).HasMaxLength(FoodOrderTerms.CollectionInstructionsMaxLength);
            // Two keys that differ only in case are two keys.
            entity.Property(order => order.IdempotencyKey).HasMaxLength(FoodOrderKey.MaxLength).UseCollation("utf8mb4_0900_bin").IsRequired();
            entity.Property(order => order.Version).HasDefaultValue(1L).IsConcurrencyToken();
            entity.Property(order => order.PaymentNeedsReview).HasDefaultValue(false);
            entity.Property(order => order.EndReason).HasMaxLength(60);
            entity.HasIndex(order => order.NextPaymentCheckAtUtc);
            // The lists of an outlet, and the orders that nobody has accepted in time.
            entity.HasIndex(order => new { order.OutletId, order.Status, order.ReceivedAtUtc });
            entity.HasIndex(order => new { order.Status, order.AcceptBeforeUtc });
            entity.HasIndex(order => order.Reference).IsUnique();
            entity.HasIndex(order => order.QuoteId).IsUnique();
            entity.HasIndex(order => new { order.CustomerId, order.IdempotencyKey }).IsUnique();
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(order => order.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<FoodOutletRecord>().WithMany().HasForeignKey(order => new { order.OutletId, order.BusinessId }).HasPrincipalKey(outlet => new { outlet.Id, outlet.OrganizationId }).OnDelete(DeleteBehavior.Restrict);
            foreach (var property in entity.Metadata.GetProperties().Where(property => !property.IsPrimaryKey() && !Changeable.Contains(property.Name))) property.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        });

        modelBuilder.Entity<FoodOrderContactRecord>(entity =>
        {
            entity.ToTable("food_order_contacts", table => table.HasCheckConstraint("CK_food_order_contacts_address",
                "(`AddressLine1` IS NULL AND `AddressLine2` IS NULL AND `City` IS NULL AND `State` IS NULL AND `PostalCode` IS NULL AND `Country` IS NULL) OR " +
                "(`ContactName` IS NOT NULL AND `AddressLine1` IS NOT NULL AND `City` IS NOT NULL AND `State` IS NOT NULL AND `PostalCode` IS NOT NULL AND `Country` IS NOT NULL)"));
            entity.HasKey(contact => contact.OrderId);
            entity.Property(contact => contact.OrderId).ValueGeneratedNever();
            entity.Property(contact => contact.ContactName).HasMaxLength(200);
            entity.Property(contact => contact.ContactPhone).HasMaxLength(32).IsRequired();
            entity.Property(contact => contact.AddressLine1).HasMaxLength(300);
            entity.Property(contact => contact.AddressLine2).HasMaxLength(300);
            entity.Property(contact => contact.City).HasMaxLength(100);
            entity.Property(contact => contact.State).HasMaxLength(100);
            entity.Property(contact => contact.PostalCode).HasMaxLength(20);
            entity.Property(contact => contact.Country).HasMaxLength(2);
            entity.HasOne<FoodOrderRecord>().WithOne().HasForeignKey<FoodOrderContactRecord>(contact => contact.OrderId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FoodOrderItemRecord>(entity =>
        {
            entity.ToTable("food_order_items", table =>
            {
                table.HasCheckConstraint("CK_food_order_items_quantity", $"`Quantity` BETWEEN 1 AND {FoodCartLimits.QuantityPerLine} AND `Position` >= 1");
                table.HasCheckConstraint("CK_food_order_items_amounts", "`BasePriceMinor` >= 1 AND `AddOnsMinor` >= 0 AND `UnitPriceMinor` = `BasePriceMinor` + `AddOnsMinor` AND `LineTotalMinor` = `UnitPriceMinor` * `Quantity`");
            });
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Id).ValueGeneratedNever();
            entity.Property(item => item.ItemName).HasMaxLength(150).IsRequired();
            entity.Property(item => item.SizeName).HasMaxLength(50);
            entity.HasIndex(item => new { item.OrderId, item.Position }).IsUnique();
            entity.HasOne<FoodOrderRecord>().WithMany().HasForeignKey(item => item.OrderId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FoodOrderItemAddOnRecord>(entity =>
        {
            entity.ToTable("food_order_item_addons", table =>
                table.HasCheckConstraint("CK_food_order_item_addons_amounts", $"`Quantity` BETWEEN 1 AND {FoodCartLimits.QuantityPerLine} AND `PriceMinor` >= 0 AND `TotalMinor` = `PriceMinor` * `Quantity`"));
            entity.HasKey(addOn => new { addOn.OrderItemId, addOn.AddOnId });
            entity.Property(addOn => addOn.AddOnName).HasMaxLength(100).IsRequired();
            entity.Property(addOn => addOn.GroupName).HasMaxLength(100).IsRequired();
            entity.HasOne<FoodOrderItemRecord>().WithMany().HasForeignKey(addOn => addOn.OrderItemId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FoodOrderEventRecord>(entity =>
        {
            entity.ToTable("food_order_events", table =>
            {
                table.HasCheckConstraint("CK_food_order_events_sequence", "`Sequence` >= 1 AND (`Sequence` = 1) = (`FromStatus` IS NULL)");
                table.HasCheckConstraint("CK_food_order_events_codes", $"(`FromStatus` IS NULL OR CAST(`FromStatus` AS BINARY) IN {Statuses}) AND CAST(`ToStatus` AS BINARY) IN {Statuses} " +
                    "AND CAST(`ActorType` AS BINARY) IN ('Customer', 'Partner', 'System') AND (CAST(`ActorType` AS BINARY) <> 'System') = (`ActorUserId` IS NOT NULL) AND (`Note` IS NULL OR CAST(`ActorType` AS BINARY) = 'Partner')");
            });
            entity.HasKey(entry => new { entry.OrderId, entry.Sequence });
            entity.Property(entry => entry.Sequence).ValueGeneratedNever();
            entity.Property(entry => entry.FromStatus).HasConversion<string>().HasMaxLength(20);
            entity.Property(entry => entry.ToStatus).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(entry => entry.ActorType).HasMaxLength(20).IsRequired();
            entity.Property(entry => entry.Reason).HasMaxLength(500);
            entity.Property(entry => entry.Note).HasMaxLength(FoodOrderEnd.NoteMaxLength);
            entity.Property(entry => entry.CorrelationId).HasMaxLength(128).IsRequired();
            entity.HasOne<FoodOrderRecord>().WithMany().HasForeignKey(entry => entry.OrderId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(entry => entry.ActorUserId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
