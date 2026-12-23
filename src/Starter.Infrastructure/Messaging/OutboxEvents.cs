using Starter.Domain.Common;
using Starter.Domain.Projects;
using Starter.Domain.Users;
using Starter.Domain.WorkItems;
using Starter.Messaging;

namespace Starter.Infrastructure.Messaging;

/// <summary>
/// The domain events that other modules hear about, and the names they are stored under. The names are
/// in the database, so a class can be renamed but its name here must stay.
/// </summary>
internal sealed class OutboxEvents(bool contentIsWanted)
{
    private static readonly Dictionary<string, Type> Types = new(StringComparer.Ordinal)
    {
        ["work-item-assigned.v1"] = typeof(WorkItemAssigned),
        ["work-item-changed.v1"] = typeof(WorkItemChanged),
        ["project-archived.v1"] = typeof(ProjectArchived),
        ["comment-changed.v1"] = typeof(CommentChanged),
        ["comment-deleted.v1"] = typeof(CommentDeleted),
        ["user-changed.v1"] = typeof(UserChanged),
    };

    private static readonly Dictionary<Type, string> Names = Types.ToDictionary(t => t.Value, t => t.Key);

    /// <summary>
    /// Returns null when nobody wants to hear about the event. Only the assistant follows content, so
    /// with AI off those events are not stored at all.
    /// </summary>
    public OutboxMessage? ToRow(IDomainEvent domainEvent, DateTimeOffset now, string? correlationId)
    {
        if (!Names.TryGetValue(domainEvent.GetType(), out var name))
        {
            // Failing the save is intentional: a forgotten event would otherwise be silently lost.
            throw new InvalidOperationException($"Domain event {domainEvent.GetType().Name} is not registered for the outbox.");
        }

        return contentIsWanted || domainEvent is WorkItemAssigned
            ? OutboxMessage.Create(name, MessageJson.Serialize(domainEvent, domainEvent.GetType()), now, correlationId)
            : null;
    }

    public static IDomainEvent Read(OutboxMessage row) =>
        Types.TryGetValue(row.Type, out var type)
            ? (IDomainEvent)MessageJson.Deserialize(row.Payload, type)
            : throw new PoisonMessageException($"Unknown event type '{row.Type}'.");
}
