using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Bank.Api.Security.RateLimiting;
using Bank.Contracts.Auth;
using Bank.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace Bank.IntegrationTests;

/// <summary>Runs only where a Redis-compatible store is available (CI starts Valkey); set REDIS_HOST to run it locally.</summary>
public sealed class RedisFactAttribute : FactAttribute
{
    public RedisFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("REDIS_HOST")))
            Skip = "REDIS_HOST is not set.";
    }
}

/// <summary>Limits counted in a store every API instance shares (RateLimiting:Redis).</summary>
[Collection(ApiCollection.Name)]
public sealed class SharedRateLimitTests
{
    private readonly ApiFactory _factory;

    public SharedRateLimitTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task TwoInstances_CountSignInAttempts_Together()
    {
        var store = new InMemoryCounter();
        using var first = Instance(b => b.ConfigureTestServices(s => s.AddSingleton<ISharedRateLimitCounter>(store)));
        using var second = Instance(b => b.ConfigureTestServices(s => s.AddSingleton<ISharedRateLimitCounter>(store)));

        var statuses = await AlternateSignInsAsync(first, second, 4);
        var blocked = await SignInAsync(first.CreateClient());

        Assert.Equal([HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests], statuses);
        Assert.True(blocked.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task WhenTheStoreCannotBeReached_EachInstanceStillCountsOnItsOwn()
    {
        // Nothing listens on port 1: every call to the store fails at once.
        using var instance = Instance(b => b.UseSetting("RateLimiting:Redis", "127.0.0.1:1,connectTimeout=200"));
        var client = instance.CreateClient();

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
            statuses.Add((await SignInAsync(client)).StatusCode);

        Assert.Equal([HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests], statuses);
    }

    [RedisFact]
    public async Task TwoInstances_ShareOneBudget_InRedis()
    {
        var redis = Environment.GetEnvironmentVariable("REDIS_HOST")!;
        // The test host has no client address, so every request is the "unknown" client; start its window afresh.
        await using (var connection = await ConnectionMultiplexer.ConnectAsync(redis))
            await connection.GetDatabase().KeyDeleteAsync(RateLimitPartitions.StoreKey("auth", "unknown"));

        using var first = Instance(b => b.UseSetting("RateLimiting:Redis", redis));
        using var second = Instance(b => b.UseSetting("RateLimiting:Redis", redis));

        var statuses = await AlternateSignInsAsync(first, second, 4);

        Assert.Equal([HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests], statuses);
    }

    /// <summary>A separate host with a low sign-in limit, so the rest of the suite is not throttled.</summary>
    private WebApplicationFactory<Program> Instance(Action<IWebHostBuilder> configure)
        => _factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("RateLimiting:Auth:PermitLimit", "3");
            configure(b);
        });

    private static async Task<List<HttpStatusCode>> AlternateSignInsAsync(
        WebApplicationFactory<Program> first, WebApplicationFactory<Program> second, int attempts)
    {
        var clients = new[] { first.CreateClient(), second.CreateClient() };
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < attempts; i++)
            statuses.Add((await SignInAsync(clients[i % 2])).StatusCode);
        return statuses;
    }

    private static Task<HttpResponseMessage> SignInAsync(HttpClient client)
        => client.PostAsJsonAsync("/api/auth/login", new LoginRequest(TestUsers.NewTcKimlikNo(78_001), "wrong-password"));

    private sealed class InMemoryCounter : ISharedRateLimitCounter
    {
        private readonly ConcurrentDictionary<string, long> _counts = new();

        public Task<(long Count, TimeSpan Remaining)> IncrementAsync(string key, TimeSpan window, CancellationToken ct)
            => Task.FromResult((_counts.AddOrUpdate(key, 1, (_, n) => n + 1), window));
    }
}
