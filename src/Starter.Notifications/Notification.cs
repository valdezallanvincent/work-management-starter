namespace Starter.Notifications;

/// <summary>
/// An in-app notification created by background processing, never directly by an API request.
/// </summary>
public sealed class Notification
{
    public const int MessageMaxLength = 500;

    public Guid Id { get; init; } = Guid.CreateVersion7();

    /// <summary>A user id from the API. There is no foreign key, because users belong to another module.</summary>
    public required Guid RecipientId { get; init; }

    public required string Message { get; init; }

    public Guid? WorkItemId { get; init; }

    public required DateTimeOffset CreatedAtUtc { get; init; }

    public DateTimeOffset? ReadAtUtc { get; private set; }

    public void MarkRead(DateTimeOffset now) => ReadAtUtc ??= now;
}
