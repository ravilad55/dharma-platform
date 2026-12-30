using Dharma.Restaurant.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Dharma.Infrastructure.Persistence;

// The payments of food orders (doc 35 §2). No card number, no bank account, no secret and no client field of a provider is ever stored.

/// <summary>One try to pay an order. What was asked for never changes; what the provider said is added.</summary>
internal sealed class FoodPaymentAttemptRecord
{
    /// <summary>Also the merchant reference at the provider.</summary>
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public int Number { get; set; }
    public string Provider { get; set; } = string.Empty;
    public FoodPaymentStatus Status { get; set; }
    public long AmountMinor { get; set; }
    public string Currency { get; set; } = FoodMoney.Currency;
    public string? GatewayOrderId { get; set; }
    /// <summary>What a later refund needs, together with the amount that was paid.</summary>
    public string? GatewayPaymentId { get; set; }
    public string? FailureCode { get; set; }
    public long? PaidAmountMinor { get; set; }
    public string? PaidCurrency { get; set; }
    public DateTimeOffset? PaidAtUtc { get; set; }
    /// <summary>Set if the money does not simply pay the order.</summary>
    public string? ReviewReason { get; set; }
    public DateTimeOffset? ReviewSinceUtc { get; set; }
    public DateTimeOffset? CheckedAtUtc { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>Each change of the status of an attempt.</summary>
internal sealed class FoodPaymentEventRecord
{
    public Guid AttemptId { get; set; }
    public int Sequence { get; set; }
    public FoodPaymentStatus? FromStatus { get; set; }
    public FoodPaymentStatus ToStatus { get; set; }
    public string Source { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
}

/// <summary>A signed notification that has arrived. Its body is not kept, only the hash.</summary>
internal sealed class FoodPaymentNotificationRecord
{
    public Guid Id { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string EventId { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    /// <summary>Null if it belongs to no attempt of ours.</summary>
    public Guid? AttemptId { get; set; }
    public string PayloadHash { get; set; } = string.Empty;
    public DateTimeOffset? OccurredAtUtc { get; set; }
    public DateTimeOffset ReceivedAtUtc { get; set; }
}

internal static class FoodPaymentModel
{
    /// <summary>What was asked for. EF refuses to save a change.</summary>
    private static readonly string[] Fixed = [nameof(FoodPaymentAttemptRecord.OrderId), nameof(FoodPaymentAttemptRecord.Number), nameof(FoodPaymentAttemptRecord.Provider), nameof(FoodPaymentAttemptRecord.AmountMinor),
        nameof(FoodPaymentAttemptRecord.Currency), nameof(FoodPaymentAttemptRecord.CreatedAtUtc)];

    private const string Codes = "('Pending', 'Initiated', 'Succeeded', 'Failed', 'Cancelled', 'RefundPending', 'Refunded')";

    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<FoodPaymentAttemptRecord>(entity =>
        {
            entity.ToTable("food_payment_attempts", table =>
            {
                table.HasCheckConstraint("CK_food_payment_attempts_codes", $"CAST(`Status` AS BINARY) IN {Codes} AND `Provider` <> ''");
                table.HasCheckConstraint("CK_food_payment_attempts_request", $"`Number` BETWEEN 1 AND {FoodPaymentRules.MaxAttempts} AND `AmountMinor` >= 1 AND CAST(`Currency` AS BINARY) = 'INR'");
                // Nobody can write "paid" without what the provider has said about it.
                table.HasCheckConstraint("CK_food_payment_attempts_paid", "(CAST(`Status` AS BINARY) IN ('Succeeded', 'RefundPending', 'Refunded')) = (`PaidAtUtc` IS NOT NULL) AND (`PaidAtUtc` IS NULL) = (`PaidAmountMinor` IS NULL) " +
                    "AND (`PaidAtUtc` IS NULL) = (`PaidCurrency` IS NULL) AND (`PaidAtUtc` IS NULL) = (`GatewayPaymentId` IS NULL) AND (`PaidAtUtc` IS NULL OR (`GatewayOrderId` IS NOT NULL AND `PaidAmountMinor` >= 1))");
                table.HasCheckConstraint("CK_food_payment_attempts_open", "CAST(`Status` AS BINARY) <> 'Initiated' OR `GatewayOrderId` IS NOT NULL");
                table.HasCheckConstraint("CK_food_payment_attempts_review", "(`ReviewReason` IS NULL) = (`ReviewSinceUtc` IS NULL) AND (`ReviewReason` IS NULL OR `PaidAtUtc` IS NOT NULL) " +
                    "AND (`ReviewReason` IS NULL OR CAST(`ReviewReason` AS BINARY) IN ('paid_late', 'paid_twice', 'wrong_amount', 'outlet_unavailable', 'account_inactive'))");
            });
            entity.HasKey(attempt => attempt.Id);
            entity.Property(attempt => attempt.Id).ValueGeneratedNever();
            entity.Property(attempt => attempt.Provider).HasMaxLength(30).IsRequired();
            entity.Property(attempt => attempt.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(attempt => attempt.Currency).HasColumnType("char(3)").IsRequired();
            // Ids of a provider may differ in case only.
            entity.Property(attempt => attempt.GatewayOrderId).HasMaxLength(100).UseCollation("utf8mb4_0900_bin");
            entity.Property(attempt => attempt.GatewayPaymentId).HasMaxLength(100).UseCollation("utf8mb4_0900_bin");
            entity.Property(attempt => attempt.FailureCode).HasMaxLength(60);
            entity.Property(attempt => attempt.PaidCurrency).HasColumnType("char(3)");
            entity.Property(attempt => attempt.ReviewReason).HasMaxLength(40);
            entity.HasIndex(attempt => new { attempt.OrderId, attempt.Number }).IsUnique();
            entity.HasIndex(attempt => new { attempt.Provider, attempt.GatewayOrderId }).IsUnique();
            // One payment never pays two orders.
            entity.HasIndex(attempt => new { attempt.Provider, attempt.GatewayPaymentId }).IsUnique();
            entity.HasIndex(attempt => attempt.ReviewSinceUtc);
            entity.HasOne<FoodOrderRecord>().WithMany().HasForeignKey(attempt => attempt.OrderId).OnDelete(DeleteBehavior.Restrict);
            foreach (var property in entity.Metadata.GetProperties().Where(property => Fixed.Contains(property.Name))) property.SetAfterSaveBehavior(PropertySaveBehavior.Throw);
        });

        modelBuilder.Entity<FoodPaymentEventRecord>(entity =>
        {
            entity.ToTable("food_payment_events", table =>
            {
                table.HasCheckConstraint("CK_food_payment_events_sequence", "`Sequence` >= 1 AND (`Sequence` = 1) = (`FromStatus` IS NULL)");
                table.HasCheckConstraint("CK_food_payment_events_codes", $"(`FromStatus` IS NULL OR CAST(`FromStatus` AS BINARY) IN {Codes}) AND CAST(`ToStatus` AS BINARY) IN {Codes} AND CAST(`Source` AS BINARY) IN ('Customer', 'Provider', 'System')");
            });
            entity.HasKey(entry => new { entry.AttemptId, entry.Sequence });
            entity.Property(entry => entry.Sequence).ValueGeneratedNever();
            entity.Property(entry => entry.FromStatus).HasConversion<string>().HasMaxLength(20);
            entity.Property(entry => entry.ToStatus).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(entry => entry.Source).HasMaxLength(20).IsRequired();
            entity.Property(entry => entry.Reason).HasMaxLength(60);
            entity.Property(entry => entry.CorrelationId).HasMaxLength(128).IsRequired();
            entity.HasOne<FoodPaymentAttemptRecord>().WithMany().HasForeignKey(entry => entry.AttemptId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FoodPaymentNotificationRecord>(entity =>
        {
            entity.ToTable("food_payment_notifications", table => table.HasCheckConstraint("CK_food_payment_notifications_values", "`Provider` <> '' AND `EventId` <> '' AND REGEXP_LIKE(`PayloadHash`, '^[0-9A-F]{64}$', 'c')"));
            entity.HasKey(notification => notification.Id);
            entity.Property(notification => notification.Id).ValueGeneratedNever();
            entity.Property(notification => notification.Provider).HasMaxLength(30).IsRequired();
            entity.Property(notification => notification.EventId).HasMaxLength(200).UseCollation("utf8mb4_0900_bin").IsRequired();
            entity.Property(notification => notification.Kind).HasMaxLength(60).IsRequired();
            entity.Property(notification => notification.PayloadHash).HasColumnType("char(64)").IsRequired();
            entity.HasIndex(notification => new { notification.Provider, notification.EventId }).IsUnique();
            entity.HasOne<FoodPaymentAttemptRecord>().WithMany().HasForeignKey(notification => notification.AttemptId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
