using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A Master Location Index entry's involvement in a report: occurred at, arrest location,
/// recovery location, residence of. Area assignments at the time of the event are added here
/// in phase 3.
/// </summary>
public sealed class LocationInvolvement : InvolvementLink
{
    public Guid LocationId { get; private set; }

    public override string IndexType => MasterIndexTypes.Location;
    public override Guid IndexEntryId => LocationId;

    private LocationInvolvement()
    {
    }

    public LocationInvolvement(
        Guid jurisdictionId,
        Guid agencyId,
        string ownerType,
        Guid ownerId,
        Guid locationId,
        Guid roleId,
        DateTime? involvedOn,
        int sequenceNumber,
        Guid linkedByUserId)
        : base(jurisdictionId, agencyId, ownerType, ownerId, roleId, involvedOn, sequenceNumber, linkedByUserId)
    {
        LocationId = locationId;
        RaiseLinked();
    }

    protected override InvolvementLink CreateInRole(Guid roleId, DateTime? involvedOn, int sequenceNumber, Guid userId) =>
        new LocationInvolvement(JurisdictionId, AgencyId, OwnerType, OwnerId, LocationId, roleId, involvedOn, sequenceNumber, userId);
}
