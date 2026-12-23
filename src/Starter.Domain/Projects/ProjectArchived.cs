using Starter.Domain.Common;

namespace Starter.Domain.Projects;

/// <summary>
/// Archiving also cancels the project's open work items in one statement, without loading them, so they
/// raise no events of their own. This event stands for all of them.
/// </summary>
public sealed record ProjectArchived(Guid ProjectId) : IDomainEvent;
