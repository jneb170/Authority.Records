using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.ArchiveArrest;
using Modules.Records.Application.Arrests.Commands.CloseArrest;
using Modules.Records.Application.Arrests.Commands.FinalizeArrest;
using Modules.Records.Application.Arrests.Commands.OpenArrest;
using Modules.Records.Application.Arrests.Commands.RestoreArrest;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.Common.Actions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Arrests.Queries.GetArrestActions;

/// <summary>
/// The arrest's lifecycle actions the caller may take now, each with the refusal its command would give (1.25 PR 10),
/// asked of each command's own handler (<see cref="TransitionChecks"/>), as for incidents.
/// </summary>
/// <remarks>Audited as a view of the arrest, as for incidents (<c>GetIncidentActionsQuery</c>).</remarks>
[RequiresPermission(Permissions.ArrestRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record GetArrestActionsQuery(Guid ArrestId) : IRequest<ArrestActionsDto?>;

/// <summary>What the caller may do with the arrest now (1.25 PR 10). See <see cref="RecordActionDto"/>.</summary>
public sealed record ArrestActionsDto(
    Guid ArrestId,
    RecordActionDto Open,
    RecordActionDto Finalize,
    RecordActionDto Close,
    RecordActionDto Archive,
    RecordActionDto Delete,
    RecordActionDto Restore);

public sealed class GetArrestActionsQueryValidator : AbstractValidator<GetArrestActionsQuery>
{
    public GetArrestActionsQueryValidator() => RuleFor(x => x.ArrestId).NotEmpty();
}

public sealed class GetArrestActionsHandler(
    IApplicationDbContext db,
    ICurrentUserContext currentUser,
    IServiceProvider services)
    : IRequestHandler<GetArrestActionsQuery, ArrestActionsDto?>
{
    public async Task<ArrestActionsDto?> Handle(GetArrestActionsQuery request, CancellationToken cancellationToken)
    {
        // As the arrest's own read finds it: visible to the caller. A deleted arrest is there only for a caller who may
        // see deleted arrests (roadmap 1.3, D30: arrest.delete beside arrest.read), who alone may restore it; for anyone
        // else its actions are not found, as the arrest is on every other route. WhereVisibleTo holds that rule.
        var arrest = await db.Arrests.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .WhereVisibleTo(db.Access)
            .Where(a => a.Id == request.ArrestId)
            .Select(a => new { a.Status, a.IsDeleted, a.IsFinalized })
            .FirstOrDefaultAsync(cancellationToken);
        if (arrest is null)
            return null;

        var id = request.ArrestId;
        Task<RecordActionDto> Check<TRequest>(TRequest command) where TRequest : IRequest =>
            TransitionChecks.CheckAsync(services, currentUser, command, cancellationToken);

        // A deleted arrest's commands do not find it: only its restore is asked, of a caller who may see it.
        if (arrest.IsDeleted)
        {
            var deleted = RecordActionDto.No(RecordActionDto.DeletedCode, "This arrest is deleted. Restore it first.");
            return new ArrestActionsDto(id, deleted, deleted, deleted, deleted, deleted,
                Restore: await Check(new RestoreArrestCommand(id)));
        }

        // A command that would go through but leave the arrest where it is (finalizing a final arrest) is not one to
        // offer. Asked first, so a refusal is still the command's own.
        static RecordActionDto Unless(bool already, string state, RecordActionDto answer) =>
            answer.Allowed && already ? RecordActionDto.No(RecordActionDto.NoChangeCode, $"This arrest is {state}.") : answer;

        return new ArrestActionsDto(
            id,
            Open: Unless(arrest.Status == RecordStatus.Open, "already open", await Check(new OpenArrestCommand(id))),
            Finalize: Unless(arrest.IsFinalized, "already final", await Check(new FinalizeArrestCommand(id))),
            Close: Unless(arrest.Status == RecordStatus.Closed, "already closed", await Check(new CloseArrestCommand(id))),
            Archive: await Check(new ArchiveArrestCommand(id)),
            Delete: await Check(new SoftDeleteArrestCommand(id)),
            Restore: Unless(true, "not deleted", await Check(new RestoreArrestCommand(id))));
    }
}
