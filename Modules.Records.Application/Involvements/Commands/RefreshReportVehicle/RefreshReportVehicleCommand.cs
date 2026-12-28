using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Involvements.Commands.RefreshReportVehicle;

/// <summary>
/// Replaces the report's copy of a vehicle, and of the plate seen, with them as they are now, for a vehicle corrected while
/// the report was still being written (roadmap 1.9, D12), in every role the vehicle has on the report. Refused once the
/// incident is closed (D14).
/// </summary>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Involvement, SubjectKey = nameof(InvolvementId))]
public sealed record RefreshReportVehicleCommand(Guid InvolvementId) : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Involvement(InvolvementId)];
}

public sealed class RefreshReportVehicleHandler : IRequestHandler<RefreshReportVehicleCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public RefreshReportVehicleHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task Handle(RefreshReportVehicleCommand request, CancellationToken cancellationToken)
    {
        VehicleReportRules.EnsureCanReadVehicles(_currentUser);
        var involvement = await InvolvementRules.OpenAsync(_dbContext, await _dbContext.VehicleInvolvements
                .FirstOrDefaultAsync(x => x.Id == request.InvolvementId, cancellationToken), cancellationToken)
            ?? throw new InvalidOperationException("The vehicle is not on this report.");

        await VehicleReportRules.EnsureReportMayChangeAsync(
            _dbContext, involvement.OwnerType, involvement.OwnerId, replacingCopy: true, cancellationToken);

        var vehicle = await VehicleReportRules.FindVehicleAsync(_dbContext, involvement.VehicleId, cancellationToken);
        var userId = _tenantProvider.GetUserId();
        involvement.RefreshSnapshot(vehicle, userId);
        // The copy is the report's copy of the vehicle, the same in every role it has on the report (D13).
        foreach (var other in await VehicleReportRules.OtherRolesAsync(_dbContext, involvement, cancellationToken))
            other.RefreshSnapshot(vehicle, userId);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
