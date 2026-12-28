using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Vehicles.Commands;

/// <summary>
/// Records a status on a vehicle's history for the caller's agency: stolen, recovered, towed, impounded, held as
/// evidence, released (roadmap 1.9, D6). Its own record, owned by the agency, so it needs no lock on the shared vehicle.
/// A status the agency lists in <see cref="ConfigurationKeys.VehicleStatusSupervised"/> (Released by default) also needs
/// <see cref="Permissions.VehicleSupervise"/> (D8). Nothing records a status by itself: the screen offers one when a theft
/// or tow is entered and sends it as this request. Returns the entry's id.
/// </summary>
[RequiresPermission(Permissions.VehicleWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record RecordVehicleStatusCommand(
    Guid VehicleId,
    Guid StatusId,
    DateTime EffectiveDate,
    string? SourceOwnerType = null,
    Guid? SourceOwnerId = null,
    // Free text: it can hold anything an officer typed, so only that it was given is recorded.
    [property: AuditRedact(AuditMask.Omit)] string? Remarks = null) : IRequest<Guid>, IRateLimitedCommand
{
    public override string ToString() => $"{nameof(RecordVehicleStatusCommand)} {{ VehicleId = {VehicleId}, StatusId = {StatusId} }}";
}

public sealed class RecordVehicleStatusCommandValidator : AbstractValidator<RecordVehicleStatusCommand>
{
    public RecordVehicleStatusCommandValidator()
    {
        RuleFor(x => x.VehicleId).NotEmpty();
        RuleFor(x => x.StatusId).NotEmpty();
        RuleFor(x => x.EffectiveDate).NotEmpty();
        RuleFor(x => x.Remarks).MaximumLength(VehicleStatusEntry.RemarksMaxLength);
        VehicleSourceRules.Apply(this, x => x.SourceOwnerType, x => x.SourceOwnerId);
    }
}

/// <summary>
/// Removes a status entry made in error, with a reason (D8). Supervisory whatever the agency's settings say: a removal
/// rewrites the vehicle's history and could end a hold, so it must not be a way round a supervised release. The entry
/// stays in the agency's history, shown as removed, and the reason is readable in the agency's audit trail.
/// </summary>
[RequiresPermission(Permissions.VehicleSupervise)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Vehicle, SubjectKey = nameof(VehicleId))]
public sealed record RemoveVehicleStatusCommand(
    Guid VehicleId,
    Guid EntryId,
    [property: AuditRedact(AuditMask.Omit)] string Reason) : IRequest
{
    public override string ToString() => $"{nameof(RemoveVehicleStatusCommand)} {{ VehicleId = {VehicleId}, EntryId = {EntryId} }}";
}

public sealed class RemoveVehicleStatusCommandValidator : AbstractValidator<RemoveVehicleStatusCommand>
{
    public RemoveVehicleStatusCommandValidator()
    {
        RuleFor(x => x.VehicleId).NotEmpty();
        RuleFor(x => x.EntryId).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(VehicleStatusEntry.RemovedReasonMaxLength);
    }
}

public sealed class VehicleStatusHandlers :
    IRequestHandler<RecordVehicleStatusCommand, Guid>,
    IRequestHandler<RemoveVehicleStatusCommand>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public VehicleStatusHandlers(IApplicationDbContext db, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<Guid> Handle(RecordVehicleStatusCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();

        // Through the vehicle's filters: another agency's unidentified vehicle, or a deleted one, is not found (D1).
        if (!await _db.Vehicles.AsNoTracking().AnyAsync(v => v.Id == request.VehicleId && v.JurisdictionId == jurisdictionId, cancellationToken))
            throw new InvalidOperationException("Vehicle not found.");

        // The status is an active item of the caller's agency's own list; another agency's item id is refused before
        // anything reads it.
        var status = await _db.PicklistItems.AsNoTracking()
            .Where(p => p.Id == request.StatusId && p.AgencyId == agencyId && p.PicklistType == PicklistTypes.VehicleStatus && p.IsActive)
            .Select(p => p.Value)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new DomainException("vehicle.status", "The status must be an active vehicle status in this agency's list.");

        var settings = await VehicleSettings.GetAsync(_db, agencyId, cancellationToken);
        if (settings.StatusSupervised.Contains(status) && !_currentUser.HasPermission(Permissions.VehicleSupervise))
            throw new UnauthorizedAccessException("This agency has a supervisor record that status.");

        var source = VehicleCommandSupport.Source(request.SourceOwnerType, request.SourceOwnerId);
        await VehicleRules.EnsureSourceAsync(_db, source, cancellationToken);

        var entry = new VehicleStatusEntry(
            jurisdictionId, agencyId, request.VehicleId, request.StatusId, request.EffectiveDate, source, request.Remarks,
            _tenantProvider.GetUserId(), await VehicleRules.AgencyTodayAsync(_db, agencyId, cancellationToken));
        _db.VehicleStatusEntries.Add(entry);
        await _db.SaveChangesAsync(cancellationToken);
        return entry.Id;
    }

    public async Task Handle(RemoveVehicleStatusCommand request, CancellationToken cancellationToken)
    {
        // The agency filter keeps another agency's entries out of reach. One learned from a report whose seal is closed to the caller
        // is not in the history they are shown, so it is not found either (3.3 D25).
        var entry = await _db.VehicleStatusEntries
            .WhereSourceNotSealedTo(_db)
            .FirstOrDefaultAsync(e => e.Id == request.EntryId && e.VehicleId == request.VehicleId, cancellationToken)
            ?? throw new InvalidOperationException("Status entry not found.");

        // The reason is kept readable in the audit trail, so it may not repeat the vehicle's numbers (D21). The vehicle
        // is read only for them, deleted or not; nothing of it is returned.
        var vehicle = await _db.Vehicles.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Include(v => v.Plates)
            .FirstOrDefaultAsync(v => v.Id == entry.VehicleId, cancellationToken);
        if (vehicle is not null)
            VehicleReasonRules.EnsureNumbersLeftOut(request.Reason, VehicleReasonRules.NumbersOf(vehicle, entry.AgencyId));

        entry.Remove(request.Reason, _tenantProvider.GetUserId());
        await _db.SaveChangesAsync(cancellationToken);
    }
}
