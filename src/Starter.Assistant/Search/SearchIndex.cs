using Microsoft.Data.SqlTypes;
using Microsoft.EntityFrameworkCore;
using Starter.Assistant.Content;

namespace Starter.Assistant.Search;

public interface ISearchIndex
{
    Task<IReadOnlyList<SearchHit>> FindSimilarItemsAsync(Guid projectId, string title, int take, double maxDistance, CancellationToken cancellationToken);

    /// <summary>Searches the work items and comments of one project.</summary>
    Task<IReadOnlyList<SearchHit>> SearchProjectAsync(Guid projectId, string question, int take, double maxDistance, CancellationToken cancellationToken);
}

public sealed record SearchHit(
    Guid WorkItemId,
    bool IsComment,
    string Title,
    string Status,
    string Priority,
    string? AssigneeName,
    DateOnly? DueDate,
    string? Text,
    double Distance);

/// <summary>
/// Vector search inside SQL Server. The distance is computed for every document of the project, which is
/// exact, and fast for thousands of rows; larger projects would need a vector index.
/// </summary>
internal sealed class SearchIndex(AssistantDbContext db, Embedder embedder) : ISearchIndex
{
    public async Task<IReadOnlyList<SearchHit>> FindSimilarItemsAsync(Guid projectId, string title, int take, double maxDistance, CancellationToken cancellationToken)
    {
        // Compared as a document, not as a question: it is the same kind of text as what it is compared with.
        var vector = await EmbedAsync(async () => (await embedder.EmbedDocumentsAsync([(title, null)], cancellationToken))[0]);
        return await SearchAsync(projectId, vector, itemsOnly: true, take, maxDistance, cancellationToken);
    }

    public async Task<IReadOnlyList<SearchHit>> SearchProjectAsync(Guid projectId, string question, int take, double maxDistance, CancellationToken cancellationToken)
    {
        var vector = await EmbedAsync(() => embedder.EmbedQuestionAsync(question, cancellationToken));
        return await SearchAsync(projectId, vector, itemsOnly: false, take, maxDistance, cancellationToken);
    }

    private async Task<IReadOnlyList<SearchHit>> SearchAsync(Guid projectId, SqlVector<float> vector, bool itemsOnly, int take, double maxDistance, CancellationToken cancellationToken)
    {
        var embeddedWith = embedder.Description;
        var lastSync = await db.CompletedSyncs.MaxAsync(s => (int?)s.Number, cancellationToken) ?? 0;

        // The project filter is part of the query, so text from other projects never reaches the caller
        // or the model. Per-project membership, if added, belongs in this same filter.
        return await (
                from d in db.Documents.AsNoTracking()
                join w in db.WorkItems on d.WorkItemId equals w.Id
                join p in db.People on w.AssigneeId equals p.Id into people
                from p in people.DefaultIfEmpty()
                where w.ProjectId == projectId
                    && d.EmbeddedWith == embeddedWith && d.Embedding != null
                    && !d.IsDeleted && d.SyncNumber >= lastSync
                    && (!itemsOnly || !d.IsComment)
                let distance = EF.Functions.VectorDistance("cosine", d.Embedding!.Value, vector)
                where distance <= maxDistance
                orderby distance
                select new SearchHit(
                    w.Id, d.IsComment, w.Title, w.Status, w.Priority, p != null ? p.DisplayName : null, w.DueDate, d.Text, distance))
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    /// <summary>For someone who is waiting, a rejected text and a missing model come down to the same thing.</summary>
    private static async Task<SqlVector<float>> EmbedAsync(Func<Task<SqlVector<float>>> embed)
    {
        try
        {
            return await embed();
        }
        catch (TextRejectedException exception)
        {
            throw new AssistantUnavailableException(exception);
        }
    }
}
