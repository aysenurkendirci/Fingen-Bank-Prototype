using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;

namespace Bank.Api.Security.RateLimiting;

/// <summary>
/// Builds the fixed window partition every policy uses: counted in the shared store when one is configured,
/// otherwise in this process. The policies only say how big their window is and whom it belongs to.
/// </summary>
public static class RateLimitPartitions
{
    public static RateLimitPartition<string> FixedWindow(HttpContext context, string policy, string key, int permitLimit, TimeSpan window)
    {
        var counter = context.RequestServices.GetService<ISharedRateLimitCounter>();
        if (counter is null)
            return RateLimitPartition.GetFixedWindowLimiter(key,
                _ => new FixedWindowRateLimiterOptions { PermitLimit = permitLimit, Window = window, QueueLimit = 0 });

        var failures = context.RequestServices.GetRequiredService<SharedStoreFailures>();
        return RateLimitPartition.Get(key, partition =>
            new SharedFixedWindowRateLimiter(counter, StoreKey(policy, partition), permitLimit, window, failures.Report));
    }

    /// <summary>
    /// The store sees a hash, not the client address or user id the partition is named by: it needs to tell clients
    /// apart, not to know who they are.
    /// </summary>
    public static string StoreKey(string policy, string partition)
        => $"fingen:rate:{policy}:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(partition)))[..32]}";
}

/// <summary>Logs that the shared store is unreachable at most once a minute, not once per request.</summary>
public sealed class SharedStoreFailures(ILogger<SharedStoreFailures> logger, TimeProvider time)
{
    private long _lastLoggedTicks;

    public void Report(Exception exception)
    {
        var now = time.GetUtcNow().UtcTicks;
        var last = Interlocked.Read(ref _lastLoggedTicks);
        if (now - last < TimeSpan.TicksPerMinute || Interlocked.CompareExchange(ref _lastLoggedTicks, now, last) != last)
            return;

        logger.LogWarning(exception, "Rate limit store unreachable; counting in this process until it is back");
    }
}
