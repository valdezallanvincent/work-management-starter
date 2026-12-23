using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Starter.Assistant.Content;
using Starter.Messaging;

namespace Starter.Assistant.Search;

/// <summary>
/// Runs the indexer in the background. While the model is away nothing is lost: documents simply stay
/// out of date until it is back.
/// </summary>
internal sealed class EmbeddingWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<AiOptions> options,
    TimeProvider timeProvider,
    ILogger<EmbeddingWorker> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var pause = await IndexAsync(stoppingToken);
                await Task.Delay(pause, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private async Task<TimeSpan> IndexAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AssistantDbContext>();
            var indexer = scope.ServiceProvider.GetRequiredService<Indexer>();

            // One copy at a time. Otherwise all of them would ask the model for the same vectors.
            var handled = 0;
            await db.TryRunAloneAsync("Indexing", async () => handled = await indexer.IndexBatchAsync(stoppingToken), stoppingToken);
            if (handled > 0)
            {
                logger.LogInformation("Indexed {Count} texts", handled);
                return TimeSpan.Zero;
            }

            return options.Value.IndexingInterval;
        }
        catch (AssistantUnavailableException exception)
        {
            logger.LogWarning("The embedding model is not available ({Reason}); trying again in {Delay}", exception.InnerException?.Message, RetryDelay);
            return RetryDelay;
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogError(exception, "Indexing failed; trying again in {Delay}", RetryDelay);
            return RetryDelay;
        }
    }
}
