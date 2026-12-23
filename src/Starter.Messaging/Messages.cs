using System.Text.Json;
using Starter.Contracts;

namespace Starter.Messaging;

/// <summary>A message on its way out, already serialized.</summary>
public sealed record OutgoingMessage(Guid Id, string Type, string Payload, string? CorrelationId, int Attempt = 1)
{
    public static OutgoingMessage Create<TMessage>(TMessage message, Guid id, string? correlationId, int attempt = 1)
        where TMessage : class, IMessage =>
        new(id, TMessage.Name, MessageJson.Serialize(message), correlationId, attempt);
}

/// <summary>A message as it was received, before anything is known about its type.</summary>
public sealed record IncomingMessage(Guid MessageId, string Type, string Payload, string? CorrelationId, int DeliveryAttempt);

public static class MessageJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static string Serialize(object value, Type type) => JsonSerializer.Serialize(value, type, Options);

    public static object Deserialize(string payload, Type type)
    {
        try
        {
            return JsonSerializer.Deserialize(payload, type, Options) ?? throw new PoisonMessageException("Message payload was empty.");
        }
        catch (JsonException exception)
        {
            throw new PoisonMessageException("Message payload could not be deserialized.", exception);
        }
    }
}

/// <summary>
/// The message can never succeed (unknown type, unreadable payload), so retrying is pointless and
/// it is dead-lettered straight away.
/// </summary>
public sealed class PoisonMessageException(string message, Exception? innerException = null)
    : Exception(message, innerException);
