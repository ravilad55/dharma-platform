using Dharma.PoojaSamagri.Application;
using Dharma.PoojaSamagri.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Dharma.Infrastructure.Persistence;

public sealed class DharmaDbContext(DbContextOptions<DharmaDbContext> options) : DbContext(options), IUnitOfWork
{
    public DbSet<OutboxRecord> Outbox => Set<OutboxRecord>();
    public DbSet<InboxRecord> Inbox => Set<InboxRecord>();
    public DbSet<IdentityUserRecord> IdentityUsers => Set<IdentityUserRecord>();
    public DbSet<IdentityCustomerProfileRecord> IdentityCustomerProfiles => Set<IdentityCustomerProfileRecord>();
    public DbSet<IdentityOtpChallengeRecord> IdentityOtpChallenges => Set<IdentityOtpChallengeRecord>();
    public DbSet<IdentitySessionRecord> IdentitySessions => Set<IdentitySessionRecord>();
    public DbSet<IdentityRefreshTokenRecord> IdentityRefreshTokens => Set<IdentityRefreshTokenRecord>();
    public DbSet<IdentityRoleRecord> IdentityRoles => Set<IdentityRoleRecord>();
    public DbSet<IdentityUserRoleRecord> IdentityUserRoles => Set<IdentityUserRoleRecord>();
    public DbSet<AdminPasswordCredentialRecord> AdminPasswordCredentials => Set<AdminPasswordCredentialRecord>();
    public DbSet<AuthAuditEventRecord> AuthAuditEvents => Set<AuthAuditEventRecord>();
    public DbSet<AdminAuditEventRecord> AdminAuditEvents => Set<AdminAuditEventRecord>();
    public DbSet<PoojaShopRecord> PoojaShops => Set<PoojaShopRecord>();
    public DbSet<ProductCategoryRecord> ProductCategories => Set<ProductCategoryRecord>();
    public DbSet<ProductRecord> Products => Set<ProductRecord>();
    public DbSet<InventoryItemRecord> InventoryItems => Set<InventoryItemRecord>();
    public DbSet<InventoryMovementRecord> InventoryMovements => Set<InventoryMovementRecord>();
    public DbSet<InventoryStockCountRecord> InventoryStockCounts => Set<InventoryStockCountRecord>();
    public DbSet<InventoryReservationRecord> InventoryReservations => Set<InventoryReservationRecord>();
        public DbSet<CartRecord> Carts => Set<CartRecord>();
        public DbSet<CartItemRecord> CartItems => Set<CartItemRecord>();
        public DbSet<OrderRecord> Orders => Set<OrderRecord>();
        public DbSet<OrderItemRecord> OrderItems => Set<OrderItemRecord>();
        public DbSet<OrderAddressRecord> OrderAddresses => Set<OrderAddressRecord>();
        public DbSet<OrderStatusHistoryRecord> OrderStatusHistory => Set<OrderStatusHistoryRecord>();
        public DbSet<OrderActionRequestRecord> OrderActionRequests => Set<OrderActionRequestRecord>();
        public DbSet<CustomerAddressRecord> CustomerAddresses => Set<CustomerAddressRecord>();
        public DbSet<OrderIdempotencyRecord> OrderIdempotencyRecords => Set<OrderIdempotencyRecord>();
        public DbSet<PanditRecord> Pandits => Set<PanditRecord>();
        public DbSet<PanditServiceRecord> PanditServices => Set<PanditServiceRecord>();
        public DbSet<BookingSlotRecord> BookingSlots => Set<BookingSlotRecord>();

    // Providers of Pandits and the history of their verification: only EfPanditStore uses them.
    internal DbSet<ServiceProviderRecord> ServiceProviders => Set<ServiceProviderRecord>();
    internal DbSet<PanditVerificationRecord> PanditVerifications => Set<PanditVerificationRecord>();
    internal DbSet<PanditVerificationCheckRecord> PanditVerificationChecks => Set<PanditVerificationCheckRecord>();
    internal DbSet<PanditCreationRequestRecord> PanditCreationRequests => Set<PanditCreationRequestRecord>();

    // The schedules of Pandits: only EfPanditScheduleStore uses them.
    internal DbSet<PanditScheduleRecord> PanditSchedules => Set<PanditScheduleRecord>();
    internal DbSet<PanditWeeklyHoursRecord> PanditWeeklyHours => Set<PanditWeeklyHoursRecord>();
    internal DbSet<PanditCalendarEntryRecord> PanditCalendarEntries => Set<PanditCalendarEntryRecord>();
    internal DbSet<PanditServiceAreaRecord> PanditServiceAreas => Set<PanditServiceAreaRecord>();
    internal DbSet<PanditPoojaRecord> PanditPoojas => Set<PanditPoojaRecord>();
    internal DbSet<PanditScheduleEventRecord> PanditScheduleEvents => Set<PanditScheduleEventRecord>();

    // The catalogue of Poojas: EfPoojaStore writes it, and EfPoojaCatalogue reads it for customers.
    internal DbSet<PoojaCategoryRecord> PoojaCategories => Set<PoojaCategoryRecord>();
    internal DbSet<PoojaRecord> Poojas => Set<PoojaRecord>();
    internal DbSet<PoojaRevisionRecord> PoojaRevisions => Set<PoojaRevisionRecord>();
    internal DbSet<PoojaChargeRecord> PoojaCharges => Set<PoojaChargeRecord>();
    internal DbSet<PoojaSamagriItemRecord> PoojaSamagriItems => Set<PoojaSamagriItemRecord>();
    internal DbSet<PoojaEventRecord> PoojaEvents => Set<PoojaEventRecord>();

    // Food partners: only EfPartnerMembers uses the first two, only EfFoodStore the others.
    internal DbSet<PartnerOrganizationRecord> PartnerOrganizations => Set<PartnerOrganizationRecord>();
    internal DbSet<PartnerMembershipRecord> PartnerMemberships => Set<PartnerMembershipRecord>();
    internal DbSet<FoodBusinessRecord> FoodBusinesses => Set<FoodBusinessRecord>();
    internal DbSet<FoodOutletRecord> FoodOutlets => Set<FoodOutletRecord>();
    internal DbSet<FoodOutletStaffRecord> FoodOutletStaff => Set<FoodOutletStaffRecord>();
    internal DbSet<FoodOutletHoursRecord> FoodOutletHours => Set<FoodOutletHoursRecord>();
    internal DbSet<FoodOutletClosureRecord> FoodOutletClosures => Set<FoodOutletClosureRecord>();
    internal DbSet<FoodOutletServiceAreaRecord> FoodOutletServiceAreas => Set<FoodOutletServiceAreaRecord>();

