using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Starter.Messaging.ServiceBus;

/// <summary>
/// Receives from the subscription of every module in this process, in peek-lock mode. Success
/// completes the message. A transient failure abandons it, so the broker redelivers it until the
/// subscription's MaxDeliveryCount moves it to the dead-letter queue. Messages that can never succeed
/// are dead-lettered immediately.
/// </summary>
internal sealed class ServiceBusConsumerService(
    ServiceBusClient client,
    IEnumerable<IMessageSubscriber> subscribers,
    IOptions<MessagingOptions> options,
    TimeProvider timeProvider,
    ILogger<ServiceBusConsumerService> logger) : BackgroundService
{
    private readonly List<ServiceBusProcessor> _processors = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value.ServiceBus;
        foreach (var subscriber in subscribers)
        {
            var processor = client.CreateProcessor(settings.TopicName, subscriber.Name, new ServiceBusProcessorOptions
            {
                AutoCompleteMessages = false,
                MaxConcurrentCalls = settings.MaxConcurrentCalls,
                ReceiveMode = ServiceBusReceiveMode.PeekLock,
            });
            processor.ProcessMessageAsync += args => HandleMessageAsync(subscriber, args);
            processor.ProcessErrorAsync += HandleErrorAsync;
            _processors.Add(processor);

            await processor.StartProcessingAsync(stoppingToken);
            logger.LogInformation("Service Bus consumer listening on {Topic}/{Subscription}", settings.TopicName, subscriber.Name);
        }

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        foreach (var processor in _processors)
        {
            await processor.StopProcessingAsync(cancellationToken);
            await processor.DisposeAsync();
        }

        await base.StopAsync(cancellationToken);
    }

    private async Task HandleMessageAsync(IMessageSubscriber subscriber, ProcessMessageEventArgs args)
    {
        var message = args.Message;
        if (!Guid.TryParse(message.MessageId, out var messageId))
        {
            await args.DeadLetterMessageAsync(message, "InvalidMessageId", "MessageId is not a GUID.", args.CancellationToken);
            return;
        }

        try
        {
            await subscriber.ConsumeAsync(
                new IncomingMessage(messageId, message.Subject, message.Body.ToString(), message.CorrelationId, message.DeliveryCount),
                args.CancellationToken);
            await args.CompleteMessageAsync(message, args.CancellationToken);
        }
        catch (PoisonMessageException exception)
        {
            logger.LogError(exception, "Dead-lettering message {MessageId}", messageId);
            await args.DeadLetterMessageAsync(message, "PoisonMessage", exception.Message, args.CancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // An abandoned message comes back at once. Without a pause, a database that is away for a few
            // seconds would use up every delivery and send good messages to the dead-letter queue.
            var delay = MessagingOptions.RetryDelay(options.Value.RetryBaseDelay, message.DeliveryCount);
            logger.LogWarning(exception, "Message {MessageId} failed on delivery {DeliveryCount}; trying again in {Delay}", messageId, message.DeliveryCount, delay);
            await Task.Delay(delay, timeProvider, args.CancellationToken);
            await args.AbandonMessageAsync(message, cancellationToken: args.CancellationToken);
        }
    }

    private Task HandleErrorAsync(ProcessErrorEventArgs args)
    {
        logger.LogError(args.Exception, "Service Bus processor error from {Source} on {Entity}", args.ErrorSource, args.EntityPath);
        return Task.CompletedTask;
    }
}
