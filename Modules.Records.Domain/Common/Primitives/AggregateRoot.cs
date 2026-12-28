using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Common.Primitives;

public abstract class AggregateRoot : Entity
{
    private readonly List<IDomainEvent> _domainEvents = new();
    public IReadOnlyCollection<IDomainEvent> DomainEvents
        => _domainEvents.AsReadOnly();

    public long Version { get; private set; }

    // Audit fields — set automatically by AuditInterceptor; never set directly by domain code.
    public DateTime CreatedAt    { get; private set; }
    public Guid     CreatedBy    { get; private set; }
    public DateTime? ModifiedAt  { get; private set; }
    public Guid?    ModifiedBy   { get; private set; }

    // Called by AuditInterceptor only.
    internal void SetCreatedAudit(Guid userId, DateTime utcNow)
    {
        CreatedAt  = utcNow;
        CreatedBy  = userId;
        ModifiedAt = utcNow;
        ModifiedBy = userId;
    }

    internal void SetModifiedAudit(Guid userId, DateTime utcNow)
    {
        ModifiedAt = utcNow;
        ModifiedBy = userId;
    }

    protected void AddDomainEvent(IDomainEvent @event)
    {
        Version++;
        AddEventWithoutChange(@event);
    }

    /// <summary>
    /// Adds an event about the record that changes nothing of it, so <see cref="Version"/> stays and whoever has it open may still
    /// save. The caller marks the row changed (<c>TouchConcurrencyToken</c>): only a saved row's events are stored.
    /// </summary>
    protected void AddEventWithoutChange(IDomainEvent @event)
    {
        if (@event is DomainEvent domainEvent)
        {
            domainEvent.AggregateId = Id;
            domainEvent.AggregateVersion = Version;
        }
        _domainEvents.Add(@event);
    }

    /// <summary>
    /// Completes the newest event of the change under way with something the caller could only learn once the change was made. It is still
    /// that one change, so <see cref="Version"/> stays.
    /// </summary>
    protected void CompleteLastEvent(Func<IDomainEvent, IDomainEvent> complete)
    {
        if (_domainEvents.Count == 0)
            throw new InvalidOperationException("There is no change under way to complete.");
        _domainEvents[^1] = complete(_domainEvents[^1]);
    }

    public void ClearDomainEvents()
        => _domainEvents.Clear();

    // Soft delete support
    public bool IsDeleted { get; protected set; }

    // Concurrency token for optimistic locking
    public byte[] RowVersion { get; private set; } = Array.Empty<byte>();


    public virtual void SoftDelete(Guid userId)
    {
        if (!IsDeleted)
            IsDeleted = true;
    }

    public virtual void Restore(Guid userId)
    {
        if (IsDeleted)
            IsDeleted = false;
    }
}
