using System.Threading.RateLimiting;

namespace Bank.Api.Security.RateLimiting;

/// <summary>
/// A fixed window limiter whose count lives in the shared store, for one partition of one policy. When the store
/// cannot be reached the request is counted by an in-process limiter instead: the limits still hold per instance,
/// and the API keeps answering rather than failing every request with the store.
/// </summary>
/// <remarks>
/// The answer needs a round trip, so it is only given asynchronously. The rate limiting middleware asks without
/// waiting first and then waits (as it does for a limiter with a queue); the first question is answered "not yet".
/// </remarks>
public sealed class SharedFixedWindowRateLimiter : RateLimiter
{
    private static readonly RateLimitLease NotYet = new Lease(false, null);
    private static readonly RateLimitLease Granted = new Lease(true, null);

    private readonly ISharedRateLimitCounter _counter;
    private readonly string _key;
    private readonly int _permitLimit;
    private readonly TimeSpan _window;
    private readonly FixedWindowRateLimiter _fallback;
    private readonly Action<Exception> _onStoreFailure;
    private long _lastUsedTicks = Environment.TickCount64;

    public SharedFixedWindowRateLimiter(
        ISharedRateLimitCounter counter, string key, int permitLimit, TimeSpan window, Action<Exception> onStoreFailure)
    {
        _counter = counter;
        _key = key;
        _permitLimit = permitLimit;
        _window = window;
        _onStoreFailure = onStoreFailure;
        _fallback = new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
        {
            PermitLimit = permitLimit,
            Window = window,
            QueueLimit = 0,
            AutoReplenishment = true,
        });
    }

    /// <summary>Lets the partitioned limiter drop partitions nobody has used for a while, as it does its own.</summary>
    public override TimeSpan? IdleDuration => TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref _lastUsedTicks));

    public override RateLimiterStatistics? GetStatistics() => null;

    protected override RateLimitLease AttemptAcquireCore(int permitCount) => NotYet;

    protected override async ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken)
    {
        Interlocked.Exchange(ref _lastUsedTicks, Environment.TickCount64);
        if (permitCount == 0)
            return Granted;

        try
        {
            var (count, remaining) = await _counter.IncrementAsync(_key, _window, cancellationToken);
            return count <= _permitLimit ? Granted : new Lease(false, remaining);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _onStoreFailure(e);
            return _fallback.AttemptAcquire(permitCount);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _fallback.Dispose();
        base.Dispose(disposing);
    }

    private sealed class Lease(bool acquired, TimeSpan? retryAfter) : RateLimitLease
    {
        public override bool IsAcquired => acquired;

        public override IEnumerable<string> MetadataNames
            => retryAfter is null ? [] : [MetadataName.RetryAfter.Name];

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            metadata = retryAfter;
            return retryAfter is not null && metadataName == MetadataName.RetryAfter.Name;
        }
    }
}
