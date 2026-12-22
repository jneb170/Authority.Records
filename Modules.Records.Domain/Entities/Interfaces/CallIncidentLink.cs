using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>
/// A call for service and a report written from it (roadmap 1G.0, D12), many to many: one call can produce several reports,
/// and one report can relate to several calls. Made by the person who starts the report, in the same save as the report, or by
/// one who says that a report written already is of the call (PR 5b). It
/// is not part of what the report says (<c>ReviewFreezeCoverageTests</c>), and it decides who may see the call: a linked call
/// is shown only to who can see every report it is linked to (D11).
/// </summary>
public sealed class CallIncidentLink : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid CallId { get; private set; }
    public Guid IncidentId { get; private set; }
    public DateTime LinkedAtUtc { get; private set; }
    public Guid LinkedByUserId { get; private set; }

    private CallIncidentLink() { } // EF Core materialization.

    /// <param name="toExistingReport">The report was written already; false for one started from the call in this save.</param>
    public CallIncidentLink(CallForService call, Incident incident, Guid linkedByUserId, DateTime linkedAtUtc, bool toExistingReport = false)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(incident);
        if (call.AgencyId != incident.AgencyId || call.JurisdictionId != incident.JurisdictionId)
            throw new ArgumentException("A call and its report belong to one agency.");

        Id = Guid.NewGuid();
        JurisdictionId = call.JurisdictionId;
        AgencyId = call.AgencyId;
        CallId = call.Id;
        IncidentId = incident.Id;
        LinkedAtUtc = linkedAtUtc;
        LinkedByUserId = linkedByUserId;

        AddDomainEvent(new CallLinkedToIncidentDomainEvent(Id, CallId, IncidentId, JurisdictionId, AgencyId, LinkedByUserId, toExistingReport));
    }

    /// <summary>A link is never deleted by a person: it says where the report came from.</summary>
    public override void SoftDelete(Guid userId) =>
        throw new Common.Exceptions.DomainException("call.link.never-deleted", "The link between a call and its report is never deleted.");
}
