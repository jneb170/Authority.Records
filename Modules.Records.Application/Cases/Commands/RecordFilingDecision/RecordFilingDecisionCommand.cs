using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.RecordFilingDecision;

/// <summary>
/// Records the prosecutor's answer to a filing. <see cref="CaseFilings.Accepted"/>: the case stays
/// pending prosecution, with the cause number and the charges as accepted (the charges filed when
/// none are given). <see cref="CaseFilings.Returned"/>: what the prosecutor asked for is required,
/// the case goes back to Active, and the request can become a task for the investigator.
/// <see cref="CaseFilings.Declined"/>: a coded reason, and the case goes back to Active for the
/// investigator to close or work. For the case's primary investigator, or a supervisor or admin.
/// </summary>
/// <param name="AcceptedCharges">For an acceptance on different charges: the charges as accepted, from the catalog.</param>
/// <param name="TaskTypeCode">For a return: when given with <paramref name="TaskDueOn"/>, the request becomes a task of this type for the investigator.</param>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CaseFiling, SubjectKey = nameof(FilingId))]
public sealed record RecordFilingDecisionCommand(
    Guid FilingId,
    string Decision,
    string? DeclineReason = null,
    string? Note = null,
    string? ProsecutorCaseNumber = null,
    IReadOnlyList<FilingChargeInput>? AcceptedCharges = null,
    string? TaskTypeCode = null,
    DateOnly? TaskDueOn = null) : IRequest, IRateLimitedCommand, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.CaseFiling(FilingId)];
}

public sealed class RecordFilingDecisionValidator : AbstractValidator<RecordFilingDecisionCommand>
{
    public RecordFilingDecisionValidator()
    {
        RuleFor(x => x.FilingId).NotEmpty();
        RuleFor(x => x.Decision).Must(CaseFilings.IsDecision).WithMessage("Choose what the prosecutor decided.");
        RuleFor(x => x.DeclineReason).Must(CaseFilings.IsDeclineReason)
            .When(x => x.Decision == CaseFilings.Declined)
            .WithMessage("Choose why the prosecutor declined.");
        RuleFor(x => x.Note).NotEmpty()
            .When(x => x.Decision == CaseFilings.Returned)
            .WithMessage("Say what the prosecutor asked for.");
        RuleFor(x => x.Note).MaximumLength(CaseFiling.MaxNoteLength);
        RuleFor(x => x.ProsecutorCaseNumber).MaximumLength(CaseFiling.MaxCaseNumberLength);
        RuleFor(x => x.AcceptedCharges).Must(c => c is null || c.Count > 0)
            .When(x => x.Decision == CaseFilings.Accepted)
            .WithMessage("Keep or add at least one charge the prosecutor accepted.");
        RuleForEach(x => x.AcceptedCharges).ChildRules(c =>
        {
            c.RuleFor(x => x.ChargeId).NotEmpty();
            c.RuleFor(x => x.Counts).InclusiveBetween(1, CaseFiling.MaxCounts);
        });
        RuleFor(x => x.TaskDueOn).NotNull()
            .When(x => !string.IsNullOrWhiteSpace(x.TaskTypeCode))
            .WithMessage("Choose when the task is due.");
    }
}

public sealed class RecordFilingDecisionHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser) : IRequestHandler<RecordFilingDecisionCommand>
{
    public async Task Handle(RecordFilingDecisionCommand request, CancellationToken cancellationToken)
    {
        var (caseRecord, filing) = await CaseFilingSupport.LoadAsync(db, request.FilingId, cancellationToken);
        var userId = tenantProvider.GetUserId();
        await CaseFilingSupport.EnsureCanFileAsync(db, caseRecord, userId, currentUser, "record the prosecutor's decision on", cancellationToken);

        IReadOnlyList<CaseFilingChargeDetails>? accepted = null;
        if (request.Decision == CaseFilings.Accepted && request.AcceptedCharges is { } charges)
        {
            // A charge kept from the filing keeps the snapshot taken when it was filed, so a later
            // change to the catalog doesn't block recording the decision. Only added charges are
            // checked against the catalog.
            var filed = filing.FiledCharges.ToDictionary(c => c.ChargeId);
            var added = charges.Where(c => !filed.ContainsKey(c.ChargeId)).ToList();
            var resolved = added.Count > 0
                ? (await CaseFilingSupport.ResolveChargesAsync(db, caseRecord, added, cancellationToken))
                    .DistinctBy(c => c.ChargeId).ToDictionary(c => c.ChargeId)
                : new Dictionary<Guid, CaseFilingChargeDetails>();
            accepted = charges
                .Select(c => filed.TryGetValue(c.ChargeId, out var kept)
                    ? kept.ToDetails() with { Counts = c.Counts }
                    : resolved[c.ChargeId] with { Counts = c.Counts })
                .ToList();
        }

        // None sent leaves the number as it is.
        var number = request.ProsecutorCaseNumber is null ? null : await CaseFilingSupport.CaseNumberToSaveAsync(
            db, currentUser, caseRecord, filing, request.ProsecutorCaseNumber, nameof(request.ProsecutorCaseNumber), cancellationToken);
        var others = await CaseFilingSupport.OtherFilingsWithProsecutorAsync(db, filing, cancellationToken);
        var now = DateTime.UtcNow;

        caseRecord.RecordFilingDecision(
            filing, request.Decision, request.DeclineReason, request.Note, number,
            accepted, others, userId, now);

        if (request.Decision == CaseFilings.Returned &&
            !string.IsNullOrWhiteSpace(request.TaskTypeCode) &&
            request.TaskDueOn is { } dueOn &&
            caseRecord.PrimaryInvestigatorUserId is { } investigator)
        {
            var typeCode = request.TaskTypeCode.Trim();
            await CaseCommandSupport.EnsureActivityTypeAsync(db, caseRecord.AgencyId, typeCode, "Choose one of the agency's activity types for the task.", cancellationToken);
            var clock = await CaseCommandSupport.GetClockAsync(db, caseRecord.AgencyId, now, cancellationToken);
            var instructions = $"Prosecutor returned filing {filing.Number}: {request.Note!.Trim()}";
            // Part of a protected victim's name or date of birth is not found, and so not replaced, where the task is shown (1.27).
            if (instructions.Length > CaseTask.MaxInstructionsLength)
                instructions = (await CaseFilingPseudonyms.ScreenAsync(db, currentUser, caseRecord.IncidentId, cancellationToken))
                    .CutToStore(instructions, CaseTask.MaxInstructionsLength);
            db.CaseTasks.Add(caseRecord.AssignTask(typeCode, instructions, investigator, dueOn, userId, now, clock.Today));
        }

        await CaseFilingSupport.SaveAsync(db, cancellationToken);
    }
}
