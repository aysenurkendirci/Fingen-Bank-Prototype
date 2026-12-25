using System.Security.Claims;
using Bank.Api.Security.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Bank.Api.Security;

/// <summary>
/// Caps the requests that each cost the database far more than an ordinary one: importing a statement (up to
/// 10,000 lines), generating demo history, uploading a goal photo and exporting all personal data. Nobody needs
/// them more than a few times in a few minutes, and without a cap one session could keep the database busy with
/// nothing else.
/// </summary>
/// <remarks>Partitioned by the signed-in user and shared like <see cref="MoneyRateLimiting"/>.</remarks>
public static class BulkRateLimiting
{
    public const string Policy = "bulk";

    public static IServiceCollection AddBulkRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        var permitLimit = configuration.GetValue("RateLimiting:Bulk:PermitLimit", 10);
        var window = TimeSpan.FromSeconds(configuration.GetValue("RateLimiting:Bulk:WindowSeconds", 300));

        return services.AddRateLimiter(options =>
            options.AddPolicy(Policy, context => RateLimitPartitions.FixedWindow(
                context, Policy,
                context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                permitLimit, window)));
    }
}
