using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Vehicles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;

/// <summary>
/// Puts a vehicle on an incident or an arrest in a role (suspect vehicle, victim vehicle, towed, in a crash ...) with what
/// the report says about it (roadmap 1.9, D12). Returns the involvement id; the same vehicle in the same role again returns
/// the existing one, unchanged. With no plate named, the vehicle's current plate is taken as the plate seen when it has
/// exactly one, unless the facts say none was seen. Like the other report links it needs no lock. Needs the vehicle read
/// besides the report write (D18). A stolen or recovered vehicle is property naming the vehicle, not a role here (D24).
/// </summary>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change)]
public sealed record LinkVehicleInvolvementCommand(
    string OwnerType,
    Guid OwnerId,
    Guid VehicleId,
    Guid RoleId,
    DateTime? InvolvedOn,
    ReportVehicleFactsInput? Facts = null) : IRequest<Guid>, IAuditSubjectSource, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Owner(OwnerType, OwnerId)];

    /// <summary>The record and the vehicle being linked, so a refused link names both (roadmap 1.4).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        [AuditSubject.ById(AuditSubjects.FromOwnerType(OwnerType), OwnerId), AuditSubject.ById(AuditSubjects.Vehicle, VehicleId)];

    // The damage and remarks stay out of logs.
    public override string ToString() =>
        $"{nameof(LinkVehicleInvolvementCommand)} {{ OwnerType = {OwnerType}, OwnerId = {OwnerId}, VehicleId = {VehicleId}, RoleId = {RoleId} }}";
}

public sealed class LinkVehicleInvolvementCommandValidator : AbstractValidator<LinkVehicleInvolvementCommand>
{
    public LinkVehicleInvolvementCommandValidator()
    {
        RuleFor(x => x.OwnerType)
            .Must(t => VehicleInvolvement.OwnerTypes.Contains(t))
            .WithMessage("Owner type must be Incident or Arrest.");
        RuleFor(x => x.OwnerId).NotEmpty();
        RuleFor(x => x.VehicleId).NotEmpty();
        RuleFor(x => x.RoleId).NotEmpty().WithMessage("Role is required.");
        RuleFor(x => x.Facts!).SetValidator(new ReportVehicleFactsInputValidator()).When(x => x.Facts is not null);
        // Only a new link reads NoPlateSeen; a save ignores it.
        RuleFor(x => x.Facts!.PlateId).Null().When(x => x.Facts is { NoPlateSeen: true })
            .WithMessage("Name the plate seen or say none was seen, not both.");
    }
}

