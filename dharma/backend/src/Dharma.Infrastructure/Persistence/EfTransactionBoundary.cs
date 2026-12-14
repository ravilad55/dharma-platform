using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace Dharma.Infrastructure.Persistence;

public sealed class EfTransactionBoundary(DharmaDbContext dbContext) : ITransactionBoundary
{
    public async Task ExecuteAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken = default)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await action(cancellationToken);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        // Translated so application services can react without depending on EF Core. Any other
        // database error propagates unchanged. The transaction is rolled back on dispose.
        catch (DbUpdateConcurrencyException exception)
        {
            throw new ConcurrencyConflictException("The row was changed by another request.", exception);
        }
        catch (DbUpdateException exception) when (exception.InnerException is MySqlException { ErrorCode: MySqlErrorCode.DuplicateKeyEntry })
        {
            throw new DuplicateKeyException("A unique value is already in use.", exception);
        }

        await transaction.CommitAsync(cancellationToken);
    }
}
