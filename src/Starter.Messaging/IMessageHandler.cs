using Starter.Contracts;

namespace Starter.Messaging;

/// <summary>
/// Handles one kind of message. Handlers only stage changes on the module's <c>DbContext</c>. The
/// subscriber saves them, together with the record that the message was processed.
/// </summary>
public interface IMessageHandler<in TMessage>
    where TMessage : class, IMessage
{
    Task HandleAsync(TMessage message, MessageContext context, CancellationToken cancellationToken);
}

public sealed record MessageContext(Guid MessageId, string? CorrelationId, int DeliveryAttempt);
