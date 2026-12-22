using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Calls;

/// <summary>
/// Says that a report written already is of this call (roadmap 1G.0, D12): what to do about a call that needs a report and has one,
/// instead of accepting its suggestion. It takes the permission to write the report and the call visible to the user, and changes
/// nothing of either. Asked again, it answers the same.
/// </summary>
/// <remarks>
/// Only for a report that carries the call's own number. A link is never taken off, and it decides who may see the call (D11), so one
/// made to the wrong report could not be put right: a report without the number is given it first, on its own screen.
/// </remarks>
[RequiresPermission(Permissions.IncidentWrite)]
[Audited(AuditKind.Change)]
public sealed record LinkCallToReportCommand(Guid CallId, Guid IncidentId) : IRequest, ITargetsRecords, IAuditSubjectSource
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];

    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        AuditSubjects.ByIds((AuditSubjects.Incident, IncidentId), (AuditSubjects.CallForService, CallId));
}

public sealed class LinkCallToReportHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider? time = null) : IRequestHandler<LinkCallToReportCommand>
{
    /// <summary>The refusal of a report that does not carry the call's number.</summary>
    public const string OtherNumberCode = "call.link.other-number";

    /// <summary>The refusal of a voided report, which is not the call's report.</summary>
    public const string VoidedCode = "call.link.voided";

    public async Task Handle(LinkCallToReportCommand request, CancellationToken cancellationToken)
    {
        var call = await db.CallsForService.AsNoTracking().WhereVisibleTo(db.Access, db).FirstOrDefaultAsync(c => c.Id == request.CallId, cancellationToken)
                   ?? throw new InvalidOperationException(CreateIncidentHandler.CallNotFound);
        var incident = await db.Incidents.AsNoTracking().WhereVisibleTo(db.Access).FirstOrDefaultAsync(i => i.Id == request.IncidentId, cancellationToken)
                       ?? throw new InvalidOperationException("Incident not found.");
        if (await db.CallIncidentLinks.AnyAsync(l => l.CallId == call.Id && l.IncidentId == incident.Id, cancellationToken))
            return;
        if (incident.Status == RecordStatus.Voided)
            throw new DomainException(VoidedCode, "The report is voided, so it can't be linked to a call.");
        if (!string.Equals(incident.CFSNum.Trim(), call.CallNumber, StringComparison.OrdinalIgnoreCase))
            throw new DomainException(OtherNumberCode, "The report doesn't have this call's number. Put the number on the report first, then link them.");

        db.CallIncidentLinks.Add(new CallIncidentLink(
            call, incident, tenant.GetUserId(), (time ?? TimeProvider.System).GetUtcNow().UtcDateTime, toExistingReport: true));
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Pressed twice, the other request linked them first; or the call was deleted since it was read, by the agency's own
            // period for calls.
            if (await db.CallIncidentLinks.AsNoTracking().AnyAsync(l => l.CallId == call.Id && l.IncidentId == incident.Id, cancellationToken))
                return;
            if (!await db.CallsForService.AsNoTracking().AnyAsync(c => c.Id == call.Id, cancellationToken))
                throw new InvalidOperationException(CreateIncidentHandler.CallNotFound);
            throw;
        }
    }
}
