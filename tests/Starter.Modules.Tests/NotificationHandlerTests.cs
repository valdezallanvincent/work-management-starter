using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Starter.Contracts;
using Starter.Messaging;
using Starter.Notifications;

namespace Starter.Modules.Tests;

public sealed class NotificationHandlerTests : IDisposable
{
    // Handlers only stage changes, so no database is needed to see what they would save.
    private readonly NotificationsDbContext _db = new(new DbContextOptionsBuilder<NotificationsDbContext>().UseSqlServer("Server=unused").Options);
    private readonly WorkItemAssignedHandler _handler;

    public NotificationHandlerTests() =>
        _handler = new WorkItemAssignedHandler(_db, new FakeTimeProvider(), NullLogger<WorkItemAssignedHandler>.Instance);

    public void Dispose() => _db.Dispose();

    [Theory]
    [InlineData("Dana Reyes", "Dana Reyes assigned you \"Pilot scanners\".")]
    [InlineData(null, "You were assigned \"Pilot scanners\".")]
    public async Task The_assignee_is_notified_with_the_name_from_the_message(string? assignedBy, string expected)
    {
        var assignee = Guid.NewGuid();

        await HandleAsync(Message(assignee, Guid.NewGuid()) with { AssignedByName = assignedBy });

        var notification = Assert.Single(_db.Notifications.Local);
        Assert.Equal(assignee, notification.RecipientId);
        Assert.Equal(expected, notification.Message);
    }

    [Fact]
    public async Task Assigning_work_to_yourself_does_not_notify()
    {
        var userId = Guid.NewGuid();

        await HandleAsync(Message(userId, userId));

        Assert.Empty(_db.Notifications.Local);
    }

    [Fact]
    public async Task Long_titles_are_shortened_to_fit()
    {
        await HandleAsync(Message(Guid.NewGuid(), Guid.NewGuid()) with { Title = new string('x', 5000) });

        Assert.True(Assert.Single(_db.Notifications.Local).Message.Length <= Notification.MessageMaxLength);
    }

    private Task HandleAsync(WorkItemAssignedMessage message) =>
        _handler.HandleAsync(message, new MessageContext(Guid.NewGuid(), "trace-1", 1), TestContext.Current.CancellationToken);

    private static WorkItemAssignedMessage Message(Guid assignee, Guid assignedBy) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "Pilot scanners", assignee, assignedBy, "Dana Reyes", DateTimeOffset.UtcNow);
}
