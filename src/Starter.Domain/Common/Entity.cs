namespace Starter.Domain.Common;

public abstract class Entity
{
    private readonly List<IDomainEvent> _domainEvents = [];

    protected Entity(Guid id) => Id = id;

    // Required by EF Core for materialization.
    protected Entity()
    {
    }

    public Guid Id { get; private set; }

    public IReadOnlyCollection<IDomainEvent> DomainEvents => _domainEvents.AsReadOnly();

    /// <summary>One request can change several things about an entity. Equal events are kept once.</summary>
    protected void Raise(IDomainEvent domainEvent)
    {
        if (!_domainEvents.Contains(domainEvent))
        {
            _domainEvents.Add(domainEvent);
        }
    }

    public void ClearDomainEvents() => _domainEvents.Clear();
}
