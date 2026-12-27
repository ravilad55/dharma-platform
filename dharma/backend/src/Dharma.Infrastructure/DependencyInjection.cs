using Dharma.Infrastructure.Auditing;
using Dharma.Infrastructure.Media;
using Dharma.Infrastructure.Messaging;
using Dharma.Infrastructure.Persistence;
using Dharma.Infrastructure.Redis;
using Dharma.Identity.Application;
using Dharma.Identity.Infrastructure;
using Dharma.Pandit.Application;
using Dharma.PoojaSamagri.Application;
using Dharma.Order.Application;
using Dharma.Restaurant.Application;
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
