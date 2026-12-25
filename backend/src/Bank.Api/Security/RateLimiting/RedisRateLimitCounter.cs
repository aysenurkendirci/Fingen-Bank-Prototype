using StackExchange.Redis;

namespace Bank.Api.Security.RateLimiting;

/// <summary>A fixed window per key in Redis: one atomic script increments the count and starts the window.</summary>
public sealed class RedisRateLimitCounter : ISharedRateLimitCounter
{
    // INCR and PEXPIRE in one script, so a crash between them cannot leave a counter that never expires. A key
    // that lost its expiry some other way gets one again.
    private const string Script = """
        local count = redis.call('INCR', KEYS[1])
        if count == 1 then
            redis.call('PEXPIRE', KEYS[1], ARGV[1])
        end
        local remaining = redis.call('PTTL', KEYS[1])
        if remaining < 0 then
            redis.call('PEXPIRE', KEYS[1], ARGV[1])
            remaining = tonumber(ARGV[1])
        end
        return { count, remaining }
        """;

    private readonly IConnectionMultiplexer _redis;

    public RedisRateLimitCounter(IConnectionMultiplexer redis) => _redis = redis;

    public async Task<(long Count, TimeSpan Remaining)> IncrementAsync(string key, TimeSpan window, CancellationToken ct)
    {
        var result = (RedisResult[])(await _redis.GetDatabase().ScriptEvaluateAsync(
            Script, [new RedisKey(key)], [(long)window.TotalMilliseconds]))!;

        return ((long)result[0], TimeSpan.FromMilliseconds((long)result[1]));
    }
}
