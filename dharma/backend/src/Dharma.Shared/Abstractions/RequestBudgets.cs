namespace Dharma.SharedKernel.Abstractions;

/// <summary>One thing that a caller may use up in a period.</summary>
/// <param name="Name">Of the counter. Part of the key.</param>
/// <param name="Limit">At most this much in one period.</param>
/// <param name="Period">Begins with the first use.</param>
/// <param name="Cost">What this request uses.</param>
/// <param name="DistinctValue">If set, different values are counted instead of requests, and a value that was already counted is free.</param>
public sealed record RequestBudget(string Name, int Limit, TimeSpan Period, int Cost = 1, string? DistinctValue = null);

/// <summary>Counts what callers use, together for all instances of an API.</summary>
public interface IRequestBudgets
{
    /// <summary>Takes all of it, or nothing. Null if it was granted, otherwise how long the caller should wait.</summary>
    /// <exception cref="RequestBudgetsUnavailableException">Nobody can count now. The caller decides what that means; it never means that there is no limit.</exception>
    Task<TimeSpan?> SpendAsync(string caller, IReadOnlyList<RequestBudget> budgets, CancellationToken cancellationToken = default);
}

public sealed class RequestBudgetsUnavailableException(Exception? inner = null) : Exception("Requests cannot be counted at the moment.", inner);
