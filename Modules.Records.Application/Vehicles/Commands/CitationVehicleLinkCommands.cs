using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Involvements.ReportVehicles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Vehicles.Commands;

/// <summary>
/// Links or relinks an issued citation's vehicle to a vehicle record (roadmap 1.9, D16), the way a records clerk resolves a
/// citation the indexer left for a person. Needs <see cref="Permissions.VehicleRead"/> besides the citation write, and the
/// citation's lock must not be another user's. The citation itself, its vehicle row, its DTOs and its print do not change:
/// the link is a record of its own, which the indexer leaves alone from then on.
/// </summary>
[RequiresPermission(Permissions.CitationWrite)]
[Audited(AuditKind.Change)]
public sealed record LinkCitationVehicleCommand(Guid CitationId, Guid VehicleId) : IRequest, IAuditSubjectSource, ITargetsRecords
{
    /// <summary>The citation, for its permission's scope (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Citation(CitationId)];

    /// <summary>The citation and the vehicle, so a refused link names both (roadmap 1.4).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        [AuditSubject.ById(AuditSubjects.Citation, CitationId), AuditSubject.ById(AuditSubjects.Vehicle, VehicleId)];
}

public sealed class LinkCitationVehicleCommandValidator : AbstractValidator<LinkCitationVehicleCommand>
{
    public LinkCitationVehicleCommandValidator()
    {
        RuleFor(x => x.CitationId).NotEmpty();
        RuleFor(x => x.VehicleId).NotEmpty().WithMessage("Choose the vehicle.");
    }
}

/// <summary>
/// Hands a citation's vehicle back to the citation vehicle indexer (the owner's answer of 14 December 2026, Q2): the link
/// becomes <see cref="CitationVehicleLinkStates.Pending"/>, audited, and the indexer looks at the citation again on its next
/// pass. A vehicle the indexer made stays. A citation with no link is left as it is.
/// </summary>
[RequiresPermission(Permissions.CitationWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Citation, SubjectKey = nameof(CitationId))]
public sealed record UnlinkCitationVehicleCommand(Guid CitationId) : IRequest, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Citation(CitationId)];
}

public sealed class UnlinkCitationVehicleCommandValidator : AbstractValidator<UnlinkCitationVehicleCommand>
{
    public UnlinkCitationVehicleCommandValidator() => RuleFor(x => x.CitationId).NotEmpty();
}

public sealed class CitationVehicleLinkHandlers :
    IRequestHandler<LinkCitationVehicleCommand>,
    IRequestHandler<UnlinkCitationVehicleCommand>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public CitationVehicleLinkHandlers(IApplicationDbContext db, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task Handle(LinkCitationVehicleCommand request, CancellationToken cancellationToken)
    {
        VehicleReportRules.EnsureCanReadVehicles(_currentUser);
        var citation = await FindCitationAsync(request.CitationId, "linked", cancellationToken);
        if (!citation.IsIssued)
            throw new DomainException("citation.vehicle-link.not-issued",
                "Only an issued citation's vehicle is linked to a vehicle record. Issue the citation first.");
        var row = await _db.CitationVehicles.AsNoTracking().FirstOrDefaultAsync(v => v.CitationId == citation.Id, cancellationToken)
                  ?? throw new DomainException("citation.vehicle-link.no-vehicle", "This citation records no vehicle.");

        // Through the filters: another jurisdiction's, a deleted one or another agency's unidentified one (D1) is not found.
        // Tracked and touched, so a delete (D19) or the loss of its last identifier (D1) saved meanwhile makes this a conflict.
        var vehicle = await VehicleReportRules.FindVehicleAsync(_db, request.VehicleId, cancellationToken, tracked: true);
        var link = await _db.CitationVehicleLinks.FirstOrDefaultAsync(l => l.CitationId == citation.Id, cancellationToken);
        if (link is { State: CitationVehicleLinkStates.Linked, IsUsers: true } && link.VehicleId == vehicle.Id)
            return;

        // D1: a vehicle nothing identifies belongs to one report, a citation included.
        if (!vehicle.IsIdentified && await OnAnotherRecordAsync(vehicle.Id, citation.Id, cancellationToken))
            throw new InvalidOperationException(
                "Nothing identifies this vehicle (no VIN, plate or owner-applied number), so it belongs to one report. Enter it again for this citation.");

        var userId = _tenantProvider.GetUserId();
        var read = CitationVehicleValues.From(row);
        if (link is null)
            _db.CitationVehicleLinks.Add(CitationVehicleLink.ByUser(citation.JurisdictionId, citation.AgencyId, citation.Id, read, vehicle.Id, userId));
        else
            link.LinkByUser(read, vehicle.Id, userId);

        _db.TouchConcurrencyToken(vehicle);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(UnlinkCitationVehicleCommand request, CancellationToken cancellationToken)
    {
        VehicleReportRules.EnsureCanReadVehicles(_currentUser);
        var citation = await FindCitationAsync(request.CitationId, "handed back to the indexer", cancellationToken);
        var link = await _db.CitationVehicleLinks.FirstOrDefaultAsync(l => l.CitationId == citation.Id, cancellationToken);
        if (link is null || link.State == CitationVehicleLinkStates.Pending)
            return;

        link.HandBack(_tenantProvider.GetUserId());
        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The citation through its filters (the caller's agency, readable, not deleted), its lock not another user's.</summary>
    private async Task<Citation> FindCitationAsync(Guid citationId, string done, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var citation = await _db.Citations.AsNoTracking()
                           .FirstOrDefaultAsync(c => c.Id == citationId && c.JurisdictionId == jurisdictionId, cancellationToken)
                       ?? throw new InvalidOperationException("Citation not found.");
        var lockTimeout = await LockTimeoutResolver.ResolveAsync(_db, citation.AgencyId, cancellationToken);
        RecordLockRules.EnsureNotBeingEditedByAnother(citation, _tenantProvider.GetUserId(), lockTimeout, "citation", done);
        return citation;
    }

    private async Task<bool> OnAnotherRecordAsync(Guid vehicleId, Guid citationId, CancellationToken cancellationToken) =>
        await _db.VehicleInvolvements.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .AnyAsync(i => i.VehicleId == vehicleId, cancellationToken)
        || await _db.CitationVehicleLinks.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .AnyAsync(l => l.VehicleId == vehicleId && l.CitationId != citationId, cancellationToken)
        || await VehicleRules.ContactsWith(_db, vehicleId).AnyAsync(cancellationToken);
}
