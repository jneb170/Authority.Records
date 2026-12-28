using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Custody;
using Modules.Records.Application.Common;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Arrests.Affidavits;

/// <summary>
/// An arrest's probable cause affidavits (post-MVP item 12, PR 2), read as its narratives are: each with its statement as the caller
/// may see it, its choices, its prints, what is missing before printing and, once sworn, how and before whom. Null when the arrest is
/// not found. One whose statement was deleted is left out.
/// </summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record GetArrestAffidavitsQuery(Guid ArrestId) : IRequest<ArrestAffidavitsDto?>;

/// <param name="Title">What the state's law calls the document ("Probable cause affidavit").</param>
/// <param name="CanWrite">The caller may start, change, print and mark one on this arrest.</param>
/// <param name="NotOffered">Why none is written on this arrest (a juvenile's, or one a court sealed, said to its custodian of records alone); null where one can be.</param>
/// <param name="WriterChoosesForm">The agency prints the declaration, so the writer may choose the oath for one document.</param>
/// <param name="AgencyForm">One of <see cref="AffidavitForms"/>: what a document prints with when it does not choose.</param>
/// <param name="OathGiverTitles">The titles offered for who gave the oath; a title can also be typed.</param>
/// <param name="OathNote">What whoever records an oath is told about who may give it; null where nothing is on file.</param>
/// <param name="ChargeLines">The arrest's charges to tick; empty for a reader who may not read charges.</param>
/// <param name="ArrestingOfficer">The affiant unless the writer is: the arresting officer the arrest names, or null.</param>
/// <param name="TimeZoneId">The zone the times are shown in, the arrest's own: a time sworn is typed in it.</param>
public sealed record ArrestAffidavitsDto(
    string Title,
    bool CanWrite,
    string? NotOffered,
    bool WriterChoosesForm,
    string AgencyForm,
    IReadOnlyList<string> OathGiverTitles,
    string? OathNote,
    IReadOnlyList<AffidavitChargeLineDto> ChargeLines,
    string? ArrestingOfficer,
    string TimeZoneId,
    IReadOnlyList<ArrestAffidavitDto> Affidavits);

public sealed record AffidavitChargeLineDto(Guid LineId, string Offense, string? Statute, string? Level);

/// <param name="State"><c>Draft</c>, <c>Sworn</c> or <c>Replaced</c> (a sworn one whose replacement is sworn too).</param>
/// <param name="ReplacesNumber">The sworn affidavit this one corrects.</param>
/// <param name="ReplacedByNumber">The affidavit written to correct this one, sworn or not yet (<paramref name="State"/> says which).</param>
/// <param name="Statement">The narrative that holds the text: it is edited, locked and saved as any narrative, until sworn.</param>
/// <param name="AffiantIsWriter">The affiant is the user who made themselves one, not the arresting officer.</param>
/// <param name="Affiant">Who a print names as affiant now, with badge; once sworn, who the signed print names. Null when nobody.</param>
/// <param name="Form">One of <see cref="AffidavitForms"/>: what it prints with now; once sworn, what was signed.</param>
/// <param name="OwnForm">The writer's choice for this document, or null to follow the agency.</param>
/// <param name="Missing">What is missing before printing; null for a reader who may not print, and once sworn.</param>
/// <param name="CannotPrint">Why it can't be printed or marked at all (the arrested person is a protected victim, the arrest is a juvenile's now, or a court sealed it or its
/// primary incident, said to the custodian of records alone); else null.</param>
/// <param name="PrintsAsDraft">It would print "DRAFT" on every page and keep no file.</param>
/// <param name="Prints">The kept prints, newest first; once sworn, the signed one alone.</param>
public sealed record ArrestAffidavitDto(
    Guid Id,
    int Number,
    string State,
    int? ReplacesNumber,
    int? ReplacedByNumber,
    NarrativeDto Statement,
    IReadOnlyList<Guid> ChargeLineIds,
    bool AffiantIsWriter,
    Guid? AffiantUserId,
    string? Affiant,
    string Form,
    string? OwnForm,
    IReadOnlyList<string>? Missing,
    string? CannotPrint,
    bool PrintsAsDraft,
    IReadOnlyList<AffidavitPrintDto> Prints,
    AffidavitSwornDto? Sworn);

/// <param name="IsCurrent">The affidavit still says what this print says, so it can be marked as the one signed; null when not known to this reader.</param>
/// <param name="CanOpen">The reader holds what opening it needs. It is refused all the same where it can hold a name that is hidden from them.</param>
public sealed record AffidavitPrintDto(
    Guid FileId, string OutputNumber, CustodyTimeDto PrintedAt, string PrintedBy, string Form, bool? IsCurrent, bool CanOpen);

