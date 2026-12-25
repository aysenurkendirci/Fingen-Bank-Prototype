namespace Bank.Api.Security.RateLimiting;

/// <summary>
/// A counter every API instance sees, so a client's budget is the same whichever instance it reaches. Implemented
/// with Redis (<see cref="RedisRateLimitCounter"/>); without one configured each instance counts on its own.
/// </summary>
public interface ISharedRateLimitCounter
{
    /// <summary>
    /// Counts one request against the key's current window, starting the window if there is none.
    /// </summary>
    /// <returns>The requests counted in the window so far, this one included, and how long the window still runs.</returns>
    Task<(long Count, TimeSpan Remaining)> IncrementAsync(string key, TimeSpan window, CancellationToken ct);
}
