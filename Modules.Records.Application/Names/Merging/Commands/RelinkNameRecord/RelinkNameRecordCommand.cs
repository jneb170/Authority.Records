using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;

/// <summary>
/// Moves one of the user's agency's records from one master name to another, when the wrong person
/// was chosen: an arrest's arrested person, a citation's or filing's defendant, a report
/// involvement, a NIBRS victim or offender on an incident, or whom a disposition request gives evidence back to. For an arrest, citation, filing or
/// involvement, the report's snapshot of the person as recorded at the time is not changed; only
/// the index link moves. A NIBRS victim's or offender's age, sex, race and ethnicity carried over
/// from the previous person are replaced by the new person's, which is an edit of the report (see
/// <see cref="Modules.Records.Domain.Entities.Incident.MoveVictimNameLink"/>).
/// <see cref="RecordType"/> is one of <see cref="NameLinkRecordTypes.Relinkable"/>.
/// </summary>
[RequiresPermission(Permissions.NameMerge)]
[Audited(AuditKind.Change)]
public sealed record RelinkNameRecordCommand(
    string RecordType,
    Guid RecordId,
    Guid FromNameId,
    Guid ToNameId,
    string Reason) : IRequest<RelinkNameRecordResult>, IAuditSubjectSource
{
    /// <summary>
    /// Both names and the record moved, so a row says what was moved from whom to whom, refused or not (1.25 PR 12c: the
    /// route lets a caller name any record). The names come first, so the row is filed under the name moved from. A NIBRS
    /// victim or offender, a property owner and a protection order party are recorded by their own row's id, with no
    /// record type of their own (<c>Unknown</c>); whom evidence goes back to, by the disposition request, which the row is found under too.
    /// </summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
    [
        AuditSubject.ById(AuditSubjects.Name, FromNameId),
        AuditSubject.ById(AuditSubjects.Name, ToNameId),
        AuditSubject.ById(RecordType == NameLinkRecordTypes.EvidenceRecipient ? AuditSubjects.EvidenceDisposition : AuditSubjects.FromOwnerType(RecordType), RecordId),
    ];
}

public sealed record RelinkNameRecordResult(long ToRecordNumber);

public sealed class RelinkNameRecordCommandValidator : AbstractValidator<RelinkNameRecordCommand>
{
    public RelinkNameRecordCommandValidator()
    {
        RuleFor(x => x.RecordType).Must(NameLinkRecordTypes.IsRelinkable)
            .WithMessage("Only an arrest, a citation, a filing, a report involvement or a NIBRS victim or offender can be moved to another name.");
        RuleFor(x => x.RecordId).NotEmpty();
        RuleFor(x => x.FromNameId).NotEmpty();
        RuleFor(x => x.ToNameId).NotEmpty().WithMessage("Choose the name to move the record to.")
            .NotEqual(x => x.FromNameId).WithMessage("Choose a different name to move the record to.");
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Give a reason for moving the record.")
            .MaximumLength(NameMerge.ReasonMaxLength);
    }
}
