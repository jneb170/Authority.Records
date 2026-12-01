using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.ProtectionOrders.Commands;

// An order's history (roadmap 1.18, PR 3; Documents/specs/1.18-protection-orders.md, D6, D16 to D21). Every request is
// refused while another user has the order open (D22) and on a deleted order; withdrawals need a reason. The change rows
// of the audit trail come from the order's events, which name the entry, never its text (D11).

/// <summary>Records that the order, or a modification of it, was served, or that service was attempted (D16). Returns the entry's id.</summary>
[RequiresPermission(Permissions.ProtectionOrderServe)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ProtectionOrder, SubjectKey = nameof(ProtectionOrderId))]
public sealed record RecordProtectionOrderServiceCommand(Guid ProtectionOrderId, ProtectionOrderServiceInput Entry) : IRequest<Guid>, IRateLimitedCommand;

/// <summary>Withdraws a service entry recorded in error, with a reason. It stays visible.</summary>
[RequiresPermission(Permissions.ProtectionOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ProtectionOrder, SubjectKey = nameof(ProtectionOrderId))]
public sealed record WithdrawProtectionOrderServiceCommand(Guid ProtectionOrderId, Guid EntryId, string Reason) : IRequest;

/// <summary>Records a court modification (D19), before its terms are edited. Returns the modification's id.</summary>
[RequiresPermission(Permissions.ProtectionOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ProtectionOrder, SubjectKey = nameof(ProtectionOrderId))]
public sealed record RecordProtectionOrderModificationCommand(Guid ProtectionOrderId, ProtectionOrderModificationInput Modification) : IRequest<Guid>, IRateLimitedCommand;

/// <summary>Withdraws a modification recorded in error, once no service of it stands.</summary>
[RequiresPermission(Permissions.ProtectionOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ProtectionOrder, SubjectKey = nameof(ProtectionOrderId))]
public sealed record WithdrawProtectionOrderModificationCommand(Guid ProtectionOrderId, Guid ModificationId, string Reason) : IRequest;

/// <summary>Changes the stated expiry, the only way it changes (D6). Returns the advisories of the type's state rule.</summary>
[RequiresPermission(Permissions.ProtectionOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ProtectionOrder, SubjectKey = nameof(ProtectionOrderId))]
public sealed record ChangeProtectionOrderExpiryCommand(Guid ProtectionOrderId, ProtectionOrderExpiryChangeInput Change)
    : IRequest<IReadOnlyList<ProtectionOrderAdvisoryDto>>, IRateLimitedCommand;

/// <summary>Records that the restrained person was confined or released (D20). Returns the notice's id.</summary>
[RequiresPermission(Permissions.ProtectionOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ProtectionOrder, SubjectKey = nameof(ProtectionOrderId))]
public sealed record RecordProtectionOrderCustodyNoticeCommand(Guid ProtectionOrderId, ProtectionOrderCustodyNoticeInput Notice) : IRequest<Guid>, IRateLimitedCommand;

[RequiresPermission(Permissions.ProtectionOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ProtectionOrder, SubjectKey = nameof(ProtectionOrderId))]
public sealed record WithdrawProtectionOrderCustodyNoticeCommand(Guid ProtectionOrderId, Guid NoticeId, string Reason) : IRequest;

/// <summary>Records that the court ended the order from a date (D17). Returns the termination's id.</summary>
[RequiresPermission(Permissions.ProtectionOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ProtectionOrder, SubjectKey = nameof(ProtectionOrderId))]
public sealed record TerminateProtectionOrderCommand(Guid ProtectionOrderId, ProtectionOrderTerminationInput Termination) : IRequest<Guid>, IRateLimitedCommand;

[RequiresPermission(Permissions.ProtectionOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ProtectionOrder, SubjectKey = nameof(ProtectionOrderId))]
public sealed record WithdrawProtectionOrderTerminationCommand(Guid ProtectionOrderId, Guid TerminationId, string Reason) : IRequest;

/// <summary>Links another order of the agency (D18). Returns the link's id.</summary>
[RequiresPermission(Permissions.ProtectionOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ProtectionOrder, SubjectKey = nameof(ProtectionOrderId))]
public sealed record LinkRelatedProtectionOrderCommand(Guid ProtectionOrderId, ProtectionOrderRelatedOrderInput Link) : IRequest<Guid>, IRateLimitedCommand;

