using Starter.Domain.Common;

namespace Starter.Domain.WorkItems;

/// <summary>Something about the work item is different, or it is new.</summary>
public sealed record WorkItemChanged(Guid WorkItemId) : IDomainEvent;

public sealed record CommentChanged(Guid CommentId) : IDomainEvent;

public sealed record CommentDeleted(Guid CommentId, Guid WorkItemId) : IDomainEvent;
