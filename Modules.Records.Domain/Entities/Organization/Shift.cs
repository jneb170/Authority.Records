using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities.Organization;

/// <summary>
/// One of the agency's shifts (watches, platoons), in agency-local time (roadmap 1.3). A shift that ends before it
/// starts crosses midnight and belongs to the day it starts. Assignments can name a shift; nothing is filtered by shift
/// yet. Deactivated, never deleted.
/// </summary>
public sealed class Shift : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int NameMaxLength = 60;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public TimeOnly StartsAt { get; private set; }
    public TimeOnly EndsAt { get; private set; }
    public bool IsActive { get; private set; } = true;

    /// <summary>True when the shift ends on the day after it starts.</summary>
    public bool CrossesMidnight => EndsAt <= StartsAt;

    private Shift() { } // EF

    public static Shift Create(Guid jurisdictionId, Guid agencyId, string name, TimeOnly startsAt, TimeOnly endsAt)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty)
            throw new DomainException("shift.agency", "A shift belongs to an agency.");

        var shift = new Shift { Id = Guid.NewGuid(), JurisdictionId = jurisdictionId, AgencyId = agencyId };
        shift.Set(name, startsAt, endsAt);
        shift.AddDomainEvent(new ShiftChangedDomainEvent(shift.Id, jurisdictionId, agencyId, OrgUnitChanges.Created, shift.Describe()));
        return shift;
    }

    public void Update(string name, TimeOnly startsAt, TimeOnly endsAt)
    {
        var before = (Name, StartsAt, EndsAt);
        Set(name, startsAt, endsAt);
        if (before != (Name, StartsAt, EndsAt))
            AddDomainEvent(new ShiftChangedDomainEvent(Id, JurisdictionId, AgencyId, OrgUnitChanges.Updated, Describe()));
    }

    /// <summary>Deactivates the shift. Refused while someone is, or will be, assigned to it.</summary>
    public void Deactivate(bool hasCurrentOrFutureAssignments)
    {
        if (!IsActive)
            return;
        if (hasCurrentOrFutureAssignments)
            throw new DomainException("shift.assigned", "End or cancel the assignments on this shift first.");

        IsActive = false;
        AddDomainEvent(new ShiftChangedDomainEvent(Id, JurisdictionId, AgencyId, OrgUnitChanges.Deactivated, Describe()));
    }

    public void Reactivate()
    {
        if (IsActive)
            return;
        IsActive = true;
        AddDomainEvent(new ShiftChangedDomainEvent(Id, JurisdictionId, AgencyId, OrgUnitChanges.Reactivated, Describe()));
    }

    private string Describe() => $"{Name} ({StartsAt:HH\\:mm} to {EndsAt:HH\\:mm})";

    private void Set(string name, TimeOnly startsAt, TimeOnly endsAt)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            throw new DomainException("shift.name", "A shift has a name.");
        if (trimmed.Length > NameMaxLength)
            throw new DomainException("shift.name", $"A shift name is at most {NameMaxLength} characters.");
        if (startsAt == endsAt)
            throw new DomainException("shift.times", "A shift ends at a different time than it starts.");

        Name = trimmed;
        StartsAt = startsAt;
        EndsAt = endsAt;
    }
}
