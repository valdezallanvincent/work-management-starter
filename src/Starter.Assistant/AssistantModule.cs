using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenAI;
using Starter.Assistant.Content;
using Starter.Assistant.Search;
using Starter.Contracts;
using Starter.Messaging;
using Starter.ServiceDefaults;

namespace Starter.Assistant;

/// <summary>
/// Everything about the AI features: tables, message handlers, indexing and endpoints. The API includes
/// this module by default; Starter.Assistant.Service runs it as a process of its own.
/// </summary>
public static class AssistantModule
{
    /// <summary>The module's Service Bus subscription.</summary>
    public const string SubscriberName = "assistant";

    private const string TelemetrySource = "Starter.Assistant";

    public static IServiceCollection AddAssistantModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AiOptions>().BindConfiguration(AiOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton<IExceptionMapper, AssistantExceptionMapper>();
        services.AddControllers().AddApplicationPart(typeof(AssistantModule).Assembly);

        if (!configuration.GetValue<bool>($"{AiOptions.SectionName}:{nameof(AiOptions.Enabled)}"))
        {
            // Only the endpoints remain, so that the client can find out that the assistant is off.
            return services.AddScoped<IAssistantService, DisabledAssistantService>();
        }

        services.AddModuleDatabase<AssistantDbContext>(configuration, AssistantDbContext.Schema);
        services.AddMessageSubscriber<AssistantDbContext>(SubscriberName, messages => messages
            .HandleRepeatable<WorkItemChangedMessage, ContentHandlers>()
            .HandleRepeatable<CommentChangedMessage, ContentHandlers>()
            .HandleRepeatable<CommentDeletedMessage, ContentHandlers>()
            .HandleRepeatable<UserChangedMessage, ContentHandlers>()
            .HandleRepeatable<ContentSyncCompletedMessage, ContentHandlers>());

        // Clients are thread-safe and pool connections, so there is one of each per application.
        services.AddChatClient(provider => CreateClient(provider, o => o.ChatTimeout)
                .GetChatClient(Options(provider).ChatModel).AsIChatClient())
            .UseOpenTelemetry(sourceName: TelemetrySource);
        services.AddEmbeddingGenerator(provider => CreateClient(provider, o => o.EmbeddingTimeout)
                .GetEmbeddingClient(Options(provider).EmbeddingModel).AsIEmbeddingGenerator())
            .UseOpenTelemetry(sourceName: TelemetrySource);

        services.AddSingleton<Embedder>();
        services.AddScoped<Indexer>();
        services.AddScoped<ISearchIndex, SearchIndex>();
        services.AddScoped<IAssistantService, AssistantService>();
        services.AddHostedService<EmbeddingWorker>();
        return services;
    }

    private static AiOptions Options(IServiceProvider provider) => provider.GetRequiredService<IOptions<AiOptions>>().Value;

    private static OpenAIClient CreateClient(IServiceProvider provider, Func<AiOptions, TimeSpan> timeout)
    {
        var settings = Options(provider);
        // The client insists on a key even though Ollama ignores it.
        var key = string.IsNullOrWhiteSpace(settings.ApiKey) ? "not-needed" : settings.ApiKey;
        return new OpenAIClient(new ApiKeyCredential(key), new OpenAIClientOptions
        {
            Endpoint = new Uri(settings.Endpoint!),
            NetworkTimeout = timeout(settings),
            // By default the client tries three more times, each with the full timeout, so someone waiting
            // for a model that hangs would wait four times as long. Indexing has its own retry.
            RetryPolicy = new ClientRetryPolicy(maxRetries: 0),
        });
    }
}
