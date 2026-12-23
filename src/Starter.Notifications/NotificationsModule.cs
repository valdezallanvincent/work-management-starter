using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Starter.Contracts;
using Starter.Messaging;
using Starter.ServiceDefaults;

namespace Starter.Notifications;

/// <summary>
/// Everything about notifications: table, message handler and endpoints. The API includes this module by
/// default; Starter.Notifications.Service runs it as a process of its own.
/// </summary>
public static class NotificationsModule
{
    /// <summary>The module's Service Bus subscription.</summary>
    public const string SubscriberName = "notifications";

    public static IServiceCollection AddNotificationsModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDatabase<NotificationsDbContext>(configuration, NotificationsDbContext.Schema);
        services.AddScoped<NotificationService>();
        services.AddMessageSubscriber<NotificationsDbContext>(SubscriberName, messages => messages
            .HandleOnce<WorkItemAssignedMessage, WorkItemAssignedHandler>());
        services.AddControllers().AddApplicationPart(typeof(NotificationsModule).Assembly);
        return services;
    }
}
