using Microsoft.Data.SqlTypes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Starter.Assistant.Content;

namespace Starter.Assistant.Search;

/// <summary>Makes the vectors that are missing or out of date.</summary>
internal sealed class Indexer(AssistantDbContext db, Embedder embedder, ILogger<Indexer> logger)
{
    // Small enough for a model on a laptop to finish well within Ai:EmbeddingTimeout.
    private const int BatchSize = 8;

    /// <summary>Returns how many documents were handled; zero means the index is complete.</summary>
    public async Task<int> IndexBatchAsync(CancellationToken cancellationToken)
    {
        var embeddedWith = embedder.Description;

        // The join leaves out comments whose work item has not arrived yet. Newest first, so that a large
        // backlog does not delay what people are working on now.
        var batch = await (
                from d in db.Documents
                join w in db.WorkItems on d.WorkItemId equals w.Id
                where !d.IsDeleted
                    && (d.EmbeddedWith != embeddedWith || d.EmbeddedTitleVersion != w.TitleVersion || d.EmbeddedTextVersion != d.TextVersion)
                orderby d.Version descending
                select new Pending(d.Id, w.Title, w.TitleVersion, d.Text, d.TextVersion))
            .Take(BatchSize)
            .ToListAsync(cancellationToken);

        if (batch.Count == 0)
        {
            return 0;
        }

        var vectors = await EmbedAsync(batch, cancellationToken);
        foreach (var (document, vector) in batch.Zip(vectors))
        {
            // Saves the versions that were read, not the current ones. If the title or text changed in the
            // meantime, the document counts as out of date and is picked up again. The same goes for two
            // instances that index the same document at once.
            await db.Documents
                .Where(d => d.Id == document.Id && !d.IsDeleted)
                .ExecuteUpdateAsync(
                    set => set
                        .SetProperty(d => d.Embedding, vector)
                        .SetProperty(d => d.EmbeddedWith, embeddedWith)
                        .SetProperty(d => d.EmbeddedTitleVersion, document.TitleVersion)
                        .SetProperty(d => d.EmbeddedTextVersion, document.TextVersion),
                    cancellationToken);
        }

        return batch.Count;
    }

    private async Task<IReadOnlyList<SqlVector<float>?>> EmbedAsync(List<Pending> batch, CancellationToken cancellationToken)
    {
        try
        {
            var vectors = await embedder.EmbedDocumentsAsync(batch.Select(d => (d.Title, d.Text)), cancellationToken);
            return vectors.Select(v => (SqlVector<float>?)v).ToList();
        }
        catch (TextRejectedException)
        {
            return await EmbedOneByOneAsync(batch, cancellationToken);
        }
    }

    /// <summary>One text that the model refuses must not keep the others from being indexed.</summary>
    private async Task<IReadOnlyList<SqlVector<float>?>> EmbedOneByOneAsync(List<Pending> batch, CancellationToken cancellationToken)
    {
        // If the model refuses even this, the settings are wrong rather than a text. The exception then
        // ends the batch, and it is tried again later.
        await embedder.EmbedDocumentsAsync([("test", null)], cancellationToken);

        var vectors = new List<SqlVector<float>?>();
        foreach (var document in batch)
        {
            try
            {
                vectors.Add((await embedder.EmbedDocumentsAsync([(document.Title, document.Text)], cancellationToken))[0]);
            }
            catch (TextRejectedException exception)
            {
                logger.LogWarning(exception, "The embedding model rejected document {DocumentId}; it cannot be found until its text changes", document.Id);
                vectors.Add(null);
            }
        }

        return vectors;
    }

    private sealed record Pending(Guid Id, string Title, long TitleVersion, string? Text, long TextVersion);
}
