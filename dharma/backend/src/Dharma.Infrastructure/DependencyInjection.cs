using Dharma.Infrastructure.Auditing;
using Dharma.Infrastructure.Media;
using Dharma.Infrastructure.Messaging;
using Dharma.Infrastructure.Persistence;
using Dharma.Infrastructure.Redis;
using Dharma.Booking.Application;
using Dharma.Identity.Application;
using Dharma.Identity.Infrastructure;
using Dharma.Pandit.Application;
using Dharma.PoojaSamagri.Application;
using Dharma.Order.Application;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Dharma.Customer.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StackExchange.Redis;

namespace Dharma.Infrastructure;

public static class DependencyInjection
{
    private static readonly string[] RequiredKeys = ["ConnectionStrings:Default", "Redis:ConnectionString"];

    public static IServiceCollection AddDharmaInfrastructure(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        EnsureRequiredConfiguration(configuration, environment);
        services.AddIdentityInfrastructure(configuration, environment);
        // Without MySQL, audit records stay in memory; with MySQL they go to admin_audit_events (below).
        services.AddSingleton<InMemoryAdminAuditTrail>();
        services.AddSingleton<IAdminAuditTrail>(sp => sp.GetRequiredService<InMemoryAdminAuditTrail>());
        services.AddScoped<ICatalogQueryService, PoojaSamagriCatalogQueryService>();
        services.AddScoped<IShopStore, EfShopStore>();
        services.AddScoped<ShopAccessService>();
        services.AddScoped<IShopAccessService>(sp => sp.GetRequiredService<ShopAccessService>());
        services.AddScoped<IShopOwnershipQuery>(sp => sp.GetRequiredService<ShopAccessService>());
        services.AddScoped<AuditedCatalogOperation>();
        services.AddScoped<ICategoryAdminStore, EfCategoryAdminStore>();
        services.AddScoped<ICategoryAdministrationService, CategoryAdministrationService>();
        services.AddScoped<IProductAdminStore, EfProductAdminStore>();
        services.AddScoped<IProductAdministrationService, ProductAdministrationService>();
        services.AddScoped<IShopAdministrationService, ShopAdministrationService>();
        services.AddScoped<IInventoryStore, EfInventoryStore>();
        services.AddScoped<InventoryTransactionRunner>();
        services.AddScoped<IInventoryAdministrationService, InventoryAdministrationService>();
        services.AddScoped<IInventoryReadStore, EfInventoryReadStore>();
        services.AddScoped<IInventoryQueryService, InventoryQueryService>();
        services.AddScoped<TransactionLockRegistry>();
        services.AddScoped<IOrderInventoryStore, EfOrderInventoryStore>();
        services.AddScoped<IOrderInventory, OrderInventoryService>();
        AddProductImageStorage(services, configuration, environment);
        services.AddScoped<IPanditQueryService, EfPanditQueryService>();
        services.AddScoped<IAvailabilityQueryService, EfAvailabilityQueryService>();
        // Providers of Pandits. Only the admin API has endpoints for them.
        services.AddScoped<IPanditStore, EfPanditStore>();
        services.AddScoped<IPanditTransactions, EfPanditTransactions>();
        services.AddScoped<IPanditAdministrationService, PanditAdministrationService>();
        services.AddScoped<IPanditPartnerService, PanditPartnerService>();
        // The schedules of Pandits.
        services.AddScoped<IPanditScheduleStore, EfPanditScheduleStore>();
        services.AddScoped<IPanditReservedTimes, EfPanditReservedTimes>();
        services.AddScoped<IPanditScheduleAdministration, PanditScheduleService>();
        services.AddScoped<IOwnPanditSchedule, PanditScheduleService>();
        // Free times: Dharma.Api asks for customers, the admin API checks one Pandit for administrators.
        services.AddScoped<IPanditAvailability, PanditAvailabilityService>();
        services.AddScoped<IPanditScheduleCheck, PanditAvailabilityService>();
        // Bookings of Poojas. They ask the Pandit module only through ICeremonyPlanner.
        services.AddSingleton(PoojaBookingSwitch.From(configuration[PoojaBookingSwitch.Setting]));
        services.AddScoped<IPanditTimeCheck, PanditAvailabilityService>();
        services.AddScoped<ICeremonyPlanner, CeremonyPlanner>();
        services.AddScoped<IBookingStore, EfBookingStore>();
        services.AddScoped<IBookingTransactions, EfBookingTransactions>();
        services.AddScoped<ICustomerBookings, BookingService>();
        services.AddScoped<IPanditBookings, BookingService>();
        services.AddScoped<IBookingAdministration, BookingService>();
        services.AddScoped<IBookingExpiry, BookingService>();
        // The catalogue of Poojas: the admin API writes it, the customer API reads what is published.
        services.AddScoped<IPoojaStore, EfPoojaStore>();
        services.AddScoped<IRetailProductReferences, EfRetailProductReferences>();
        services.AddScoped<IPoojaAdministrationService, PoojaAdministrationService>();
        services.AddScoped<IPoojaCatalogue, EfPoojaCatalogue>();
        // Fail closed, as food: customers get nothing of it outside Development and Test unless somebody turns it on, and that needs the approval of the product owner.
        services.AddSingleton(new PoojaCatalogueSwitch(configuration.GetValue<bool?>("PoojaCatalogue:Enabled") ?? (environment.IsDevelopment() || environment.IsEnvironment("Test"))));
        services.AddScoped<ICartService, CartService>();
        services.AddScoped<ICartStore, EfCartStore>();
        services.AddScoped<ICartChangeStore, EfCartChangeStore>();
        services.AddScoped<IOrderCartRevalidationStore, EfCartStore>();
        services.AddScoped<IOrderCartRevalidationService, OrderCartRevalidationService>();
        services.AddScoped<IOrderCheckoutStore, EfOrderCheckoutStore>();
        services.AddScoped<IOrderAddressSnapshotSource, EfOrderCheckoutStore>();
        services.AddScoped<IOrderCheckoutService, OrderCheckoutService>();
        services.AddScoped<IOrderHistoryStore, EfOrderHistoryStore>();
        services.AddScoped<IOrderHistoryService, OrderHistoryService>();
        services.AddScoped<IOrderActionStore, EfOrderActionStore>();
        services.AddScoped<IStaffOrderReadStore, EfStaffOrderReadStore>();
        services.AddScoped<IStaffOrderQueryService, StaffOrderQueryService>();
        services.AddScoped<IOrderActionService, OrderActionService>();
        // The worker that calls it runs only in Dharma.Api (doc 28-B §9).
        services.AddScoped<IReservationExpiryStore, EfReservationExpiryStore>();
        services.AddScoped<IReservationExpiryService, ReservationExpiryService>();
        // Food partners (doc 29 §11 to §13). Only the admin API has endpoints for them.
        services.AddScoped<PartnerLockOrder>();
        services.AddScoped<IFoodStore, EfFoodStore>();
        services.AddScoped<IFoodTransactions, EfFoodTransactions>();
        services.AddScoped<IFoodBusinessService, FoodBusinessService>();
        services.AddScoped<IFoodMemberService, FoodMemberService>();
        services.AddScoped<IFoodOutletService, FoodOutletService>();
        services.AddScoped<IFoodPartnerService, FoodPartnerService>();
        services.AddScoped<IFoodMenuStore, EfFoodMenuStore>();
        services.AddScoped<IFoodMenuReader, EfFoodMenuReader>();
        services.AddScoped<IFoodMenuService, FoodMenuService>();
        // What the public sees of them (doc 31). Reading only; only Dharma.Api has endpoints for it.
        services.AddScoped<EfFoodCatalogueReader>();
        services.AddSingleton<IFoodCatalogueSource, CachedFoodCatalogueSource>();
        services.AddScoped<IFoodCatalogue, FoodCatalogue>();
        // The food cart of customers (doc 32). Only Dharma.Api has endpoints for it.
        services.AddScoped<IFoodOutletReader>(sp => sp.GetRequiredService<EfFoodCatalogueReader>());
        services.AddScoped<IFoodCartStore, EfFoodCartStore>();
        services.AddScoped<IFoodCartTransactions, EfFoodCartTransactions>();
        services.AddScoped<IFoodCartService, FoodCartService>();
        // The checkout of the food cart (doc 33). Only Dharma.Api has endpoints for it.
        services.AddScoped<IFoodQuoteStore, EfFoodQuoteStore>();
        services.AddScoped<IFoodCustomerReader, EfFoodCustomerReader>();
        services.AddSingleton<IFoodTaxCalculator, TaxesIncludedInPrices>();
        services.AddScoped<IFoodCheckoutService, FoodCheckoutService>();
        // Food orders (doc 34). Only Dharma.Api has endpoints for them.
        services.AddScoped<IFoodOrderStore, EfFoodOrderStore>();
        services.AddScoped<IFoodOrderService, FoodOrderService>();
        // The same orders for their outlet (doc 38): Dharma.Admin.Api has the endpoints, Dharma.Api ends what nobody accepts and hands over the notices.
        services.AddScoped<IFoodPartnerOrderStore, EfFoodPartnerOrderStore>();
        services.AddScoped<IFoodPartnerOrderService, FoodPartnerOrderService>();
        services.AddScoped<IFoodOrderExpiry, FoodOrderExpiry>();
        services.AddScoped<IFoodNoticeDispatcher, FoodNoticeDispatcher>();
        // Their online payments (doc 35). No provider is chosen, so no IPaymentGateway is registered, and online payment is not available.
        services.AddSingleton<FoodPaymentGateways>();
        services.AddSingleton<IFoodPaymentLog, FoodPaymentLog>();
        services.AddScoped<IFoodPaymentStore, EfFoodPaymentStore>();
        services.AddScoped<IFoodPaymentService, FoodPaymentService>();
        // Fail closed: Production takes no food order unless somebody turns it on, and that needs phase 5 and the approval of the product owner.
        services.AddSingleton(new FoodOrdering(configuration.GetValue<bool?>("FoodOrdering:Enabled") ?? (environment.IsDevelopment() || environment.IsEnvironment("Test"))) { AcceptanceTime = AcceptanceTimeOf(configuration) });
        services.AddSingleton<IFoodImageProcessor, FoodImageProcessor>();
        services.AddSingleton(FoodImageStorageFactory.Create(configuration, environment));
        services.AddScoped<IAddressService, AddressService>();
        services.AddScoped<IAddressStore, EfAddressStore>();
        var connectionString = configuration.GetConnectionString("Default");
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            services.AddDbContext<DharmaDbContext>(options =>
                options.UseMySql(connectionString, ServerVersion.AutoDetect(connectionString)));
            services.AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<DharmaDbContext>());
            services.AddScoped<ITransactionBoundary, EfTransactionBoundary>();
            services.AddScoped<IOutboxStore, EfOutboxStore>();
            services.AddScoped<IEventPublisher, JsonEventPublisher>();
            services.AddScoped<IIdentityStore, EfIdentityStore>();
            // With the database only: the sign-in works without it on a host that has none, and then admits nobody by a membership.
            services.AddScoped<IPartnerMembers, EfPartnerMembers>();
            services.AddScoped<IPasswordCredentialStore, EfPasswordCredentialStore>();
            services.AddScoped<IAuditPublisher, EfAuditPublisher>();
            services.AddScoped<IRoleAdministrationStore, EfRoleAdministrationStore>();
            services.AddScoped<IAdminAuditTrail, EfAdminAuditTrail>();
            // Reads the migration history and reports a schema that is behind. It never changes one.
            services.AddSingleton<DatabaseSchemaState>();
            services.AddHealthChecks().AddCheck<DatabaseSchemaHealthCheck>(DatabaseSchemaHealthCheck.Name);
        }

        // Always there: without Redis it refuses instead of letting everything through.
        services.AddSingleton<IRequestBudgets, RedisRequestBudgets>();
        var redisConnection = configuration["Redis:ConnectionString"];
        if (!string.IsNullOrWhiteSpace(redisConnection))
        {
            services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(redisConnection));
            services.AddSingleton<ICache, RedisCache>();
            services.AddSingleton<IDistributedLock, RedisDistributedLock>();
            services.AddSingleton<IAuthRateLimiter, RedisAuthRateLimiter>();
        }

        return services;
    }

    private static void AddProductImageStorage(IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.AddScoped<ICustomerProductImageService, CustomerProductImageService>();
        services.AddSingleton(ProductImageStorageFactory.Create(configuration, environment));
    }

    /// <summary><c>FoodOrdering:AcceptanceMinutes</c>, for the whole system (doc 38 §4).</summary>
    private static TimeSpan AcceptanceTimeOf(IConfiguration configuration)
    {
        const int longest = 120;
        if (configuration.GetValue<int?>("FoodOrdering:AcceptanceMinutes") is not { } minutes) return FoodOrderLifecycle.DefaultAcceptanceTime;
        return minutes is >= 1 and <= longest ? TimeSpan.FromMinutes(minutes) : throw new InvalidOperationException($"FoodOrdering:AcceptanceMinutes must be from 1 to {longest}.");
    }

    // Without these settings the registrations above fall back to in-memory persistence and no-op
    // locking and rate limiting, which is acceptable only for local development and tests.
    private static void EnsureRequiredConfiguration(IConfiguration configuration, IHostEnvironment environment)
    {
        if (environment.IsDevelopment() || environment.IsEnvironment("Test"))
            return;

        var missing = RequiredKeys
            .Where(key => string.IsNullOrWhiteSpace(configuration[key]))
            .ToArray();
        if (missing.Length > 0)
            throw new InvalidOperationException($"Missing required configuration for the {environment.EnvironmentName} environment: {string.Join(", ", missing)}.");
    }

}
