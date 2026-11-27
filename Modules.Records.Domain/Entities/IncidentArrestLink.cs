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
