using Starter.Messaging;

namespace Starter.Infrastructure.Messaging;

/// <summary>
/// A domain event that still has to be passed on, saved in the same transaction as the change that raised
/// it. So a change is never saved without its event, and no event is sent for a change that was rolled back.
/// </summary>
public sealed class OutboxMessage
{
    private OutboxMessage()
    {
    }

    public Guid Id { get; private set; }

    public string Type { get; private set; } = null!;

    public string Payload { get; private set; } = null!;

    public string? CorrelationId { get; private set; }

    public DateTimeOffset OccurredAtUtc { get; private set; }

    public DateTimeOffset NextAttemptAtUtc { get; private set; }

    public int AttemptCount { get; private set; }

    public DateTimeOffset? ProcessedAtUtc { get; private set; }

    public DateTimeOffset? DeadLetteredAtUtc { get; private set; }

    public string? LastError { get; private set; }

    public static OutboxMessage Create(string type, string payload, DateTimeOffset now, string? correlationId) => new()
    {
        Id = Guid.CreateVersion7(),
        Type = type,
        Payload = payload,
        CorrelationId = correlationId,
        OccurredAtUtc = now,
        NextAttemptAtUtc = now,
    };

    public void MarkProcessed(DateTimeOffset now)
    {
        ProcessedAtUtc = now;
        LastError = null;
    }

    public void RecordFailure(string error, DateTimeOffset now, int maxAttempts, TimeSpan baseDelay)
    {
        AttemptCount++;
        LastError = error.Length > 2000 ? error[..2000] : error;

        if (AttemptCount >= maxAttempts)
        {
            DeadLetteredAtUtc = now;
            return;
        }

        NextAttemptAtUtc = now + MessagingOptions.RetryDelay(baseDelay, AttemptCount);
    }

    public void DeadLetter(string error, DateTimeOffset now)
    {
        AttemptCount++;
        LastError = error.Length > 2000 ? error[..2000] : error;
        DeadLetteredAtUtc = now;
    }
}
