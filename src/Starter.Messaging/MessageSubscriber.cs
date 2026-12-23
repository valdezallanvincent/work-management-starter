using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Starter.Messaging;

/// <summary>One module's side of the conversation: its name and the messages it wants.</summary>
public interface IMessageSubscriber
{
    /// <summary>Also the name of the module's Service Bus subscription.</summary>
    string Name { get; }

    IReadOnlyCollection<string> MessageTypes { get; }

    /// <summary>Returns false when the message had already been processed.</summary>
    Task<bool> ConsumeAsync(IncomingMessage message, CancellationToken cancellationToken);
}

/// <summary>
/// Used by every transport: find the handler, run it, and save its changes together with the
/// processed-message record. That single transaction is what turns at-least-once delivery into an
/// effectively-once side effect.
/// </summary>
internal sealed class MessageSubscriber<TContext>(
    string name,
    IReadOnlyDictionary<string, HandlerRegistration> handlers,
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<MessageSubscriber<TContext>> logger) : IMessageSubscriber
    where TContext : DbContext
{
    private const int MaxAttempts = 3;

    public string Name => name;

    public IReadOnlyCollection<string> MessageTypes { get; } = [.. handlers.Keys];

    public async Task<bool> ConsumeAsync(IncomingMessage message, CancellationToken cancellationToken)
    {
        // The message starts its own trace. The conversation id is the trace id of the request that
        // caused it, so the two can be found from each other.
        using var activity = MessagingDiagnostics.Source.StartActivity($"process {message.Type}", ActivityKind.Consumer);
        activity?.SetTag("messaging.operation.type", "process");
        activity?.SetTag("messaging.consumer.group.name", name);
        activity?.SetTag("messaging.message.id", message.MessageId);
        activity?.SetTag("messaging.message.conversation_id", message.CorrelationId);

        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await ProcessAsync(message, cancellationToken);
                }
                catch (DbUpdateException) when (attempt < MaxAttempts)
                {
                    // Usually another message about the same thing was saved at the same moment. Nothing of this
                    // one was saved, so it can simply start again and see the change.
                }
            }
        }
        catch (Exception exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.Message);
            throw;
        }
    }

    private async Task<bool> ProcessAsync(IncomingMessage message, CancellationToken cancellationToken)
    {
        if (!handlers.TryGetValue(message.Type, out var handler))
        {
            throw new PoisonMessageException($"No handler is registered for message type '{message.Type}'.");
        }

        var payload = MessageJson.Deserialize(message.Payload, handler.MessageType);

        using var logScope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["MessageId"] = message.MessageId,
            ["MessageType"] = message.Type,
            ["CorrelationId"] = message.CorrelationId,
        });

        if (handler.OncePerMessage && await IsProcessedAsync(message.MessageId, cancellationToken))
        {
            logger.LogInformation("Duplicate message skipped (attempt {Attempt})", message.DeliveryAttempt);
            return false;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var context = new MessageContext(message.MessageId, message.CorrelationId, message.DeliveryAttempt);
        await handler.Invoke(scope.ServiceProvider, payload, context, cancellationToken);

        if (handler.OncePerMessage)
        {
            db.Set<ProcessedMessage>().Add(new ProcessedMessage { MessageId = message.MessageId, ProcessedAtUtc = timeProvider.GetUtcNow() });
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException) when (handler.OncePerMessage)
        {
            // Several deliveries of the same message can pass the check above together. The primary key
            // lets one of them save. The others roll back completely, so the side effect exists once.
            if (!await IsProcessedAsync(message.MessageId, cancellationToken))
            {
                throw;
            }

            logger.LogInformation("Message processed concurrently by another delivery; changes discarded");
            return false;
        }

        logger.LogDebug("Message processed");
        return true;
    }

    private async Task<bool> IsProcessedAsync(Guid messageId, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TContext>().Set<ProcessedMessage>()
            .AnyAsync(m => m.MessageId == messageId, cancellationToken);
    }
}

internal sealed record HandlerRegistration(
    Type MessageType,
    bool OncePerMessage,
    Func<IServiceProvider, object, MessageContext, CancellationToken, Task> Invoke);
