using FluentValidation;
using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Scopes;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Organization.Commands;

/// <summary>
/// Moves an incident, arrest or citation of the active agency to another of its active units (roadmap 1.3).
/// <paramref name="RecordType"/> is an <see cref="InvolvementOwnerTypes"/> value. The request needs <c>records.route</c>
/// (D38: a move changes who sees and supervises the record under unit and division scope), held at a scope that covers both
/// the record and the new unit; the handler also needs the record type's own write permission (<c>incident.write</c>,
/// <c>arrest.write</c> or <c>citation.write</c>) at a scope that covers the record, as one attribute cannot name three.
/// Refused while another user has the record open. Audited.
/// </summary>
[RequiresPermission(Permissions.RecordsRoute)]
[Audited(AuditKind.Change)]
public sealed record SetRecordOwningUnitCommand(string RecordType, Guid RecordId, Guid UnitId) : IRequest, IAuditSubjectSource, ITargetsRecords
{
    /// <summary>The record and the unit it goes to: <c>records.route</c>'s scope must cover both (D38).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Owner(RecordType, RecordId), RecordTarget.Unit(UnitId)];

    /// <summary>The record being moved, so a refused move names it (roadmap 1.4).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(RecordType), RecordId)];
}

public sealed class SetRecordOwningUnitValidator : AbstractValidator<SetRecordOwningUnitCommand>
{
    public SetRecordOwningUnitValidator()
    {
        RuleFor(c => c.RecordType).Must(InvolvementOwnerTypes.IsSupported)
            .WithMessage("Choose an incident, an arrest or a citation.");
        RuleFor(c => c.RecordId).NotEmpty();
        RuleFor(c => c.UnitId).NotEmpty().WithMessage("Choose a unit.");
    }
}

public sealed class SetRecordOwningUnitHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ICurrentUserContext currentUser,
    IModificationContext modification,
    IAgencyModules modules) : IRequestHandler<SetRecordOwningUnitCommand>
{
    public async Task Handle(SetRecordOwningUnitCommand request, CancellationToken cancellationToken)
    {
        var agencyId = OrgUnitRules.RequireAgency(tenant);
        var write = request.RecordType switch
        {
            InvolvementOwnerTypes.Incident => Permissions.IncidentWrite,
            InvolvementOwnerTypes.Arrest => Permissions.ArrestWrite,
            _ => Permissions.CitationWrite,
        };
        if (!currentUser.HasPermission(write))
            throw PermissionRefusal.For(modules, agencyId, write, $"You need {write} to move this record to another unit.");
        // The type's write reaches the record at its own scope (1.3 PR 5); records.route's is the pipeline's.
        await RecordScopeCheck.EnsureCoversAsync(db, write, [RecordTarget.Owner(request.RecordType, request.RecordId)], cancellationToken);

        var unit = await OrgUnitRules.FindAsync(db, agencyId, request.UnitId, cancellationToken);
        if (!unit.IsActive)
            throw new InvalidOperationException("Choose an active unit.");

        // Only a record the user can see, of the active agency: units are the agency's own.
        var access = db.Access;
        IUnitOwned? record = request.RecordType switch
        {
            InvolvementOwnerTypes.Incident => await db.Incidents.WhereVisibleTo(access)
                .FirstOrDefaultAsync(r => r.Id == request.RecordId, cancellationToken),
            InvolvementOwnerTypes.Arrest => await db.Arrests.WhereVisibleTo(access)
                .FirstOrDefaultAsync(r => r.Id == request.RecordId, cancellationToken),
            _ => await db.Citations.WhereVisibleTo(access)
                .FirstOrDefaultAsync(r => r.Id == request.RecordId, cancellationToken),
        };
        if (record is null)
            throw new InvalidOperationException($"{request.RecordType} record not found.");

        var lockTimeout = await LockTimeoutResolver.ResolveAsync(db, agencyId, cancellationToken);
        var previousUnit = record.OwningUnitId is { } previousId && previousId != unit.Id
            ? await db.OrgUnits.AsNoTracking().Where(u => u.Id == previousId).Select(u => u.Name).FirstOrDefaultAsync(cancellationToken)
            : null;
        record.ChangeOwningUnit(unit.Id, unit.Name, modification, lockTimeout, previousUnit);
        await db.SaveChangesAsync(cancellationToken);
    }
}
