using System.Data;

namespace Dharma.SharedKernel.Abstractions;

public interface ITransactionBoundary
{
    Task ExecuteAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs <paramref name="action"/> in a transaction with the given settings, for callers that lock rows and repeat the
    /// whole operation when it loses a race. Unlike the other overload:
    /// <list type="bullet">
    /// <item>a deadlock or lock timeout is reported as <see cref="LockConflictException"/>;</item>
    /// <item>an error of the commit itself is reported as <see cref="CommitOutcomeUnknownException"/>;</item>
    /// <item><paramref name="cancellationToken"/> does not cancel the commit once it has started.</item>
    /// </list>
    /// After any exception the boundary must not be used again: repeat the operation in a new dependency-injection scope.
    /// </summary>
    Task ExecuteAsync(Func<CancellationToken, Task> action, TransactionSettings settings, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This transaction boundary cannot apply transaction settings.");
}

/// <param name="IsolationLevel">The isolation level of this transaction only.</param>
/// <param name="LockWaitSeconds">How long one statement waits for a row lock. MySQL's default is 50 seconds.</param>
public sealed record TransactionSettings(IsolationLevel IsolationLevel, int LockWaitSeconds);
