using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Warrants;

namespace Modules.Records.Application.Warrants.Commands;

/// <summary>
/// Enters a warrant (roadmap 1.16): its facts, subject, charges, bond, cautions and extradition. Returns the advisories
/// (a deceased subject, a possible duplicate: D25, D34). Needs <see cref="Permissions.NameRead"/>, checked in the handler.
/// </summary>
/// <remarks>The details name a person and carry court numbers, so the audit trail records only that they were provided.</remarks>
[RequiresPermission(Permissions.WarrantWrite)]
[Audited(AuditKind.Change)]
public sealed record CreateWarrantCommand(
    [property: AuditRedact(AuditMask.Omit)] WarrantDetails Details) : IRequest<CreateWarrantResult>, IRateLimitedCommand
{
    public override string ToString() => $"{nameof(CreateWarrantCommand)} {{ Type = {Details?.TypeId} }}";
}

public sealed record CreateWarrantResult(Guid Id, long RecordNumber, IReadOnlyList<WarrantAdvisoryDto> Advisories);

/// <summary>Corrects a warrant's facts under the lock (D26). Once closed only its notes and the paper's location change.</summary>
[RequiresPermission(Permissions.WarrantWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Warrant, SubjectKey = nameof(WarrantId))]
public sealed record UpdateWarrantCommand(
    Guid WarrantId,
    [property: AuditRedact(AuditMask.Omit)] WarrantDetails Details,
    // The version the screen read when its edit began (#278); a save over a newer one is refused. Null: not checked.
    Guid? ExpectedVersion = null) : IRequest<IReadOnlyList<WarrantAdvisoryDto>>
{
    public override string ToString() => $"{nameof(UpdateWarrantCommand)} {{ WarrantId = {WarrantId} }}";
}

/// <summary>
/// Records the incident, citation and case the warrant came from (D14), under the lock. Each named record must be one the
/// caller may read; a link the caller cannot see (a type they may not read, or a record restricted from them or deleted)
/// is kept as it is (send null, or its id, to keep it).
/// </summary>
[RequiresPermission(Permissions.WarrantWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Warrant, SubjectKey = nameof(WarrantId))]
public sealed record LinkWarrantRecordsCommand(Guid WarrantId, Guid? IncidentId, Guid? CitationId, Guid? CaseId) : IRequest;

/// <summary>Seals a warrant (D21), under the lock, with a reason. Needs <see cref="Permissions.WarrantWrite"/> as well.</summary>
[RequiresPermission(Permissions.WarrantConfidential)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Warrant, SubjectKey = nameof(WarrantId))]
public sealed record SealWarrantCommand(
    Guid WarrantId,
    [property: AuditRedact(AuditMask.Omit)] string Reason) : IRequest
{
    public override string ToString() => $"{nameof(SealWarrantCommand)} {{ WarrantId = {WarrantId} }}";
}

/// <summary>Unseals a warrant (D21), under the lock. Needs <see cref="Permissions.WarrantWrite"/> as well.</summary>
[RequiresPermission(Permissions.WarrantConfidential)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Warrant, SubjectKey = nameof(WarrantId))]
public sealed record UnsealWarrantCommand(Guid WarrantId) : IRequest;

/// <summary>Deletes a warrant entered in error, before anything was recorded on it (D25), with a reason.</summary>
[RequiresPermission(Permissions.WarrantDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Warrant, SubjectKey = nameof(WarrantId))]
public sealed record SoftDeleteWarrantCommand(
    Guid WarrantId,
    [property: AuditRedact(AuditMask.Omit)] string Reason) : IRequest
{
    public override string ToString() => $"{nameof(SoftDeleteWarrantCommand)} {{ WarrantId = {WarrantId} }}";
}

[RequiresPermission(Permissions.WarrantDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Warrant, SubjectKey = nameof(WarrantId))]
public sealed record RestoreWarrantCommand(Guid WarrantId) : IRequest;

/// <summary>Acquires the edit lock on a warrant's facts. Needs <see cref="Permissions.WarrantWrite"/>, checked in the handler (D26).</summary>
[RequiresPermission(Permissions.WarrantRead)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Warrant, SubjectKey = nameof(WarrantId))]
public sealed record AcquireWarrantLockCommand(Guid WarrantId) : IRequest;

/// <summary>Renews the edit lock the user holds.</summary>
[RequiresPermission(Permissions.WarrantRead)]
[Audited(AuditKind.Reference)]
public sealed record RenewWarrantLockCommand(Guid WarrantId) : IRequest;

