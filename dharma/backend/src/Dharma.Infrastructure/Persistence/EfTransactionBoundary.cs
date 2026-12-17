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
        await SaveAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task ExecuteAsync(Func<CancellationToken, Task> action, TransactionSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(settings);
        var transaction = await dbContext.Database.BeginTransactionAsync(settings.IsolationLevel, cancellationToken);
        var committing = false;
        try
        {
            // Both settings end with this transaction's connection: MySqlConnector resets the session before the pool reuses it.
            await dbContext.Database.ExecuteSqlAsync($"SET SESSION innodb_lock_wait_timeout = {settings.LockWaitSeconds}", cancellationToken);
            await action(cancellationToken);
            await SaveAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            committing = true;
            await transaction.CommitAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            // Explicit, because after a lock timeout MySQL has undone only the last statement.
            await IgnoreErrorsAsync(() => new ValueTask(transaction.RollbackAsync(CancellationToken.None)));
            if (committing) throw new CommitOutcomeUnknownException("The database did not confirm the commit.", exception);
            if (IsLockConflict(exception)) throw new LockConflictException("Another transaction held a lock that this one needed.", exception);
            throw;
        }
        finally
        {
            await IgnoreErrorsAsync(transaction.DisposeAsync);
        }
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        // Translated so application services can react without depending on EF Core. Any other
        // database error propagates unchanged. The caller rolls the transaction back.
        catch (DbUpdateConcurrencyException exception)
        {
            throw new ConcurrencyConflictException("The row was changed by another request.", exception);
        }
        catch (DbUpdateException exception) when (exception.InnerException is MySqlException { ErrorCode: MySqlErrorCode.DuplicateKeyEntry })
        {
            throw new DuplicateKeyException("A unique value is already in use.", exception);
        }
    }

    /// <summary>EF Core wraps these errors, in a <see cref="DbUpdateException"/> or an <see cref="InvalidOperationException"/>.</summary>
    private static bool IsLockConflict(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
            if (current is MySqlException { ErrorCode: MySqlErrorCode.LockDeadlock or MySqlErrorCode.LockWaitTimeout }) return true;
        return false;
    }

    /// <summary>
    /// Cleaning up must not replace the result: a broken connection cannot roll back, but then the server does it, and an
    /// error after a confirmed commit changes nothing.
    /// </summary>
    private static async Task IgnoreErrorsAsync(Func<ValueTask> cleanUp)
    {
        try { await cleanUp(); }
        catch (Exception) { }
    }
}
