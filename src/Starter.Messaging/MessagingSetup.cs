using Azure.Messaging.ServiceBus;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Starter.Contracts;
using Starter.Messaging.ServiceBus;

namespace Starter.Messaging;

public static class MessagingSetup
{
    /// <summary>Adds the configured transport and, with Service Bus, the consumer for this process's modules.</summary>
    public static IServiceCollection AddMessaging(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<MessagingOptions>().BindConfiguration(MessagingOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        var settings = configuration.GetSection(MessagingOptions.SectionName).Get<MessagingOptions>() ?? new MessagingOptions();

        if (settings.Transport == MessageTransport.InProcess)
        {
            return services.AddSingleton<IMessageTransport, InProcessTransport>();
        }

        var connectionString = settings.ServiceBus.ConnectionString;
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("Messaging:Transport is AzureServiceBus but Messaging:ServiceBus:ConnectionString is not configured.");
        }

        // ServiceBusClient and its senders are thread-safe and expensive to create: one per application.
        services.AddSingleton(_ => new ServiceBusClient(connectionString));
        services.AddSingleton(provider => provider.GetRequiredService<ServiceBusClient>().CreateSender(settings.ServiceBus.TopicName));
        services.AddSingleton<IMessageTransport, ServiceBusTransport>();

        if (settings.Enabled)
        {
            services.AddHostedService<ServiceBusConsumerService>();
        }

        return services;
    }

    /// <summary>Declares which messages a module handles. Its changes are saved through <typeparamref name="TContext"/>.</summary>
    public static IServiceCollection AddMessageSubscriber<TContext>(this IServiceCollection services, string name, Action<MessageSubscription> configure)
        where TContext : DbContext
    {
        var subscription = new MessageSubscription(services);
        configure(subscription);

        return services.AddSingleton<IMessageSubscriber>(provider => new MessageSubscriber<TContext>(
            name,
            subscription.Handlers,
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<MessageSubscriber<TContext>>>()));
    }
}

public sealed class MessageSubscription
{
    private readonly IServiceCollection _services;

    internal MessageSubscription(IServiceCollection services) => _services = services;

    internal Dictionary<string, HandlerRegistration> Handlers { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// For a handler that must not take effect twice, such as one that adds a row. Needs
    /// <see cref="ProcessedMessageConfiguration"/> in the module's model.
    /// </summary>
    public MessageSubscription HandleOnce<TMessage, THandler>()
        where TMessage : class, IMessage
        where THandler : class, IMessageHandler<TMessage> =>
        Add<TMessage, THandler>(oncePerMessage: true);

    /// <summary>For a handler that gives the same result when repeated, such as one that overwrites a copy.</summary>
    public MessageSubscription HandleRepeatable<TMessage, THandler>()
        where TMessage : class, IMessage
        where THandler : class, IMessageHandler<TMessage> =>
        Add<TMessage, THandler>(oncePerMessage: false);

    private MessageSubscription Add<TMessage, THandler>(bool oncePerMessage)
        where TMessage : class, IMessage
        where THandler : class, IMessageHandler<TMessage>
    {
        _services.AddScoped<IMessageHandler<TMessage>, THandler>();
        Handlers.Add(TMessage.Name, new HandlerRegistration(
            typeof(TMessage),
            oncePerMessage,
            (provider, message, context, cancellationToken) =>
                provider.GetRequiredService<IMessageHandler<TMessage>>().HandleAsync((TMessage)message, context, cancellationToken)));
        return this;
    }
}
