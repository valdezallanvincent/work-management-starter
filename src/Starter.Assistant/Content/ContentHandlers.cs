using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Starter.Contracts;
using Starter.Messaging;

namespace Starter.Assistant.Content;

/// <summary>
/// Keeps the copies current. These handlers only store text and never call the model, so a slow model
/// cannot hold up messages. Making the vectors is a separate step: see EmbeddingWorker.
/// </summary>
/// <remarks>Handling a message twice gives the same result, so there is no record of processed messages.</remarks>
internal sealed class ContentHandlers(AssistantDbContext db, TimeProvider timeProvider, ILogger<ContentHandlers> logger) :
    IMessageHandler<WorkItemChangedMessage>,
    IMessageHandler<CommentChangedMessage>,
    IMessageHandler<CommentDeletedMessage>,
    IMessageHandler<UserChangedMessage>,
    IMessageHandler<ContentSyncCompletedMessage>
{
    public async Task HandleAsync(WorkItemChangedMessage message, MessageContext context, CancellationToken cancellationToken)
    {
        var item = await db.WorkItems.FindAsync([message.Id], cancellationToken)
            ?? db.WorkItems.Add(new WorkItemCopy { Id = message.Id }).Entity;

        if (item.TryAdvance(message.Version, message.SyncNumber))
        {
            item.ProjectId = message.ProjectId;
            item.SetTitle(message.Title);
            item.Status = message.Status;
            item.Priority = message.Priority;
            item.AssigneeId = message.AssigneeId;
            item.DueDate = message.DueDate;
        }

        var description = await GetDocumentAsync(message.Id, message.Id, isComment: false, cancellationToken);
        if (description.TryAdvance(message.Version, message.SyncNumber))
        {
            description.SetText(message.Description);
        }
    }

    public async Task HandleAsync(CommentChangedMessage message, MessageContext context, CancellationToken cancellationToken)
    {
        var comment = await GetDocumentAsync(message.Id, message.WorkItemId, isComment: true, cancellationToken);
        if (comment.TryAdvance(message.Version, message.SyncNumber))
        {
            comment.SetText(message.Body);
        }
    }

    public async Task HandleAsync(CommentDeletedMessage message, MessageContext context, CancellationToken cancellationToken)
    {
        var comment = await GetDocumentAsync(message.Id, message.WorkItemId, isComment: true, cancellationToken);
        comment.TryAdvance(comment.Version, message.SyncNumber);
        comment.Delete();
    }

    public async Task HandleAsync(UserChangedMessage message, MessageContext context, CancellationToken cancellationToken)
    {
        var person = await db.People.FindAsync([message.Id], cancellationToken)
            ?? db.People.Add(new PersonCopy { Id = message.Id }).Entity;

        if (person.TryAdvance(message.Version, message.SyncNumber))
        {
            person.DisplayName = message.DisplayName;
        }
    }

    /// <summary>
    /// Searches ignore copies from before the latest finished sync, so what is deleted here has already
    /// stopped being visible. That also covers a late message that brings one of them back.
    /// </summary>
    public async Task HandleAsync(ContentSyncCompletedMessage message, MessageContext context, CancellationToken cancellationToken)
    {
        var number = message.SyncNumber;
        if (!await db.CompletedSyncs.AnyAsync(s => s.Number == number, cancellationToken))
        {
            db.CompletedSyncs.Add(new CompletedSync { Number = number, CompletedAtUtc = timeProvider.GetUtcNow() });
        }

        var removed = await db.Documents.Where(d => d.SyncNumber < number).ExecuteDeleteAsync(cancellationToken);
        await db.WorkItems.Where(w => w.SyncNumber < number).ExecuteDeleteAsync(cancellationToken);
        await db.People.Where(p => p.SyncNumber < number).ExecuteDeleteAsync(cancellationToken);

        logger.LogInformation("Content sync {SyncNumber} finished; {Count} outdated texts removed", number, removed);
    }

    private async Task<Document> GetDocumentAsync(Guid id, Guid workItemId, bool isComment, CancellationToken cancellationToken) =>
        await db.Documents.FindAsync([id], cancellationToken)
        ?? db.Documents.Add(new Document { Id = id, WorkItemId = workItemId, IsComment = isComment }).Entity;
}
