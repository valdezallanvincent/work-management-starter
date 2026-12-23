using System.ClientModel;
using Microsoft.Data.SqlTypes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Starter.Assistant.Content;

namespace Starter.Assistant.Search;

/// <summary>Turns text into vectors: lists of numbers that are close together when texts mean much the same.</summary>
internal sealed class Embedder(IEmbeddingGenerator<string, Embedding<float>> generator, IOptions<AiOptions> options)
{
    private const int MaxTextLength = 6000;

    private AiOptions Settings => options.Value;

    /// <summary>Stored with each vector. Changing the model or the prefix makes all of them out of date.</summary>
    public string Description => $"{Settings.EmbeddingModel}|{Settings.DocumentPrefix}";

    public Task<IReadOnlyList<SqlVector<float>>> EmbedDocumentsAsync(IEnumerable<(string Title, string? Text)> documents, CancellationToken cancellationToken) =>
        EmbedAsync(documents.Select(d => Settings.DocumentPrefix + Limit($"{d.Title}\n{d.Text}".Trim())).ToList(), cancellationToken);

    public async Task<SqlVector<float>> EmbedQuestionAsync(string question, CancellationToken cancellationToken) =>
        (await EmbedAsync([Settings.QueryPrefix + Limit(question)], cancellationToken))[0];

    private async Task<IReadOnlyList<SqlVector<float>>> EmbedAsync(List<string> texts, CancellationToken cancellationToken)
    {
        GeneratedEmbeddings<Embedding<float>> result;
        try
        {
            result = await generator.GenerateAsync(texts, new EmbeddingGenerationOptions { Dimensions = Document.Dimensions }, cancellationToken);
        }
        catch (ClientResultException exception) when (exception.Status is 400 or 413 or 422)
        {
            throw new TextRejectedException(exception);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AssistantUnavailableException(exception);
        }

        if (result.Count != texts.Count || result.Any(e => e.Vector.Length != Document.Dimensions))
        {
            throw new InvalidOperationException($"Embedding model '{Settings.EmbeddingModel}' must return {Document.Dimensions} dimensions per text.");
        }

        return result.Select(e => new SqlVector<float>(e.Vector)).ToList();
    }

    private static string Limit(string text) => text.Length <= MaxTextLength ? text : text[..MaxTextLength];
}

/// <summary>The model refused the text itself, for example because it is too long. Sending it again would not help.</summary>
internal sealed class TextRejectedException(Exception innerException)
    : Exception("The embedding model rejected the text.", innerException);
