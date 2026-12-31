using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

/// <inheritdoc cref="IRetailProductReferences"/>
internal sealed class EfRetailProductReferences(DharmaDbContext dbContext) : IRetailProductReferences
{
    public async Task<IReadOnlyDictionary<Guid, RetailProductReference>> FindAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(productIds);
        if (productIds.Count == 0) return new Dictionary<Guid, RetailProductReference>();
        // The same conditions as in PoojaSamagriCatalogQueryService; a test compares the two.
        return await dbContext.Products.AsNoTracking().Where(product => productIds.Contains(product.Id))
            .Select(product => new RetailProductReference(product.Id, product.Name, product.Shop.Name,
                product.IsActive && product.IsAvailable && product.ApprovalStatus == ProductApprovalStatus.Approved && product.Category.IsActive && product.Shop.IsActive))
            .ToDictionaryAsync(product => product.Id, cancellationToken);
    }
}
