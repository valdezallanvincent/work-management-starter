using System.ComponentModel.DataAnnotations;

namespace Starter.Messaging;

public enum MessageTransport
{
    /// <summary>Handlers run in this process, fed directly from the SQL outbox. No broker required.</summary>
    InProcess,

    /// <summary>Messages go through an Azure Service Bus topic, so other processes can receive them.</summary>
    AzureServiceBus,
}

public sealed class MessagingOptions
{
    public const string SectionName = "Messaging";

    /// <summary>Turns the background dispatcher and consumers on or off; tests drive them directly.</summary>
    public bool Enabled { get; set; } = true;

    public MessageTransport Transport { get; set; } = MessageTransport.InProcess;

    [Range(typeof(TimeSpan), "00:00:00.100", "00:10:00")]
    public TimeSpan PollingInterval { get; set; } = TimeSpan.FromSeconds(2);

    [Range(1, 500)]
    public int BatchSize { get; set; } = 20;

    /// <summary>Outbox attempts. With Service Bus, the subscription's MaxDeliveryCount limits deliveries.</summary>
    [Range(1, 50)]
    public int MaxAttempts { get; set; } = 5;

    [Range(typeof(TimeSpan), "00:00:00.100", "01:00:00")]
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(5);

    public ServiceBusOptions ServiceBus { get; set; } = new();

    /// <summary>Exponential backoff with a ceiling: 1x, 2x, 4x ... capped at 64x the base delay.</summary>
    public static TimeSpan RetryDelay(TimeSpan baseDelay, int failedAttempts) =>
        baseDelay * Math.Pow(2, Math.Clamp(failedAttempts - 1, 0, 6));
}

public sealed class ServiceBusOptions
{
    /// <summary>Supplied via environment variable or user secrets, never committed.</summary>
    public string? ConnectionString { get; set; }

    /// <summary>Each module listens on its own subscription of this topic.</summary>
    public string TopicName { get; set; } = "starter-events";

    [Range(1, 64)]
    public int MaxConcurrentCalls { get; set; } = 4;
}
