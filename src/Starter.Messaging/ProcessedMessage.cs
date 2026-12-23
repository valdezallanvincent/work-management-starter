using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Starter.Messaging;

/// <summary>
/// Remembers that a message was handled, written in the same transaction as what the handler did.
/// Each module keeps its own table, because a transaction cannot span two databases.
/// </summary>
public sealed class ProcessedMessage
{
    public Guid MessageId { get; init; }

    public DateTimeOffset ProcessedAtUtc { get; init; }
}

public sealed class ProcessedMessageConfiguration : IEntityTypeConfiguration<ProcessedMessage>
{
    public void Configure(EntityTypeBuilder<ProcessedMessage> builder)
    {
        builder.ToTable("ProcessedMessages");
        builder.HasKey(m => m.MessageId);
        builder.Property(m => m.MessageId).ValueGeneratedNever();
    }
}