/// <param name="SignedHow">One of <see cref="AffidavitSignings"/>.</param>
/// <param name="OathGiverName">Who gave the oath; null for a declaration.</param>
/// <param name="DeclarationCounty">Where a declaration was signed; null for an oath.</param>
/// <param name="SignedFileId">The signed print; null once its file is no longer kept (a court order took it).</param>
/// <param name="CorrectionReason">Why the marking was last corrected; null when it never was.</param>
/// <param name="First">What the marking said before it was ever corrected; null when it never was.</param>
public sealed record AffidavitSwornDto(
    string SignedHow, CustodyTimeDto SwornAt, string? OathGiverName, string? OathGiverTitle, string? DeclarationCounty, Guid? SignedFileId,
    string MarkedBy, CustodyTimeDto MarkedAt, string? CorrectionReason, string? CorrectedBy, CustodyTimeDto? CorrectedAt,
    AffidavitFirstMarkingDto? First);

public sealed record AffidavitFirstMarkingDto(CustodyTimeDto SwornAt, string? OathGiverName, string? OathGiverTitle, string? DeclarationCounty);

/// <summary>
/// Starts an affidavit on an arrest: the narrative that holds its statement, its link and the row that makes it an affidavit, in one
/// save, with every charge of the arrest ticked. It never waits for the arrest's review. Refused on a juvenile's arrest, and on one
/// that is closed, archived, void or deleted. <paramref name="ReplacesAffidavitId"/> names the sworn affidavit of this arrest that it
/// corrects, whose statement and choices it starts from.
/// </summary>
/// <returns>The new affidavit's id.</returns>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record StartArrestAffidavitCommand(Guid ArrestId, Guid? ReplacesAffidavitId = null) : IRequest<Guid>, IRateLimitedCommand, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Arrest(ArrestId)];
}

/// <summary>
/// Saves the writer's choices on an affidavit that is not sworn: which of the arrest's charges it alleges, whether the writer is the
/// affiant in place of the arresting officer, and, where the agency prints the declaration, the closing words of this one.
/// </summary>
/// <param name="AffiantIsWriter">True makes the caller the affiant (or keeps whoever made themselves one); false, the arresting officer.</param>
/// <param name="Form">One of <see cref="AffidavitForms"/>, or null to follow the agency.</param>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record SaveArrestAffidavitChoicesCommand(
    Guid ArrestId, Guid AffidavitId, IReadOnlyList<Guid> ChargeLineIds, bool AffiantIsWriter, [property: AuditKeep] string? Form = null)
    : IRequest, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Arrest(ArrestId)];
}

/// <summary>
/// Prints an affidavit that is not sworn, to be signed on paper. The filled parts are read again, the PDF is drawn before the save,
/// and unless it is a draft (no statement or no affiant) the file is kept as that print's, with the output. Also needs permission to
/// print records and to read names and charges (and the incident and the places it names): it is printed whole or not at all.
/// A sworn affidavit is not printed again: its signed print is opened (<see cref="GetArrestAffidavitFileQuery"/>).
/// </summary>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Print, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record PrintArrestAffidavitCommand(Guid ArrestId, Guid AffidavitId, string? Recipient = null)
    : IRequest<AffidavitFileDto>, IRateLimitedCommand, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Arrest(ArrestId)];
}

/// <param name="FileId">The kept file; null for a draft, which keeps none.</param>
public sealed record AffidavitFileDto(
    Guid ArrestId, Guid AffidavitId, Guid? FileId, string FileName, [property: AuditRedact(AuditMask.Omit)] byte[] Content,
    string OutputNumber, string? Sha256, bool IsDraft) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.Arrest, ArrestId)];
}

/// <summary>
/// Records that a print came back signed: when, and for an oath before whom, for a declaration in which county. Refused when the
/// statement or a filled part no longer reads as that print does, and for a draft. From then on the text is locked, that print's
/// file is the affidavit, and the files of the other prints are deleted (their output rows stay).
/// </summary>
/// <param name="FileId">The print that was signed.</param>
/// <param name="SwornAt">As the paper says, in the arrest's zone.</param>
/// <param name="OathGiverUserId">Who gave the oath, where it was somebody of the agency; their name is then read, not typed.</param>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record MarkArrestAffidavitSwornCommand(
    Guid ArrestId,
    Guid AffidavitId,
    Guid FileId,
    CustodyTime SwornAt,
    Guid? OathGiverUserId = null,
    [property: AuditRedact(AuditMask.Omit)] string? OathGiverName = null,
    [property: AuditRedact(AuditMask.FreeText)] string? OathGiverTitle = null,
    [property: AuditRedact(AuditMask.FreeText)] string? DeclarationCounty = null,
    string? EntryTimeZoneId = null) : IRequest, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Arrest(ArrestId)];
}

