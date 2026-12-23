using Microsoft.EntityFrameworkCore;
using Starter.Contracts;
using Starter.Domain.Projects;
using Starter.Domain.Users;
using Starter.Domain.WorkItems;
using Starter.Infrastructure.Persistence;
using Starter.Messaging;

namespace Starter.Infrastructure.Messaging;

/// <summary>
/// Turns a stored event into the messages to send. The event only says what happened to which record.
/// The message is built from the data at the moment of sending, so it is complete, and a retry sends
/// the current content instead of an old one.
/// </summary>
internal sealed class MessageFactory(StarterDbContext db, ContentReader content)
{
    /// <summary>Returns nothing when the record is gone, in which case another event tells the rest.</summary>
    public async Task<IReadOnlyList<OutgoingMessage>> CreateAsync(OutboxMessage row, CancellationToken cancellationToken) =>
        OutboxEvents.Read(row) switch
        {
            WorkItemAssigned e => [await CreateAssignedAsync(e, row, cancellationToken)],
            WorkItemChanged e => ToOutgoing(row, await content.ReadAsync(db.WorkItems.Where(w => w.Id == e.WorkItemId), cancellationToken)),
            ProjectArchived e => ToOutgoing(row, await content.ReadAsync(
                db.WorkItems.Where(w => w.ProjectId == e.ProjectId && w.Status == WorkItemStatus.Cancelled), cancellationToken)),
            CommentChanged e => ToOutgoing(row, await content.ReadAsync(db.WorkItemComments.Where(c => c.Id == e.CommentId), cancellationToken)),
            CommentDeleted e => ToOutgoing(row, [new CommentDeletedMessage(e.CommentId, e.WorkItemId, await content.GetSyncNumberAsync(cancellationToken))]),
            UserChanged e => ToOutgoing(row, await content.ReadAsync(db.Users.Where(u => u.Id == e.UserId), cancellationToken)),
            var other => throw new InvalidOperationException($"There is no message for {other.GetType().Name}."),
        };

    /// <summary>Uses the id of the outbox row, so that a receiver can recognise a repeated delivery.</summary>
    private async Task<OutgoingMessage> CreateAssignedAsync(WorkItemAssigned e, OutboxMessage row, CancellationToken cancellationToken)
    {
        var assignedBy = await db.Users.Where(u => u.Id == e.AssignedById).Select(u => u.DisplayName).FirstOrDefaultAsync(cancellationToken);
        var message = new WorkItemAssignedMessage(e.WorkItemId, e.ProjectId, e.Title, e.AssigneeId, e.AssignedById, assignedBy, e.OccurredAtUtc);
        return OutgoingMessage.Create(message, row.Id, row.CorrelationId, row.AttemptCount + 1);
    }

    /// <summary>
    /// Content messages do no harm when repeated and one row can lead to several, so each gets an id of its
    /// own. With a shared id, the broker's duplicate detection would drop all but the first.
    /// </summary>
    private static List<OutgoingMessage> ToOutgoing<TMessage>(OutboxMessage row, IReadOnlyList<TMessage> messages)
        where TMessage : class, IMessage =>
        messages.Select(m => OutgoingMessage.Create(m, Guid.CreateVersion7(), row.CorrelationId, row.AttemptCount + 1)).ToList();
}