    // Menus of outlets: only EfFoodMenuStore uses them.
    internal DbSet<FoodMenuRecord> FoodMenus => Set<FoodMenuRecord>();
    internal DbSet<FoodMenuCategoryRecord> FoodMenuCategories => Set<FoodMenuCategoryRecord>();
    internal DbSet<FoodMenuItemRecord> FoodMenuItems => Set<FoodMenuItemRecord>();
    internal DbSet<FoodItemVariantRecord> FoodItemVariants => Set<FoodItemVariantRecord>();
    internal DbSet<FoodAddOnGroupRecord> FoodAddOnGroups => Set<FoodAddOnGroupRecord>();
    internal DbSet<FoodAddOnRecord> FoodAddOns => Set<FoodAddOnRecord>();

    // Food carts of customers: only EfFoodCartStore uses them.
    internal DbSet<FoodCartRecord> FoodCarts => Set<FoodCartRecord>();
    internal DbSet<FoodCartItemRecord> FoodCartItems => Set<FoodCartItemRecord>();
    internal DbSet<FoodCartItemAddOnRecord> FoodCartItemAddOns => Set<FoodCartItemAddOnRecord>();
    // The last checkout quote of each customer: only EfFoodQuoteStore uses it.
    internal DbSet<FoodQuoteRecord> FoodQuotes => Set<FoodQuoteRecord>();
    // Food orders: only EfFoodOrderStore and EfFoodPartnerOrderStore use them.
    internal DbSet<FoodOrderRecord> FoodOrders => Set<FoodOrderRecord>();
    internal DbSet<FoodOrderContactRecord> FoodOrderContacts => Set<FoodOrderContactRecord>();
    internal DbSet<FoodOrderItemRecord> FoodOrderItems => Set<FoodOrderItemRecord>();
    internal DbSet<FoodOrderItemAddOnRecord> FoodOrderItemAddOns => Set<FoodOrderItemAddOnRecord>();
    internal DbSet<FoodOrderEventRecord> FoodOrderEvents => Set<FoodOrderEventRecord>();
    // Payments of food orders: only EfFoodPaymentStore uses them.
    internal DbSet<FoodPaymentAttemptRecord> FoodPaymentAttempts => Set<FoodPaymentAttemptRecord>();
    internal DbSet<FoodPaymentEventRecord> FoodPaymentEvents => Set<FoodPaymentEventRecord>();
    internal DbSet<FoodPaymentNotificationRecord> FoodPaymentNotifications => Set<FoodPaymentNotificationRecord>();
    // Bookings of Poojas: only EfBookingStore and EfPanditReservedTimes use them.
    internal DbSet<PoojaBookingRecord> PoojaBookings => Set<PoojaBookingRecord>();
    internal DbSet<PoojaBookingContactRecord> PoojaBookingContacts => Set<PoojaBookingContactRecord>();
    internal DbSet<PoojaBookingChargeRecord> PoojaBookingCharges => Set<PoojaBookingChargeRecord>();
    internal DbSet<PoojaBookingSamagriRecord> PoojaBookingSamagri => Set<PoojaBookingSamagriRecord>();
    internal DbSet<PoojaBookingAssignmentRecord> PoojaBookingAssignments => Set<PoojaBookingAssignmentRecord>();
    internal DbSet<PoojaBookingQuarterRecord> PoojaBookingQuarters => Set<PoojaBookingQuarterRecord>();
    internal DbSet<PoojaBookingMoveRecord> PoojaBookingMoves => Set<PoojaBookingMoveRecord>();
    internal DbSet<PoojaBookingMoveAnswerRecord> PoojaBookingMoveAnswers => Set<PoojaBookingMoveAnswerRecord>();
    internal DbSet<PoojaBookingEventRecord> PoojaBookingEvents => Set<PoojaBookingEventRecord>();

    /// <summary>Saves changes; refuses to modify or delete the append-only records: audit events, inventory movements, stock counts, reservations, order actions, order history, checkout keys, the copies in food orders, and the events and notifications of their payments.</summary>
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        GuardAppendOnlyRecords();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    /// <summary>Saves changes; refuses to modify or delete the append-only records: audit events, inventory movements, stock counts, reservations, order actions, order history, checkout keys, the copies in food orders, and the events and notifications of their payments.</summary>
    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        GuardAppendOnlyRecords();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void GuardAppendOnlyRecords()
    {
        if (HasModifiedOrDeleted<AdminAuditEventRecord>())
            throw new InvalidOperationException("Administrative audit records are append-only and cannot be modified or deleted.");
        if (HasModifiedOrDeleted<AuthAuditEventRecord>())
            throw new InvalidOperationException("Authentication audit records are append-only and cannot be modified or deleted.");
        if (HasModifiedOrDeleted<InventoryMovementRecord>())
            throw new InvalidOperationException("Inventory movements are append-only and cannot be modified or deleted. Correct a mistake with a new movement.");
        if (HasModifiedOrDeleted<InventoryStockCountRecord>())
            throw new InvalidOperationException("Stock counts are append-only and cannot be modified or deleted. Correct a mistake with a new count.");
        if (HasModifiedOrDeleted<InventoryReservationRecord>())
            throw new InvalidOperationException("Reservations are append-only and cannot be modified or deleted. Their release or dispatch is a new inventory movement.");
        if (HasModifiedOrDeleted<OrderActionRequestRecord>())
            throw new InvalidOperationException("Recorded order actions are append-only and cannot be modified or deleted.");
        if (HasModifiedOrDeleted<OrderStatusHistoryRecord>())
            throw new InvalidOperationException("The status history of orders is append-only and cannot be modified or deleted.");
        if (HasModifiedOrDeleted<OrderIdempotencyRecord>())
            throw new InvalidOperationException("The keys of checkout requests are append-only and cannot be modified or deleted.");
        if (HasModifiedOrDeleted<FoodOrderItemRecord>())
            throw new InvalidOperationException("The dishes of food orders are append-only and cannot be modified or deleted.");
        if (HasModifiedOrDeleted<FoodOrderItemAddOnRecord>())
            throw new InvalidOperationException("The add-ons of food orders are append-only and cannot be modified or deleted.");
        if (HasModifiedOrDeleted<FoodOrderContactRecord>())
            throw new InvalidOperationException("The contacts of food orders are append-only and cannot be modified or deleted.");
        if (HasModifiedOrDeleted<FoodOrderEventRecord>())
            throw new InvalidOperationException("The events of food orders are append-only and cannot be modified or deleted.");
        if (HasModifiedOrDeleted<FoodPaymentEventRecord>())
            throw new InvalidOperationException("The events of food payments are append-only and cannot be modified or deleted.");
        if (HasModifiedOrDeleted<FoodPaymentNotificationRecord>())
            throw new InvalidOperationException("The notifications of payment providers are append-only and cannot be modified or deleted.");
        if (HasModifiedOrDeleted<PanditVerificationRecord>())
            throw new InvalidOperationException("The history of a verification is append-only and cannot be modified or deleted.");
        if (HasModifiedOrDeleted<PanditVerificationCheckRecord>())
            throw new InvalidOperationException("The checks of a verification are append-only and cannot be modified or deleted.");
        if (HasModifiedOrDeleted<PanditCreationRequestRecord>())
            throw new InvalidOperationException("The keys of creation requests are append-only and cannot be modified or deleted.");
        if (HasModifiedOrDeleted<PanditScheduleEventRecord>())
            throw new InvalidOperationException("The history of a schedule is append-only and cannot be modified or deleted.");
        if (HasModifiedOrDeleted<PoojaEventRecord>())
            throw new InvalidOperationException("The history of a Pooja is append-only and cannot be modified or deleted.");
        if (HasModifiedOrDeleted<PoojaBookingChargeRecord>())
            throw new InvalidOperationException("The charges of a booking are append-only and cannot be modified or deleted.");
        if (HasModifiedOrDeleted<PoojaBookingSamagriRecord>())
            throw new InvalidOperationException("The checklist of a booking is append-only and cannot be modified or deleted.");
        if (HasModifiedOrDeleted<PoojaBookingEventRecord>())
            throw new InvalidOperationException("The history of a booking is append-only and cannot be modified or deleted.");
        PoojaCatalogueModel.GuardReleasedContent(ChangeTracker);
    }

