using Azure.Messaging.ServiceBus;

namespace Starter.Messaging.ServiceBus;

/// <summary>
/// Publishes to the topic. MessageId is the outbox id, so if a send succeeds but the outbox update does
/// not, the resend can be dropped by the topic's duplicate detection (when enabled) and is otherwise
/// recognised by the subscriber. Subscriptions select messages by Subject.
/// </summary>
internal sealed class ServiceBusTransport(ServiceBusSender sender) : IMessageTransport
{
    public async Task SendAsync(OutgoingMessage message, CancellationToken cancellationToken)
    {
        try
        {
            await sender.SendMessageAsync(
                new ServiceBusMessage(BinaryData.FromString(message.Payload))
                {
                    MessageId = message.Id.ToString(),
                    CorrelationId = message.CorrelationId,
                    Subject = message.Type,
                    ContentType = "application/json",
                },
                cancellationToken);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or ServiceBusException { Reason: not ServiceBusFailureReason.MessageSizeExceeded })
        {
            // No connection, no such topic, a wrong key: the next message would fail in the same way.
            throw new TransportUnavailableException(exception);
        }
    }
}
