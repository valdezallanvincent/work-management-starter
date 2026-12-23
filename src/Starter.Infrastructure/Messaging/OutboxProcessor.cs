using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Starter.Infrastructure.Persistence;
using Starter.Messaging;

namespace Starter.Infrastructure.Messaging;

/// <summary>
/// Polls the outbox and hands pending messages to the configured transport.
/// Rows are claimed with UPDLOCK + READPAST inside a transaction, so several API instances can run
/// the dispatcher without picking up the same batch. Delivery is still at-least-once overall.
/// </summary>
public sealed class OutboxProcessor(
    IServiceScopeFactory scopeFactory,
    IOptions<MessagingOptions> options,
    TimeProvider timeProvider,
    ILogger<OutboxProcessor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        logger.LogInformation("Outbox processor started using {Transport} transport", settings.Transport);

        using var timer = new PeriodicTimer(settings.PollingInterval, timeProvider);
        do
        {
            try
            {
                // Drain quickly while there is a backlog, then fall back to the polling interval.
                while (await ProcessBatchAsync(stoppingToken) == settings.BatchSize && !stoppingToken.IsCancellationRequested)
                {
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                // Database outages must not kill the hosted service; the next tick retries.
                logger.LogError(exception, "Outbox batch failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    /// <summary>Processes one batch and returns how many messages are done with for now.</summary>
    public async Task<int> ProcessBatchAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<StarterDbContext>();
        var messages = scope.ServiceProvider.GetRequiredService<MessageFactory>();
        var transport = scope.ServiceProvider.GetRequiredService<IMessageTransport>();

        var handled = 0;
        var strategy = db.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async ct =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);

            var now = timeProvider.GetUtcNow();
            var batch = await db.OutboxMessages
                .FromSql($"""
                    SELECT TOP ({settings.BatchSize}) *
                    FROM OutboxMessages WITH (UPDLOCK, READPAST, ROWLOCK)
                    WHERE ProcessedAtUtc IS NULL AND DeadLetteredAtUtc IS NULL AND NextAttemptAtUtc <= {now}
                    ORDER BY OccurredAtUtc
                    """)
                .ToListAsync(ct);

            handled = 0;
            foreach (var row in batch)
            {
                if (!await TryDispatchAsync(messages, transport, row, settings, ct))
                {
                    break;
                }

                handled++;
            }

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }, cancellationToken);

        return handled;
    }

    /// <summary>Returns false when the transport is away, because the rest of the batch would fail as well.</summary>
    private async Task<bool> TryDispatchAsync(MessageFactory messages, IMessageTransport transport, OutboxMessage row, MessagingOptions settings, CancellationToken cancellationToken)
    {
        using var logScope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["MessageId"] = row.Id,
            ["MessageType"] = row.Type,
            ["CorrelationId"] = row.CorrelationId,
        });

        try
        {
            foreach (var message in await messages.CreateAsync(row, cancellationToken))
            {
                await transport.SendAsync(message, cancellationToken);
            }

            row.MarkProcessed(timeProvider.GetUtcNow());
        }
        catch (TransportUnavailableException exception)
        {
            logger.LogWarning(
                "Messages cannot be sent right now and stay in the outbox; trying again in {Delay} ({Reason})",
                settings.PollingInterval, exception.InnerException?.Message);
            return false;
        }
        catch (PoisonMessageException exception)
        {
            row.DeadLetter(exception.Message, timeProvider.GetUtcNow());
            logger.LogError(exception, "Message dead-lettered: it cannot be processed");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            row.RecordFailure(exception.Message, timeProvider.GetUtcNow(), settings.MaxAttempts, settings.RetryBaseDelay);
            if (row.DeadLetteredAtUtc is not null)
            {
                logger.LogError(exception, "Message dead-lettered after {Attempts} attempts", row.AttemptCount);
            }
            else
            {
                logger.LogWarning(exception, "Message delivery failed (attempt {Attempt}); retry at {NextAttempt}", row.AttemptCount, row.NextAttemptAtUtc);
            }
        }

        return true;
    }
}