[RequiresPermission(Permissions.ProtectionOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ProtectionOrder, SubjectKey = nameof(ProtectionOrderId))]
public sealed record UnlinkRelatedProtectionOrderCommand(Guid ProtectionOrderId, Guid LinkId) : IRequest;

/// <summary>
/// Records the incident and the arrest the order arose from. Each named record must be one the caller may read (naming
/// one of a type they may not read is refused). A link the caller cannot see (a type they may not read, or a record
/// restricted from them or deleted) is kept as it is, never cleared or replaced by them: send null to keep it (or, for a
/// record restricted from them or deleted, its id).
/// </summary>
[RequiresPermission(Permissions.ProtectionOrderWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.ProtectionOrder, SubjectKey = nameof(ProtectionOrderId))]
public sealed record LinkProtectionOrderRecordsCommand(Guid ProtectionOrderId, Guid? IncidentId, Guid? ArrestId) : IRequest;

internal static class HistoryRules
{
    public static IRuleBuilderOptions<T, string> WithdrawReason<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty().WithMessage("Say why the entry is withdrawn.")
            .MaximumLength(ProtectionOrderHistoryEntry.ReasonMaxLength);
}

public sealed class RecordProtectionOrderServiceValidator : AbstractValidator<RecordProtectionOrderServiceCommand>
{
    public RecordProtectionOrderServiceValidator()
    {
        RuleFor(x => x.ProtectionOrderId).NotEmpty();
        RuleFor(x => x.Entry).NotNull();
        RuleFor(x => x.Entry.Outcome).IsInEnum().When(x => x.Entry is not null);
        RuleFor(x => x.Entry.ServedByText).MaximumLength(ProtectionOrderServiceEntry.ServedByTextMaxLength).When(x => x.Entry is not null);
        RuleFor(x => x.Entry.Place).MaximumLength(ProtectionOrderServiceEntry.PlaceMaxLength).When(x => x.Entry is not null);
        RuleFor(x => x.Entry.Notes).MaximumLength(ProtectionOrderServiceEntry.NotesMaxLength).When(x => x.Entry is not null);
    }
}

public sealed class WithdrawProtectionOrderServiceValidator : AbstractValidator<WithdrawProtectionOrderServiceCommand>
{
    public WithdrawProtectionOrderServiceValidator()
    {
        RuleFor(x => x.ProtectionOrderId).NotEmpty();
        RuleFor(x => x.EntryId).NotEmpty();
        RuleFor(x => x.Reason).WithdrawReason();
    }
}

public sealed class RecordProtectionOrderModificationValidator : AbstractValidator<RecordProtectionOrderModificationCommand>
{
    public RecordProtectionOrderModificationValidator()
    {
        RuleFor(x => x.ProtectionOrderId).NotEmpty();
        RuleFor(x => x.Modification).NotNull();
        RuleFor(x => x.Modification.ReceivedFrom).IsInEnum().When(x => x.Modification is not null);
        RuleFor(x => x.Modification.CourtText).MaximumLength(ProtectionOrderModification.CourtTextMaxLength).When(x => x.Modification is not null);
        RuleFor(x => x.Modification.Summary).MaximumLength(ProtectionOrderModification.SummaryMaxLength).When(x => x.Modification is not null);
    }
}

public sealed class WithdrawProtectionOrderModificationValidator : AbstractValidator<WithdrawProtectionOrderModificationCommand>
{
    public WithdrawProtectionOrderModificationValidator()
    {
        RuleFor(x => x.ProtectionOrderId).NotEmpty();
        RuleFor(x => x.ModificationId).NotEmpty();
        RuleFor(x => x.Reason).WithdrawReason();
    }
}

