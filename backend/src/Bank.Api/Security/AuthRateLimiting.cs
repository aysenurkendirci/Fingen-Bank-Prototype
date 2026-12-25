using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Bank.Api.Security;

/// <summary>
/// Caps login and register attempts per client address. Without it, the login endpoint lets anyone try
/// passwords (or lists of identity numbers) as fast as the network allows.
/// </summary>
/// <remarks>
/// Partitioned by remote IP. Behind a reverse proxy every request would share the proxy's address, so a
/// deployment must enable forwarded headers before this partitioning is meaningful.
///
/// Known limit: the counters live in this process. With more than one API instance each has its own budget,
/// so the real limit is the configured one times the number of instances; a shared store (Redis) would fix it.
/// </remarks>
public static class AuthRateLimiting
{
    public const string Policy = "auth";

    public static IServiceCollection AddAuthRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        var permitLimit = configuration.GetValue("RateLimiting:Auth:PermitLimit", 10);
        var window = TimeSpan.FromSeconds(configuration.GetValue("RateLimiting:Auth:WindowSeconds", 60));

        return services.AddRateLimiter(options =>
        {
            options.AddPolicy(Policy, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = permitLimit, Window = window, QueueLimit = 0 }));

            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, ct) =>
            {
                // Every policy answers here; each knows how long its own window still runs.
                var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var remaining) ? remaining : window;
                context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();
                await context.HttpContext.Response.WriteAsJsonAsync(
                    new ProblemDetails
                    {
                        Status = StatusCodes.Status429TooManyRequests,
                        Title = "Çok fazla deneme",
                        Detail = "Kısa sürede çok fazla istek geldi. Lütfen biraz bekleyip tekrar deneyin."
                    },
                    options: null,
                    contentType: "application/problem+json",
                    cancellationToken: ct);
            };
        });
    }
}
