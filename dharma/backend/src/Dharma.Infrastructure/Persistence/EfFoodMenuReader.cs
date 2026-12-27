using System.Data;
using Dharma.Restaurant.Application;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Infrastructure.Persistence;

/// <summary>Several queries see one moment only in a transaction of this isolation level. It takes no locks.</summary>
internal sealed class EfFoodMenuReader(IFoodMenuStore store, ITransactionBoundary transactions) : IFoodMenuReader
{
    public static readonly TransactionSettings Settings = new(IsolationLevel.RepeatableRead, LockWaitSeconds: 5);

    public Task<FoodMenu?> ReadMenuAsync(Guid outletId, CancellationToken cancellationToken) => ReadAsync(ct => store.GetMenuAsync(outletId, ct), cancellationToken);

    public Task<FoodMenuItem?> ReadItemAsync(Guid outletId, Guid itemId, CancellationToken cancellationToken) => ReadAsync(ct => store.FindItemAsync(outletId, itemId, ct), cancellationToken);

    private async Task<T?> ReadAsync<T>(Func<CancellationToken, Task<T?>> read, CancellationToken cancellationToken) where T : class
    {
        T? result = null;
        await transactions.ExecuteAsync(async ct => result = await read(ct), Settings, cancellationToken);
        return result;
    }
}
