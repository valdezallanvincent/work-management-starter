namespace Starter.Messaging;

/// <summary>
/// Where messages are handed over. Throwing means "not delivered, retry later". After several attempts the
/// message is given up, except when the reason is a <see cref="TransportUnavailableException"/>.
/// </summary>
public interface IMessageTransport
{
    Task SendAsync(OutgoingMessage message, CancellationToken cancellationToken);
}

/// <summary>
/// The transport itself does not work, for example because there is no connection. That says nothing about
/// the message, so the message waits for as long as it takes.
/// </summary>
public sealed class TransportUnavailableException(Exception innerException)
    : Exception("The message transport is not available.", innerException);

/// <summary>
/// Local transport: the outbox table is the queue and handlers run in this process. Durability comes
/// from SQL Server, not from memory. A crash after a handler commits but before the outbox row is
/// marked processed causes a redelivery, which the subscriber recognises.
/// </summary>
internal sealed class InProcessTransport(IEnumerable<IMessageSubscriber> subscribers) : IMessageTransport
{
    public async Task SendAsync(OutgoingMessage message, CancellationToken cancellationToken)
    {
        var incoming = new IncomingMessage(message.Id, message.Type, message.Payload, message.CorrelationId, message.Attempt);

        // As on a Service Bus topic, a message nobody subscribed to is simply dropped.
        foreach (var subscriber in subscribers.Where(s => s.MessageTypes.Contains(message.Type)))
        {
            await subscriber.ConsumeAsync(incoming, cancellationToken);
        }
    }
}
