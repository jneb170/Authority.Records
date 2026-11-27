using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Factories;

public sealed class ArrestFactory
{
    public Arrest Create(Guid jurisdictionId, Guid agencyId, Guid? nameId, DateTime arrestedAt, string arrestNum, Guid? primaryIncidentId = null, TimeZoneInfo? agencyTimeZone = null,
        Guid? arrestTypeId = null)
        => new Arrest(jurisdictionId, agencyId, nameId, arrestedAt, arrestNum, primaryIncidentId, agencyTimeZone, arrestTypeId);

    /// <summary>An arrest whose time the entry screen has read (#134): the instant, offset and zone it was entered in.</summary>
    public Arrest Create(Guid jurisdictionId, Guid agencyId, Guid? nameId, AgencyLocalTime arrestedAt, bool timeUnknown, string arrestNum, Guid? primaryIncidentId = null,
        Guid? arrestTypeId = null)
        => new Arrest(jurisdictionId, agencyId, nameId, arrestedAt, timeUnknown, arrestNum, primaryIncidentId, arrestTypeId);
}
