using Dharma.Restaurant.Domain;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

/// <summary>The last checkout quote of a customer (doc 33). A newer one takes its place, so the table never has more rows than customers.</summary>
internal sealed class FoodQuoteRecord
{
    public Guid CustomerId { get; set; }
    /// <summary>New with every quote; an older one is unknown from then on.</summary>
    public Guid QuoteId { get; set; }
    public Guid OutletId { get; set; }
    public long CartVersion { get; set; }
    public FulfilmentType Fulfilment { get; set; }
    /// <summary>Without a foreign key: customers may delete an address at any time, and the quote then no longer counts.</summary>
    public Guid? AddressId { get; set; }
    public long ItemsMinor { get; set; }
    public long DeliveryFeeMinor { get; set; }
    public long AddedTaxMinor { get; set; }
    public long TotalMinor { get; set; }
    public long? PreviousTotalMinor { get; set; }
    public bool NeedsConfirmation { get; set; }
    public DateTimeOffset? ConfirmedAtUtc { get; set; }
    public string Fingerprint { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    /// <summary>When an order was placed with it. The order names the quote; a second one with the same quote is refused by its unique index.</summary>
    public DateTimeOffset? ConsumedAtUtc { get; set; }
}

internal static class FoodQuoteModel
{
    public static void Configure(ModelBuilder modelBuilder) => modelBuilder.Entity<FoodQuoteRecord>(entity =>
    {
        entity.ToTable("food_quotes", table =>
        {
            table.HasCheckConstraint("CK_food_quotes_fulfilment", "CAST(`Fulfilment` AS BINARY) IN ('Takeaway', 'Delivery') AND (CAST(`Fulfilment` AS BINARY) = 'Delivery') = (`AddressId` IS NOT NULL)");
            table.HasCheckConstraint("CK_food_quotes_amounts", "`ItemsMinor` >= 1 AND `DeliveryFeeMinor` >= 0 AND `AddedTaxMinor` >= 0 AND `TotalMinor` = `ItemsMinor` + `DeliveryFeeMinor` + `AddedTaxMinor`");
            table.HasCheckConstraint("CK_food_quotes_times", "`ExpiresAtUtc` > `CreatedAtUtc`");
        });
        entity.HasKey(quote => quote.CustomerId);
        entity.Property(quote => quote.CustomerId).ValueGeneratedNever();
        entity.HasIndex(quote => quote.QuoteId).IsUnique();
        entity.Property(quote => quote.Fulfilment).HasConversion<string>().HasMaxLength(20).IsRequired();
        entity.Property(quote => quote.Fingerprint).HasColumnType("char(64)").IsRequired();
        entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(quote => quote.CustomerId).OnDelete(DeleteBehavior.Restrict);
        entity.HasOne<FoodOutletRecord>().WithMany().HasForeignKey(quote => quote.OutletId).OnDelete(DeleteBehavior.Restrict);
    });
}
