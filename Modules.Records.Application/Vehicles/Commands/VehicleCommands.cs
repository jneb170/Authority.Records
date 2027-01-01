using System.Text.Json;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Vehicles.Commands;

/// <summary>
/// Creates a vehicle in the jurisdiction's vehicle index (roadmap 1.9), with its first plate when one is
/// given. A VIN that raises warnings needs <see cref="VinOverrideReason"/> (D2). <see cref="CreatedFromOwnerType"/>
/// names the report the user was working on, if any (D19). The vehicle is matched against the index first (D10):
/// under the agency's duplicate settings a strong candidate stops the create with a
/// <see cref="PossibleDuplicateVehicleException"/> until <see cref="ReviewedMatchVehicleIds"/> names every candidate
/// the user reviewed (and <see cref="NotDuplicateReason"/> gives a reason where one is needed), and a VIN already on
/// another vehicle may refuse it outright. Creating past a match is audited.
/// </summary>
[RequiresPermission(Permissions.VehicleWrite)]
[Audited(AuditKind.Change)]
public sealed record CreateVehicleCommand(
    VehicleDetailsInput Details,
    // The plate is a whole object: its number is a token, and nothing else of it is worth an audit criterion.
    [property: AuditRedact(AuditMask.Omit)] VehiclePlateInput? Plate = null,
    string? VinOverrideReason = null,
    string? CreatedFromOwnerType = null,
    Guid? CreatedFromOwnerId = null,
    IReadOnlyList<Guid>? ReviewedMatchVehicleIds = null,
    string? NotDuplicateReason = null) : IRequest<CreateVehicleResult>, IRateLimitedCommand
{
    // The VIN, plate and owner-applied number stay out of logs (D21).
    public override string ToString() =>
        $"{nameof(CreateVehicleCommand)} {{ Reviewed = {ReviewedMatchVehicleIds?.Count ?? 0} }}";
}

/// <summary>The new vehicle and the vehicles it may be (every candidate, strong or not).</summary>
public sealed record CreateVehicleResult(
    Guid Id,
    long RecordNumber,
    IReadOnlyList<VehicleMatchCandidateDto> CrossReferences) : IAuditSubjects
{
    /// <summary>The other vehicles the save showed, for its audit row (roadmap 1.4); not the vehicle created.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => CrossReferences.Select(c => c.GetAuditSubject());
}

public sealed class CreateVehicleCommandValidator : AbstractValidator<CreateVehicleCommand>
{
    public CreateVehicleCommandValidator(IAgencyWallClock agencyClock)
    {
        RuleFor(x => x.Details).NotNull().SetValidator(new VehicleDetailsValidator(agencyClock, isNew: true));
        RuleFor(x => x.Plate!).SetValidator(new VehiclePlateInputValidator(agencyClock)).When(x => x.Plate is not null);
        RuleFor(x => x.VinOverrideReason).MaximumLength(VehicleVinOverrideAudit.ReasonMaxLength);
        VehicleReasonRules.KeepVinOut(this, x => x.VinOverrideReason, x => x.Details);
        RuleFor(x => x.NotDuplicateReason).MaximumLength(VehicleDuplicateOverrideAudit.ReasonMaxLength);
        RuleFor(x => x.ReviewedMatchVehicleIds!.Count).LessThanOrEqualTo(VehicleCommandSupport.MaxReviewedMatches)
            .When(x => x.ReviewedMatchVehicleIds is not null);
        VehicleReasonRules.KeepVinOut(this, x => x.NotDuplicateReason, x => x.Details);
        VehicleSourceRules.Apply(this, x => x.CreatedFromOwnerType, x => x.CreatedFromOwnerId);
    }
}

