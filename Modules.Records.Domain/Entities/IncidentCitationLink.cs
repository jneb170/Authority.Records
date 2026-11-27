using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

public sealed class IncidentCitationLink : AggregateRoot, IMultiTenant
{
    public Guid JurisdictionId { get; private set; }
    public Guid IncidentId { get; private set; }
    public Guid CitationId { get; private set; }
    public DateTime LinkedAtUtc { get; private set; }
    public Guid LinkedByUserId { get; private set; }

    /// <summary>
    /// NIBRS (roadmap 1.2): the citation is reported as this incident's arrestee, which clears the
    /// incident. True by default, as a link usually means the person was cited for the
    /// incident; false for a citation linked for context only.
    /// </summary>
    public bool ReportAsArrestee { get; private set; } = true;

    private IncidentCitationLink() { } // EF

    public IncidentCitationLink(Guid jurisdictionId, Guid incidentId, Guid citationId, Guid linkedByUserId)
    {
        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        IncidentId = incidentId;
        CitationId = citationId;
        LinkedAtUtc = DateTime.UtcNow;
        LinkedByUserId = linkedByUserId;

        AddDomainEvent(new CitationLinkedToIncidentDomainEvent(Id, CitationId, IncidentId, JurisdictionId, LinkedByUserId));
    }

    /// <summary>Sets whether the citation is reported as this incident's arrestee.</summary>
    public void SetReportAsArrestee(bool reportAsArrestee, Guid userId)
    {
        if (ReportAsArrestee == reportAsArrestee)
            return;

        ReportAsArrestee = reportAsArrestee;
        AddDomainEvent(new IncidentCitationLinkReportingChangedDomainEvent(Id, CitationId, IncidentId, JurisdictionId, reportAsArrestee, userId));
    }

    public void Unlink(Guid unlinkedByUserId)
    {
        AddDomainEvent(new CitationUnlinkedFromIncidentDomainEvent(Id, CitationId, IncidentId, JurisdictionId, unlinkedByUserId));
    }
}
