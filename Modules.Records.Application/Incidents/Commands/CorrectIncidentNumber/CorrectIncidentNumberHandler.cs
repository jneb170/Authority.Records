using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Actions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Numbering;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Incidents.Commands.CorrectIncidentNumber;

public sealed class CorrectIncidentNumberHandler(
    IApplicationDbContext dbContext,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext)
    : IRequestHandler<CorrectIncidentNumberCommand>, ITransitionCheck<CorrectIncidentNumberCommand>
{
    public Task Handle(CorrectIncidentNumberCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: true, cancellationToken);

    /// <summary>
    /// Whether the correction is offered now (<c>GET /incidents/{id}/actions</c>, 1.25 PR 10): the report's state and lock,
    /// whatever number is typed later. The number's own rules are the validator's and the domain's when it is sent.
    /// </summary>
    Task ITransitionCheck<CorrectIncidentNumberCommand>.CheckAsync(CorrectIncidentNumberCommand request, CancellationToken cancellationToken) =>
        RunAsync(request, save: false, cancellationToken);

    private async Task RunAsync(CorrectIncidentNumberCommand request, bool save, CancellationToken cancellationToken)
    {
        // Through the query filters, as every incident command reads it: one the user cannot see is not found.
        var incident = await dbContext.Incidents
            .FirstOrDefaultAsync(i =>
                i.Id == request.IncidentId &&
                i.JurisdictionId == tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Incident not found.");

        var lockTimeout = await LockTimeoutResolver.ResolveAsync(dbContext, tenantProvider.GetAgencyId(), cancellationToken);
        if (!save)
        {
            incident.EnsureIncidentNumberCorrectable(modificationContext, lockTimeout);
            return;
        }

        incident.CorrectIncidentNumber(request.IncidentNumber, request.Reason, modificationContext, lockTimeout);
        // Another incident of the agency has it, deleted ones and those the user may not open included, in any letter case and whatever blanks are around it, as
        // NIBRS reports it (data element 2). One taken between this and the save is refused by the save, in the same words.
        if (await RecordNumbers.TakenAsync(
                dbContext, incident.JurisdictionId, incident.AgencyId, InvolvementOwnerTypes.Incident, incident.IncidentNum, incident.Id, cancellationToken))
            throw RecordNumberTaken.Refusal(InvolvementOwnerTypes.Incident, incident.IncidentNum);

        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
