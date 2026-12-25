using System.Collections.Concurrent;
using System.Threading.RateLimiting;
using Bank.Api.Security.RateLimiting;

namespace Bank.UnitTests.Api;

public sealed class SharedFixedWindowRateLimiterTests
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    [Fact]
    public async Task TwoInstances_ShareOneBudget()
    {
        var store = new InMemoryCounter();
        using var first = Limiter(store, permitLimit: 3);
        using var second = Limiter(store, permitLimit: 3);

        var answers = new List<bool>();
        foreach (var limiter in new[] { first, second, first, second })
            answers.Add((await limiter.AcquireAsync()).IsAcquired);

        Assert.Equal([true, true, true, false], answers);
    }

    [Fact]
    public async Task ARefusal_SaysWhenToTryAgain()
    {
        using var limiter = Limiter(new InMemoryCounter(remaining: TimeSpan.FromSeconds(42)), permitLimit: 1);

        await limiter.AcquireAsync();
        var refused = await limiter.AcquireAsync();

        Assert.False(refused.IsAcquired);
        Assert.True(refused.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter));
        Assert.Equal(TimeSpan.FromSeconds(42), retryAfter);
    }

    [Fact]
    public void WithoutWaiting_TheAnswerIsNotYet_SoTheMiddlewareAsksAgainAsynchronously()
    {
        var store = new InMemoryCounter();
        using var limiter = Limiter(store, permitLimit: 5);

        Assert.False(limiter.AttemptAcquire().IsAcquired);
        Assert.Equal(0, store.Calls);
    }

    [Fact]
    public async Task WhenTheStoreIsDown_ThisProcessCounts_AndTheFailureIsReported()
    {
        var reported = 0;
        using var limiter = new SharedFixedWindowRateLimiter(new BrokenCounter(), "k", 2, Minute, _ => reported++);

        var answers = new List<bool>();
        for (var i = 0; i < 3; i++)
            answers.Add((await limiter.AcquireAsync()).IsAcquired);

        Assert.Equal([true, true, false], answers);
        Assert.Equal(3, reported);
    }

    [Fact]
    public void TheStoreSeesAHash_NotTheClient()
    {
        var key = RateLimitPartitions.StoreKey("auth", "203.0.113.7");

        Assert.StartsWith("fingen:rate:auth:", key);
        Assert.DoesNotContain("203.0.113.7", key);
        Assert.Equal(key, RateLimitPartitions.StoreKey("auth", "203.0.113.7"));
        Assert.NotEqual(key, RateLimitPartitions.StoreKey("money", "203.0.113.7"));
    }

    private static SharedFixedWindowRateLimiter Limiter(ISharedRateLimitCounter store, int permitLimit)
        => new(store, "fingen:rate:test:k", permitLimit, Minute, _ => { });

    private sealed class InMemoryCounter(TimeSpan? remaining = null) : ISharedRateLimitCounter
    {
        private readonly ConcurrentDictionary<string, long> _counts = new();
        public int Calls;

        public Task<(long Count, TimeSpan Remaining)> IncrementAsync(string key, TimeSpan window, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult((_counts.AddOrUpdate(key, 1, (_, n) => n + 1), remaining ?? window));
        }
    }

    private sealed class BrokenCounter : ISharedRateLimitCounter
    {
        public Task<(long Count, TimeSpan Remaining)> IncrementAsync(string key, TimeSpan window, CancellationToken ct)
            => Task.FromException<(long, TimeSpan)>(new TimeoutException("store unreachable"));
    }
}
