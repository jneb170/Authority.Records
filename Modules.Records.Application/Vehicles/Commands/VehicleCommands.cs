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

namespace Modules.Records.Application.Vehicles.Commands;

/// <summary>
/// Creates a vehicle in the jurisdiction's vehicle index (roadmap 1.9), with its first plate when one is
/// given. A VIN that raises warnings needs <see cref="VinOverrideReason"/> (D2). <see cref="CreatedFromOwnerType"/>
/// names the report the user was working on, if any (D19).
/// </summary>
[RequiresPermission(Permissions.VehicleWrite)]
[Audited(AuditKind.Change)]
public sealed record CreateVehicleCommand(
    VehicleDetailsInput Details,
    // The plate is a whole object: its number is a token, and nothing else of it is worth an audit criterion.
    [property: AuditRedact(AuditMask.Omit)] VehiclePlateInput? Plate = null,
    string? VinOverrideReason = null,
    string? CreatedFromOwnerType = null,
    Guid? CreatedFromOwnerId = null) : IRequest<CreateVehicleResult>, IRateLimitedCommand
{
    // The VIN, plate and owner-applied number stay out of logs (D21).
    public override string ToString() => nameof(CreateVehicleCommand);
}

// The audit trail records a successful create through its change rows, so the result names no record of its own.
public sealed record CreateVehicleResult(Guid Id, long RecordNumber);

public sealed class CreateVehicleCommandValidator : AbstractValidator<CreateVehicleCommand>
{
    public CreateVehicleCommandValidator()
    {
        RuleFor(x => x.Details).NotNull().SetValidator(new VehicleDetailsValidator());
        RuleFor(x => x.Plate!).SetValidator(new VehiclePlateInputValidator()).When(x => x.Plate is not null);
        RuleFor(x => x.VinOverrideReason).MaximumLength(VehicleVinOverrideAudit.ReasonMaxLength);
        VehicleReasonRules.KeepVinOut(this, x => x.VinOverrideReason, x => x.Details);
        VehicleSourceRules.Apply(this, x => x.CreatedFromOwnerType, x => x.CreatedFromOwnerId);
    }
}

public sealed class CreateVehicleHandler : IRequestHandler<CreateVehicleCommand, CreateVehicleResult>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;

    public CreateVehicleHandler(IApplicationDbContext db, ITenantProvider tenantProvider, IModificationContext modificationContext)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
    }

    public async Task<CreateVehicleResult> Handle(CreateVehicleCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();

        var details = request.Details.ToDetails();
        await VehicleRules.EnsureCodesAsync(_db, _tenantProvider, details, existing: null, cancellationToken);
        var plate = request.Plate is null ? null : VehicleCommandSupport.ToDetails(request.Plate);
        if (plate is not null)
        {
            await VehicleRules.EnsurePlateCodesAsync(_db, _tenantProvider, plate, cancellationToken);
            await VehicleRules.EnsureSourceAsync(_db, plate.Source, cancellationToken);
        }
        var createdFrom = VehicleCommandSupport.Source(request.CreatedFromOwnerType, request.CreatedFromOwnerId);
        await VehicleRules.EnsureSourceAsync(_db, createdFrom, cancellationToken);

        var vehicle = new Vehicle(jurisdictionId, agencyId, details, request.VinOverrideReason, createdFrom);
        if (plate is not null)
            vehicle.RecordPlate(plate, _modificationContext, agencyId, await VehicleRules.AgencyTodayAsync(_db, agencyId, cancellationToken));

        VehicleRequiredFields.EnsureDescribed(vehicle, hasPlate: plate is not null);
        var settings = await VehicleSettings.GetAsync(_db, agencyId, cancellationToken);
        VehicleRules.EnsureRequiredFields(settings.RequiredFields, vehicle, presentBefore: null);

        _db.Vehicles.Add(vehicle);
        VehicleVinOverrideAudit.AddIfOverridden(_db, _tenantProvider, vehicle, vehicle.GetVinWarnings(), request.VinOverrideReason);
        await _db.SaveChangesAsync(cancellationToken);

        return new CreateVehicleResult(vehicle.Id, vehicle.RecordNumber);
    }
}