public sealed class LinkVehicleInvolvementHandler : IRequestHandler<LinkVehicleInvolvementCommand, Guid>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public LinkVehicleInvolvementHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<Guid> Handle(LinkVehicleInvolvementCommand request, CancellationToken cancellationToken)
    {
        VehicleReportRules.EnsureCanReadVehicles(_currentUser);
        VehicleReportRules.EnsureOwnerType(request.OwnerType);
        var agencyId = await InvolvementRules.ResolveWritableOwnerAgencyAsync(
            _dbContext, request.OwnerType, request.OwnerId, cancellationToken);

        // Through the filters: another agency's vehicle with no identifier is not found (D1).
        // Tracked, so the link can hold it as read: a delete (D19) or the loss of its last identifier (D1) saved meanwhile
        // makes this save a conflict instead of leaving a report on a vehicle that may no longer carry it.
        var vehicle = await VehicleReportRules.FindVehicleAsync(_dbContext, request.VehicleId, cancellationToken, tracked: true);

        await InvolvementRules.EnsureRoleAsync(_dbContext, MasterIndexTypes.Vehicle, agencyId, request.RoleId, cancellationToken);
        VehicleReportRules.EnsureVehicleRole(
            await VehicleReportRules.RoleValueAsync(_dbContext, agencyId, request.RoleId, cancellationToken));
        await VehicleReportRules.EnsureReportMayChangeAsync(
            _dbContext, request.OwnerType, request.OwnerId, replacingCopy: false, cancellationToken);
        await InvolvementRules.EnsureReportDateAsync(
            _dbContext, agencyId, request.OwnerType, request.OwnerId, request.InvolvedOn, cancellationToken);

        // D1: a vehicle nothing identifies belongs to one report, in any of its roles (unlinked entries are history).
        if (!vehicle.IsIdentified)
        {
            var elsewhere = await _dbContext.VehicleInvolvements.AsNoTracking()
                .IgnoreQueryFilters([QueryFilterNames.Agency])
                .AnyAsync(x => x.VehicleId == vehicle.Id && !(x.OwnerType == request.OwnerType && x.OwnerId == request.OwnerId),
                    cancellationToken)
                // A citation linked to it is a report too (1.9 PR 7, D16).
                || await _dbContext.CitationVehicleLinks.AsNoTracking()
                    .IgnoreQueryFilters([QueryFilterNames.Agency])
                    .AnyAsync(l => l.VehicleId == vehicle.Id, cancellationToken)
                // And a field contact (roadmap 1.17).
                || await VehicleRules.ContactsWith(_dbContext, vehicle.Id).AnyAsync(cancellationToken);
            if (elsewhere)
                throw new InvalidOperationException(
                    "Nothing identifies this vehicle (no VIN, plate or owner-applied number), so it belongs to one report. Enter it again on this report.");
        }

        var existing = await InvolvementRules.FindLinkedIdAsync(
            _dbContext, MasterIndexTypes.Vehicle, request.OwnerType, request.OwnerId, vehicle.Id, request.RoleId, cancellationToken);
        if (existing is { } existingId)
            return existingId;

        // The vehicle in another role on this report (D13): the new role takes its copy and plate seen, which every linked
        // role shares. With none linked, a closed incident takes the copy of its latest unlinked entry, so it keeps its copy
        // through an unlink and a link again (D14); an open report takes the vehicle as it is now.
        var onReport = _dbContext.VehicleInvolvements.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(x => x.OwnerType == request.OwnerType && x.OwnerId == request.OwnerId && x.VehicleId == vehicle.Id);
        var sameVehicle = await onReport.Where(x => !x.IsDeleted).OrderByDescending(x => x.LinkedAtUtc).FirstOrDefaultAsync(cancellationToken);
        if (sameVehicle is null && request.OwnerType == InvolvementOwnerTypes.Incident
            && await _dbContext.Incidents.AsNoTracking().AnyAsync(i => i.Id == request.OwnerId && i.Status == RecordStatus.Closed, cancellationToken))
            sameVehicle = await onReport.OrderByDescending(x => x.LinkedAtUtc).FirstOrDefaultAsync(cancellationToken);
        var (facts, plate) = await VehicleReportRules.ResolveFactsAsync(
            _dbContext, vehicle, request.Facts ?? new(), defaultPlate: true, cancellationToken, sameVehicleOnReport: sameVehicle);
        // Naming another plate seen replaces the report's copy of the plate, which a closed incident keeps (D14).
        if (sameVehicle is not null && facts.PlateId != sameVehicle.PlateId)
        {
            await VehicleReportRules.EnsureReportMayChangeAsync(
                _dbContext, request.OwnerType, request.OwnerId, replacingCopy: true, cancellationToken);
            // Nor is it replaced by whoever is shown the vehicle's other roles with no plate (UpdateVehicleInvolvementCommand).
            var incidents = await ScreenPseudonyms.IncidentsOfAsync(_dbContext, request.OwnerType, request.OwnerId, cancellationToken);
            if (await ScreenPseudonyms.HidesVehicleAsync(_dbContext, _currentUser, incidents, vehicle.Id,
                    sameVehicle.Snapshot?.PlateNumber, sameVehicle.Snapshot?.Vin, cancellationToken))
                throw new ValidationException([new FluentValidation.Results.ValidationFailure(
                    $"{nameof(request.Facts)}.{nameof(ReportVehicleFactsInput.PlateId)}", PseudonymScreens.VehicleWithheldMessage)]);
        }

        var sequenceNumber = await InvolvementRules.NextSequenceNumberAsync(
            _dbContext, MasterIndexTypes.Vehicle, request.OwnerType, request.OwnerId, request.RoleId, cancellationToken);
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var vehicleNumber = await VehicleNumberAsync(jurisdictionId, agencyId, request.OwnerType, request.OwnerId, vehicle.Id, cancellationToken);

        var userId = _tenantProvider.GetUserId();
        var involvement = new VehicleInvolvement(
            jurisdictionId, agencyId, request.OwnerType, request.OwnerId, vehicle, plate,
            request.RoleId, request.InvolvedOn, sequenceNumber, vehicleNumber, userId, sameVehicle);
        involvement.UpdateVehicleDetails(facts, plate, userId);
        // Another plate seen than the report's copy holds reaches the vehicle's other roles too.
        if (sameVehicle is not null && facts.PlateId != sameVehicle.PlateId)
            foreach (var other in await VehicleReportRules.OtherRolesAsync(_dbContext, involvement, cancellationToken))
                other.ChangePlateSeen(plate, userId);

        _dbContext.TouchConcurrencyToken(vehicle);
        try
        {
            return await InvolvementRules.SaveNewLinkAsync(_dbContext, involvement, cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // The touch makes any save of the vehicle meanwhile a conflict, the same link sent twice (a double-click)
            // included: as SaveNewLinkAsync does for its own race, the winner's id is returned when it linked the same
            // vehicle in the same role.
            if (await InvolvementRules.FindLinkedIdAsync(_dbContext, MasterIndexTypes.Vehicle, request.OwnerType, request.OwnerId,
                    vehicle.Id, request.RoleId, cancellationToken) is { } winnerId)
                return winnerId;
            throw;
        }
    }

    /// <summary>
    /// D13: the vehicle's number on the report, kept from the register for a vehicle the report has listed before (unlinked
    /// too, so a number printed on paper stays the vehicle's), else the next one, registered with the link so the register's
    /// unique indexes settle a race between two people adding different vehicles at once.
    /// </summary>
    private async Task<int> VehicleNumberAsync(
        Guid jurisdictionId, Guid agencyId, string ownerType, Guid ownerId, Guid vehicleId, CancellationToken cancellationToken)
    {
        var onReport = _dbContext.ReportVehicleNumbers.Where(x => x.OwnerType == ownerType && x.OwnerId == ownerId);

        var own = await onReport.Where(x => x.VehicleId == vehicleId)
            .Select(x => (int?)x.VehicleNumber).FirstOrDefaultAsync(cancellationToken);
        if (own is { } number)
            return number;

        var next = (await onReport.MaxAsync(x => (int?)x.VehicleNumber, cancellationToken) ?? 0) + 1;
        _dbContext.ReportVehicleNumbers.Add(new ReportVehicleNumber(jurisdictionId, agencyId, ownerType, ownerId, vehicleId, next));
        return next;
    }
}

/// <summary>The field rules of what a report says about a vehicle; the aggregate and the handler check the rest.</summary>
public sealed class ReportVehicleFactsInputValidator : AbstractValidator<ReportVehicleFactsInput>
{
    public ReportVehicleFactsInputValidator()
    {
        RuleFor(x => x.PlateId).NotEqual(Guid.Empty).When(x => x.PlateId is not null);
        RuleFor(x => x.DriverNameId).NotEqual(Guid.Empty).When(x => x.DriverNameId is not null);
        RuleFor(x => x.OwnerNameId).NotEqual(Guid.Empty).When(x => x.OwnerNameId is not null);
        RuleFor(x => x.Damage).MaximumLength(VehicleInvolvement.DamageMaxLength);
        RuleFor(x => x.Remarks).MaximumLength(VehicleInvolvement.RemarksMaxLength);
    }
}
