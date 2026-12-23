using Starter.Domain.Common;

namespace Starter.Domain.Users;

/// <summary>The user is new or has another name. Signing in and other account changes do not count.</summary>
public sealed record UserChanged(Guid UserId) : IDomainEvent;
