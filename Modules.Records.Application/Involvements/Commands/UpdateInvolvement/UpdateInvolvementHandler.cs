using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Application.Incidents.FamilyViolence;
using Modules.Records.Application.Involvements.ReportProperty;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Release.Pseudonyms;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Involvements.Commands.UpdateInvolvement;

public sealed class UpdateInvolvementHandler : IRequestHandler<UpdateInvolvementCommand, Guid>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public UpdateInvolvementHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<Guid> Handle(UpdateInvolvementCommand request, CancellationToken cancellationToken)
    {
        var userId = _tenantProvider.GetUserId();
        var involvement = await InvolvementRules.FindAsync(_dbContext, request.IndexType, request.InvolvementId, cancellationToken);

        await InvolvementRules.ResolveWritableOwnerAgencyAsync(_dbContext, involvement.OwnerType, involvement.OwnerId, cancellationToken);

        if (involvement is PropertyInvolvement)
            PropertyReportRules.EnsureCanReadProperty(_currentUser);
        if (involvement is PropertyInvolvement)
            await EnsurePropertyChangeAsync(involvement, request, cancellationToken);
        if (involvement is VehicleInvolvement vehicle)
            await EnsureVehicleChangeAsync(vehicle, request, cancellationToken);

        if (involvement.RoleId == request.RoleId)
        {
            involvement.ChangeInvolvedOn(request.InvolvedOn, userId);
            await _dbContext.SaveChangesAsync(cancellationToken);
            return involvement.Id;
        }

        await InvolvementRules.EnsureRoleAsync(_dbContext, request.IndexType, involvement.AgencyId, request.RoleId, cancellationToken);

        if (await InvolvementRules.ExistsAsync(_dbContext, request.IndexType, involvement.OwnerType, involvement.OwnerId,
                involvement.IndexEntryId, request.RoleId, cancellationToken))
            throw new InvalidOperationException("The entry already has that role on this report.");

        var sequenceNumber = await InvolvementRules.NextSequenceNumberAsync(
            _dbContext, request.IndexType, involvement.OwnerType, involvement.OwnerId, request.RoleId, cancellationToken);

        var moved = involvement.MoveToRole(request.RoleId, sequenceNumber, request.InvolvedOn, userId);
        InvolvementRules.Add(_dbContext, moved);
        await FamilyViolenceSections.FollowAsync(_dbContext, involvement, moved, cancellationToken);

        await InvolvementRules.SaveAsync(_dbContext, cancellationToken);
        return moved.Id;
    }

    /// <summary>
    /// Property on a report (roadmap 1.10): the report status and date rules, no None or Unknown
    /// role, and no move from Stolen to Recovered, which would erase the theft: a recovery is an
    /// involvement of its own.
    /// </summary>
    private async Task EnsurePropertyChangeAsync(
        InvolvementLink involvement, UpdateInvolvementCommand request, CancellationToken cancellationToken)
    {
        var current = await PropertyReportRules.RoleValueAsync(_dbContext, involvement.AgencyId, involvement.RoleId, cancellationToken);
        var next = request.RoleId == involvement.RoleId
            ? current
            : await PropertyReportRules.RoleValueAsync(_dbContext, involvement.AgencyId, request.RoleId, cancellationToken);

        PropertyReportRules.EnsureItemRole(next);
        if (PropertyInvolvementRoles.IsRecovered(next) && !PropertyInvolvementRoles.IsRecovered(current)
            && (PropertyInvolvementRoles.IsStolen(current) || await TheftWasMovedAwayAsync(involvement, cancellationToken)))
            throw new InvalidOperationException(
                "Moving stolen property to recovered would erase the theft. Record the recovery as its own entry on the report.");

        await PropertyReportRules.EnsureReportMayChangeAsync(
            _dbContext, involvement.OwnerType, involvement.OwnerId, next, refreshingCopy: false, cancellationToken,
            fromRoleValue: current);
        await PropertyReportRules.EnsureDateAsync(
            _dbContext, involvement.AgencyId, involvement.OwnerType, involvement.OwnerId, next, request.InvolvedOn, cancellationToken);
    }

    /// <summary>
    /// A vehicle on a report (roadmap 1.9): the vehicle read, the report status and date rules, and no Stolen or Recovered
    /// role, which are property naming the vehicle (D24). The role keeps its vehicle number and facts (D13).
    /// </summary>
    private async Task EnsureVehicleChangeAsync(
        VehicleInvolvement involvement, UpdateInvolvementCommand request, CancellationToken cancellationToken)
    {
        VehicleReportRules.EnsureCanReadVehicles(_currentUser);
        if (request.RoleId != involvement.RoleId)
        {
            VehicleReportRules.EnsureVehicleRole(
                await VehicleReportRules.RoleValueAsync(_dbContext, involvement.AgencyId, request.RoleId, cancellationToken));
            await ScreenPseudonyms.EnsureMayTakeRoleAwayAsync(_dbContext, _currentUser, involvement, cancellationToken);
        }
        await VehicleReportRules.EnsureReportMayChangeAsync(
            _dbContext, involvement.OwnerType, involvement.OwnerId, replacingCopy: false, cancellationToken);
        await InvolvementRules.EnsureReportDateAsync(
            _dbContext, involvement.AgencyId, involvement.OwnerType, involvement.OwnerId, request.InvolvedOn, cancellationToken);
    }

    /// <summary>
    /// Whether the item was stolen on this report and is no longer: the theft was moved to another
    /// role (or taken off), so moving that entry on into Recovered would erase it in two steps.
    /// </summary>
    private async Task<bool> TheftWasMovedAwayAsync(InvolvementLink involvement, CancellationToken cancellationToken)
    {
        var stolenRoleIds = _dbContext.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == involvement.AgencyId && p.PicklistType == PicklistTypes.PropertyInvolvementRole
                        && p.Value == NibrsCodes.LossStolen)
            .Select(p => p.Id);
        var thefts = await _dbContext.PropertyInvolvements.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(x => x.OwnerType == involvement.OwnerType && x.OwnerId == involvement.OwnerId
                        && x.PropertyItemId == involvement.IndexEntryId && stolenRoleIds.Contains(x.RoleId))
            .Select(x => x.IsDeleted)
            .ToListAsync(cancellationToken);
        return thefts.Count > 0 && thefts.All(deleted => deleted);
    }
}
