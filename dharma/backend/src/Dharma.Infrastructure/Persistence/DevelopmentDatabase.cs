using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Dharma.Infrastructure.Persistence;

public static class DevelopmentDatabase
{
    /// <summary>
    /// Development only: applies pending migrations and seeds the development catalog and pandits.
    /// Called by the customer API at startup (unchanged behaviour); the admin API never migrates.
    /// </summary>
    public static async Task MigrateAndSeedDevelopmentDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using (var scope = services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<DharmaDbContext>();
            await dbContext.Database.MigrateAsync(cancellationToken);
        }

        await services.SeedDevelopmentCatalogAsync(cancellationToken);
        await services.SeedDevelopmentPanditsAsync(cancellationToken);
    }
}