    private bool HasModifiedOrDeleted<TRecord>() where TRecord : class =>
        ChangeTracker.Entries<TRecord>().Any(entry => entry.State is EntityState.Modified or EntityState.Deleted);

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AdminAuditEventRecord>(entity =>
        {
            entity.ToTable("admin_audit_events");
            entity.HasKey(audit => audit.Id);
            entity.Property(audit => audit.Action).HasMaxLength(100).IsRequired();
            entity.Property(audit => audit.TargetType).HasMaxLength(100).IsRequired();
            entity.Property(audit => audit.TargetId).HasMaxLength(100).IsRequired();
            entity.Property(audit => audit.Outcome).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(audit => audit.Reason).HasMaxLength(100);
            entity.Property(audit => audit.CorrelationId).HasMaxLength(128).IsRequired();
            entity.Property(audit => audit.Changes).HasColumnType("json");
            entity.HasIndex(audit => audit.OccurredAtUtc);
            entity.HasIndex(audit => new { audit.ActorUserId, audit.OccurredAtUtc });
            entity.HasIndex(audit => new { audit.TargetType, audit.TargetId, audit.OccurredAtUtc });
            entity.HasIndex(audit => audit.CorrelationId);
        });
        modelBuilder.Entity<OutboxRecord>(entity =>
        {
            entity.ToTable("outbox_messages");
            entity.HasKey(message => message.Id);
            entity.Property(message => message.EventType).HasMaxLength(250).IsRequired();
            entity.Property(message => message.Payload).IsRequired();
            entity.Property(message => message.IdempotencyKey).HasMaxLength(250);
            entity.HasIndex(message => new { message.PublishedAt, message.OccurredAt });
            entity.Property(message => message.Attempts).HasDefaultValue(0);
            entity.Property(message => message.LastError).HasMaxLength(100);
            entity.HasIndex(message => message.IdempotencyKey).IsUnique();
            entity.HasIndex(message => message.NextAttemptAtUtc);
        });