public sealed class CreateVehicleHandler : IRequestHandler<CreateVehicleCommand, CreateVehicleResult>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ICaseAssigneeDirectory _directory;
    private readonly IAgencyWallClock _clock;

    public CreateVehicleHandler(
        IApplicationDbContext db, ITenantProvider tenantProvider, IModificationContext modificationContext, ICaseAssigneeDirectory directory,
        IAgencyWallClock clock)
    {
        _clock = clock;
        _db = db;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _directory = directory;
    }

    public async Task<CreateVehicleResult> Handle(CreateVehicleCommand request, CancellationToken cancellationToken)
    {
        // The aggregate normalised the entry, so the probe is exactly what would be stored. It is not added to the
        // context until the duplicate check passes (D10).
        var (vehicle, settings, scored) = await VehicleCreateGate.ProbeAsync(
            _db, _tenantProvider, _modificationContext, _clock, request, cancellationToken);
        var overridden = await VehicleDuplicateCheck.CheckAsync(
            _db, _tenantProvider, _directory, settings, scored, request.ReviewedMatchVehicleIds, request.NotDuplicateReason, cancellationToken);

        _db.Vehicles.Add(vehicle);
        VehicleVinOverrideAudit.AddIfOverridden(_db, _tenantProvider, vehicle, vehicle.GetVinWarnings(), request.VinOverrideReason);
        VehicleDuplicateOverrideAudit.Add(_db, _tenantProvider, vehicle, VehicleDuplicateOverrideAudit.Actions.Created,
            overridden, request.NotDuplicateReason);
        await _db.SaveChangesAsync(cancellationToken);

        return new CreateVehicleResult(vehicle.Id, vehicle.RecordNumber,
            await VehicleMatchFinder.ToDtosAsync(_db, _tenantProvider, _directory, scored, cancellationToken));
    }
}

/// <summary>The vehicle as a create would store it, the agency's settings, and the index's candidates for it.</summary>
internal sealed record VehicleCreateProbe(Vehicle Vehicle, VehicleSettings Settings, IReadOnlyList<ScoredVehicleCandidate> Scored);

/// <summary>
/// The steps of a vehicle's create that decide whether it may be made, apart from the handler so the save of a whole new report
/// (roadmap 4.13, entry by type, E21) asks the same questions before anything is saved.
/// </summary>
internal static class VehicleCreateGate
{
    /// <summary>
    /// Builds the vehicle, checked and normalised, with its plate, and finds its candidates; it is added to no context. Throws
    /// <see cref="VinWarningsException"/> for a VIN that raises warnings with no reason to keep it (D2).
    /// </summary>
    public static async Task<VehicleCreateProbe> ProbeAsync(
        IApplicationDbContext db, ITenantProvider tenantProvider, IModificationContext modificationContext, IAgencyWallClock clock,
        CreateVehicleCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var agencyId = tenantProvider.GetAgencyId();

        var details = request.Details.ToDetails();
        await VehicleRules.EnsureCodesAsync(db, tenantProvider, details, existing: null, cancellationToken);
        var plate = request.Plate is null ? null : VehicleCommandSupport.ToDetails(request.Plate);
        if (plate is not null)
        {
            await VehicleRules.EnsurePlateCodesAsync(db, tenantProvider, plate, cancellationToken);
            await VehicleRules.EnsureSourceAsync(db, plate.Source, cancellationToken);
        }
        var createdFrom = VehicleCommandSupport.Source(request.CreatedFromOwnerType, request.CreatedFromOwnerId);
        await VehicleRules.EnsureSourceAsync(db, createdFrom, cancellationToken);

        var vehicle = new Vehicle(jurisdictionId, agencyId, details, clock.Calendar.Today, request.VinOverrideReason, createdFrom);
        if (plate is not null)
            vehicle.RecordPlate(plate, modificationContext, agencyId, await VehicleRules.AgencyTodayAsync(db, agencyId, cancellationToken));

        VehicleRequiredFields.EnsureDescribed(vehicle, hasPlate: plate is not null);
        var settings = await VehicleSettings.GetAsync(db, agencyId, cancellationToken);
        VehicleRules.EnsureRequiredFields(settings.RequiredFields, vehicle, presentBefore: null);

        var scored = await new VehicleMatchFinder(db)
            .FindAsync(jurisdictionId, VehicleMatchFinder.ProfileOf(vehicle), excludeVehicleId: null, cancellationToken);
        // Both reasons are kept in clear in jurisdiction-wide audit rows (D21).
        var numbers = VehicleReasonRules.NumbersOf(vehicle, agencyId).Concat(VehicleReasonRules.NumbersOf(scored)).ToList();
        VehicleReasonRules.EnsureNumbersLeftOut(request.VinOverrideReason, numbers);
        VehicleReasonRules.EnsureNumbersLeftOut(request.NotDuplicateReason, numbers);
        return new VehicleCreateProbe(vehicle, settings, scored);
    }
}

