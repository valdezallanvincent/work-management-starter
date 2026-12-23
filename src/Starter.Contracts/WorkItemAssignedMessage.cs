namespace Starter.Contracts;

/// <summary>Carries the name of whoever assigned the work, because a receiver has no user table to look it up in.</summary>
public sealed record WorkItemAssignedMessage(
    Guid WorkItemId,
    Guid ProjectId,
    string Title,
    Guid AssigneeId,
    Guid? AssignedById,
    string? AssignedByName,
    DateTimeOffset OccurredAtUtc) : IMessage
{
    public static string Name => "work-item-assigned.v1";
}
