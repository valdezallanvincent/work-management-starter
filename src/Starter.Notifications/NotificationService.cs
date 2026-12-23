using Microsoft.EntityFrameworkCore;

namespace Starter.Notifications;

public sealed record NotificationDto(
    Guid Id,
    string Message,
    Guid? WorkItemId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ReadAtUtc);

public sealed record NotificationListDto(IReadOnlyList<NotificationDto> Items, int UnreadCount);

/// <summary>
/// Works on the DbContext directly. The module has one table and no business rules worth isolating, so
/// the layers and repositories of the core would only add files here.
/// </summary>
public sealed class NotificationService(NotificationsDbContext db, TimeProvider timeProvider)
{
    private const int RecentLimit = 20;

    public async Task<NotificationListDto> GetRecentAsync(Guid userId, CancellationToken cancellationToken)
    {
        var mine = db.Notifications.AsNoTracking().Where(n => n.RecipientId == userId);

        var items = await mine
            .OrderByDescending(n => n.CreatedAtUtc)
            .Take(RecentLimit)
            .Select(n => new NotificationDto(n.Id, n.Message, n.WorkItemId, n.CreatedAtUtc, n.ReadAtUtc))
            .ToListAsync(cancellationToken);

        var unread = await mine.CountAsync(n => n.ReadAtUtc == null, cancellationToken);
        return new NotificationListDto(items, unread);
    }

    /// <summary>Returns false when the user has no such notification, including when it is someone else's.</summary>
    public async Task<bool> MarkReadAsync(Guid userId, Guid notificationId, CancellationToken cancellationToken)
    {
        var notification = await db.Notifications.FirstOrDefaultAsync(n => n.Id == notificationId && n.RecipientId == userId, cancellationToken);
        if (notification is null)
        {
            return false;
        }

        notification.MarkRead(timeProvider.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public Task MarkAllReadAsync(Guid userId, CancellationToken cancellationToken)
    {
        DateTimeOffset? now = timeProvider.GetUtcNow();
        return db.Notifications
            .Where(n => n.RecipientId == userId && n.ReadAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAtUtc, now), cancellationToken);
    }
}
