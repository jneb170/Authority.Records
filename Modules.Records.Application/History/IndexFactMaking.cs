using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.History;

/// <summary>
/// When a record or a detail row was made and by whom, which is what the value it held then is dated by (roadmap 1.29, D5). One older than the store may
/// have said something else before, which nobody kept: then it counts from the day the store began at the latest, and nobody is named for it.
/// </summary>
/// <param name="ByAgencyId">The agency that typed it; null where the row does not keep that, and for what is older than the store.</param>
/// <param name="AgencyId">Whose day it was: the agency that typed it, where the row keeps that, else the record's own, which for an email or an alias nothing better tells.</param>
/// <param name="Older">Older than the store.</param>
public sealed record IndexFactMaking(DateTime AtUtc, Guid? ByUserId, Guid? ByAgencyId, Guid? AgencyId, Guid JurisdictionId, bool Older)
{
    /// <param name="field">One whose past was kept before the store began tells of every record since it was made (<see cref="IndexFactField.KeptBefore"/>).</param>
    public static IndexFactMaking Of(Name name, IndexFactField field, DateTime beganAtUtc)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(field);
        return Of(name.CreatedAt, name.CreatedBy, name.AgencyId, name.AgencyId, name.JurisdictionId, field.KeptBefore ? DateTime.MinValue : beganAtUtc);
    }

    /// <param name="owner">The name it is on; null where that is not at hand.</param>
    public static IndexFactMaking Of(NameProfileItem item, Name? owner, DateTime beganAtUtc)
    {
        ArgumentNullException.ThrowIfNull(item);
        var typedBy = (item as NameOrganizationContact)?.RecordedByAgencyId;
        return Of(item.RecordedAtUtc, item.RecordedByUserId, typedBy, typedBy ?? owner?.AgencyId, item.JurisdictionId, beganAtUtc);
    }

    private static IndexFactMaking Of(DateTime atUtc, Guid by, Guid? byAgencyId, Guid? agencyId, Guid jurisdictionId, DateTime beganAtUtc)
    {
        var older = atUtc < beganAtUtc;
        return new IndexFactMaking(older ? beganAtUtc : atUtc, older || by == Guid.Empty ? null : by, older ? null : byAgencyId, agencyId, jurisdictionId, older);
    }

    public IndexFactDate DateIn(IndexFactDays days)
    {
        ArgumentNullException.ThrowIfNull(days);
        var day = days.Of(JurisdictionId, AgencyId, AtUtc);
        return Older ? IndexFactDate.RecordedOnOrBefore(day) : IndexFactDate.RecordedOn(day);
    }
}
