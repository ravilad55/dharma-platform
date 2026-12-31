namespace Dharma.SharedKernel.Abstractions;

/// <summary>What another module may know about a product of the Pooja Samagri shop. Price and stock are deliberately missing: whoever needs them asks the shop at that moment.</summary>
/// <param name="Id">The product.</param>
/// <param name="Name">Its present name.</param>
/// <param name="ShopName">Who sells it.</param>
/// <param name="IsVisibleToCustomers">Whether customers find it in the shop now. It says nothing about stock.</param>
public sealed record RetailProductReference(Guid Id, string Name, string ShopName, bool IsVisibleToCustomers);

/// <summary>Reading only, so that other modules can refer to a product without knowing the tables of the shop.</summary>
public interface IRetailProductReferences
{
    /// <summary>Those of <paramref name="productIds"/> that exist; unknown ids are left out. One read, however many ids are given.</summary>
    Task<IReadOnlyDictionary<Guid, RetailProductReference>> FindAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default);
}
