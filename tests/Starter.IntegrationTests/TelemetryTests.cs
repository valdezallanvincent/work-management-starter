using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Starter.Contracts;
using Starter.Infrastructure.Messaging;
using Starter.Messaging;
using Starter.Notifications;

namespace Starter.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class TelemetryTests(ApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Requests_and_messages_are_traced_without_health_or_polling_noise()
    {
        using var spans = new RecordedSpans();
        await using var traced = factory.WithWebHostBuilder(builder => builder
            .UseSetting("OpenTelemetry:Enabled", "true")
            .ConfigureTestServices(services => services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddProcessor(spans))));
        using var client = traced.CreateClient(new() { BaseAddress = new Uri("https://localhost") });

        await client.GetAsync("/health/ready", Ct);
        await traced.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(Ct);
        await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "nobody@example.test", password = "irrelevant-password" }, Ct);

        // The name does not fit in the column, so saving the notification fails.
        var message = new WorkItemAssignedMessage(Guid.NewGuid(), Guid.NewGuid(), "Pilot scanners", Guid.NewGuid(), null, new string('x', 1000), DateTimeOffset.UtcNow);
        await Assert.ThrowsAnyAsync<Exception>(() => traced.Services.GetServices<IMessageSubscriber>().Single(s => s.Name == NotificationsModule.SubscriberName)
            .ConsumeAsync(new IncomingMessage(Guid.NewGuid(), WorkItemAssignedMessage.Name, MessageJson.Serialize(message), "origin-trace", 1), Ct));

        var request = Assert.Single(spans.All, s => s.Kind == ActivityKind.Server);
        Assert.Contains("auth/login", request.DisplayName, StringComparison.Ordinal);
        Assert.Contains(spans.All, s => s.Source.Name.Contains("SqlClient", StringComparison.Ordinal) && s.TraceId == request.TraceId);

        var consume = Assert.Single(spans.All, s => s.Kind == ActivityKind.Consumer && Equals(s.GetTagItem("messaging.message.conversation_id"), "origin-trace"));
        Assert.Equal(ActivityStatusCode.Error, consume.Status);
        Assert.Contains(spans.All, s => s.Source.Name.Contains("SqlClient", StringComparison.Ordinal) && s.TraceId == consume.TraceId);

        Assert.DoesNotContain(spans.All, s => s.Source.Name.Contains("SqlClient", StringComparison.Ordinal) && s.ParentSpanId == default);
    }

    /// <summary>Keeps what an exporter would send: spans still marked as recorded when they end.</summary>
    private sealed class RecordedSpans : BaseProcessor<Activity>
    {
        public ConcurrentBag<Activity> All { get; } = [];

        public override void OnEnd(Activity data)
        {
            if (data.Recorded)
            {
                All.Add(data);
            }
        }
    }
}
