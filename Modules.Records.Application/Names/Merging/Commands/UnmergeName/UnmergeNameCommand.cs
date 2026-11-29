using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Merging.Commands.UnmergeName;

/// <summary>
/// Undoes a merge: the retired name returns to the index, with the detail rows, report links,
/// photos and employer rows the merge moved from it, and the survivor's fields go back to their
/// values from before the merge. Anything changed or added after the merge stays where it is now,
/// and the result says how much.
/// </summary>
[RequiresPermission(Permissions.NameMerge)]
[Audited(AuditKind.Change, Subject = AuditSubjects.NameMerge, SubjectKey = nameof(MergeId))]
public sealed record UnmergeNameCommand(Guid MergeId, string Reason) : IRequest<UnmergeNameResult>;

/// <param name="FieldsKept">Fields left as they are because they were changed after the merge.</param>
/// <param name="ItemsMovedBack">
/// Detail rows, photos, employer rows and report links moved back. Report links on agency records are counted only when
/// the user can see them (their agency's records of a type they can read; roadmap 1.3, D35), though every agency's move back.
/// </param>
/// <param name="ItemsKept">Detail rows, report links or photos no longer on the survivor, so not moved back; report links counted as above.</param>
public sealed record UnmergeNameResult(
    long SurvivorRecordNumber,
    long RestoredRecordNumber,
    int FieldsRestored,
    int FieldsKept,
    int ItemsMovedBack,
    int ItemsKept);

public sealed class UnmergeNameCommandValidator : AbstractValidator<UnmergeNameCommand>
{
    public UnmergeNameCommandValidator()
    {
        RuleFor(x => x.MergeId).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Give a reason for undoing the merge.")
            .MaximumLength(NameMerge.ReasonMaxLength);
    }
}
