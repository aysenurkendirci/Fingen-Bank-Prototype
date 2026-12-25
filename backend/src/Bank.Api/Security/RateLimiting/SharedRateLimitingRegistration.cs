using Microsoft.Extensions.DependencyInjection.Extensions;
using StackExchange.Redis;

namespace Bank.Api.Security.RateLimiting;

public static class SharedRateLimitingRegistration
{
    /// <summary>
    /// With <c>RateLimiting:Redis</c> set (a StackExchange.Redis configuration string such as "redis:6379"), every
    /// limit is counted in Redis and shared by all API instances. Without it each instance counts on its own.
    /// </summary>
    public static IServiceCollection AddSharedRateLimitStore(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton<SharedStoreFailures>();

        var connection = configuration["RateLimiting:Redis"];
        if (string.IsNullOrWhiteSpace(connection))
            return services;

        var options = ConfigurationOptions.Parse(connection);
        // Start even while Redis is down and keep reconnecting; the limiters count locally meanwhile. A short
        // timeout keeps a slow store from holding up every request.
        options.AbortOnConnectFail = false;
        options.ConnectTimeout = 2_000;
        options.SyncTimeout = 1_000;
        options.AsyncTimeout = 1_000;

        services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(options));
        services.AddSingleton<ISharedRateLimitCounter, RedisRateLimitCounter>();
        return services;
    }
}
