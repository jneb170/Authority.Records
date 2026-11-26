using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A user who changed an incident report: the incident itself, one of its children (persons, charges, NIBRS
/// segments, links) or one of its report narratives (roadmap 1.1). Written at save time by the persistence
/// layer, one row per incident and user, with the time of their latest change. Together with the creator and
/// the submitter, the contributors since the last approval are the report's authors, who may not decide its
/// review unless the agency allows self-approval.
/// </summary>
public sealed class IncidentContributor : IMultiTenant, IAgencyOwned
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid IncidentId { get; private set; }
    public Guid UserId { get; private set; }
    public DateTime LastChangedAtUtc { get; private set; }

    private IncidentContributor() { } // EF

    public IncidentContributor(Guid jurisdictionId, Guid agencyId, Guid incidentId, Guid userId, DateTime nowUtc)
    {
        Id               = Guid.NewGuid();
        JurisdictionId   = jurisdictionId;
        AgencyId         = agencyId;
        IncidentId       = incidentId;
        UserId           = userId;
        LastChangedAtUtc = nowUtc;
    }

    public void Touch(DateTime nowUtc)
    {
        if (nowUtc > LastChangedAtUtc)
            LastChangedAtUtc = nowUtc;
    }
}