/// <summary>Releases the edit lock the user holds.</summary>
[RequiresPermission(Permissions.WarrantRead)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Warrant, SubjectKey = nameof(WarrantId))]
public sealed record ReleaseWarrantLockCommand(Guid WarrantId) : IRequest;

/// <summary>
/// Takes over the live lock another user holds, with a reason (#127), as the agency's take-over setting allows.
/// <paramref name="ExpectedHolderUserId"/>: the holder the caller was shown, if any (1.25 PR 7); the takeover is refused as
/// a conflict when someone else holds the lock by now.
/// </summary>
[RequiresPermission(Permissions.WarrantWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Warrant, SubjectKey = nameof(WarrantId))]
public sealed record TakeOverWarrantLockCommand(
    Guid WarrantId,
    [property: AuditRedact(AuditMask.Omit)] string Reason,
    Guid? ExpectedHolderUserId = null) : IRequest
{
    public override string ToString() => $"{nameof(TakeOverWarrantLockCommand)} {{ WarrantId = {WarrantId} }}";
}

/// <summary>The field rules a request can check before the handler; the aggregate checks them again with the agency's date.</summary>
public sealed class WarrantDetailsValidator : AbstractValidator<WarrantDetails>
{
    public WarrantDetailsValidator()
    {
        RuleFor(x => x.TypeId).NotEmpty().WithMessage("The warrant's type is required.");
        RuleFor(x => x.WarrantNumber).NotEmpty().MaximumLength(Warrant.WarrantNumberMaxLength);
        RuleFor(x => x.CourtCaseNumber).MaximumLength(Warrant.CourtCaseNumberMaxLength);
        RuleFor(x => x.IssuingCourtName).NotEmpty().MaximumLength(Warrant.CourtNameMaxLength);
        RuleFor(x => x.IssuingCourtOri).Must(BeAnOri).When(x => !string.IsNullOrWhiteSpace(x.IssuingCourtOri))
            .WithMessage("The court's ORI is nine letters and digits.");
        RuleFor(x => x.IssuingState).Must(s => UsStates.Normalize(s!.Trim().ToUpperInvariant()) is not null)
            .When(x => !string.IsNullOrWhiteSpace(x.IssuingState))
            .WithMessage("The issuing state must be a two-letter state or territory code.");
        RuleFor(x => x.JudgeName).MaximumLength(Warrant.JudgeNameMaxLength);
        RuleFor(x => x.IssuedOn).NotEmpty().WithMessage("The issue date is required.");
        RuleFor(x => x.ReceivedOn).Cascade(CascadeMode.Stop).NotEmpty().WithMessage("The date received is required.")
            .GreaterThanOrEqualTo(x => x.IssuedOn.AddDays(-1)).When(x => x.IssuedOn != default)
            .WithMessage("The date received cannot be before the issue date.");
        RuleFor(x => x.ExpiresOn).GreaterThan(x => x.IssuedOn).When(x => x.ExpiresOn is not null)
            .WithMessage("A stated expiry date must be after the issue date.");
        RuleFor(x => x.SubjectNameId).NotEmpty().WithMessage("The wanted person is required.");
        RuleFor(x => x.SubjectNameAsOnWarrant).NotEmpty().MaximumLength(Warrant.SubjectNameMaxLength);
        RuleFor(x => x.Level).IsInEnum();
        RuleFor(x => x.Charges).Cascade(CascadeMode.Stop).NotEmpty().WithMessage("A warrant needs at least one charge.")
            .Must(c => c.Count <= Warrant.MaxCharges).WithMessage($"A warrant has at most {Warrant.MaxCharges} charges.")
            .Must(c => c.All(charge => charge is not null)).WithMessage("Each charge is either chosen from the charge list or written out, one of them.");
        RuleForEach(x => x.Charges).Where(charge => charge is not null).ChildRules(c =>
        {
            c.RuleFor(x => x).Must(x => (x.ChargeId is null) != string.IsNullOrWhiteSpace(x.OffenseText) && x.ChargeId != Guid.Empty)
                .WithMessage("Each charge is either chosen from the charge list or written out, one of them.");
            c.RuleFor(x => x.OffenseText).MaximumLength(Warrant.OffenseTextMaxLength);
            c.RuleFor(x => x.Counts).InclusiveBetween(1, Warrant.MaxCounts);
            c.RuleFor(x => x.NcicOffenseCode).Matches("^[0-9]{4}$").When(x => !string.IsNullOrWhiteSpace(x.NcicOffenseCode))
                .WithMessage("The NCIC offense code is four digits.");
            c.RuleFor(x => x.OriginalCaseNumber).MaximumLength(Warrant.OriginalCaseNumberMaxLength);
        });
        RuleFor(x => x.BondKind).IsInEnum();
        RuleFor(x => x.BondAmount).Cascade(CascadeMode.Stop).NotNull().GreaterThan(0).LessThanOrEqualTo(Warrant.MaxBondAmount)
            .Must(a => decimal.Round(a!.Value, 2) == a.Value).WithMessage("The bond amount is in dollars and cents.")
            .When(x => x.BondKind == WarrantBondKind.Amount);
        RuleFor(x => x.BondAmount).Null().When(x => x.BondKind != WarrantBondKind.Amount)
            .WithMessage("A bond amount is recorded only when the warrant sets an amount.");
        RuleFor(x => x.BondTypeId).Null().When(x => x.BondKind != WarrantBondKind.Amount)
            .WithMessage("A bond type is recorded only when the warrant sets an amount.");
        RuleFor(x => x.BondNote).MaximumLength(Warrant.BondNoteMaxLength);
        RuleFor(x => x.CautionIds).Cascade(CascadeMode.Stop).NotNull()
            .Must(c => c.All(id => id != Guid.Empty)).WithMessage("A caution is not one of the agency's choices.")
            .Must(c => c.Count <= Warrant.MaxCautions).WithMessage($"A warrant has at most {Warrant.MaxCautions} cautions.")
            .Must(c => c.Distinct().Count() == c.Count).WithMessage("Each caution may be given once.");
        RuleFor(x => x.CautionNote).MaximumLength(Warrant.CautionNoteMaxLength);
        RuleFor(x => x.Extradition).IsInEnum();
        RuleFor(x => x.ExtraditionLimits).MaximumLength(Warrant.ExtraditionLimitsMaxLength);
        RuleFor(x => x.ExtraditionLimits).NotEmpty().When(x => ExtraditionCodes.NeedsLimitsText(x.Extradition))
            .WithMessage("Describe the extradition limits: NCIC carries them in its remarks for this choice.");
        RuleFor(x => x.StateFileOwner).IsInEnum();
        RuleFor(x => x.OwnerAgencyName).NotEmpty().When(x => x.StateFileOwner == WarrantStateFileOwner.OtherAgency)
            .WithMessage("Name the agency that enters the warrant in the state file.");
        RuleFor(x => x.OwnerAgencyName).MaximumLength(Warrant.OwnerAgencyNameMaxLength);
        RuleFor(x => x.OwnerAgencyOri).Must(BeAnOri).When(x => !string.IsNullOrWhiteSpace(x.OwnerAgencyOri))
            .WithMessage("The entering agency's ORI is nine letters and digits.");
        RuleFor(x => x.NotEnteredReason).NotEmpty().When(x => x.StateFileOwner == WarrantStateFileOwner.NotEntered)
            .WithMessage("Say why the warrant is not entered in the state file.");
        RuleFor(x => x.NotEnteredReason).MaximumLength(Warrant.NotEnteredReasonMaxLength);
        RuleFor(x => x.PaperLocation).MaximumLength(Warrant.PaperLocationMaxLength);
        RuleFor(x => x.Notes).MaximumLength(Warrant.NotesMaxLength);
    }

