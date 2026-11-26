using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Cases;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Commands.OpenIncident;

public sealed class OpenIncidentHandler : IRequestHandler<OpenIncidentCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ILifecyclePolicy<Incident> _lifecyclePolicy;
    private readonly ICaseAssigneeDirectory _caseAssignees;

    public OpenIncidentHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IModificationContext modificationContext,
        ILifecyclePolicy<Incident> lifecyclePolicy,
        ICaseAssigneeDirectory caseAssignees)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _lifecyclePolicy = lifecyclePolicy;
        _caseAssignees = caseAssignees;
    }

    public async Task Handle(OpenIncidentCommand request, CancellationToken cancellationToken)
    {
        var incident = await _dbContext.Incidents
            .FirstOrDefaultAsync(i =>
                i.Id == request.IncidentId &&
                i.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Incident not found.");

        var wasDraft = incident.Status == RecordStatus.Draft;

        // The agency's required fields (issue #123). Checked here rather than in the lifecycle
        // policy because it reads the agency's setting and the incident's narratives and charges.
        if (wasDraft)
            await IncidentReportReadiness.EnsureCompleteAsync(_dbContext, incident, "open", cancellationToken);

        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_dbContext, incident.AgencyId, cancellationToken);
        incident.Open(_modificationContext, _lifecyclePolicy, lockTimeout);

        // Case intake: opening the report starts the follow-up record in the same save, so an
        // opened incident is never left without its case because a later step failed.
        if (wasDraft)
        {
            var intakeMode = await CaseCommandSupport.GetIntakeModeAsync(_dbContext, incident.AgencyId, cancellationToken);
            var hasCase = await _dbContext.Cases.AnyAsync(c => c.IncidentId == incident.Id, cancellationToken);
            if (intakeMode != CaseIntakeModes.Manual && !hasCase)
            {
                await CaseCommandSupport.OpenAsync(
                    _dbContext, _caseAssignees, incident, _modificationContext.UserId, intakeMode,
                    DateTime.UtcNow, cancellationToken);
            }
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
