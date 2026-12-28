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

    /// <summary>
    /// When they last changed the report as one of its writers: while it was not approved (a draft, returned, reopened, or
    /// back in review). Null for someone who only ever changed it in an amendment of the approved report, such as Records
    /// correcting it (post-MVP item 14). A row from before this was kept has its <see cref="LastChangedAtUtc"/>: the migration
    /// counts everybody then on a report as one of its writers. Who wrote the report may not check it for Records; who amended
    /// it may.
    /// </summary>
    public DateTime? WroteAtUtc { get; private set; }

    private IncidentContributor() { } // EF

    public IncidentContributor(Guid jurisdictionId, Guid agencyId, Guid incidentId, Guid userId, DateTime nowUtc, bool asWriter = false)
    {
        WroteAtUtc       = asWriter ? nowUtc : null;
        Id               = Guid.NewGuid();
        JurisdictionId   = jurisdictionId;
        AgencyId         = agencyId;
        IncidentId       = incidentId;
        UserId           = userId;
        LastChangedAtUtc = nowUtc;
    }

    /// <param name="asWriter">The change was made to a report that was not approved, so by one of its writers.</param>
    public void Touch(DateTime nowUtc, bool asWriter = false)
    {
        if (nowUtc > LastChangedAtUtc)
            LastChangedAtUtc = nowUtc;
        if (asWriter && (WroteAtUtc is null || nowUtc > WroteAtUtc))
            WroteAtUtc = nowUtc;
    }
}
