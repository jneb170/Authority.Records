using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.UpdateCaseFiling;

/// <summary>
/// Changes a draft filing: the defendant, arrest, office, custody and charges, and the answers to
/// the agency's packet checklist (included, pending or not applicable, with an optional note). An
/// item not answered here keeps its earlier answer. For the case's primary investigator, or a
/// supervisor or admin.
/// </summary>
/// <param name="DefendantNameId">
/// A person on the report or the subject of an arrest linked to it. Empty for a victim whose name the caller may not see
/// (roadmap 1.27): the draft keeps them, or takes them from <paramref name="ArrestId"/>.
/// </param>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CaseFiling, SubjectKey = nameof(FilingId))]
public sealed record UpdateCaseFilingCommand(
    Guid FilingId,
    Guid DefendantNameId,
    Guid? ArrestId,
    Guid ProsecutorOfficeId,
    string CustodyStatus,
    IReadOnlyList<FilingChargeInput> Charges,
    IReadOnlyList<FilingChecklistInput>? Checklist = null) : IRequest, IRateLimitedCommand, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.CaseFiling(FilingId)];
}

public sealed class UpdateCaseFilingValidator : AbstractValidator<UpdateCaseFilingCommand>
{
    public UpdateCaseFilingValidator()
    {
        RuleFor(x => x.FilingId).NotEmpty();
        // None is sent for a defendant the caller is not shown by name (roadmap 1.27), so the handler asks for one.
        RuleFor(x => x.ProsecutorOfficeId).NotEmpty().WithMessage("Choose the prosecutor's office.");
        RuleFor(x => x.CustodyStatus).Must(CaseFilings.IsCustodyStatus).WithMessage("Say whether the defendant is in custody.");
        RuleFor(x => x.Charges).NotEmpty().WithMessage("Add at least one charge from the charge catalog.")
            .Must(c => c is null || c.Count <= CaseFiling.MaxCharges).WithMessage($"A filing has at most {CaseFiling.MaxCharges} charges.");
        RuleForEach(x => x.Charges).ChildRules(c =>
        {
            c.RuleFor(x => x.ChargeId).NotEmpty().WithMessage("Choose each charge from the charge catalog.");
            c.RuleFor(x => x.Counts).InclusiveBetween(1, CaseFiling.MaxCounts).WithMessage($"Each charge has from 1 to {CaseFiling.MaxCounts} counts.");
        });
        RuleForEach(x => x.Checklist).ChildRules(c =>
        {
            c.RuleFor(x => x.ItemCode).NotEmpty().MaximumLength(CaseFiling.MaxCodeLength);
            c.RuleFor(x => x.Answer).Must(CaseFilings.IsChecklistAnswer)
                .WithMessage("Answer each checklist item: included, pending or not applicable.");
            c.RuleFor(x => x.Note).MaximumLength(CaseFiling.MaxChecklistNoteLength)
                .WithMessage($"Keep each checklist note under {CaseFiling.MaxChecklistNoteLength} characters.");
        });
    }
}

public sealed class UpdateCaseFilingHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser) : IRequestHandler<UpdateCaseFilingCommand>
{
    public async Task Handle(UpdateCaseFilingCommand request, CancellationToken cancellationToken)
    {
        var (caseRecord, filing) = await CaseFilingSupport.LoadAsync(db, request.FilingId, cancellationToken);
        var userId = tenantProvider.GetUserId();
        await CaseFilingSupport.EnsureCanFileAsync(db, caseRecord, userId, currentUser, "change a filing on", cancellationToken);
        await CaseFilingSupport.EnsureArrestReadableAsync(db, filing, cancellationToken);

        var details = await CaseFilingSupport.ResolveDetailsAsync(
            db, caseRecord, request.DefendantNameId, request.ArrestId, request.ProsecutorOfficeId,
            request.CustodyStatus, request.Charges, currentUser, cancellationToken,
            alreadyOnFiling: filing.Charges.Select(c => c.ChargeId).ToHashSet(),
            filingDefendantNameId: filing.DefendantNameId);

        var now = DateTime.UtcNow;
        filing.UpdateDraft(details, userId, now);

        var items = await CaseFilingSupport.ChecklistItemsAsync(db, caseRecord.AgencyId, cancellationToken);
        var answers = await CaseFilingSupport.NotesToSaveAsync(db, currentUser, caseRecord, filing, request.Checklist, cancellationToken);
        var merged = CaseFilingSupport.MergeChecklist(items, filing, answers);
        if (merged.Count > 0 || filing.Checklist.Count > 0)
            filing.AnswerChecklist(merged, userId, now);

        await CaseFilingSupport.SaveAsync(db, cancellationToken);
    }
}
