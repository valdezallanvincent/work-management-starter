using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Starter.Contracts;
using Starter.Domain.Users;
using Starter.Infrastructure.Messaging;
using Starter.Messaging;
using Starter.Notifications;

namespace Starter.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public sealed class MessagingTests(ApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private OutboxProcessor Processor => factory.Services.GetRequiredService<OutboxProcessor>();
    private IMessageSubscriber Notifications => factory.Services.GetServices<IMessageSubscriber>().Single(s => s.Name == NotificationsModule.SubscriberName);

    [Fact]
    public async Task Assignment_writes_an_outbox_message_in_the_same_transaction_and_dispatch_notifies_the_assignee()
    {
        var manager = await factory.CreateUserAsync(UserRole.Manager);
        var assignee = await factory.CreateUserAsync(UserRole.Member);
        using var client = await factory.SignInAsync(manager);
        var item = await client.CreateWorkItemAsync((await client.CreateProjectAsync()).Id);

        await client.PutAsJsonAsync($"/api/v1/work-items/{item.Id}/assignee", new { assigneeId = assignee.Id, item.RowVersion }, Ct);

        var pending = await factory.WithDbAsync(db => db.OutboxMessages.AsNoTracking()
            .Where(m => m.ProcessedAtUtc == null && m.Payload.Contains(item.Id.ToString())).ToListAsync(Ct));
        var message = Assert.Single(pending);
        Assert.Equal("work-item-assigned.v1", message.Type);
        Assert.NotNull(message.CorrelationId);

        await Processor.ProcessBatchAsync(Ct);

        using var assigneeClient = await factory.SignInAsync(assignee);
        var notifications = await (await assigneeClient.GetAsync("/api/v1/notifications", Ct)).ReadAsync<NotificationListDto>();
        var notification = Assert.Single(notifications.Items);
        Assert.Equal(1, notifications.UnreadCount);
        Assert.Equal(item.Id, notification.WorkItemId);
        Assert.StartsWith(manager.DisplayName, notification.Message, StringComparison.Ordinal);
        var processed = await factory.WithDbAsync(db => db.OutboxMessages.AsNoTracking().SingleAsync(m => m.Id == message.Id, Ct));
        Assert.NotNull(processed.ProcessedAtUtc);
    }

    [Fact]
    public async Task Notifications_can_only_be_read_and_marked_by_their_recipient()
    {
        var recipient = await factory.CreateUserAsync(UserRole.Member);
        await Notifications.ConsumeAsync(Assigned(recipient.Id), Ct);
        using var other = await factory.SignInAsync(await factory.CreateUserAsync(UserRole.Admin));
        using var client = await factory.SignInAsync(recipient);
        var id = (await ListAsync(client)).Items.Single().Id;

        Assert.Empty((await ListAsync(other)).Items);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await other.PostAsync($"/api/v1/notifications/{id}/read", null, Ct)).StatusCode);
        Assert.Equal(1, (await ListAsync(client)).UnreadCount);

        Assert.Equal(System.Net.HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/notifications/{id}/read", null, Ct)).StatusCode);
        Assert.Equal(0, (await ListAsync(client)).UnreadCount);

        static async Task<NotificationListDto> ListAsync(HttpClient client) =>
            await (await client.GetAsync("/api/v1/notifications", Ct)).ReadAsync<NotificationListDto>();
    }

    [Fact]
    public async Task A_redelivered_message_is_processed_only_once()
    {
        var assignee = Guid.NewGuid();
        var incoming = Assigned(assignee);

        var first = await Notifications.ConsumeAsync(incoming, Ct);
        var second = await Notifications.ConsumeAsync(incoming with { DeliveryAttempt = 2 }, Ct);

        Assert.True(first);
        Assert.False(second);
        Assert.Equal(1, await CountNotificationsAsync(assignee));
    }

    [Fact]
    public async Task Concurrent_deliveries_of_the_same_message_produce_one_side_effect()
    {
        var assignee = Guid.NewGuid();
        var incoming = Assigned(assignee);

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Notifications.ConsumeAsync(incoming, Ct)));

        Assert.Equal(1, results.Count(processed => processed));
        Assert.Equal(1, await CountNotificationsAsync(assignee));
    }

    [Fact]
    public async Task Messages_that_can_never_succeed_are_dead_lettered_without_retrying()
    {
        var id = await AddOutboxMessageAsync("unknown-message.v1", "{}");

        await Processor.ProcessBatchAsync(Ct);

        var message = await factory.WithDbAsync(db => db.OutboxMessages.AsNoTracking().SingleAsync(m => m.Id == id, Ct));
        Assert.NotNull(message.DeadLetteredAtUtc);
        Assert.Equal(1, message.AttemptCount);
        Assert.Contains("Unknown event type", message.LastError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Failing_messages_are_retried_later_with_backoff()
    {
        await using var app = WithTransport(new FailingTransport(new InvalidOperationException("The message was refused.")));
        var id = await AddAssignmentAsync(Guid.NewGuid());

        await app.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(Ct);

        var message = await GetOutboxMessageAsync(id);
        Assert.Null(message.ProcessedAtUtc);
        Assert.Null(message.DeadLetteredAtUtc);
        Assert.Equal(1, message.AttemptCount);
        Assert.True(message.NextAttemptAtUtc > DateTimeOffset.UtcNow);
        Assert.Equal("The message was refused.", message.LastError);
    }

    [Fact]
    public async Task Messages_wait_without_using_up_their_attempts_while_the_transport_is_away()
    {
        var transport = new FailingTransport(new TransportUnavailableException(new TimeoutException()));
        await using var app = WithTransport(transport);
        var assignee = Guid.NewGuid();
        var id = await AddAssignmentAsync(assignee);
        var maxAttempts = factory.Services.GetRequiredService<IOptions<MessagingOptions>>().Value.MaxAttempts;

        for (var attempt = 0; attempt <= maxAttempts; attempt++)
        {
            Assert.Equal(0, await app.Services.GetRequiredService<OutboxProcessor>().ProcessBatchAsync(Ct));
        }

        var message = await GetOutboxMessageAsync(id);
        Assert.Equal(0, message.AttemptCount);
        Assert.Null(message.DeadLetteredAtUtc);
        Assert.Equal(maxAttempts + 1, transport.Calls);

        await Processor.ProcessBatchAsync(Ct);

        Assert.NotNull((await GetOutboxMessageAsync(id)).ProcessedAtUtc);
        Assert.Equal(1, await CountNotificationsAsync(assignee));
    }

    private WebApplicationFactory<Program> WithTransport(IMessageTransport transport) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.Replace(ServiceDescriptor.Singleton(transport))));

    private static IncomingMessage Assigned(Guid assigneeId)
    {
        var message = new WorkItemAssignedMessage(Guid.NewGuid(), Guid.NewGuid(), "Pilot scanners", assigneeId, null, null, DateTimeOffset.UtcNow);
        return new IncomingMessage(Guid.NewGuid(), WorkItemAssignedMessage.Name, MessageJson.Serialize(message), "test-correlation", 1);
    }

    private Task<int> CountNotificationsAsync(Guid recipientId) =>
        factory.Services.WithDbAsync((NotificationsDbContext db) => db.Notifications.CountAsync(n => n.RecipientId == recipientId, Ct));

    private Task<OutboxMessage> GetOutboxMessageAsync(Guid id) =>
        factory.WithDbAsync(db => db.OutboxMessages.AsNoTracking().SingleAsync(m => m.Id == id, Ct));

    private Task<Guid> AddAssignmentAsync(Guid assigneeId) =>
        AddOutboxMessageAsync("work-item-assigned.v1", MessageJson.Serialize(new
        {
            workItemId = Guid.NewGuid(),
            projectId = Guid.NewGuid(),
            title = "Retry",
            assigneeId,
            occurredAtUtc = DateTimeOffset.UtcNow,
        }));

    private Task<Guid> AddOutboxMessageAsync(string type, string payload) =>
        factory.WithDbAsync(async db =>
        {
            var outbox = OutboxMessage.Create(type, payload, DateTimeOffset.UtcNow, null);
            db.OutboxMessages.Add(outbox);
            await db.SaveChangesAsync(Ct);
            return outbox.Id;
        });

    private sealed class FailingTransport(Exception exception) : IMessageTransport
    {
        public int Calls { get; private set; }

        public Task SendAsync(OutgoingMessage message, CancellationToken cancellationToken)
        {
            Calls++;
            throw exception;
        }
    }
}
