using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Involvements.Commands.LinkVehicleInvolvement;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Involvements.Commands.UpdateVehicleInvolvement;

/// <summary>
/// Saves what a report says about a vehicle on it (roadmap 1.9, D12): the plate seen, the driver and owner as recorded,
/// the commercial and hazardous-material flags, damage and remarks. A save replaces every fact: one left out is cleared, so
/// a save without the driver removes the driver. Changing the plate seen replaces the report's copy of the plate, in every
/// role the vehicle has on the report, which a closed incident keeps as it was closed with. The role and date change through <c>UpdateInvolvementCommand</c>.
/// <paramref name="ExpectedIncidentVersion"/> is the incident's version the entry was read with
/// (<c>ReportVehicleDto.IncidentVersion</c>): a save over a newer one is refused as stale, as after a victim's pseudonym is
/// withdrawn (roadmap 1.27 follow-up, <see cref="IncidentEntryVersions"/>); null is not checked.
/// </summary>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Involvement, SubjectKey = nameof(InvolvementId))]
public sealed record UpdateVehicleInvolvementCommand(Guid InvolvementId, ReportVehicleFactsInput Facts, Guid? ExpectedIncidentVersion = null)
    : IRequest, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Involvement(InvolvementId)];
    // The damage and remarks stay out of logs.
    public override string ToString() => $"{nameof(UpdateVehicleInvolvementCommand)} {{ InvolvementId = {InvolvementId} }}";
}

public sealed class UpdateVehicleInvolvementCommandValidator : AbstractValidator<UpdateVehicleInvolvementCommand>
{
    public UpdateVehicleInvolvementCommandValidator()
    {
        RuleFor(x => x.InvolvementId).NotEmpty();
        RuleFor(x => x.Facts).NotNull().SetValidator(new ReportVehicleFactsInputValidator());
    }
}

public sealed class UpdateVehicleInvolvementHandler : IRequestHandler<UpdateVehicleInvolvementCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public UpdateVehicleInvolvementHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task Handle(UpdateVehicleInvolvementCommand request, CancellationToken cancellationToken)
    {
        VehicleReportRules.EnsureCanReadVehicles(_currentUser);
        // Through the agency filter: another agency's involvement is not found.
        var involvement = await _dbContext.VehicleInvolvements
            .FirstOrDefaultAsync(x => x.Id == request.InvolvementId, cancellationToken)
            ?? throw new InvalidOperationException("The vehicle is not on this report.");

        // A vehicle that leads back to a victim whose name this caller may not see (the owner's ruling of 23 December 2026) came to
        // them with no plate. None sent back keeps the one recorded and any other is refused below, alike, whatever it is.
        var incidents = await ScreenPseudonyms.IncidentsOfAsync(_dbContext, involvement.OwnerType, involvement.OwnerId, cancellationToken);
        var vehicleHidden = await ScreenPseudonyms.HidesVehicleAsync(_dbContext, _currentUser, incidents, involvement.VehicleId,
            involvement.Snapshot?.PlateNumber, involvement.Snapshot?.Vin, cancellationToken);
        var keepsPlate = vehicleHidden || (request.Facts.PlateWithheld && request.Facts.PlateId is null);
        await VehicleReportRules.EnsureReportMayChangeAsync(
            _dbContext, involvement.OwnerType, involvement.OwnerId,
            replacingCopy: !keepsPlate && request.Facts.PlateId != involvement.PlateId, cancellationToken);
        // A form read before the incident moved on (a victim's pseudonym withdrawn) is refused before anything it sends is
        // weighed: its screened text and its missing driver or owner would otherwise be saved (roadmap 1.27 follow-up).
        await IncidentEntryVersions.EnsureAsync(_dbContext, involvement.OwnerType, involvement.OwnerId, request.ExpectedIncidentVersion,
            nameof(request.ExpectedIncidentVersion), cancellationToken);

        // The vehicle as the report's agency sees it; a vehicle on a report is never deleted (D19), and the report's
        // agency always sees one that was identified when it was linked (D1's last-identifier guard).
        var vehicle = await VehicleReportRules.FindVehicleAsync(_dbContext, involvement.VehicleId, cancellationToken);

        // Victim pseudonyms (roadmap 1.27): a driver or owner the screen hid came with no id, so none sent back keeps them
        // and any other is refused alike (a guess is never confirmed); damage and remarks shown with a victim's details
        // replaced are kept as recorded, or refused if changed.
        var submitted = request.Facts;
        if (vehicleHidden && submitted.PlateId is not null)
            throw Withheld(nameof(submitted.PlateId), PseudonymScreens.VehicleWithheldMessage);
        if (keepsPlate)
            submitted = submitted with { PlateId = involvement.PlateId };
        if (involvement.DriverNameId is { } driver && await ScreenPseudonyms.HidesPersonAsync(_dbContext, _currentUser, incidents, driver, cancellationToken))
        {
            if (submitted.DriverNameId is not null)
                throw Withheld(nameof(submitted.DriverNameId), PseudonymScreens.LinkWithheldMessage);
            submitted = submitted with { DriverNameId = driver };
        }
        if (involvement.OwnerNameId is { } owner && await ScreenPseudonyms.HidesPersonAsync(_dbContext, _currentUser, incidents, owner, cancellationToken))
        {
            if (submitted.OwnerNameId is not null)
                throw Withheld(nameof(submitted.OwnerNameId), PseudonymScreens.LinkWithheldMessage);
            submitted = submitted with { OwnerNameId = owner };
        }
        submitted = submitted with
        {
            Damage = await ScreenPseudonyms.TextToSaveAsync(_dbContext, _currentUser, incidents, involvement.Damage, submitted.Damage,
                $"{nameof(request.Facts)}.{nameof(submitted.Damage)}", cancellationToken),
            Remarks = await ScreenPseudonyms.TextToSaveAsync(_dbContext, _currentUser, incidents, involvement.Remarks, submitted.Remarks,
                $"{nameof(request.Facts)}.{nameof(submitted.Remarks)}", cancellationToken),
        };

        var (facts, plate) = await VehicleReportRules.ResolveFactsAsync(
            _dbContext, vehicle, submitted, defaultPlate: false, cancellationToken, current: involvement);
        var plateChanges = facts.PlateId != involvement.PlateId;
        var userId = _tenantProvider.GetUserId();
        involvement.UpdateVehicleDetails(facts, plate, userId);
        // The plate seen is part of the report's copy of the vehicle, the same in every role (D13).
        if (plateChanges)
            foreach (var other in await VehicleReportRules.OtherRolesAsync(_dbContext, involvement, cancellationToken))
                other.ChangePlateSeen(plate, userId);
        await InvolvementRules.SaveAsync(_dbContext, cancellationToken);
    }

    private static ValidationException Withheld(string property, string message) =>
        new([new FluentValidation.Results.ValidationFailure($"{nameof(UpdateVehicleInvolvementCommand.Facts)}.{property}", message)]);
}
