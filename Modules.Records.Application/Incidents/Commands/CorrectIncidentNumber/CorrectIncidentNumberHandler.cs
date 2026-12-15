using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Actions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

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
        if (await NumberTakenAsync(incident, cancellationToken))
            throw Taken(incident.IncidentNum);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException)
        {
            // Another incident took the number between the check and the save: the unique index refused it.
            if (await NumberTakenAsync(incident, cancellationToken))
                throw Taken(incident.IncidentNum);
            throw;
        }
    }

    /// <summary>
    /// Whether another incident of the agency has the number, deleted ones and those the user may not open included (the
    /// unique index counts them), in any letter case and with blanks around a stored number ignored, as NIBRS reports it
    /// (data element 2 goes out trimmed and in capitals, so " 26-1" and "26-1" would be one number at the state): a read
    /// to decide (<c>ReadToDecide</c>), so the answer says only that the number is in use, never which report has it.
    /// </summary>
    private Task<bool> NumberTakenAsync(Incident incident, CancellationToken cancellationToken)
    {
        // The corrected number is already trimmed and in capitals (IncidentNumberCorrectionRules.Normalize).
        var number = incident.IncidentNum.ToLower();
        return dbContext.Incidents.AsNoTracking().ReadToDecide(dbContext.Access)
            .AnyAsync(i => i.Id != incident.Id && i.IncidentNum.Trim().ToLower() == number, cancellationToken);
    }

    private static DomainException Taken(string number) =>
        new("incident.number.taken", $"Another incident in your agency already has the number {number}.");
}
