namespace Modules.Records.Domain.Abstractions;

/// <summary>
/// A record that belongs to one of the agency's units (roadmap 1.3): the author's primary unit on the day the record
/// was created, stamped once by the database context as the record is first saved. Unit and division scopes compare
/// it with the user's units. Null for a record created before 1.3, or by an author with no primary unit that day.
/// </summary>
public interface IUnitOwned : IAgencyOwned
{
    Guid? OwningUnitId { get; }

    /// <summary>Stamps the owning unit of a new record; does nothing once one is set.</summary>
    void StampOwningUnit(Guid unitId);

    /// <summary>Moves the record to another unit, refused while another user has it open; raises the change event.</summary>
    void ChangeOwningUnit(Guid unitId, string unitName, IModificationContext context, TimeSpan lockTimeout, string? previousUnitName = null);
}