/// <summary>
/// Saves a vehicle's details: a correction. A save replaces every field, so a field left out is cleared. Needs
/// the lock while someone else may hold it, as names and locations do. A new VIN that raises warnings needs a
/// reason (D2); the agency's required fields apply only to what the save would clear (D9). A save that sets or
/// changes the VIN is matched as a create is (D10), with <see cref="ReviewedMatchVehicleIds"/> and
/// <see cref="NotDuplicateReason"/>; one that changes the make or model year of a vehicle whose VIN another vehicle
/// has meets the VIN rule again. No reason may repeat a VIN, plate or owner-applied number (D21).
/// </summary>
[RequiresPermission(Permissions.VehicleWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record UpdateVehicleDetailsCommand(
    Guid VehicleId,
    VehicleDetailsInput Details,
    string? VinOverrideReason = null,
    // 1.25 PR 5: the version of the vehicle the screen read; a save over a newer one is refused. Required by the validator
    // (RecordVersionRules, 1.25 cleanup B).
    Guid? ExpectedVersion = null,
    IReadOnlyList<Guid>? ReviewedMatchVehicleIds = null,
    string? NotDuplicateReason = null)
    : IRequest<UpdateVehicleDetailsResult>
{
    public override string ToString() =>
        $"{nameof(UpdateVehicleDetailsCommand)} {{ VehicleId = {VehicleId}, Reviewed = {ReviewedMatchVehicleIds?.Count ?? 0} }}";
}

/// <summary>What the save changed, and the vehicles this one may now be (worked out after any change).</summary>
public sealed record UpdateVehicleDetailsResult(
    IReadOnlyList<string> ChangedFields,
    IReadOnlyList<VehicleMatchCandidateDto> CrossReferences) : IAuditSubjects
{
    /// <summary>The other vehicles the save showed, for its audit row (roadmap 1.4).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => CrossReferences.Select(c => c.GetAuditSubject());
}

public sealed class UpdateVehicleDetailsCommandValidator : AbstractValidator<UpdateVehicleDetailsCommand>
{
    public UpdateVehicleDetailsCommandValidator(IAgencyWallClock agencyClock)
    {
        RuleFor(x => x.VehicleId).NotEmpty();
        RuleFor(x => x.ExpectedVersion).RequiredRecordVersion();
        RuleFor(x => x.Details).NotNull().SetValidator(new VehicleDetailsValidator(agencyClock, isNew: false));
        RuleFor(x => x.VinOverrideReason).MaximumLength(VehicleVinOverrideAudit.ReasonMaxLength);
        VehicleReasonRules.KeepVinOut(this, x => x.VinOverrideReason, x => x.Details);
        RuleFor(x => x.NotDuplicateReason).MaximumLength(VehicleDuplicateOverrideAudit.ReasonMaxLength);
        RuleFor(x => x.ReviewedMatchVehicleIds!.Count).LessThanOrEqualTo(VehicleCommandSupport.MaxReviewedMatches)
            .When(x => x.ReviewedMatchVehicleIds is not null);
        VehicleReasonRules.KeepVinOut(this, x => x.NotDuplicateReason, x => x.Details);
    }
}

public sealed class UpdateVehicleDetailsHandler : IRequestHandler<UpdateVehicleDetailsCommand, UpdateVehicleDetailsResult>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ICaseAssigneeDirectory _directory;
    private readonly IAgencyWallClock _clock;

    public UpdateVehicleDetailsHandler(
        IApplicationDbContext db, ITenantProvider tenantProvider, IModificationContext modificationContext, ICaseAssigneeDirectory directory,
        IAgencyWallClock clock)
    {
        _clock = clock;
        _db = db;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _directory = directory;
    }

    public async Task<UpdateVehicleDetailsResult> Handle(UpdateVehicleDetailsCommand request, CancellationToken cancellationToken)
    {
        var vehicle = await VehicleRules.FindAsync(_db, _tenantProvider, request.VehicleId, cancellationToken);
        // 1.25 PR 5: a save made against an older version is refused once the lock has been checked, before the VIN
        // warnings, so a stale save is not first asked for a reason it then cannot use.
        vehicle.EnsureCanEdit(_modificationContext);
        vehicle.EnsureVersion(request.ExpectedVersion, "vehicle");
        VehicleReasonRules.EnsureOldVinLeftOut(request.VinOverrideReason, vehicle);
        VehicleReasonRules.EnsureOldVinLeftOut(request.NotDuplicateReason, vehicle);
        var details = request.Details.ToDetails();
        await VehicleRules.EnsureCodesAsync(_db, _tenantProvider, details, vehicle, cancellationToken);

        var presentBefore = VehicleRequiredFields.Present(vehicle, hasPlate: vehicle.Plates.Any(p => p.IsCurrent));
        var wasIdentified = vehicle.IsIdentified;
        var vinBefore = vehicle.VinState == VehicleVinStates.Known ? vehicle.Vin : null;
        var agencyId = _tenantProvider.GetAgencyId();
        var numbersBefore = VehicleReasonRules.NumbersOf(vehicle, agencyId).ToList();
        var (makeBefore, yearBefore) = (vehicle.MakeCode, vehicle.ModelYear);
        var newWarnings = vehicle.NewVinWarnings(details, _clock.Calendar.Today);

        var changed = vehicle.UpdateDetails(details, _modificationContext, _clock.Calendar.Today, request.VinOverrideReason);
        if (changed.Count == 0)
        {
            // Nothing saved, but the result still lists what the vehicle matches, as every save's result does.
            var unchanged = await new VehicleMatchFinder(_db)
                .FindAsync(vehicle.JurisdictionId, VehicleMatchFinder.ProfileOf(vehicle), vehicle.Id, cancellationToken);
            return new UpdateVehicleDetailsResult(changed,
                await VehicleMatchFinder.ToDtosAsync(_db, _tenantProvider, _directory, unchanged, cancellationToken));
        }

        // Any plate not removed describes the vehicle (D9's floor), an ended one included, as on create.
        VehicleRequiredFields.EnsureDescribed(vehicle, hasPlate: vehicle.Plates.Any(p => !p.IsRemoved));
        var settings = await VehicleSettings.GetAsync(_db, _tenantProvider.GetAgencyId(), cancellationToken);
        VehicleRules.EnsureRequiredFields(settings.RequiredFields, vehicle, presentBefore);
        await VehicleRules.EnsureMayLoseIdentityAsync(_db, _tenantProvider, vehicle, wasIdentified, cancellationToken);

        var scored = await new VehicleMatchFinder(_db)
            .FindAsync(vehicle.JurisdictionId, VehicleMatchFinder.ProfileOf(vehicle), vehicle.Id, cancellationToken);
        var numbers = numbersBefore.Concat(VehicleReasonRules.NumbersOf(vehicle, agencyId)).Concat(VehicleReasonRules.NumbersOf(scored)).ToList();
        VehicleReasonRules.EnsureNumbersLeftOut(request.VinOverrideReason, numbers);
        VehicleReasonRules.EnsureNumbersLeftOut(request.NotDuplicateReason, numbers);

        // D10 applies when the save sets or changes the VIN, not to every correction of a vehicle already indexed. A
        // make or year change can lift the contradiction that let this vehicle keep another vehicle's VIN, so the VIN
        // rule (and only it) is applied again to each vehicle with this VIN that the save makes agree: otherwise a second
        // save would walk around Block. A correction that leaves the two told apart is not asked about again.
        var vinAfter = vehicle.VinState == VehicleVinStates.Known ? vehicle.Vin : null;
        var vinChanged = vinAfter is not null && !string.Equals(vinAfter, vinBefore, StringComparison.Ordinal);
        var nowAgreeing = vinAfter is not null && !vinChanged
                          && (changed.Contains(nameof(Vehicle.MakeCode)) || changed.Contains(nameof(Vehicle.ModelYear)))
            ? scored.Where(s => s.HasSameVin && !s.IsContradicted
                                && VehicleMatcher.Contradicts(makeBefore, yearBefore, s.Candidate.MakeCode, s.Candidate.ModelYear))
                .ToList()
            : [];
        var overridden = vinChanged
            ? await VehicleDuplicateCheck.CheckAsync(
                _db, _tenantProvider, _directory, settings, scored, request.ReviewedMatchVehicleIds, request.NotDuplicateReason, cancellationToken)
            : nowAgreeing.Count > 0
            ? await VehicleDuplicateCheck.CheckAsync(
                _db, _tenantProvider, _directory, settings, nowAgreeing, request.ReviewedMatchVehicleIds, request.NotDuplicateReason, cancellationToken)
            : VehicleDuplicateCheckResult.None;

        VehicleVinOverrideAudit.AddIfOverridden(_db, _tenantProvider, vehicle, newWarnings, request.VinOverrideReason);
        VehicleDuplicateOverrideAudit.Add(_db, _tenantProvider, vehicle,
            vinChanged ? VehicleDuplicateOverrideAudit.Actions.VinChanged : VehicleDuplicateOverrideAudit.Actions.MakeOrYearChanged,
            overridden, request.NotDuplicateReason);
        await _db.SaveChangesAsync(cancellationToken);
        return new UpdateVehicleDetailsResult(changed,
            await VehicleMatchFinder.ToDtosAsync(_db, _tenantProvider, _directory, scored, cancellationToken));
    }
}

/// <summary>
/// Records a plate seen on a vehicle (D4). A plate current on another vehicle is accepted, and the result lists the
/// other vehicles that plate matches (its cross-references), so the user sees at once where else it is.
/// </summary>
[RequiresPermission(Permissions.VehicleWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record RecordVehiclePlateCommand(
    Guid VehicleId,
    [property: AuditRedact(AuditMask.Omit)] VehiclePlateInput Plate) : IRequest<RecordVehiclePlateResult>, IRateLimitedCommand
{
    public override string ToString() => $"{nameof(RecordVehiclePlateCommand)} {{ VehicleId = {VehicleId} }}";
}

/// <summary>The plate recorded, and the other vehicles in the jurisdiction with that plate.</summary>
public sealed record RecordVehiclePlateResult(Guid PlateId, IReadOnlyList<VehicleMatchCandidateDto> CrossReferences) : IAuditSubjects
{
    /// <summary>The other vehicles the save showed, for its audit row (roadmap 1.4).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => CrossReferences.Select(c => c.GetAuditSubject());
}

public sealed class RecordVehiclePlateCommandValidator : AbstractValidator<RecordVehiclePlateCommand>
{
    public RecordVehiclePlateCommandValidator(IAgencyWallClock agencyClock)
    {
        RuleFor(x => x.VehicleId).NotEmpty();
        RuleFor(x => x.Plate).NotNull().SetValidator(new VehiclePlateInputValidator(agencyClock));
    }
}

/// <summary>Records the day a plate came off a vehicle.</summary>
[RequiresPermission(Permissions.VehicleWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record EndVehiclePlateCommand(Guid VehicleId, Guid PlateId, DateTime ToDate) : IRequest;

public sealed class EndVehiclePlateCommandValidator : AbstractValidator<EndVehiclePlateCommand>
{
    public EndVehiclePlateCommandValidator()
    {
        RuleFor(x => x.VehicleId).NotEmpty();
        RuleFor(x => x.PlateId).NotEmpty();
        RuleFor(x => x.ToDate).NotEmpty();
    }
}

/// <summary>Takes a plate entered in error off a vehicle. The row is kept and audited, never deleted (D4).</summary>
[RequiresPermission(Permissions.VehicleWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record RemoveVehiclePlateCommand(Guid VehicleId, Guid PlateId) : IRequest;

public sealed class RemoveVehiclePlateCommandValidator : AbstractValidator<RemoveVehiclePlateCommand>
{
    public RemoveVehiclePlateCommandValidator()
    {
        RuleFor(x => x.VehicleId).NotEmpty();
        RuleFor(x => x.PlateId).NotEmpty();
    }
}

public sealed class VehiclePlateHandlers :
    IRequestHandler<RecordVehiclePlateCommand, RecordVehiclePlateResult>,
    IRequestHandler<EndVehiclePlateCommand>,
    IRequestHandler<RemoveVehiclePlateCommand>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;
    private readonly ICaseAssigneeDirectory _directory;

    public VehiclePlateHandlers(
        IApplicationDbContext db, ITenantProvider tenantProvider, IModificationContext modificationContext, ICaseAssigneeDirectory directory)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
        _directory = directory;
    }

    public async Task<RecordVehiclePlateResult> Handle(RecordVehiclePlateCommand request, CancellationToken cancellationToken)
    {
        var vehicle = await VehicleRules.FindAsync(_db, _tenantProvider, request.VehicleId, cancellationToken);
        var plate = VehicleCommandSupport.ToDetails(request.Plate);
        await VehicleRules.EnsurePlateCodesAsync(_db, _tenantProvider, plate, cancellationToken);
        await VehicleRules.EnsureSourceAsync(_db, plate.Source, cancellationToken);

        var agencyId = _tenantProvider.GetAgencyId();
        var recorded = vehicle.RecordPlate(plate, _modificationContext, agencyId,
            await VehicleRules.AgencyTodayAsync(_db, agencyId, cancellationToken));
        await _db.SaveChangesAsync(cancellationToken);

        // The plate's cross-references: other vehicles with this plate, scored against the whole vehicle (its VIN, make and
        // year say whether they are the same one), as its cross-references are. Only vehicles the plate matched are listed.
        var probe = VehicleMatchFinder.ProfileOf(vehicle) with
        {
            OwnerAppliedNumber = null,
            Plates = [new(recorded.Number, recorded.StateCode, recorded.IsCurrent, recorded.PlateTypeCode)]
        };
        var scored = (await new VehicleMatchFinder(_db).FindAsync(vehicle.JurisdictionId, probe, vehicle.Id, cancellationToken))
            .Where(s => s.HasPlateEvidence)
            .ToList();
        return new RecordVehiclePlateResult(recorded.Id,
            await VehicleMatchFinder.ToDtosAsync(_db, _tenantProvider, _directory, scored, cancellationToken));
    }

    public async Task Handle(EndVehiclePlateCommand request, CancellationToken cancellationToken)
    {
        var vehicle = await VehicleRules.FindAsync(_db, _tenantProvider, request.VehicleId, cancellationToken);
        VehicleCommandSupport.EnsurePlateVisible(vehicle, request.PlateId, _tenantProvider.GetAgencyId());
        var presentBefore = VehicleRequiredFields.Present(vehicle, hasPlate: vehicle.Plates.Any(p => p.IsCurrent));
        var agencyId = _tenantProvider.GetAgencyId();
        vehicle.EndPlate(request.PlateId, request.ToDate, _modificationContext,
            await VehicleRules.AgencyTodayAsync(_db, agencyId, cancellationToken));

        // Ending the last current plate clears the plate, which an agency may require (D9).
        var settings = await VehicleSettings.GetAsync(_db, agencyId, cancellationToken);
        VehicleRules.EnsureRequiredFields(settings.RequiredFields, vehicle, presentBefore);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(RemoveVehiclePlateCommand request, CancellationToken cancellationToken)
    {
        var vehicle = await VehicleRules.FindAsync(_db, _tenantProvider, request.VehicleId, cancellationToken);
        VehicleCommandSupport.EnsurePlateVisible(vehicle, request.PlateId, _tenantProvider.GetAgencyId());
        var presentBefore = VehicleRequiredFields.Present(vehicle, hasPlate: vehicle.Plates.Any(p => p.IsCurrent));
        var wasIdentified = vehicle.IsIdentified;
        vehicle.RemovePlate(request.PlateId, _modificationContext);

        // D9: removing the only plate may leave nothing at all to describe the vehicle, or clear a required plate.
        VehicleRequiredFields.EnsureDescribed(vehicle, hasPlate: vehicle.Plates.Any(p => !p.IsRemoved));
        var settings = await VehicleSettings.GetAsync(_db, _tenantProvider.GetAgencyId(), cancellationToken);
        VehicleRules.EnsureRequiredFields(settings.RequiredFields, vehicle, presentBefore);
        await VehicleRules.EnsureMayLoseIdentityAsync(_db, _tenantProvider, vehicle, wasIdentified, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>
/// Deletes a vehicle (soft delete; it can be restored). Supervisory, because a vehicle is shared by the
/// jurisdiction's agencies (D19). Refused while any agency's status entry names the vehicle; later items add its
/// reports and citation links.
/// </summary>
[RequiresPermission(Permissions.VehicleDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record SoftDeleteVehicleCommand(Guid VehicleId) : IRequest;

/// <summary>
/// Restores a deleted vehicle. Another vehicle given its VIN while it was deleted meets the VIN rule (D10) as a create
/// would: under Block, with nothing to tell the two apart, the restore is refused and the other vehicle offered;
/// otherwise <see cref="ReviewedMatchVehicleIds"/> and <see cref="NotDuplicateReason"/> are needed, and restoring past
/// it is audited.
/// </summary>
[RequiresPermission(Permissions.VehicleDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record RestoreVehicleCommand(
    Guid VehicleId,
    IReadOnlyList<Guid>? ReviewedMatchVehicleIds = null,
    string? NotDuplicateReason = null) : IRequest
{
    public override string ToString() =>
        $"{nameof(RestoreVehicleCommand)} {{ VehicleId = {VehicleId}, Reviewed = {ReviewedMatchVehicleIds?.Count ?? 0} }}";
}

public sealed class SoftDeleteVehicleCommandValidator : AbstractValidator<SoftDeleteVehicleCommand>
{
    public SoftDeleteVehicleCommandValidator() => RuleFor(x => x.VehicleId).NotEmpty();
}

public sealed class RestoreVehicleCommandValidator : AbstractValidator<RestoreVehicleCommand>
{
    public RestoreVehicleCommandValidator()
    {
        RuleFor(x => x.VehicleId).NotEmpty();
        RuleFor(x => x.NotDuplicateReason).MaximumLength(VehicleDuplicateOverrideAudit.ReasonMaxLength);
        RuleFor(x => x.ReviewedMatchVehicleIds!.Count).LessThanOrEqualTo(VehicleCommandSupport.MaxReviewedMatches)
            .When(x => x.ReviewedMatchVehicleIds is not null);
    }
}

public sealed class VehicleDeleteHandlers : IRequestHandler<SoftDeleteVehicleCommand>, IRequestHandler<RestoreVehicleCommand>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICaseAssigneeDirectory _directory;

    public VehicleDeleteHandlers(IApplicationDbContext db, ITenantProvider tenantProvider, ICaseAssigneeDirectory directory)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _directory = directory;
    }

    public async Task Handle(SoftDeleteVehicleCommand request, CancellationToken cancellationToken)
    {
        var vehicle = await VehicleRules.FindAsync(_db, _tenantProvider, request.VehicleId, cancellationToken);

        // Someone is editing it, perhaps in another agency: their save would land on a deleted vehicle.
        var timeout = await LockTimeoutResolver.ResolveAsync(
            _db, vehicle.LockedByAgencyId ?? _tenantProvider.GetAgencyId(), cancellationToken);
        if (vehicle.IsLockedByAnother(_tenantProvider.GetUserId(), timeout))
            throw new DomainException("record.locked", "Someone is editing this vehicle. Try again when they have finished.");
        await VehicleRules.EnsureMayDeleteAsync(_db, vehicle, cancellationToken);

        vehicle.SoftDelete(_tenantProvider.GetUserId());
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(RestoreVehicleCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var vehicle = await _db.Vehicles
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Include(v => v.Plates)
            .Include(v => v.PersonLinks)
            .FirstOrDefaultAsync(v => v.Id == request.VehicleId && v.JurisdictionId == jurisdictionId, cancellationToken)
            ?? throw new InvalidOperationException("Vehicle not found.");

        // A vehicle given this VIN while this one was deleted meets the VIN rule (D10), and only it, as a create would:
        // under Block, with nothing to tell the two apart, the restore is refused and the other vehicle offered;
        // otherwise it needs the review and a reason, and is audited.
        var overridden = VehicleDuplicateCheckResult.None;
        if (vehicle.IsDeleted && vehicle.VinState == VehicleVinStates.Known)
        {
            var twins = (await new VehicleMatchFinder(_db)
                    .FindAsync(jurisdictionId, VehicleMatchFinder.ProfileOf(vehicle), vehicle.Id, cancellationToken))
                .Where(s => s.HasSameVin)
                .ToList();
            VehicleReasonRules.EnsureNumbersLeftOut(request.NotDuplicateReason,
                VehicleReasonRules.NumbersOf(vehicle, _tenantProvider.GetAgencyId()).Concat(VehicleReasonRules.NumbersOf(twins)));
            overridden = await VehicleDuplicateCheck.CheckAsync(_db, _tenantProvider, _directory,
                await VehicleSettings.GetAsync(_db, _tenantProvider.GetAgencyId(), cancellationToken), twins,
                request.ReviewedMatchVehicleIds, request.NotDuplicateReason, cancellationToken);
        }

        vehicle.Restore(_tenantProvider.GetUserId());
        VehicleDuplicateOverrideAudit.Add(_db, _tenantProvider, vehicle, VehicleDuplicateOverrideAudit.Actions.Restored,
            overridden, request.NotDuplicateReason);
        await _db.SaveChangesAsync(cancellationToken);
    }
}

internal static class VehicleCommandSupport
{
    /// <summary>The most candidate ids a save may name as reviewed; far more than a save ever shows.</summary>
    public const int MaxReviewedMatches = 50;

    public static SourceReport? Source(string? ownerType, Guid? ownerId) =>
        !string.IsNullOrWhiteSpace(ownerType) && ownerId is { } id && id != Guid.Empty
            ? new SourceReport(ownerType.Trim(), id)
            : null;

    public static VehiclePlateDetails ToDetails(VehiclePlateInput input) => new()
    {
        Number = input.Number,
        StateCode = input.StateCode,
        StateUnknown = input.StateUnknown,
        ExpiryYear = input.ExpiryYear,
        IsNonExpiring = input.IsNonExpiring,
        PlateTypeCode = input.PlateTypeCode,
        FromDate = input.FromDate,
        ToDate = input.ToDate,
        Source = Source(input.SourceOwnerType, input.SourceOwnerId)
    };

    /// <summary>A removed plate is only its recording agency's to see (D20), so only that agency may touch it.</summary>
    public static void EnsurePlateVisible(Vehicle vehicle, Guid plateId, Guid agencyId)
    {
        var plate = vehicle.Plates.FirstOrDefault(p => p.Id == plateId);
        if (plate is null || !plate.IsVisibleTo(agencyId))
            throw new InvalidOperationException("Plate not found.");
    }
}

/// <summary>
/// Records that a VIN was kept although it raised warnings: which warnings (codes, never the VIN) and the
/// reason given (D2). A shared record's history, so no agency on the row, as for names; an unidentified
/// vehicle has no VIN.
/// </summary>
public static class VehicleVinOverrideAudit
{
    public const int ReasonMaxLength = 500;
    public const string EventType = "VehicleVinWarningsOverridden";
    public const string ActionType = "VinWarningsOverridden";
    public const string Message = "A VIN was kept as entered although it does not pass the standard VIN checks.";

    internal static void AddIfOverridden(
        IApplicationDbContext db, ITenantProvider tenantProvider, Vehicle vehicle, IReadOnlyList<string> warnings, string? reason)
    {
        if (warnings.Count == 0)
            return;

        var userId = tenantProvider.GetUserId();
        db.AuditLogReadModels.Add(AuditLogReadModel.Create(
            id: Guid.NewGuid(),
            eventId: Guid.NewGuid(),
            eventType: EventType,
            severity: "Information",
            occurredOnUtc: DateTime.UtcNow,
            jurisdictionId: vehicle.JurisdictionId,
            aggregateId: vehicle.Id,
            aggregateVersion: vehicle.Version,
            recordType: "Vehicle",
            actionType: ActionType,
            userId: userId == Guid.Empty ? null : userId,
            message: Message,
            payload: JsonSerializer.Serialize(new
            {
                VehicleId = vehicle.Id,
                Warnings = warnings,
                Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim()
            }),
            agencyId: null));
    }
}
