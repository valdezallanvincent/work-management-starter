using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Starter.Assistant.Content;
using Starter.Assistant.Search;

namespace Starter.IntegrationTests;

/// <summary>Predictable stand-ins for the models. They prove the wiring, not the quality of answers.</summary>
internal static class FakeModels
{
    /// <summary>Switches AI on with the stand-ins. Tests run the indexer themselves, so results do not depend on timing.</summary>
    public static IWebHostBuilder UseFakeModels(this IWebHostBuilder builder, WordEmbeddings embeddings) => builder
        .UseSetting("Ai:Enabled", "true")
        .UseSetting("Ai:SimilarMaxDistance", "0.5")
        .UseSetting("Ai:AnswerMaxDistance", "0.8")
        .UseSetting("RateLimiting:AssistantPermitsPerMinute", "2")
        .ConfigureTestServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IEmbeddingGenerator<string, Embedding<float>>>(embeddings));
            services.Replace(ServiceDescriptor.Singleton<IChatClient>(new CitingChat()));
            services.RemoveEmbeddingWorker();
        });

    public static void RemoveEmbeddingWorker(this IServiceCollection services) =>
        services.Remove(services.Single(s => s.ServiceType == typeof(IHostedService) && s.ImplementationType == typeof(EmbeddingWorker)));

    public static async Task IndexAsync(this IServiceProvider services, CancellationToken cancellationToken)
    {
        int handled;
        do
        {
            await using var scope = services.CreateAsyncScope();
            handled = await scope.ServiceProvider.GetRequiredService<Indexer>().IndexBatchAsync(cancellationToken);
        }
        while (handled > 0);
    }

    private sealed class CitingChat : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "See the first source [1].")));

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}

/// <summary>One dimension per word, so texts are close exactly when they share words.</summary>
internal sealed class WordEmbeddings : IEmbeddingGenerator<string, Embedding<float>>
{
    public bool IsDown { get; set; }

    /// <summary>Texts containing this word are refused, the way a real model refuses text that is too long.</summary>
    public string? RejectedWord { get; set; }

    /// <summary>Runs before the next call returns, to test what happens to changes made in the meantime.</summary>
    public Func<Task>? DuringNextCall { get; set; }

    public List<string> Texts { get; } = [];

    public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var texts = values.ToList();
        if (IsDown)
        {
            throw new HttpRequestException("connection refused");
        }

        if (RejectedWord is not null && texts.Any(t => t.Contains(RejectedWord, StringComparison.Ordinal)))
        {
            throw new ClientResultException("the input is too long", new BadRequest());
        }

        Texts.AddRange(texts);
        if (DuringNextCall is { } action)
        {
            DuringNextCall = null;
            await action();
        }

        return new GeneratedEmbeddings<Embedding<float>>(texts.Select(t => new Embedding<float>(ToVector(t))));
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }

    private static float[] ToVector(string text)
    {
        var vector = new float[Document.Dimensions];
        foreach (var word in text.Split([' ', '\n', ':', '.', '?'], StringSplitOptions.RemoveEmptyEntries).Where(w => !w.StartsWith("search_", StringComparison.Ordinal)))
        {
            var hash = word.ToUpperInvariant().Aggregate(17u, (h, c) => (h * 31) + c);
            vector[hash % vector.Length] += 1;
        }

        return vector;
    }

    private sealed class BadRequest : PipelineResponse
    {
        public override int Status => 400;

        public override string ReasonPhrase => "Bad Request";

        public override Stream? ContentStream { get; set; }

        public override BinaryData Content => BinaryData.FromString(string.Empty);

        protected override PipelineResponseHeaders HeadersCore => throw new NotSupportedException();

        public override BinaryData BufferContent(CancellationToken cancellationToken = default) => Content;

        public override ValueTask<BinaryData> BufferContentAsync(CancellationToken cancellationToken = default) => new(Content);

        public override void Dispose()
        {
        }
    }
}
