using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.StartCaseFiling;

/// <summary>
/// Starts a filing with the prosecutor (a draft) for one defendant: the office, the defendant's
/// custody, the charges from the catalog, and the agency's packet checklist, not yet answered.
/// Nothing goes to the prosecutor until the case is filed. For the case's primary investigator, or a
/// supervisor or admin. Returns the filing id.
/// </summary>
/// <param name="DefendantNameId">
/// A person on the report or the subject of an arrest linked to it. Empty for a victim whose name the caller may not see
/// (roadmap 1.27): they are taken from <paramref name="ArrestId"/>, or from the filing refiled.
/// </param>
/// <param name="ArrestId">The defendant's arrest linked to the incident, when there is one.</param>
/// <param name="RefilesFilingId">A filing the prosecutor returned, when this sends the case again.</param>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Case, SubjectKey = nameof(CaseId))]
public sealed record StartCaseFilingCommand(
    Guid CaseId,
    Guid DefendantNameId,
    Guid? ArrestId,
    Guid ProsecutorOfficeId,
    string CustodyStatus,
    IReadOnlyList<FilingChargeInput> Charges,
    Guid? RefilesFilingId = null) : IRequest<Guid>, IRateLimitedCommand, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Case(CaseId)];
}

public sealed class StartCaseFilingValidator : AbstractValidator<StartCaseFilingCommand>
{
    public StartCaseFilingValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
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
    }
}

public sealed class StartCaseFilingHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser) : IRequestHandler<StartCaseFilingCommand, Guid>
{
    public async Task<Guid> Handle(StartCaseFilingCommand request, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, request.CaseId, cancellationToken);
        var userId = tenantProvider.GetUserId();
        await CaseFilingSupport.EnsureCanFileAsync(db, caseRecord, userId, currentUser, "start a filing on", cancellationToken);

        CaseFiling? refiles = null;
        if (request.RefilesFilingId is { } refId && refId != Guid.Empty)
            refiles = await db.CaseFilings.WhereArrestOpenTo(db.Access).FirstOrDefaultAsync(f => f.Id == refId && f.CaseId == caseRecord.Id, cancellationToken)
                      ?? throw new InvalidOperationException("Choose a filing on this case to refile.");
        if (refiles is not null)
            await CaseFilingSupport.EnsureArrestReadableAsync(db, refiles, cancellationToken);

        // A refiling for the returned filing's defendant starts from its charges, so those may stay even if since
        // retired, as may the defendant's arrest's.
        var details = await CaseFilingSupport.ResolveDetailsAsync(
            db, caseRecord, request.DefendantNameId, request.ArrestId, request.ProsecutorOfficeId,
            request.CustodyStatus, request.Charges, currentUser, cancellationToken, refiles: refiles);

        var now = DateTime.UtcNow;
        var number = await CaseFilingSupport.NextNumberAsync(db, caseRecord.Id, cancellationToken);
        // One that a court's seal closed with its arrest is no refiling any more, for anybody (3.3 B15 g): the case's page offers the refile, and a refusal would tell of it.
        var alreadyRefiled = refiles is not null && await db.CaseFilings.WhereArrestNotSealed(db).AnyAsync(
            f => f.RefilesFilingId == refiles.Id && f.Status != CaseFilings.Discarded, cancellationToken);
        var filing = caseRecord.StartFiling(number, details, userId, now, refiles, alreadyRefiled);

        var checklist = await CaseFilingSupport.ChecklistItemsAsync(db, caseRecord.AgencyId, cancellationToken);
        if (checklist.Count > 0)
            filing.AnswerChecklist(CaseFilingSupport.MergeChecklist(checklist, refiles, answers: null), userId, now);

        db.CaseFilings.Add(filing);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // The filing number is unique within the case: someone started another one at the same time.
            throw new InvalidOperationException("Someone else started a filing on this case at the same time. Reload the case and try again.");
        }

        return filing.Id;
    }
}
