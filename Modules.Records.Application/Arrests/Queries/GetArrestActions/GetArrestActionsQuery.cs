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
/// <remarks>Audited as reference data, as the record's lock state is; the record's read is audited by its own query.</remarks>
[RequiresPermission(Permissions.ArrestRead)]
[Audited(AuditKind.Reference)]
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
        // As the arrest's own read finds it: visible to the caller, and still found once deleted.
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

        if (arrest.IsDeleted)
        {
            var deleted = RecordActionDto.No(RecordActionDto.DeletedCode, "This arrest is deleted. Restore it first.");
            return new ArrestActionsDto(id, deleted, deleted, deleted, deleted,
                Delete: RecordActionDto.No(RecordActionDto.NoChangeCode, "This arrest is already deleted."),
                Restore: await Check(new RestoreArrestCommand(id)));
        }

        // A transition to where the arrest already is goes through and changes nothing: not one to offer.
        RecordActionDto Already(string state) => RecordActionDto.No(RecordActionDto.NoChangeCode, $"This arrest is already {state}.");

        return new ArrestActionsDto(
            id,
            Open: arrest.Status == RecordStatus.Open ? Already("open") : await Check(new OpenArrestCommand(id)),
            Finalize: arrest.IsFinalized ? Already("final") : await Check(new FinalizeArrestCommand(id)),
            Close: arrest.Status == RecordStatus.Closed ? Already("closed") : await Check(new CloseArrestCommand(id)),
            Archive: await Check(new ArchiveArrestCommand(id)),
            Delete: await Check(new SoftDeleteArrestCommand(id)),
            Restore: RecordActionDto.No(RecordActionDto.NoChangeCode, "This arrest isn't deleted."));
    }
}
