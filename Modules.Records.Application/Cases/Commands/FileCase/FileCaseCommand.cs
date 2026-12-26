using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.FileCase;

/// <summary>
/// Sends a draft filing to the prosecutor. Everything the RMS holds on the case goes with it (the
/// narratives on the incident, every activity-log entry, struck ones included, and the files on the case and its incident), with the narratives,
/// files and booking photos of the report's arrests, citations and property (the owner's rulings of 26 December 2026), the packet is
/// built and stored exactly as sent, and the case moves to "Pending: prosecution".
/// <paramref name="Certified"/> is the filing officer's statement that everything required to be
/// disclosed has been given to the prosecutor (Texas CCP art. 2A.209). For the case's primary
/// investigator, or a supervisor or admin. Returns the disclosure number (1).
/// </summary>
/// <param name="Method">How it was delivered: one of <see cref="CaseFilings.Methods"/>.</param>
/// <param name="ProsecutorCaseNumber">The prosecutor's intake or cause number, when given at filing.</param>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CaseFiling, SubjectKey = nameof(FilingId))]
public sealed record FileCaseCommand(
    Guid FilingId,
    string Method,
    bool Certified,
    string? ProsecutorCaseNumber = null) : IRequest<int>, IRateLimitedCommand, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.CaseFiling(FilingId)];
}

public sealed class FileCaseValidator : AbstractValidator<FileCaseCommand>
{
    public FileCaseValidator()
    {
        RuleFor(x => x.FilingId).NotEmpty();
        RuleFor(x => x.Method).Must(CaseFilings.IsMethod).WithMessage("Say how the case was sent to the prosecutor.");
        RuleFor(x => x.Certified).Equal(true)
            .WithMessage("Confirm the statement of what is given to the prosecutor.");
        RuleFor(x => x.ProsecutorCaseNumber).MaximumLength(CaseFiling.MaxCaseNumberLength);
    }
}

public sealed class FileCaseHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService images) : IRequestHandler<FileCaseCommand, int>
{
    public async Task<int> Handle(FileCaseCommand request, CancellationToken cancellationToken)
    {
        var (caseRecord, filing) = await CaseFilingSupport.LoadAsync(db, request.FilingId, cancellationToken);
        var userId = tenantProvider.GetUserId();
        await CaseFilingSupport.EnsureCanFileAsync(db, caseRecord, userId, currentUser, "file", cancellationToken);
        // The packet carries the incident's narratives and people: refused, up front, to a reader who sees only the case.
        await CaseVisibility.EnsureIncidentSeenAsync(db, caseRecord.IncidentId, "Filing the case", cancellationToken);
        await CaseFilingSupport.EnsureArrestReadableAsync(db, filing, cancellationToken);

        var items = await CaseDisclosableItems.ReadForAsync(db, images, caseRecord, filing, cancellationToken);
        // Those of an arrest or a citation do not stand in for the report's.
        if (items.Narratives.All(n => n.Record is not null))
            throw new InvalidOperationException("The incident has no report narrative to send. Write it before filing.");

        var (checklistBlocks, _) = await CaseFilingSupport.GetSettingsAsync(db, caseRecord.AgencyId, cancellationToken);
        var now = DateTime.UtcNow;

        // Items the agency added to the checklist since the draft was last saved are not answered:
        // bring them in, so Block mode stops on them and the packet lists them.
        var checklistItems = await CaseFilingSupport.ChecklistItemsAsync(db, caseRecord.AgencyId, cancellationToken);
        if (filing.IsDraft && checklistItems.Any(i => filing.Checklist.All(a => a.ItemCode != i.Code)))
            filing.AnswerChecklist(CaseFilingSupport.MergeChecklist(checklistItems, filing, answers: null), userId, now);

        var disclosure = caseRecord.File(
            filing, request.Method, request.ProsecutorCaseNumber, request.Certified,
            items.Refs, checklistBlocks, userId, now);

        var packet = await FilingPacketBuilder.BuildAsync(
            db, directory, users, currentUser, caseRecord, filing, disclosure, items, items, userId, now, cancellationToken);
        db.CaseFilingPackets.Add(filing.StorePacket(disclosure.Number, packet.Serialize(), now));

        await CaseFilingSupport.SaveAsync(db, cancellationToken);
        return disclosure.Number;
    }
}
