using System.Security.Cryptography;
using System.Text;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace Dharma.Infrastructure.Redis;

/// <summary>
/// Budgets in Redis, so that all instances count together. One script checks and takes, so simultaneous requests cannot exceed a limit. Callers and
/// counted values are stored as hashes only and disappear with their period.
/// </summary>
internal sealed class RedisRequestBudgets(IServiceProvider services, TimeProvider clock) : IRequestBudgets
{
    /// <summary>A public page must not wait for the much longer limits of the connection.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(2);
    /// <summary>After a failure nobody asks again for this long. Otherwise every request would wait, and they would pile up.</summary>
    internal static readonly TimeSpan Pause = TimeSpan.FromSeconds(5);

    private const string Script = """
        for i, key in ipairs(KEYS) do
          local cost, limit, period, value = tonumber(ARGV[i*4-3]), tonumber(ARGV[i*4-2]), tonumber(ARGV[i*4-1]), ARGV[i*4]
          local over
          if value == '' then over = tonumber(redis.call('GET', key) or '0') + cost > limit
          else over = redis.call('SISMEMBER', key, value) == 0 and redis.call('SCARD', key) >= limit end
          if over then
            local left = redis.call('PTTL', key)
            return left > 0 and left or period
          end
        end
        for i, key in ipairs(KEYS) do
          local value = ARGV[i*4]
          if value == '' then redis.call('INCRBY', key, ARGV[i*4-3]) else redis.call('SADD', key, value) end
          if redis.call('PTTL', key) < 0 then redis.call('PEXPIRE', key, ARGV[i*4-1]) end
        end
        return 0
        """;

    private long closedUntil;
    private Task<IConnectionMultiplexer>? connection;

    public async Task<TimeSpan?> SpendAsync(string caller, IReadOnlyList<RequestBudget> budgets, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(caller);
        ArgumentNullException.ThrowIfNull(budgets);
        if (clock.GetUtcNow().UtcTicks < Interlocked.Read(ref closedUntil)) throw new RequestBudgetsUnavailableException();
        // The braces keep all keys of a caller on one server of a cluster.
        var owner = $"dharma:budget:{{{Hash(caller)}}}:";
        var keys = budgets.Select(budget => new RedisKey(owner + budget.Name)).ToArray();
        var values = budgets.SelectMany(budget => new RedisValue[] { budget.Cost, budget.Limit, (long)budget.Period.TotalMilliseconds, budget.DistinctValue is { } value ? Hash($"{caller}|{value}") : string.Empty }).ToArray();
        try
        {
            return await AskAsync(keys, values).WaitAsync(Patience, cancellationToken) is var wait && wait == 0 ? null : TimeSpan.FromMilliseconds(wait);
        }
        // A missing registration is the same to the caller: nobody counts.
        catch (Exception failure) when (failure is RedisException or TimeoutException or InvalidOperationException)
        {
            Interlocked.Exchange(ref closedUntil, (clock.GetUtcNow() + Pause).UtcTicks);
            throw new RequestBudgetsUnavailableException(failure);
        }
    }

    private async Task<long> AskAsync(RedisKey[] keys, RedisValue[] values) => (long)await (await ConnectAsync()).GetDatabase().ScriptEvaluateAsync(Script, keys, values);

    /// <summary>The first use connects, and that blocks a thread. Requests that come meanwhile wait for the same attempt and take no thread each.</summary>
    private Task<IConnectionMultiplexer> ConnectAsync()
    {
        var current = Volatile.Read(ref connection);
        if (current is not null && !current.IsFaulted) return current;
        var attempt = new TaskCompletionSource<IConnectionMultiplexer>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref connection, attempt.Task, current) is var other && !ReferenceEquals(other, current)) return other!;
        _ = Task.Run(() =>
        {
            try { attempt.SetResult(services.GetRequiredService<IConnectionMultiplexer>()); }
            catch (Exception failure) { attempt.SetException(failure as RedisException ?? (Exception)new InvalidOperationException("There is no connection to Redis.", failure)); }
        });
        return attempt.Task;
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 16);
}