        modelBuilder.Entity<CartRecord>(entity =>
        {
            entity.ToTable("carts");
            entity.HasKey(cart => cart.Id);
            entity.Property(cart => cart.Currency).HasMaxLength(3).IsRequired();
            entity.HasIndex(cart => cart.CustomerId).IsUnique();
            entity.HasIndex(cart => new { cart.ShopId, cart.Status });
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(cart => cart.CustomerId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<PoojaShopRecord>().WithMany().HasForeignKey(cart => cart.ShopId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CartItemRecord>(entity =>
        {
            entity.ToTable("cart_items");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.UnitPrice).HasPrecision(18, 2);
            entity.Property(item => item.Currency).HasMaxLength(3).IsRequired();
            entity.HasIndex(item => new { item.CartId, item.ProductId }).IsUnique();
            entity.HasIndex(item => item.CartId);
            entity.HasOne<CartRecord>().WithMany().HasForeignKey(item => item.CartId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<ProductRecord>().WithMany().HasForeignKey(item => item.ProductId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OrderRecord>(entity =>
        {
            entity.ToTable("orders", table =>
            {
                table.HasCheckConstraint(OrderPersistenceRules.OrderVersionConstraint, "`Version` >= 1");
                // 1 = Pending. Confirming, cancelling or expiring an order removes its deadline in the same statement.
                table.HasCheckConstraint(OrderPersistenceRules.ReservationDeadlineConstraint, "`ReservationExpiresAtUtc` IS NULL OR `Status` = 1");
            });
            entity.HasKey(order => order.Id);
            // Every order action locks the row first; the token is the second line of defence (doc 28 §20.2).
            entity.Property(order => order.Version).HasDefaultValue(1L).IsConcurrencyToken();
            entity.Property(order => order.OrderNumber).HasMaxLength(32).IsRequired();
            entity.Property(order => order.Currency).HasMaxLength(3).IsRequired();
            entity.Property(order => order.Subtotal).HasPrecision(18, 2);
            entity.Property(order => order.TaxAmount).HasPrecision(18, 2);
            entity.Property(order => order.DiscountAmount).HasPrecision(18, 2);
            entity.Property(order => order.DeliveryFee).HasPrecision(18, 2);
            entity.Property(order => order.TotalAmount).HasPrecision(18, 2);
            entity.HasIndex(order => order.OrderNumber).IsUnique();
            entity.HasIndex(order => new { order.CustomerId, order.CreatedAtUtc });
            entity.HasIndex(order => new { order.CustomerId, order.Status, order.CreatedAtUtc });
            entity.HasIndex(order => new { order.ShopId, order.Status, order.CreatedAtUtc });
            entity.HasIndex(order => order.ReservationExpiresAtUtc);
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(order => order.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PoojaShopRecord>().WithMany().HasForeignKey(order => order.ShopId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OrderActionRequestRecord>(entity =>
        {
            entity.ToTable("order_action_requests", table =>
            {
                table.HasCheckConstraint(OrderPersistenceRules.ActionOperationConstraint,
                    "CAST(`Operation` AS BINARY) IN ('confirm', 'start_processing', 'ready', 'dispatch', 'deliver', 'cancel', 'expire') " +
                    "AND (CAST(`Operation` AS BINARY) <> 'expire' OR CAST(`ActorType` AS BINARY) = 'System')");
                table.HasCheckConstraint(OrderPersistenceRules.ActionActorConstraint,
                    "CAST(`ActorType` AS BINARY) IN ('Admin', 'Partner', 'Customer', 'System') AND (`ActorUserId` IS NULL) = (CAST(`ActorType` AS BINARY) = 'System')");
                // A history row exactly when the status changed.
                table.HasCheckConstraint(OrderPersistenceRules.ActionHistoryConstraint, "(`StatusHistoryId` IS NULL) = (`FromStatus` = `ToStatus`)");
                table.HasCheckConstraint(OrderPersistenceRules.ActionVersionConstraint, "`ResultVersion` >= 1");
            });
            entity.HasKey(action => action.Id);
            entity.Property(action => action.Operation).HasMaxLength(OrderPersistenceRules.OperationMaxLength).IsRequired();
            // Keys are compared exactly, as in the ledger (doc 28 §18).
            entity.Property(action => action.RequestKey).HasMaxLength(OrderPersistenceRules.RequestKeyMaxLength).UseCollation("utf8mb4_0900_bin").IsRequired();
            entity.Property(action => action.RequestFingerprint).HasMaxLength(OrderPersistenceRules.RequestFingerprintMaxLength).IsRequired();
            entity.Property(action => action.ActorType).HasMaxLength(OrderPersistenceRules.ActorTypeMaxLength).IsRequired();
            entity.Property(action => action.ReasonCode).HasMaxLength(OrderPersistenceRules.ReasonCodeMaxLength);
            entity.Property(action => action.Note).HasMaxLength(OrderPersistenceRules.NoteMaxLength);
            entity.Property(action => action.CorrelationId).HasMaxLength(OrderPersistenceRules.CorrelationIdMaxLength).IsRequired();
            entity.HasIndex(action => new { action.OrderId, action.RequestKey }).IsUnique();
            entity.HasIndex(action => new { action.OrderId, action.OccurredAtUtc });
            entity.HasOne<OrderRecord>().WithMany().HasForeignKey(action => action.OrderId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<OrderStatusHistoryRecord>().WithMany().HasForeignKey(action => action.StatusHistoryId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OrderItemRecord>(entity =>
        {
            entity.ToTable("order_items", table => table.HasCheckConstraint("CK_order_items_quantity_positive", "Quantity > 0"));
            entity.HasKey(item => item.Id);
            entity.Property(item => item.ProductNameSnapshot).HasMaxLength(200).IsRequired();
            entity.Property(item => item.SkuSnapshot).HasMaxLength(100).IsRequired();
            entity.Property(item => item.Currency).HasMaxLength(3).IsRequired();
            entity.Property(item => item.UnitPrice).HasPrecision(18, 2);
            entity.Property(item => item.TaxAmount).HasPrecision(18, 2);
            entity.Property(item => item.DiscountAmount).HasPrecision(18, 2);
            entity.Property(item => item.LineTotal).HasPrecision(18, 2);
            // The target of the reservations' foreign key: a reservation has the order, product and quantity of its line.
            entity.HasAlternateKey(item => new { item.Id, item.OrderId, item.ProductId, item.Quantity });
            entity.HasIndex(item => item.OrderId);
            entity.HasIndex(item => item.ProductId);
            entity.HasOne<OrderRecord>().WithMany().HasForeignKey(item => item.OrderId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<ProductRecord>().WithMany().HasForeignKey(item => item.ProductId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OrderAddressRecord>(entity =>
        {
            entity.ToTable("order_addresses");
            entity.HasKey(address => address.Id);
            entity.Property(address => address.ContactName).HasMaxLength(200).IsRequired();
            entity.Property(address => address.ContactPhone).HasMaxLength(32).IsRequired();
            entity.Property(address => address.AddressLine1).HasMaxLength(300).IsRequired();
            entity.Property(address => address.AddressLine2).HasMaxLength(300);
            entity.Property(address => address.City).HasMaxLength(100).IsRequired();
            entity.Property(address => address.State).HasMaxLength(100).IsRequired();
            entity.Property(address => address.PostalCode).HasMaxLength(20).IsRequired();
            entity.Property(address => address.Country).HasMaxLength(2).IsRequired();
            entity.Property(address => address.Latitude).HasPrecision(9, 6);
            entity.Property(address => address.Longitude).HasPrecision(9, 6);
            entity.HasIndex(address => address.OrderId).IsUnique();
            entity.HasOne<OrderRecord>().WithMany().HasForeignKey(address => address.OrderId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<OrderStatusHistoryRecord>(entity =>
        {
            entity.ToTable("order_status_history");
            entity.HasKey(history => history.Id);
            entity.Property(history => history.Actor).HasMaxLength(100).IsRequired();
            entity.Property(history => history.Reason).HasMaxLength(1000);
            entity.HasIndex(history => new { history.OrderId, history.CreatedAtUtc });
            // Not a cascade: MySQL checks no privileges on the rows a cascade deletes, so deleting an order would delete its history.
            entity.HasOne<OrderRecord>().WithMany().HasForeignKey(history => history.OrderId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CustomerAddressRecord>(entity =>
        {
            entity.ToTable("customer_addresses");
            entity.HasKey(address => address.Id);
            entity.Property(address => address.Label).HasMaxLength(100).IsRequired();
            entity.Property(address => address.ContactName).HasMaxLength(200).IsRequired();
            entity.Property(address => address.ContactPhone).HasMaxLength(32).IsRequired();
            entity.Property(address => address.AddressLine1).HasMaxLength(300).IsRequired();
            entity.Property(address => address.AddressLine2).HasMaxLength(300);
            entity.Property(address => address.City).HasMaxLength(100).IsRequired();
            entity.Property(address => address.State).HasMaxLength(100).IsRequired();
            entity.Property(address => address.PostalCode).HasMaxLength(20).IsRequired();
            entity.Property(address => address.Country).HasMaxLength(2).IsRequired();
            entity.Property(address => address.Latitude).HasPrecision(9, 6);
            entity.Property(address => address.Longitude).HasPrecision(9, 6);
            entity.HasIndex(address => new { address.CustomerId, address.IsDefault, address.CreatedAtUtc });
            entity.HasIndex(address => address.DefaultForCustomerId).IsUnique();
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(address => address.CustomerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OrderIdempotencyRecord>(entity =>
        {
            entity.ToTable("order_idempotency_records");
            entity.HasKey(record => record.Id);
            entity.Property(record => record.Key).HasMaxLength(250).IsRequired();
            entity.Property(record => record.RequestFingerprint).HasMaxLength(64).IsRequired();
            entity.HasIndex(record => new { record.CustomerId, record.Key }).IsUnique();
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(record => record.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<OrderRecord>().WithMany().HasForeignKey(record => record.OrderId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<InboxRecord>(entity =>
        {
            entity.ToTable("inbox_messages");
            entity.HasKey(message => new { message.EventId, message.Consumer });
            entity.Property(message => message.Consumer).HasMaxLength(250);
        });

        modelBuilder.Entity<IdentityUserRecord>(entity =>
        {
            entity.ToTable("users");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.PhoneNormalized).HasMaxLength(32).IsRequired();
            entity.Property(x => x.PhoneLookupHash).HasMaxLength(128).IsRequired();
            entity.Property(x => x.DisplayName).HasMaxLength(200);
            entity.Property(x => x.CreatedBy).HasMaxLength(100);
            entity.Property(x => x.UpdatedBy).HasMaxLength(100);
            entity.HasIndex(x => x.PhoneNormalized).IsUnique();
            entity.HasIndex(x => x.PhoneLookupHash).IsUnique();
        });

        modelBuilder.Entity<IdentityCustomerProfileRecord>(entity =>
        {
            entity.ToTable("customer_profiles");
            entity.HasKey(x => x.UserId);
            entity.Property(x => x.Preferences).HasMaxLength(4000);
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<IdentityOtpChallengeRecord>(entity =>
        {
            entity.ToTable("otp_challenges");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.PhoneNormalized).HasMaxLength(32).IsRequired();
            entity.Property(x => x.CodeHash).HasMaxLength(512).IsRequired();
            entity.HasIndex(x => new { x.PhoneNormalized, x.CreatedAt });
            entity.HasIndex(x => new { x.State, x.ExpiresAt });
        });

        modelBuilder.Entity<IdentitySessionRecord>(entity =>
        {
            entity.ToTable("sessions");
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => new { x.UserId, x.State, x.LastSeenAt });
            entity.HasIndex(x => new { x.FamilyId, x.State });
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<IdentityRefreshTokenRecord>(entity =>
        {
            entity.ToTable("refresh_token_nodes");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TokenHash).HasMaxLength(128).IsRequired();
            entity.HasIndex(x => x.TokenHash).IsUnique();
            entity.HasIndex(x => new { x.FamilyId, x.ExpiresAt });
            entity.HasOne<IdentitySessionRecord>().WithMany().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<IdentityRoleRecord>(entity =>
        {
            entity.ToTable("roles");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Code).HasMaxLength(50).IsRequired();
            entity.Property(x => x.Description).HasMaxLength(200);
            entity.HasIndex(x => x.Code).IsUnique();
        });

        modelBuilder.Entity<IdentityUserRoleRecord>(entity =>
        {
            entity.ToTable("user_roles");
            entity.HasKey(x => new { x.UserId, x.RoleId });
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<IdentityRoleRecord>().WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Cascade);
        });

        // Admin username and password (one per account). Only the hash is stored; NormalizedUsername
        // (lower case) is unique, so usernames are unique without regard to case.
        modelBuilder.Entity<AdminPasswordCredentialRecord>(entity =>
        {
            entity.ToTable("admin_password_credentials");
            entity.HasKey(x => x.UserId);
            entity.Property(x => x.Username).HasMaxLength(64).IsRequired();
            entity.Property(x => x.NormalizedUsername).HasMaxLength(64).IsRequired();
            entity.Property(x => x.PasswordHash).HasMaxLength(256).IsRequired();
            entity.HasIndex(x => x.NormalizedUsername).IsUnique();
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AuthAuditEventRecord>(entity =>
        {
            entity.ToTable("auth_audit_events");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.EventType).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Outcome).HasMaxLength(50).IsRequired();
            entity.Property(x => x.Reason).HasMaxLength(100);
            entity.Property(x => x.CorrelationId).HasMaxLength(100).IsRequired();
            entity.Property(x => x.SafeMetadata).HasMaxLength(1000);
            entity.HasIndex(x => new { x.UserId, x.OccurredAt });
            entity.HasIndex(x => new { x.EventType, x.OccurredAt });
            entity.HasIndex(x => x.CorrelationId);
        });

        modelBuilder.Entity<PoojaShopRecord>(entity =>
        {
            // Dharma-operated shops have no owner; partner-operated shops always have one. The binary comparison
            // accepts only the exact spellings, whatever the column's collation.
            entity.ToTable("pooja_shops", table => table.HasCheckConstraint(
                ShopRules.OwnershipCheckConstraint,
                "(CAST(`OperatedBy` AS BINARY) = 'Dharma' AND `OwnerUserId` IS NULL) OR (CAST(`OperatedBy` AS BINARY) = 'Partner' AND `OwnerUserId` IS NOT NULL)"));
            entity.HasKey(shop => shop.Id);
            entity.Property(shop => shop.Name).HasMaxLength(ShopRules.NameMaxLength).IsRequired();
            entity.Property(shop => shop.OperatedBy).HasConversion<string>().HasMaxLength(ShopRules.OperatedByMaxLength).IsRequired();
            entity.Property(shop => shop.Description).HasMaxLength(ShopRules.DescriptionMaxLength);
            entity.Property(shop => shop.ContactPhone).HasMaxLength(ShopRules.ContactPhoneMaxLength);
            entity.Property(shop => shop.ContactEmail).HasMaxLength(ShopRules.ContactEmailMaxLength);
            entity.Property(shop => shop.City).HasMaxLength(ShopRules.CityMaxLength);
            entity.HasIndex(shop => shop.Name);
            entity.HasIndex(shop => shop.OwnerUserId);
            // Admin list filtered by operating model and status, ordered by name.
            entity.HasIndex(shop => new { shop.OperatedBy, shop.IsActive, shop.Name });
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(shop => shop.OwnerUserId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
            // Optimistic concurrency reuses the existing UpdatedAtUtc column (no version column).
            entity.Property(shop => shop.UpdatedAtUtc).IsConcurrencyToken();
        });

        modelBuilder.Entity<ProductCategoryRecord>(entity =>
        {
            entity.ToTable("product_categories");
            entity.HasKey(category => category.Id);
            entity.Property(category => category.Name).HasMaxLength(100).IsRequired();
            entity.Property(category => category.Description).HasMaxLength(500);
            entity.HasIndex(category => category.Name).IsUnique();
            entity.HasIndex(category => new { category.IsActive, category.SortOrder });
            // Optimistic concurrency reuses the existing UpdatedAtUtc column (no version column).
            entity.Property(category => category.UpdatedAtUtc).IsConcurrencyToken();
        });

        modelBuilder.Entity<ProductRecord>(entity =>
        {
            entity.ToTable("products");
            entity.HasKey(product => product.Id);
            entity.Property(product => product.Name).HasMaxLength(200).IsRequired();
            entity.Property(product => product.Description).HasMaxLength(2000);
            entity.Property(product => product.Sku).HasMaxLength(100).IsRequired();
            entity.Property(product => product.Currency).HasMaxLength(3).IsRequired();
            entity.Property(product => product.ImageUrl).HasMaxLength(500);
            entity.Property(product => product.Price).HasPrecision(18, 2);
            entity.Property(product => product.ApprovalStatus).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.HasIndex(product => new { product.PoojaShopId, product.Sku }).IsUnique();
            entity.HasIndex(product => new { product.CategoryId, product.IsActive, product.IsAvailable });
            entity.HasOne(product => product.Shop).WithMany().HasForeignKey(product => product.PoojaShopId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(product => product.Category).WithMany().HasForeignKey(product => product.CategoryId).OnDelete(DeleteBehavior.Restrict);
            // Optimistic concurrency reuses the existing UpdatedAtUtc column (no version column).
            entity.Property(product => product.UpdatedAtUtc).IsConcurrencyToken();
        });

        modelBuilder.Entity<InventoryItemRecord>(entity =>
        {
            entity.ToTable("inventory_items", table =>
            {
                table.HasCheckConstraint(InventoryRules.ItemQuantitiesConstraint,
                    "`OnHandQuantity` >= 0 AND `ReservedQuantity` >= 0 AND `ReservedQuantity` <= `OnHandQuantity`");
                table.HasCheckConstraint(InventoryRules.ItemThresholdConstraint, "`LowStockThreshold` IS NULL OR `LowStockThreshold` >= 0");
                // The binary comparison accepts only the exact spellings, as for pooja_shops.OperatedBy.
                table.HasCheckConstraint(InventoryRules.ItemUnitConstraint, "CAST(`Unit` AS BINARY) = 'Piece' OR CAST(`Unit` AS BINARY) = 'Pack'");
            });
            entity.HasKey(item => item.ProductId);
            entity.Property(item => item.Unit).HasConversion<string>().HasMaxLength(InventoryRules.UnitMaxLength).IsRequired();
            entity.HasOne<ProductRecord>().WithOne().HasForeignKey<InventoryItemRecord>(item => item.ProductId).OnDelete(DeleteBehavior.Restrict);
            // No concurrency token, unlike products and shops: inventory operations lock this row first (decision T4).
        });

        modelBuilder.Entity<InventoryMovementRecord>(entity =>
        {
            entity.ToTable("inventory_movements", table =>
            {
                table.HasCheckConstraint(InventoryRules.MovementArithmeticConstraint, "`OnHandBefore` + `OnHandDelta` = `OnHandAfter`");
                table.HasCheckConstraint(InventoryRules.MovementQuantitiesConstraint,
                    "`OnHandBefore` >= 0 AND `OnHandAfter` >= 0 AND `ReservedAfter` >= 0 AND `ReservedAfter` <= `OnHandAfter`");
                // Only the opening stock (movement number 1) may change nothing.
                table.HasCheckConstraint(InventoryRules.MovementNotEmptyConstraint, "`OnHandDelta` <> 0 OR `ReservedDelta` <> 0 OR `MovementNumber` = 1");
                // What each order movement does, and that no other movement changes reserved units. IS NOT NULL comes first on purpose:
                // MySQL accepts a check whose result is null.
                table.HasCheckConstraint(InventoryRules.MovementOrderStockConstraint,
                    // IS TRUE: MySQL accepts only an expression that is boolean by its syntax (error 3812), and a bare CASE is not.
                    "(CASE " +
                    "WHEN CAST(`Type` AS BINARY) = 'Reserved' THEN `OrderId` IS NOT NULL AND `OrderQuantity` IS NOT NULL AND `OrderQuantity` > 0 " +
                    "AND `OnHandDelta` = 0 AND `ReservedDelta` = `OrderQuantity` " +
                    "WHEN CAST(`Type` AS BINARY) = 'Released' THEN `OrderId` IS NOT NULL AND `OrderQuantity` IS NOT NULL AND `OrderQuantity` > 0 " +
                    "AND `OnHandDelta` = 0 AND `ReservedDelta` = -`OrderQuantity` " +
                    "WHEN CAST(`Type` AS BINARY) = 'Dispatched' THEN `OrderId` IS NOT NULL AND `OrderQuantity` IS NOT NULL AND `OrderQuantity` > 0 " +
                    "AND `OnHandDelta` = -`OrderQuantity` AND `ReservedDelta` = -`OrderQuantity` " +
                    "ELSE `OrderId` IS NULL AND `OrderQuantity` IS NULL AND `ReservedDelta` = 0 END) IS TRUE");
            });
            entity.HasKey(movement => movement.Id);
            entity.Property(movement => movement.Type).HasConversion<string>().HasMaxLength(InventoryRules.MovementTypeMaxLength).IsRequired();
            entity.Property(movement => movement.ReasonCode).HasMaxLength(InventoryRules.ReasonCodeMaxLength);
            entity.Property(movement => movement.ReferenceNumber).HasMaxLength(InventoryRules.ReferenceNumberMaxLength);
            entity.Property(movement => movement.Note).HasMaxLength(InventoryRules.NoteMaxLength);
            entity.Property(movement => movement.ActorType).HasConversion<string>().HasMaxLength(InventoryRules.ActorTypeMaxLength).IsRequired();
            // Keys are compared exactly: the default collation would treat "a1" and "A1" as the same request.
            entity.Property(movement => movement.RequestKey).HasMaxLength(InventoryRules.RequestKeyMaxLength).UseCollation("utf8mb4_0900_bin").IsRequired();
            entity.Property(movement => movement.RequestFingerprint).HasMaxLength(InventoryRules.RequestFingerprintMaxLength).IsRequired();
            entity.Property(movement => movement.CorrelationId).HasMaxLength(InventoryRules.CorrelationIdMaxLength).IsRequired();
            entity.HasIndex(movement => new { movement.ProductId, movement.MovementNumber }).IsUnique();
            entity.HasIndex(movement => new { movement.ProductId, movement.RequestKey, movement.RequestLine }).IsUnique();
            entity.HasIndex(movement => new { movement.ShopId, movement.OccurredAtUtc });
            entity.HasOne<InventoryItemRecord>().WithMany().HasForeignKey(movement => movement.ProductId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PoojaShopRecord>().WithMany().HasForeignKey(movement => movement.ShopId).OnDelete(DeleteBehavior.Restrict);
            // Release and dispatch have the same phase, so the unique index below lets a reservation end in one way only, whatever
            // the request keys are (doc 28-B §5).
            entity.Property(movement => movement.OrderStockPhase).HasColumnType("tinyint").HasComputedColumnSql(
                "CASE WHEN CAST(`Type` AS BINARY) = 'Reserved' THEN 1 WHEN CAST(`Type` AS BINARY) IN ('Released', 'Dispatched') THEN 2 END", stored: true);
            entity.HasIndex(movement => new { movement.OrderId, movement.ProductId, movement.OrderStockPhase }).IsUnique();
            entity.HasIndex(movement => new { movement.OrderId, movement.ProductId, movement.OrderQuantity });
            // MySQL does not check this key while OrderId is null; the check constraint decides when it may be.
            entity.HasOne<InventoryReservationRecord>().WithMany()
                .HasForeignKey(movement => new { movement.OrderId, movement.ProductId, movement.OrderQuantity })
                .HasPrincipalKey(reservation => new { reservation.OrderId, reservation.ProductId, reservation.Quantity })
                .HasConstraintName("FK_inventory_movements_inventory_reservations_Order").OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<InventoryReservationRecord>(entity =>
        {
            entity.ToTable("inventory_reservations", table => table.HasCheckConstraint(InventoryRules.ReservationQuantityConstraint, "`Quantity` > 0"));
            entity.HasKey(reservation => reservation.OrderItemId);
            entity.Property(reservation => reservation.OrderItemId).ValueGeneratedNever();
            entity.HasAlternateKey(reservation => new { reservation.OrderId, reservation.ProductId, reservation.Quantity });
            entity.HasIndex(reservation => new { reservation.OrderId, reservation.ProductId }).IsUnique();
            entity.HasIndex(reservation => new { reservation.OrderItemId, reservation.OrderId, reservation.ProductId, reservation.Quantity }).IsUnique()
                .HasDatabaseName("IX_inventory_reservations_Line");
            entity.HasIndex(reservation => reservation.ProductId);
            entity.HasOne<OrderItemRecord>().WithOne()
                .HasForeignKey<InventoryReservationRecord>(reservation => new { reservation.OrderItemId, reservation.OrderId, reservation.ProductId, reservation.Quantity })
                .HasPrincipalKey<OrderItemRecord>(item => new { item.Id, item.OrderId, item.ProductId, item.Quantity })
                .HasConstraintName("FK_inventory_reservations_order_items_Line").OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<OrderRecord>().WithMany().HasForeignKey(reservation => reservation.OrderId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<InventoryItemRecord>().WithMany().HasForeignKey(reservation => reservation.ProductId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<InventoryStockCountRecord>(entity =>
        {
            entity.ToTable("inventory_stock_counts", table =>
            {
                // A count sets the units on hand and leaves the reserved ones alone, so they have to fit both numbers.
                table.HasCheckConstraint(InventoryRules.StockCountQuantitiesConstraint,
                    "`ExpectedQuantity` >= 0 AND `CountedQuantity` >= 0 AND `ReservedQuantity` >= 0 AND `ReservedQuantity` <= `ExpectedQuantity` AND `ReservedQuantity` <= `CountedQuantity`");
                // Both directions: no movement without a difference, and no difference without its movement.
                table.HasCheckConstraint(InventoryRules.StockCountMovementConstraint, "(`MovementId` IS NULL) = (`CountedQuantity` = `ExpectedQuantity`)");
            });
            entity.HasKey(count => count.Id);
            entity.Property(count => count.Note).HasMaxLength(InventoryRules.NoteMaxLength);
            entity.Property(count => count.ActorType).HasConversion<string>().HasMaxLength(InventoryRules.ActorTypeMaxLength).IsRequired();
            // Compared exactly, as in the ledger.
            entity.Property(count => count.RequestKey).HasMaxLength(InventoryRules.RequestKeyMaxLength).UseCollation("utf8mb4_0900_bin").IsRequired();
            entity.Property(count => count.RequestFingerprint).HasMaxLength(InventoryRules.RequestFingerprintMaxLength).IsRequired();
            entity.Property(count => count.CorrelationId).HasMaxLength(InventoryRules.CorrelationIdMaxLength).IsRequired();
            entity.HasIndex(count => new { count.ProductId, count.RequestKey }).IsUnique();
            entity.HasIndex(count => new { count.ShopId, count.OccurredAtUtc });
            entity.HasOne<InventoryItemRecord>().WithMany().HasForeignKey(count => count.ProductId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PoojaShopRecord>().WithMany().HasForeignKey(count => count.ShopId).OnDelete(DeleteBehavior.Restrict);
            // A movement belongs to at most one count.
            entity.HasIndex(count => count.MovementId).IsUnique();
            // With the product and the shop, so a count cannot refer to a movement of another product or shop. MySQL does not
            // check this key while MovementId is null: the shop of a count without a difference is checked by the application.
            entity.HasOne<InventoryMovementRecord>().WithOne()
                .HasForeignKey<InventoryStockCountRecord>(count => new { count.MovementId, count.ProductId, count.ShopId })
                .HasPrincipalKey<InventoryMovementRecord>(movement => new { movement.Id, movement.ProductId, movement.ShopId })
                .HasConstraintName("FK_inventory_stock_counts_inventory_movements_Movement").OnDelete(DeleteBehavior.Restrict);
        });

        // Store the language list as a single delimited column. Keeps the discovery slice simple while
        // remaining queryable by name. A pipe delimiter avoids collisions with language names.
        var languagesConverter = new ValueConverter<List<string>, string>(
            languages => string.Join('|', languages),
            value => string.IsNullOrEmpty(value) ? new List<string>() : value.Split('|', StringSplitOptions.RemoveEmptyEntries).ToList());
        var languagesComparer = new ValueComparer<List<string>>(
            (left, right) => (left ?? new List<string>()).SequenceEqual(right ?? new List<string>()),
            list => list.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
            list => list.ToList());

        modelBuilder.Entity<PanditRecord>(entity =>
        {
            entity.ToTable("pandits");
            entity.HasKey(pandit => pandit.Id);
            entity.Property(pandit => pandit.DisplayName).HasMaxLength(200).IsRequired();
            entity.Property(pandit => pandit.ImageUrl).HasMaxLength(500);
            entity.Property(pandit => pandit.ShortDescription).HasMaxLength(2000);
            entity.Property(pandit => pandit.City).HasMaxLength(100).IsRequired();
            entity.Property(pandit => pandit.State).HasMaxLength(100).IsRequired();
            entity.Property(pandit => pandit.Languages).HasMaxLength(500).HasConversion(languagesConverter, languagesComparer);
            entity.Property(pandit => pandit.Rating).HasPrecision(3, 2);
            // Discovery filters: browse active pandits by location and availability.
            entity.HasIndex(pandit => new { pandit.IsActive, pandit.City, pandit.IsAvailable });
            entity.HasIndex(pandit => new { pandit.IsActive, pandit.State });
        });

        modelBuilder.Entity<PanditServiceRecord>(entity =>
        {
            entity.ToTable("pandit_services");
            entity.HasKey(service => service.Id);
            entity.Property(service => service.Name).HasMaxLength(200).IsRequired();
            entity.Property(service => service.Description).HasMaxLength(2000);
            entity.Property(service => service.Currency).HasMaxLength(3).IsRequired();
            entity.Property(service => service.Price).HasPrecision(18, 2);
            entity.HasIndex(service => new { service.PanditId, service.IsActive });
            // Restrict delete so a Pandit that is (later) referenced by bookings cannot be removed in a
            // way that orphans historical service snapshots.
            entity.HasOne(service => service.Pandit).WithMany().HasForeignKey(service => service.PanditId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<BookingSlotRecord>(entity =>
        {
            entity.ToTable("booking_slots");
            entity.HasKey(slot => slot.Id);
            entity.Property(slot => slot.Status).IsRequired();
            // Primary availability lookup: slots for a pandit+service ordered by start time.
            entity.HasIndex(slot => new { slot.PanditId, slot.ServiceId, slot.StartAtUtc });
            entity.HasIndex(slot => new { slot.ServiceId, slot.Status });
            // Restrict delete so slots cannot orphan, and future bookings referencing a slot stay safe.
            entity.HasOne(slot => slot.Pandit).WithMany().HasForeignKey(slot => slot.PanditId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(slot => slot.Service).WithMany().HasForeignKey(slot => slot.ServiceId).OnDelete(DeleteBehavior.Restrict);
        });

        FoodPartnerModel.Configure(modelBuilder);
        FoodMenuModel.Configure(modelBuilder);
        FoodCartModel.Configure(modelBuilder);
        FoodQuoteModel.Configure(modelBuilder);
        FoodOrderModel.Configure(modelBuilder);
        FoodPaymentModel.Configure(modelBuilder);
        PanditProviderModel.Configure(modelBuilder);
        PanditScheduleModel.Configure(modelBuilder);
        PoojaCatalogueModel.Configure(modelBuilder);
        PoojaBookingModel.Configure(modelBuilder);
    }
}

public sealed class OutboxRecord
{
    public Guid Id { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public string? IdempotencyKey { get; set; }
    /// <summary>How often somebody has tried to hand it over.</summary>
    public int Attempts { get; set; }
    /// <summary>Null: never again, because it was handed over or given up.</summary>
    public DateTimeOffset? NextAttemptAtUtc { get; set; }
    /// <summary>A code or the type of the error, never its message.</summary>
    public string? LastError { get; set; }
}

public sealed class InboxRecord
{
    public Guid EventId { get; set; }
    public string Consumer { get; set; } = string.Empty;
    public DateTimeOffset ProcessedAt { get; set; }
}

public sealed class PoojaShopRecord
{
    public Guid Id { get; set; }
    /// <summary>Who runs the shop. Existing rows were migrated as Partner, except the seed shop (Dharma).</summary>
    public Dharma.PoojaSamagri.Application.ShopOperatedBy OperatedBy { get; set; } = Dharma.PoojaSamagri.Application.ShopOperatedBy.Partner;
    /// <summary>The partner owner; null for a Dharma-operated shop.</summary>
    public Guid? OwnerUserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? ContactPhone { get; set; }
    public string? ContactEmail { get; set; }
    public string? City { get; set; }
    public bool IsActive { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public sealed class ProductCategoryRecord
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int SortOrder { get; set; }
    public bool IsActive { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public sealed class ProductRecord
{
    public Guid Id { get; set; }
    public Guid PoojaShopId { get; set; }
    public Guid CategoryId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public decimal Price { get; set; }
    public string Currency { get; set; } = "INR";
    public string Sku { get; set; } = string.Empty;
    public string? ImageUrl { get; set; }
    public bool IsActive { get; set; }
    public bool IsAvailable { get; set; }
    /// <summary>Moderation state; customers see Approved products only. Existing rows were migrated as Approved.</summary>
    public Dharma.PoojaSamagri.Application.ProductApprovalStatus ApprovalStatus { get; set; } = Dharma.PoojaSamagri.Application.ProductApprovalStatus.Approved;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public PoojaShopRecord Shop { get; set; } = null!;
    public ProductCategoryRecord Category { get; set; } = null!;
}
