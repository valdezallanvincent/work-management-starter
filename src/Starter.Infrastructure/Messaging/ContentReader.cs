using System.Buffers.Binary;
using Microsoft.EntityFrameworkCore;
using Starter.Contracts;
using Starter.Domain.Users;
using Starter.Domain.WorkItems;
using Starter.Infrastructure.Persistence;

namespace Starter.Infrastructure.Messaging;

/// <summary>Reads content as messages that hold everything a receiver needs to keep its own copy.</summary>
/// <remarks>
/// Every method reads the content first and the sync number second. That order matters: when a message
/// carries an older number than a sync, its content was read before that sync began, so the sync has sent
/// the same content or newer. A receiver can therefore ignore the message without missing anything.
/// </remarks>
internal sealed class ContentReader(StarterDbContext db)
{
    public async Task<IReadOnlyList<WorkItemChangedMessage>> ReadAsync(IQueryable<WorkItem> workItems, CancellationToken cancellationToken)
    {
        var rows = await workItems.AsNoTracking().ToListAsync(cancellationToken);
        var syncNumber = await GetSyncNumberAsync(cancellationToken);
        return rows.ConvertAll(w => new WorkItemChangedMessage(
            w.Id, w.ProjectId, w.Title, w.Description, w.Status.ToString(), w.Priority.ToString(), w.AssigneeId, w.DueDate, ToVersion(w.RowVersion), syncNumber));
    }

    public async Task<IReadOnlyList<CommentChangedMessage>> ReadAsync(IQueryable<WorkItemComment> comments, CancellationToken cancellationToken)
    {
        var rows = await comments.AsNoTracking()
            .Select(c => new { c.Id, c.WorkItemId, c.Body, RowVersion = EF.Property<byte[]>(c, RowVersions.Property) })
            .ToListAsync(cancellationToken);
        var syncNumber = await GetSyncNumberAsync(cancellationToken);
        return rows.ConvertAll(c => new CommentChangedMessage(c.Id, c.WorkItemId, c.Body, ToVersion(c.RowVersion), syncNumber));
    }

    public async Task<IReadOnlyList<UserChangedMessage>> ReadAsync(IQueryable<User> users, CancellationToken cancellationToken)
    {
        var rows = await users.AsNoTracking()
            .Select(u => new { u.Id, u.DisplayName, RowVersion = EF.Property<byte[]>(u, RowVersions.Property) })
            .ToListAsync(cancellationToken);
        var syncNumber = await GetSyncNumberAsync(cancellationToken);
        return rows.ConvertAll(u => new UserChangedMessage(u.Id, u.DisplayName, ToVersion(u.RowVersion), syncNumber));
    }

    public async Task<int> GetSyncNumberAsync(CancellationToken cancellationToken) =>
        await db.ContentSyncs.MaxAsync(s => (int?)s.Number, cancellationToken) ?? 0;

    /// <summary>SQL Server raises a row version with every change, across the whole database.</summary>
    private static long ToVersion(byte[] rowVersion) => BinaryPrimitives.ReadInt64BigEndian(rowVersion);
}
