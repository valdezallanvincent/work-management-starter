using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Starter.Assistant;
using Starter.Messaging;
using Starter.Notifications;

namespace Starter.Modules.Tests;

/// <summary>
/// A subscription only receives the message types it is configured for. If a handler were added without
/// its filter, nothing would fail: the messages would just never arrive. This test compares the two.
/// </summary>
public sealed class ServiceBusConfigTests
{
    [Fact]
    public void Every_subscription_receives_exactly_the_messages_its_module_handles()
    {
        var topic = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "servicebus-config.json")))
            .RootElement.GetProperty("UserConfig").GetProperty("Namespaces")[0].GetProperty("Topics")[0];
        var configured = topic.GetProperty("Subscriptions").EnumerateArray().ToDictionary(
            s => s.GetProperty("Name").GetString()!,
            s => string.Join(", ", s.GetProperty("Rules").EnumerateArray()
                .Select(r => r.GetProperty("Properties").GetProperty("CorrelationFilter").GetProperty("Label").GetString()).Order(StringComparer.Ordinal)));

        var handled = Subscribers().ToDictionary(s => s.Name, s => string.Join(", ", s.MessageTypes.Order(StringComparer.Ordinal)));

        Assert.Equal(new MessagingOptions().ServiceBus.TopicName, topic.GetProperty("Name").GetString());
        Assert.Equal(handled.OrderBy(h => h.Key, StringComparer.Ordinal), configured.OrderBy(c => c.Key, StringComparer.Ordinal));
    }

    private static IEnumerable<IMessageSubscriber> Subscribers()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Database"] = "Server=unused",
            ["Ai:Enabled"] = "true",
        }).Build();

        return new ServiceCollection()
            .AddLogging()
            .AddSingleton(TimeProvider.System)
            .AddNotificationsModule(configuration)
            .AddAssistantModule(configuration)
            .BuildServiceProvider()
            .GetServices<IMessageSubscriber>();
    }
}