/// <summary>
/// Corrects a mistake in the marking of a sworn affidavit (a wrong date typed, a misspelled name), with the reason. The signed
/// paper, its file and the statement stay as they are, and "sworn" is never taken back.
/// </summary>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record CorrectArrestAffidavitMarkingCommand(
    Guid ArrestId,
    Guid AffidavitId,
    CustodyTime SwornAt,
    [property: AuditRedact(AuditMask.FreeText)] string Reason,
    Guid? OathGiverUserId = null,
    [property: AuditRedact(AuditMask.Omit)] string? OathGiverName = null,
    [property: AuditRedact(AuditMask.FreeText)] string? OathGiverTitle = null,
    [property: AuditRedact(AuditMask.FreeText)] string? DeclarationCounty = null,
    string? EntryTimeZoneId = null) : IRequest, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Arrest(ArrestId)];
}

/// <summary>
/// The kept PDF of one print, exactly as it was printed: of a sworn affidavit, the paper that was signed. Audited as an export of
/// the arrest. The reader needs what printing it needs, since it holds the same parts. Not found for a file the caller cannot see.
/// </summary>
[RequiresPermission(Permissions.RecordsPrint)]
[Audited(AuditKind.Export, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record GetArrestAffidavitFileQuery(Guid ArrestId, Guid FileId) : IRequest<AffidavitFileDto>, ITargetsRecords
{
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Arrest(ArrestId)];
}

public sealed class StartArrestAffidavitValidator : AbstractValidator<StartArrestAffidavitCommand>
{
    public StartArrestAffidavitValidator() => RuleFor(x => x.ArrestId).NotEmpty();
}

public sealed class SaveArrestAffidavitChoicesValidator : AbstractValidator<SaveArrestAffidavitChoicesCommand>
{
    /// <summary>More than any arrest has: a bound on what is stored, not a rule about charges.</summary>
    public const int MaxChargeLines = 200;

    public SaveArrestAffidavitChoicesValidator()
    {
        RuleFor(x => x.ArrestId).NotEmpty();
        RuleFor(x => x.AffidavitId).NotEmpty();
        RuleFor(x => x.ChargeLineIds).NotNull().Must(lines => lines is null || lines.Count <= MaxChargeLines)
            .WithMessage($"An affidavit alleges at most {MaxChargeLines} charges.");
        RuleFor(x => x.Form).Must(form => form is null || AffidavitForms.IsKnown(form)).WithMessage("Choose the oath or the declaration.");
    }
}

public sealed class PrintArrestAffidavitValidator : AbstractValidator<PrintArrestAffidavitCommand>
{
    public PrintArrestAffidavitValidator()
    {
        RuleFor(x => x.ArrestId).NotEmpty();
        RuleFor(x => x.AffidavitId).NotEmpty();
        RuleFor(x => x.Recipient).MaximumLength(RecordOutputs.RecipientMaxLength);
    }
}

public sealed class MarkArrestAffidavitSwornValidator : AbstractValidator<MarkArrestAffidavitSwornCommand>
{
    public MarkArrestAffidavitSwornValidator()
    {
        RuleFor(x => x.ArrestId).NotEmpty();
        RuleFor(x => x.AffidavitId).NotEmpty();
        RuleFor(x => x.FileId).NotEmpty().WithMessage("Choose the print that was signed.");
        RuleFor(x => x.SwornAt).NotNull().WithMessage("Enter the date and time it was sworn.");
        RuleFor(x => x.OathGiverName).MaximumLength(ArrestAffidavit.MaxNameLength);
        RuleFor(x => x.OathGiverTitle).MaximumLength(ArrestAffidavit.MaxTitleLength);
        RuleFor(x => x.DeclarationCounty).MaximumLength(ArrestAffidavit.MaxCountyLength);
    }
}

public sealed class CorrectArrestAffidavitMarkingValidator : AbstractValidator<CorrectArrestAffidavitMarkingCommand>
{
    public CorrectArrestAffidavitMarkingValidator()
    {
        RuleFor(x => x.ArrestId).NotEmpty();
        RuleFor(x => x.AffidavitId).NotEmpty();
        RuleFor(x => x.SwornAt).NotNull().WithMessage("Enter the date and time it was sworn.");
        RuleFor(x => x.Reason).NotEmpty().WithMessage("Say why the marking is corrected.").MaximumLength(ArrestAffidavit.MaxReasonLength);
        RuleFor(x => x.OathGiverName).MaximumLength(ArrestAffidavit.MaxNameLength);
        RuleFor(x => x.OathGiverTitle).MaximumLength(ArrestAffidavit.MaxTitleLength);
        RuleFor(x => x.DeclarationCounty).MaximumLength(ArrestAffidavit.MaxCountyLength);
    }
}

public sealed class GetArrestAffidavitFileValidator : AbstractValidator<GetArrestAffidavitFileQuery>
{
    public GetArrestAffidavitFileValidator()
    {
        RuleFor(x => x.ArrestId).NotEmpty();
        RuleFor(x => x.FileId).NotEmpty();
    }
}
