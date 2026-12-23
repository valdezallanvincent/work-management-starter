using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Testcontainers.Redis;

namespace Starter.IntegrationTests;

/// <summary>Two copies of the API behind a load balancer have to count the requests of a client together.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class SharedRateLimitTests(ApiFactory factory) : IAsyncLifetime
{
    private const int Limit = 4;

    private readonly RedisContainer _redis = new RedisBuilder("redis:7.4-alpine").Build();
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _redis.StartAsync(Ct);

    public ValueTask DisposeAsync() => _redis.DisposeAsync();

    [Fact]
    public async Task Copies_share_one_limit_and_count_alone_while_redis_is_away()
    {
        await using var first = StartCopy();
        await using var second = StartCopy();
        using var firstClient = first.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        using var secondClient = second.CreateClient(new() { BaseAddress = new Uri("https://localhost") });

        Assert.Equal(Limit, await CountAcceptedAsync(firstClient, secondClient));

        await _redis.StopAsync(Ct);
        _time.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(2 * Limit, await CountAcceptedAsync(firstClient, secondClient));
    }

    private WebApplicationFactory<Program> StartCopy() => factory.WithWebHostBuilder(builder => builder
        .UseSetting("ConnectionStrings:Redis", _redis.GetConnectionString())
        .UseSetting("RateLimiting:AuthenticationPermitsPerMinute", $"{Limit}")
        .ConfigureTestServices(services => services.AddSingleton<TimeProvider>(_time)));

    /// <summary>Sends twice the limit to each copy in turn, and counts the attempts that were not refused with 429.</summary>
    private static async Task<int> CountAcceptedAsync(params HttpClient[] copies)
    {
        var accepted = 0;
        for (var attempt = 0; attempt < 2 * Limit; attempt++)
        {
            foreach (var copy in copies)
            {
                var response = await copy.PostAsJsonAsync("/api/v1/auth/login", new { email = "nobody@example.test", password = "irrelevant-password" }, Ct);
                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    Assert.InRange(response.Headers.RetryAfter?.Delta ?? TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(60));
                }
                else
                {
                    Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
                    accepted++;
                }
            }
        }

        return accepted;
    }
}
