using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Starter.ServiceDefaults;

/// <summary>Counters in Redis that all copies of the application add to. Redis removes each one when its time is over.</summary>
internal sealed class RedisCounter(string connectionString, TimeProvider timeProvider, ILogger<RedisCounter> logger) : IAsyncDisposable
{
    private const string KeyPrefix = "starter:requests:";
    private static readonly TimeSpan BackOff = TimeSpan.FromSeconds(30);

    // The longest that a request waits for Redis.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1);

    private readonly Lazy<Task<ConnectionMultiplexer>> _connection = new(() => ConnectAsync(connectionString));

    // Ticks of the time until which Redis is left alone.
    private long _awayUntilTicks;

    /// <summary>
    /// Adds one, and returns the new count and the time until the counter starts again. A new counter lasts as long as
    /// <paramref name="window"/>. The result is null while Redis cannot be reached.
    /// </summary>
    public async Task<(long Count, TimeSpan Remaining)?> IncrementAsync(string name, TimeSpan window)
    {
        if (timeProvider.GetUtcNow().UtcTicks < Interlocked.Read(ref _awayUntilTicks))
        {
            return null;
        }

        try
        {
            var connection = await _connection.Value.WaitAsync(Patience);

            // Redis runs these together, so other copies cannot come in between.
            var transaction = connection.GetDatabase().CreateTransaction();
            _ = transaction.StringSetAsync(KeyPrefix + name, 0, window, When.NotExists);
            var count = transaction.StringIncrementAsync(KeyPrefix + name);
            var remaining = transaction.KeyTimeToLiveAsync(KeyPrefix + name);
            await transaction.ExecuteAsync();
            return (await count, await remaining ?? window);
        }
        catch (Exception exception)
        {
            // Without this pause, every request would wait for the same timeout.
            Interlocked.Exchange(ref _awayUntilTicks, timeProvider.GetUtcNow().Add(BackOff).UtcTicks);
            logger.LogWarning(exception, "Redis cannot count requests; each copy counts its own for the next {BackOffSeconds}s", BackOff.TotalSeconds);
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection.IsValueCreated)
        {
            await (await _connection.Value).DisposeAsync();
        }
    }

    private static Task<ConnectionMultiplexer> ConnectAsync(string connectionString)
    {
        var options = ConfigurationOptions.Parse(connectionString);
        options.AsyncTimeout = (int)Patience.TotalMilliseconds;
        // Without Redis, keep trying to connect in the background. Until that works, refuse commands right away.
        options.AbortOnConnectFail = false;
        options.BacklogPolicy = BacklogPolicy.FailFast;
        return ConnectionMultiplexer.ConnectAsync(options);
    }
}
