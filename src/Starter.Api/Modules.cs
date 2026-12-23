using Starter.Assistant;
using Starter.Messaging;
using Starter.Notifications;

namespace Starter.Api;

/// <summary>
/// The modules that can run either inside the API (the default) or as services of their own. Set
/// Modules:Notifications or Modules:Assistant to false when the module runs elsewhere.
/// </summary>
internal static class Modules
{
    public static IServiceCollection AddModules(this IServiceCollection services, IConfiguration configuration)
    {
        var notifications = configuration.GetValue("Modules:Notifications", true);
        var assistant = configuration.GetValue("Modules:Assistant", true);

        var transport = configuration.GetValue($"{MessagingOptions.SectionName}:{nameof(MessagingOptions.Transport)}", MessageTransport.InProcess);
        if (transport == MessageTransport.InProcess && !(notifications && assistant))
        {
            // Without this check, messages for the missing module would be dropped without a word.
            throw new InvalidOperationException(
                "A module is switched off under Modules, so another process has to receive its messages. Set Messaging:Transport to AzureServiceBus.");
        }

        if (notifications)
        {
            services.AddNotificationsModule(configuration);
        }

        if (assistant)
        {
            services.AddAssistantModule(configuration);
        }

        return services;
    }
}
