using System.Security.Claims;
using System.Threading.RateLimiting;
using Bank.Api.Security.RateLimiting;

namespace Bank.Api.Security;

/// <summary>
/// A ceiling on every request, far above what the app sends, for the endpoints no named policy covers. A script
/// holding a stolen token, or hammering an open endpoint, is slowed down before it can read through every page of
/// a customer's history or tie up the database.
/// </summary>
/// <remarks>
/// Partitioned by the signed-in user, otherwise by client address. Health checks are left out: the orchestrator
/// asks them from one address and must always get an answer.
///
/// Shared between API instances when Redis is configured, like the other limits.
/// </remarks>
public static class GlobalRateLimiting
{
    public static IServiceCollection AddGlobalRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        var permitLimit = configuration.GetValue("RateLimiting:Global:PermitLimit", 600);
        var window = TimeSpan.FromSeconds(configuration.GetValue("RateLimiting:Global:WindowSeconds", 60));

        return services.AddRateLimiter(options =>
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                context.Request.Path.StartsWithSegments("/health")
                    ? RateLimitPartition.GetNoLimiter("health")
                    : RateLimitPartitions.FixedWindow(
                        context, "global",
                        context.User.FindFirstValue(ClaimTypes.NameIdentifier) is { } userId
                            ? "user:" + userId
                            : "ip:" + (context.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
                        permitLimit, window)));
    }
}
