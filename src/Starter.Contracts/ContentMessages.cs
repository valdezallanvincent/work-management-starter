namespace Starter.Contracts;

// These messages carry the whole current state of a record, not the difference, so a receiver can
// keep its own copy without asking for more.
//
// Version comes from the sender's row version and only ever goes up. Messages can arrive out of
// order, so a receiver ignores one that is older than what it has.
//
// SyncNumber is the number of the latest full sync when the message was sent. See
// ContentSyncCompletedMessage.

public sealed record WorkItemChangedMessage(
    Guid Id,
    Guid ProjectId,
    string Title,
    string? Description,
    string Status,
    string Priority,
    Guid? AssigneeId,
    DateOnly? DueDate,
    long Version,
    int SyncNumber) : IMessage
{
    public static string Name => "work-item-changed.v1";
}

public sealed record CommentChangedMessage(
    Guid Id,
    Guid WorkItemId,
    string Body,
    long Version,
    int SyncNumber) : IMessage
{
    public static string Name => "comment-changed.v1";
}

/// <summary>Has no version: a deleted comment never comes back.</summary>
public sealed record CommentDeletedMessage(Guid Id, Guid WorkItemId, int SyncNumber) : IMessage
{
    public static string Name => "comment-deleted.v1";
}

public sealed record UserChangedMessage(Guid Id, string DisplayName, long Version, int SyncNumber) : IMessage
{
    public static string Name => "user-changed.v1";
}

/// <summary>
/// Everything that exists has been sent with this number or a higher one. A copy that still has a
/// lower number is of something that no longer exists, so the receiver deletes it.
/// </summary>
public sealed record ContentSyncCompletedMessage(int SyncNumber) : IMessage
{
    public static string Name => "content-sync-completed.v1";
}
