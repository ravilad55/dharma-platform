using Dharma.Infrastructure.Persistence;

namespace Dharma.Admin.Api.Tests;

public sealed class ShortLivedCopiesTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 27, 0, 0, 0, TimeSpan.Zero);
    private readonly FoodClock clock = new() { Now = Start };
    private int loads;

    private ShortLivedCopies<string, int> Copies(long capacity = 100) => new(clock, TimeSpan.FromSeconds(30), capacity, _ => 10);

    private Task<int> Load() => Task.FromResult(Interlocked.Increment(ref loads));

    [Fact]
    public async Task AValue_IsReadAgainAfterItsTime_AndWhenTheClockWasSetBack()
    {
        var copies = Copies();
        Assert.Equal(1, await copies.GetAsync("a", Load, default));
        clock.Now = Start.AddSeconds(29.9);
        Assert.Equal(1, await copies.GetAsync("a", Load, default));
        clock.Now = Start.AddSeconds(30);
        Assert.Equal(2, await copies.GetAsync("a", Load, default));
        clock.Now = Start;
        Assert.Equal(3, await copies.GetAsync("a", Load, default));
        Assert.Equal(4, await copies.GetAsync("b", Load, default));
    }

    [Fact]
    public async Task RequestsTogether_ShareOneRead_AndOneThatGivesUpDoesNotStopTheOthers()
    {
        var copies = Copies();
        var gate = new TaskCompletionSource();
        async Task<int> Slow()
        {
            await gate.Task;
            return await Load();
        }

        using var impatient = new CancellationTokenSource();
        var first = copies.GetAsync("a", Slow, impatient.Token);
        var others = Enumerable.Range(0, 20).Select(_ => copies.GetAsync("a", Slow, default)).ToArray();
        await impatient.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        gate.SetResult();
        Assert.All(await Task.WhenAll(others), value => Assert.Equal(1, value));
        Assert.Equal(1, loads);
    }

    [Fact]
    public async Task AFailedRead_IsToldAndNotKept()
    {
        var copies = Copies();
        await Assert.ThrowsAsync<TimeoutException>(() => copies.GetAsync("a", () => throw new TimeoutException(), default));
        Assert.Equal(1, await copies.GetAsync("a", Load, default));
    }

    [Fact]
    public async Task TheOldest_AreDroppedAboveTheLimit()
    {
        var copies = Copies(capacity: 30);
        foreach (var key in new[] { "a", "b", "c", "d" })
        {
            await copies.GetAsync(key, Load, default);
            clock.Now = clock.Now!.Value.AddSeconds(1);
        }
        Assert.Equal(3, copies.Count);
        Assert.Equal(4, await copies.GetAsync("d", Load, default));
        Assert.Equal(5, await copies.GetAsync("a", Load, default));
        clock.Now = clock.Now!.Value.AddMinutes(1);
        await copies.GetAsync("e", Load, default);
        Assert.Equal(1, copies.Count);
    }
}