    private static bool BeAnOri(string? value) =>
        value!.Trim() is { Length: Warrant.CourtOriLength } ori && ori.All(char.IsAsciiLetterOrDigit);
}

public sealed class CreateWarrantCommandValidator : AbstractValidator<CreateWarrantCommand>
{
    public CreateWarrantCommandValidator()
    {
        RuleFor(x => x.Details).NotNull().SetValidator(new WarrantDetailsValidator());
    }
}

public sealed class UpdateWarrantCommandValidator : AbstractValidator<UpdateWarrantCommand>
{
    public UpdateWarrantCommandValidator()
    {
        RuleFor(x => x.WarrantId).NotEmpty();
        RuleFor(x => x.Details).NotNull().SetValidator(new WarrantDetailsValidator());
    }
}

public sealed class SealWarrantCommandValidator : AbstractValidator<SealWarrantCommand>
{
    public SealWarrantCommandValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(Warrant.ReasonMaxLength);
    }
}

public sealed class SoftDeleteWarrantCommandValidator : AbstractValidator<SoftDeleteWarrantCommand>
{
    public SoftDeleteWarrantCommandValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(Warrant.ReasonMaxLength);
    }
}

public sealed class TakeOverWarrantLockCommandValidator : AbstractValidator<TakeOverWarrantLockCommand>
{
    public TakeOverWarrantLockCommandValidator()
    {
        RuleFor(x => x.WarrantId).NotEmpty();
        RuleFor(x => x.Reason).LockTakeoverReason();
    }
}
