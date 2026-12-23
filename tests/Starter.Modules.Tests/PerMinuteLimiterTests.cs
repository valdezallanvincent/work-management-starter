using System.Threading.RateLimiting;
using Microsoft.Extensions.Time.Testing;
using Starter.ServiceDefaults;

namespace Starter.Modules.Tests;

/// <summary>The limiter without Redis. SharedRateLimitTests covers it with Redis and through the API.</summary>
public sealed class PerMinuteLimiterTests : IAsyncDisposable
{
    private readonly FakeTimeProvider _time = new();
    private readonly PerMinuteLimiter _limiter;

    public PerMinuteLimiterTests() => _limiter = new PerMinuteLimiter("login:10.0.0.1", permits: 2, redis: null, _time);

    public ValueTask DisposeAsync() => _limiter.DisposeAsync();

    [Fact]
    public async Task Requests_above_the_limit_have_to_wait_until_a_minute_after_the_first()
    {
        Assert.True((await AcquireAsync()).IsAcquired);
        _time.Advance(TimeSpan.FromSeconds(45));
        Assert.True((await AcquireAsync()).IsAcquired);

        var refused = await AcquireAsync();
        Assert.False(refused.IsAcquired);
        Assert.True(refused.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter));
        Assert.Equal(TimeSpan.FromSeconds(15), retryAfter);

        _time.Advance(retryAfter);
        Assert.True((await AcquireAsync()).IsAcquired);
    }

    /// <summary>ASP.NET Core throws idle limiters away. If that happened within the minute, the client could start again from zero.</summary>
    [Fact]
    public async Task A_limiter_is_not_idle_before_its_minute_is_over()
    {
        await AcquireAsync();

        _time.Advance(TimeSpan.FromSeconds(59));
        Assert.Null(_limiter.IdleDuration);

        _time.Advance(TimeSpan.FromSeconds(11));
        Assert.Equal(TimeSpan.FromSeconds(10), _limiter.IdleDuration);
    }

    private async Task<RateLimitLease> AcquireAsync() => await _limiter.AcquireAsync(cancellationToken: TestContext.Current.CancellationToken);
}
