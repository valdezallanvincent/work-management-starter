using System.ComponentModel.DataAnnotations;

namespace Starter.Assistant;

public sealed class AiOptions : IValidatableObject
{
    public const string SectionName = "Ai";

    /// <summary>Everything AI-related is off unless this is set: no tables, no model calls, no background work.</summary>
    public bool Enabled { get; set; }

    /// <summary>Any OpenAI-compatible endpoint: Ollama, OpenAI, or Azure OpenAI's /openai/v1/ path.</summary>
    public string? Endpoint { get; set; }

    /// <summary>From user secrets or the environment. Ollama does not need one.</summary>
    public string? ApiKey { get; set; }

    public string ChatModel { get; set; } = string.Empty;

    public string EmbeddingModel { get; set; } = string.Empty;

    /// <summary>Some embedding models, including nomic-embed-text, expect the purpose at the start of the text.</summary>
    public string DocumentPrefix { get; set; } = string.Empty;

    public string QueryPrefix { get; set; } = string.Empty;

    /// <summary>Cosine distance, 0 to 2, above which items are not similar. Depends on the embedding model.</summary>
    [Range(0.0, 2.0)]
    public double SimilarMaxDistance { get; set; } = 0.25;

    /// <summary>Cosine distance above which text is not relevant to a question. Depends on the embedding model.</summary>
    [Range(0.0, 2.0)]
    public double AnswerMaxDistance { get; set; } = 0.45;

    [Range(1, 20)]
    public int MaxSources { get; set; } = 6;

    [Range(50, 4000)]
    public int MaxAnswerTokens { get; set; } = 400;

    /// <summary>How much the wording may vary. At 0 the answers are steady. Leave it empty for a model that refuses this setting.</summary>
    [Range(0.0, 2.0)]
    public float? Temperature { get; set; } = 0;

    [Range(typeof(TimeSpan), "00:00:01", "00:05:00")]
    public TimeSpan ChatTimeout { get; set; } = TimeSpan.FromSeconds(60);

    [Range(typeof(TimeSpan), "00:00:01", "00:05:00")]
    public TimeSpan EmbeddingTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How often to look for new or changed text once everything is indexed.</summary>
    [Range(typeof(TimeSpan), "00:00:00.100", "00:10:00")]
    public TimeSpan IndexingInterval { get; set; } = TimeSpan.FromSeconds(2);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!Enabled)
        {
            yield break;
        }

        if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out _))
        {
            yield return new ValidationResult("Ai:Endpoint must be an absolute URL when Ai:Enabled is true.", [nameof(Endpoint)]);
        }

        if (string.IsNullOrWhiteSpace(ChatModel) || string.IsNullOrWhiteSpace(EmbeddingModel))
        {
            yield return new ValidationResult("Ai:ChatModel and Ai:EmbeddingModel are required when Ai:Enabled is true.", [nameof(ChatModel), nameof(EmbeddingModel)]);
        }
    }
}
