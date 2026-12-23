using Microsoft.Extensions.Logging;
using Starter.Contracts;
using Starter.Messaging;

namespace Starter.Notifications;

/// <summary>
/// Notifies the assignee. Runs from the outbox, so the assignment request does not wait for it, and a
/// failure here never rolls back an assignment.
/// </summary>
internal sealed class WorkItemAssignedHandler(
    NotificationsDbContext db,
    TimeProvider timeProvider,
    ILogger<WorkItemAssignedHandler> logger) : IMessageHandler<WorkItemAssignedMessage>
{
    public Task HandleAsync(WorkItemAssignedMessage message, MessageContext context, CancellationToken cancellationToken)
    {
        if (message.AssigneeId == message.AssignedById)
        {
            logger.LogDebug("Skipping notification for self-assignment of work item {WorkItemId}", message.WorkItemId);
            return Task.CompletedTask;
        }

        db.Notifications.Add(new Notification
        {
            RecipientId = message.AssigneeId,
            Message = message.AssignedByName is null
                ? $"You were assigned \"{Truncate(message.Title)}\"."
                : $"{message.AssignedByName} assigned you \"{Truncate(message.Title)}\".",
            WorkItemId = message.WorkItemId,
            CreatedAtUtc = timeProvider.GetUtcNow(),
        });
        logger.LogInformation(
            "Notification staged for assignee {AssigneeId} of work item {WorkItemId} (message {MessageId})",
            message.AssigneeId, message.WorkItemId, context.MessageId);
        return Task.CompletedTask;
    }

    private static string Truncate(string title) => title.Length <= 120 ? title : string.Concat(title.AsSpan(0, 117), "...");
}