/// <summary>
/// Saves a vehicle's details: a correction. A save replaces every field, so a field left out is cleared. Needs
/// the lock while someone else may hold it, as names and locations do. A new VIN that raises warnings needs a
/// reason (D2); the agency's required fields apply only to what the save would clear (D9).
/// </summary>
[RequiresPermission(Permissions.VehicleWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record UpdateVehicleDetailsCommand(
    Guid VehicleId,
    VehicleDetailsInput Details,
    string? VinOverrideReason = null,
    // 1.25 PR 5: the version of the vehicle the screen read; a save over a newer one is refused. Null: not checked.
    Guid? ExpectedVersion = null)
    : IRequest<UpdateVehicleDetailsResult>
{
    public override string ToString() => $"{nameof(UpdateVehicleDetailsCommand)} {{ VehicleId = {VehicleId} }}";
}

public sealed record UpdateVehicleDetailsResult(IReadOnlyList<string> ChangedFields);

public sealed class UpdateVehicleDetailsCommandValidator : AbstractValidator<UpdateVehicleDetailsCommand>
{
    public UpdateVehicleDetailsCommandValidator()
    {
        RuleFor(x => x.VehicleId).NotEmpty();
        RuleFor(x => x.Details).NotNull().SetValidator(new VehicleDetailsValidator());
        RuleFor(x => x.VinOverrideReason).MaximumLength(VehicleVinOverrideAudit.ReasonMaxLength);
        VehicleReasonRules.KeepVinOut(this, x => x.VinOverrideReason, x => x.Details);
    }
}

public sealed class UpdateVehicleDetailsHandler : IRequestHandler<UpdateVehicleDetailsCommand, UpdateVehicleDetailsResult>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;

    public UpdateVehicleDetailsHandler(IApplicationDbContext db, ITenantProvider tenantProvider, IModificationContext modificationContext)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
    }

    public async Task<UpdateVehicleDetailsResult> Handle(UpdateVehicleDetailsCommand request, CancellationToken cancellationToken)
    {
        var vehicle = await VehicleRules.FindAsync(_db, _tenantProvider, request.VehicleId, cancellationToken);
        // 1.25 PR 5: a save made against an older version is refused once the lock has been checked, before the VIN
        // warnings, so a stale save is not first asked for a reason it then cannot use.
        vehicle.EnsureCanEdit(_modificationContext);
        vehicle.EnsureVersion(request.ExpectedVersion, "vehicle");
        VehicleReasonRules.EnsureOldVinLeftOut(request.VinOverrideReason, vehicle);
        var details = request.Details.ToDetails();
        await VehicleRules.EnsureCodesAsync(_db, _tenantProvider, details, vehicle, cancellationToken);

        var presentBefore = VehicleRequiredFields.Present(vehicle, hasPlate: vehicle.GetCurrentPlates().Count > 0);
        var wasIdentified = vehicle.IsIdentified;
        var newWarnings = vehicle.NewVinWarnings(details);

        var changed = vehicle.UpdateDetails(details, _modificationContext, request.VinOverrideReason);
        if (changed.Count == 0)
            return new UpdateVehicleDetailsResult(changed);

        // Any plate not removed describes the vehicle (D9's floor), an ended one included, as on create.
        VehicleRequiredFields.EnsureDescribed(vehicle, hasPlate: vehicle.Plates.Any(p => !p.IsRemoved));
        var settings = await VehicleSettings.GetAsync(_db, _tenantProvider.GetAgencyId(), cancellationToken);
        VehicleRules.EnsureRequiredFields(settings.RequiredFields, vehicle, presentBefore);
        await VehicleRules.EnsureMayLoseIdentityAsync(_db, _tenantProvider, vehicle, wasIdentified, cancellationToken);

        VehicleVinOverrideAudit.AddIfOverridden(_db, _tenantProvider, vehicle, newWarnings, request.VinOverrideReason);
        await _db.SaveChangesAsync(cancellationToken);
        return new UpdateVehicleDetailsResult(changed);
    }
}

