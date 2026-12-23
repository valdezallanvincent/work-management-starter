using System.Threading.RateLimiting;

namespace Starter.ServiceDefaults;

/// <summary>
/// Allows one client a number of requests per minute, counted from its first request. With Redis, all copies of the
/// application count together. Without it, or while it is away, each copy counts for itself: a limit per copy is
/// better than no limit, and better than refusing everybody.
/// </summary>
internal sealed class PerMinuteLimiter(string client, int permits, RedisCounter? redis, TimeProvider timeProvider) : RateLimiter
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly Lock _lock = new();
    private DateTimeOffset _end = timeProvider.GetUtcNow();
    private long _count;

    /// <summary>ASP.NET Core drops limiters that are idle. This one holds a count, so it stays until its minute is over.</summary>
    public override TimeSpan? IdleDuration
    {
        get
        {
            lock (_lock)
            {
                var idle = timeProvider.GetUtcNow() - _end;
                return idle > TimeSpan.Zero ? idle : null;
            }
        }
    }

    public override RateLimiterStatistics? GetStatistics() => null;

    /// <summary>An answer from Redis takes a moment, so there is none here. ASP.NET Core then calls AcquireAsync.</summary>
    protected override RateLimitLease AttemptAcquireCore(int permitCount) => new Lease(TimeSpan.Zero);

    protected override async ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken)
    {
        var (count, remaining) = CountHere();
        if (redis is not null)
        {
            (count, remaining) = await redis.IncrementAsync(client, Window) ?? (count, remaining);
        }

        return new Lease(count <= permits ? null : remaining);
    }

    private (long Count, TimeSpan Remaining) CountHere()
    {
        lock (_lock)
        {
            var now = timeProvider.GetUtcNow();
            if (now >= _end)
            {
                (_count, _end) = (0, now + Window);
            }

            return (++_count, _end - now);
        }
    }

    /// <param name="retryAfter">Null when the request may go on.</param>
    private sealed class Lease(TimeSpan? retryAfter) : RateLimitLease
    {
        public override bool IsAcquired => retryAfter is null;

        public override IEnumerable<string> MetadataNames => retryAfter is null ? [] : [MetadataName.RetryAfter.Name];

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            metadata = metadataName == MetadataName.RetryAfter.Name ? retryAfter : null;
            return metadata is not null;
        }
    }
}