public sealed class ChangeProtectionOrderExpiryValidator : AbstractValidator<ChangeProtectionOrderExpiryCommand>
{
    public ChangeProtectionOrderExpiryValidator()
    {
        RuleFor(x => x.ProtectionOrderId).NotEmpty();
        RuleFor(x => x.Change).NotNull();
        RuleFor(x => x.Change.Expiry).NotNull().When(x => x.Change is not null);
        RuleFor(x => x.Change.Expiry.Kind).IsInEnum().When(x => x.Change?.Expiry is not null);
        RuleFor(x => x.Change.Reason).IsInEnum().When(x => x.Change is not null);
        RuleFor(x => x.Change.ReceivedFrom).IsInEnum().When(x => x.Change is not null);
        RuleFor(x => x.Change.Note).MaximumLength(ProtectionOrderExpiryChange.NoteMaxLength).When(x => x.Change is not null);
    }
}

public sealed class RecordProtectionOrderCustodyNoticeValidator : AbstractValidator<RecordProtectionOrderCustodyNoticeCommand>
{
    public RecordProtectionOrderCustodyNoticeValidator()
    {
        RuleFor(x => x.ProtectionOrderId).NotEmpty();
        RuleFor(x => x.Notice).NotNull();
        RuleFor(x => x.Notice.Kind).IsInEnum().When(x => x.Notice is not null);
        RuleFor(x => x.Notice.ReceivedFrom).IsInEnum().When(x => x.Notice is not null);
        RuleFor(x => x.Notice.Note).MaximumLength(ProtectionOrderCustodyNotice.NoteMaxLength).When(x => x.Notice is not null);
    }
}

public sealed class WithdrawProtectionOrderCustodyNoticeValidator : AbstractValidator<WithdrawProtectionOrderCustodyNoticeCommand>
{
    public WithdrawProtectionOrderCustodyNoticeValidator()
    {
        RuleFor(x => x.ProtectionOrderId).NotEmpty();
        RuleFor(x => x.NoticeId).NotEmpty();
        RuleFor(x => x.Reason).WithdrawReason();
    }
}

public sealed class TerminateProtectionOrderValidator : AbstractValidator<TerminateProtectionOrderCommand>
{
    public TerminateProtectionOrderValidator()
    {
        RuleFor(x => x.ProtectionOrderId).NotEmpty();
        RuleFor(x => x.Termination).NotNull();
        RuleFor(x => x.Termination.Kind).IsInEnum().When(x => x.Termination is not null);
        RuleFor(x => x.Termination.ReceivedFrom).IsInEnum().When(x => x.Termination is not null);
        RuleFor(x => x.Termination.CourtText).MaximumLength(ProtectionOrderTermination.CourtTextMaxLength).When(x => x.Termination is not null);
        RuleFor(x => x.Termination.Note).MaximumLength(ProtectionOrderTermination.NoteMaxLength).When(x => x.Termination is not null);
    }
}

public sealed class WithdrawProtectionOrderTerminationValidator : AbstractValidator<WithdrawProtectionOrderTerminationCommand>
{
    public WithdrawProtectionOrderTerminationValidator()
    {
        RuleFor(x => x.ProtectionOrderId).NotEmpty();
        RuleFor(x => x.TerminationId).NotEmpty();
        RuleFor(x => x.Reason).WithdrawReason();
    }
}

public sealed class LinkRelatedProtectionOrderValidator : AbstractValidator<LinkRelatedProtectionOrderCommand>
{
    public LinkRelatedProtectionOrderValidator()
    {
        RuleFor(x => x.ProtectionOrderId).NotEmpty();
        RuleFor(x => x.Link).NotNull();
        RuleFor(x => x.Link.OtherOrderId).NotEmpty().When(x => x.Link is not null);
        RuleFor(x => x.Link.Kind).IsInEnum().When(x => x.Link is not null);
        RuleFor(x => x.Link.Note).MaximumLength(ProtectionOrderRelatedOrder.NoteMaxLength).When(x => x.Link is not null);
    }
}

public sealed class UnlinkRelatedProtectionOrderValidator : AbstractValidator<UnlinkRelatedProtectionOrderCommand>
{
    public UnlinkRelatedProtectionOrderValidator()
    {
        RuleFor(x => x.ProtectionOrderId).NotEmpty();
        RuleFor(x => x.LinkId).NotEmpty();
    }
}

public sealed class LinkProtectionOrderRecordsValidator : AbstractValidator<LinkProtectionOrderRecordsCommand>
{
    public LinkProtectionOrderRecordsValidator() => RuleFor(x => x.ProtectionOrderId).NotEmpty();
}