/// <summary>Records a plate seen on a vehicle (D4). A plate current on another vehicle is accepted.</summary>
[RequiresPermission(Permissions.VehicleWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record RecordVehiclePlateCommand(
    Guid VehicleId,
    [property: AuditRedact(AuditMask.Omit)] VehiclePlateInput Plate) : IRequest<Guid>, IRateLimitedCommand
{
    public override string ToString() => $"{nameof(RecordVehiclePlateCommand)} {{ VehicleId = {VehicleId} }}";
}

public sealed class RecordVehiclePlateCommandValidator : AbstractValidator<RecordVehiclePlateCommand>
{
    public RecordVehiclePlateCommandValidator()
    {
        RuleFor(x => x.VehicleId).NotEmpty();
        RuleFor(x => x.Plate).NotNull().SetValidator(new VehiclePlateInputValidator());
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
    IRequestHandler<RecordVehiclePlateCommand, Guid>,
    IRequestHandler<EndVehiclePlateCommand>,
    IRequestHandler<RemoveVehiclePlateCommand>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly IModificationContext _modificationContext;

    public VehiclePlateHandlers(IApplicationDbContext db, ITenantProvider tenantProvider, IModificationContext modificationContext)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _modificationContext = modificationContext;
    }

    public async Task<Guid> Handle(RecordVehiclePlateCommand request, CancellationToken cancellationToken)
    {
        var vehicle = await VehicleRules.FindAsync(_db, _tenantProvider, request.VehicleId, cancellationToken);
        var plate = VehicleCommandSupport.ToDetails(request.Plate);
        await VehicleRules.EnsurePlateCodesAsync(_db, _tenantProvider, plate, cancellationToken);
        await VehicleRules.EnsureSourceAsync(_db, plate.Source, cancellationToken);

        var agencyId = _tenantProvider.GetAgencyId();
        var recorded = vehicle.RecordPlate(plate, _modificationContext, agencyId,
            await VehicleRules.AgencyTodayAsync(_db, agencyId, cancellationToken));
        await _db.SaveChangesAsync(cancellationToken);
        return recorded.Id;
    }

    public async Task Handle(EndVehiclePlateCommand request, CancellationToken cancellationToken)
    {
        var vehicle = await VehicleRules.FindAsync(_db, _tenantProvider, request.VehicleId, cancellationToken);
        VehicleCommandSupport.EnsurePlateVisible(vehicle, request.PlateId, _tenantProvider.GetAgencyId());
        var presentBefore = VehicleRequiredFields.Present(vehicle, hasPlate: vehicle.GetCurrentPlates().Count > 0);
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
        var presentBefore = VehicleRequiredFields.Present(vehicle, hasPlate: vehicle.GetCurrentPlates().Count > 0);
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
/// jurisdiction's agencies (D19). Later items refuse it while any agency's report, status entry or citation
/// link names the vehicle.
/// </summary>
[RequiresPermission(Permissions.VehicleDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record SoftDeleteVehicleCommand(Guid VehicleId) : IRequest;

/// <summary>Restores a deleted vehicle.</summary>
[RequiresPermission(Permissions.VehicleDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record RestoreVehicleCommand(Guid VehicleId) : IRequest;

public sealed class SoftDeleteVehicleCommandValidator : AbstractValidator<SoftDeleteVehicleCommand>
{
    public SoftDeleteVehicleCommandValidator() => RuleFor(x => x.VehicleId).NotEmpty();
}

public sealed class RestoreVehicleCommandValidator : AbstractValidator<RestoreVehicleCommand>
{
    public RestoreVehicleCommandValidator() => RuleFor(x => x.VehicleId).NotEmpty();
}

public sealed class VehicleDeleteHandlers : IRequestHandler<SoftDeleteVehicleCommand>, IRequestHandler<RestoreVehicleCommand>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;

    public VehicleDeleteHandlers(IApplicationDbContext db, ITenantProvider tenantProvider)
    {
        _db = db;
        _tenantProvider = tenantProvider;
    }

    public async Task Handle(SoftDeleteVehicleCommand request, CancellationToken cancellationToken)
    {
        var vehicle = await VehicleRules.FindAsync(_db, _tenantProvider, request.VehicleId, cancellationToken);

        // Someone is editing it, perhaps in another agency: their save would land on a deleted vehicle.
        var timeout = await LockTimeoutResolver.ResolveAsync(
            _db, vehicle.LockedByAgencyId ?? _tenantProvider.GetAgencyId(), cancellationToken);
        if (vehicle.IsLockedByAnother(_tenantProvider.GetUserId(), timeout))
            throw new DomainException("record.locked", "Someone is editing this vehicle. Try again when they have finished.");

        vehicle.SoftDelete(_tenantProvider.GetUserId());
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(RestoreVehicleCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var vehicle = await _db.Vehicles
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Include(v => v.Plates)
            .FirstOrDefaultAsync(v => v.Id == request.VehicleId && v.JurisdictionId == jurisdictionId, cancellationToken)
            ?? throw new InvalidOperationException("Vehicle not found.");

        vehicle.Restore(_tenantProvider.GetUserId());
        await _db.SaveChangesAsync(cancellationToken);
    }
}

internal static class VehicleCommandSupport
{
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
        if (plate is null || (plate.IsRemoved && plate.RecordedByAgencyId != agencyId))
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
