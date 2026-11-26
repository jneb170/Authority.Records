using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Merging.Commands.MergeNames;

/// <summary>
/// Merges <see cref="RetiredNameId"/> into <see cref="SurvivorNameId"/> (LEITSC section 2). Every
/// arrest, citation, filing, report involvement, NIBRS victim and offender, photo and employer row that points at the retired
/// name moves to the survivor, in every agency of the jurisdiction, because the index is shared;
/// the retired record is kept read only and its number resolves to the survivor. Reports keep their
/// snapshot of the person. <see cref="FieldsFromRetired"/> lists the fields (see
/// <see cref="NameMergeFields"/>) where the reviewer chose the retired record's value.
/// </summary>
[RequiresPermission(Permissions.NameMerge)]
[Audited(AuditKind.Change)]
public sealed record MergeNamesCommand(
    Guid SurvivorNameId,
    Guid RetiredNameId,
    IReadOnlyList<string> FieldsFromRetired,
    string Reason,
    Guid? DuplicateCandidateId = null) : IRequest<MergeNamesResult>, IAuditSubjectSource
{
    /// <summary>Both names, so a refused merge names them (roadmap 1.4).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        [AuditSubject.ById(AuditSubjects.Name, SurvivorNameId), AuditSubject.ById(AuditSubjects.Name, RetiredNameId)];
}

/// <summary>What a merge moved. Counts cover every agency, since the reviewer moved them all.</summary>
/// <param name="InvolvementsLeft">
/// Report involvements, and NIBRS victims and offenders, left on the retired name because the same
/// report already lists the survivor in that role; the retired record still opens and points at the
/// survivor.
/// </param>
public sealed record MergeNamesResult(
    Guid MergeId,
    long SurvivorRecordNumber,
    long RetiredRecordNumber,
    int FieldsTaken,
    int DetailRowsMoved,
    int ReportLinksMoved,
    int PhotosMoved,
    int InvolvementsLeft);

public sealed class MergeNamesCommandValidator : AbstractValidator<MergeNamesCommand>
{
    public MergeNamesCommandValidator()
    {
        RuleFor(x => x.SurvivorNameId).NotEmpty();
        RuleFor(x => x.RetiredNameId).NotEmpty()
            .NotEqual(x => x.SurvivorNameId).WithMessage("Choose two different names to merge.");
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Give a reason for merging the names.")
            .MaximumLength(NameMerge.ReasonMaxLength);
        RuleFor(x => x.FieldsFromRetired).NotNull();
        RuleForEach(x => x.FieldsFromRetired)
            .Must(key => NameMergeFields.Find(key) is not null).WithMessage("Unknown field '{PropertyValue}'.");
    }
}
