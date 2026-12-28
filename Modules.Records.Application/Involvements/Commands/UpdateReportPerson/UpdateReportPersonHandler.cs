using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.FamilyViolence;
using Modules.Records.Application.Involvements.ReportPersons;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Involvements.Commands.UpdateReportPerson;

public sealed class UpdateReportPersonHandler : IRequestHandler<UpdateReportPersonCommand, Guid>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public UpdateReportPersonHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<Guid> Handle(UpdateReportPersonCommand request, CancellationToken cancellationToken)
    {
        var userId = _tenantProvider.GetUserId();
        var involvement = await ReportPersonRules.FindAsync(_dbContext, request.InvolvementId, cancellationToken);
        await ReportPersonRules.EnsureReportMayChangeAsync(
            _dbContext, involvement.OwnerType, involvement.OwnerId, replacingCopy: false, cancellationToken);
        // A row read before the incident moved on (a victim's pseudonym withdrawn) is refused before its description is
        // weighed: the screened copy would otherwise be saved over the recorded one (roadmap 1.27 follow-up).
        await IncidentEntryVersions.EnsureAsync(_dbContext, involvement.OwnerType, involvement.OwnerId, request.ExpectedIncidentVersion,
            nameof(request.ExpectedIncidentVersion), cancellationToken);

        // A description shown with a pseudonym victim's details replaced is kept as stored, or refused if changed (roadmap 1.27).
        var description = await ScreenPseudonyms.TextToSaveAsync(
            _dbContext, _currentUser, await ScreenPseudonyms.IncidentsOfAsync(_dbContext, involvement.OwnerType, involvement.OwnerId, cancellationToken),
            involvement.DescriptionAtTime, request.DescriptionAtTime, nameof(request.DescriptionAtTime), cancellationToken);

        var target = involvement;
        if (request.RoleId != involvement.RoleId)
        {
            await InvolvementRules.EnsureRoleAsync(_dbContext, MasterIndexTypes.Name, involvement.AgencyId, request.RoleId, cancellationToken);

            if (await InvolvementRules.ExistsAsync(_dbContext, MasterIndexTypes.Name, involvement.OwnerType, involvement.OwnerId,
                    involvement.NameId, request.RoleId, cancellationToken))
                throw new InvalidOperationException("The person already has that role on this report.");

            var sequenceNumber = await InvolvementRules.NextSequenceNumberAsync(
                _dbContext, MasterIndexTypes.Name, involvement.OwnerType, involvement.OwnerId, request.RoleId, cancellationToken);

            target = (NameInvolvement)involvement.MoveToRole(request.RoleId, sequenceNumber, involvement.InvolvedOn, userId);
            InvolvementRules.Add(_dbContext, target);
            await FamilyViolenceSections.FollowAsync(_dbContext, involvement, target, cancellationToken);
        }

        // Refused details throw here, before anything is saved, so a role change is not left half done.
        target.UpdatePersonDetails(
            request.StatementTaken,
            request.EstimatedAgeLow,
            request.EstimatedAgeHigh,
            description,
            userId);

        await InvolvementRules.SaveAsync(_dbContext, cancellationToken);
        return target.Id;
    }
}
