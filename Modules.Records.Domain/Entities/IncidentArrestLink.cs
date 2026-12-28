using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

public sealed class IncidentArrestLink : AggregateRoot, IMultiTenant
{
    public Guid JurisdictionId { get; private set; }
    public Guid IncidentId { get; private set; }
    public Guid ArrestId { get; private set; }
    public DateTime LinkedAtUtc { get; private set; }
    public Guid LinkedByUserId { get; private set; }

    /// <summary>
    /// NIBRS (roadmap 1.2): the arrest is reported as this incident's arrestee, which clears the
    /// incident. True by default, as a link usually means the person was arrested for the
    /// incident; false for an arrest linked for context only.
    /// </summary>
    public bool ReportAsArrestee { get; private set; } = true;

    /// <summary>
    /// The link keeps the arrest on an incident hidden from the user whose save adds it (<see cref="KeptOnHiddenIncident"/>), who so takes no
    /// part in that incident. Only of the save that adds it: not stored.
    /// </summary>
    public bool KeepsHiddenIncident { get; }

    private IncidentArrestLink() { } // EF

    public IncidentArrestLink(Guid jurisdictionId, Guid incidentId, Guid arrestId, Guid linkedByUserId)
    {
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        IncidentId = incidentId;
        ArrestId = arrestId;
        LinkedAtUtc = DateTime.UtcNow;
        LinkedByUserId = linkedByUserId;

        AddDomainEvent(new ArrestLinkedToIncidentDomainEvent(Id, ArrestId, IncidentId, JurisdictionId, LinkedByUserId));
    }

    private IncidentArrestLink(Guid jurisdictionId, Guid incidentId, Guid arrestId, Guid linkedByUserId, bool keepsHiddenIncident)
        : this(jurisdictionId, incidentId, arrestId, linkedByUserId) => KeepsHiddenIncident = keepsHiddenIncident;

    /// <summary>
    /// The link that keeps an arrest on its primary incident when a user from whom that incident is hidden puts another in its place (roadmap
    /// 1.27). For context only: without a link the arrest was not reported as the incident's arrestee, and it is not from here either.
    /// </summary>
    public static IncidentArrestLink KeptOnHiddenIncident(Guid jurisdictionId, Guid incidentId, Guid arrestId, Guid userId)
    {
        var link = new IncidentArrestLink(jurisdictionId, incidentId, arrestId, userId, keepsHiddenIncident: true);
        link.SetReportAsArrestee(false, userId);
        return link;
    }

    /// <summary>Sets whether the arrest is reported as this incident's arrestee.</summary>
    public void SetReportAsArrestee(bool reportAsArrestee, Guid userId)
    {
        if (ReportAsArrestee == reportAsArrestee)
            return;

        ReportAsArrestee = reportAsArrestee;
        AddDomainEvent(new IncidentArrestLinkReportingChangedDomainEvent(Id, ArrestId, IncidentId, JurisdictionId, reportAsArrestee, userId));
    }

    public void Unlink(Guid unlinkedByUserId)
    {
        AddDomainEvent(new ArrestUnlinkedFromIncidentDomainEvent(Id, ArrestId, IncidentId, JurisdictionId, unlinkedByUserId));
    }
}
