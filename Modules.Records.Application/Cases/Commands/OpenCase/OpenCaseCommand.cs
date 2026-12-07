using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Cases.Commands.OpenCase;

/// <summary>
/// Opens the case on an incident, for an incident opened before case management existed or in an
/// agency whose intake mode is "Manual". Idempotent: returns the existing case's id when there is one.
/// </summary>
[RequiresPermission(Permissions.CaseSupervise)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record OpenCaseCommand(Guid IncidentId) : IRequest<Guid>, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Incident(IncidentId)];
}

public sealed class OpenCaseValidator : AbstractValidator<OpenCaseCommand>
{
    public OpenCaseValidator() => RuleFor(x => x.IncidentId).NotEmpty();
}

public sealed class OpenCaseHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICaseAssigneeDirectory directory) : IRequestHandler<OpenCaseCommand, Guid>
{
    public async Task<Guid> Handle(OpenCaseCommand request, CancellationToken cancellationToken)
    {
        // The case follows its incident: one the caller cannot read is not found, case or no case (roadmap 1.3, 1.25
        // slice D: a client sends the incident's id, which the case page took from the incident it showed).
        var incident = await db.Incidents.AsNoTracking()
            .WhereVisibleTo(db.Access)
            .FirstOrDefaultAsync(i => i.Id == request.IncidentId, cancellationToken)
            ?? throw new InvalidOperationException("Incident not found.");

        var existing = await db.Cases.AsNoTracking()
            .Where(c => c.IncidentId == request.IncidentId)
            .Select(c => (Guid?)c.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (existing is { } id)
            return id;

        // A supervisor opening a case by hand is screening it; it waits in the queue for assignment.
        var opened = await CaseCommandSupport.OpenAsync(
            db, directory, incident, tenantProvider.GetUserId(), Domain.Common.CaseIntakeModes.Queue,
            DateTime.UtcNow, cancellationToken);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Another request opened the case first (unique index on IncidentId).
            db.Detach(opened);
            return await db.Cases.AsNoTracking()
                .Where(c => c.IncidentId == request.IncidentId)
                .Select(c => c.Id)
                .FirstAsync(cancellationToken);
        }

        return opened.Id;
    }
}
