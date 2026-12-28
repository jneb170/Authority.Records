using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.DiscloseToProsecutor;

/// <summary>
/// Sends the prosecutor what the RMS holds on the case that they have not received in its present
/// form: supplements and log entries written and files added since, and items changed or struck since they were
/// sent. All of it goes: the duty to disclose covers everything, so there is no picking. The packet
/// is stored as sent, with a new certification. For a filing the prosecutor has (filed or accepted);
/// for the case's primary investigator, or a supervisor or admin. Returns the disclosure number.
/// </summary>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Change, Subject = AuditSubjects.CaseFiling, SubjectKey = nameof(FilingId))]
public sealed record DiscloseToProsecutorCommand(Guid FilingId, bool Certified) : IRequest<int>, IRateLimitedCommand, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.CaseFiling(FilingId)];
}

public sealed class DiscloseToProsecutorValidator : AbstractValidator<DiscloseToProsecutorCommand>
{
    public DiscloseToProsecutorValidator()
    {
        RuleFor(x => x.FilingId).NotEmpty();
        RuleFor(x => x.Certified).Equal(true)
            .WithMessage("Confirm the statement of what is given to the prosecutor.");
    }
}

public sealed class DiscloseToProsecutorHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser,
    ICaseAssigneeDirectory directory,
    IUserLookupService users,
    IMugshotStorageService images) : IRequestHandler<DiscloseToProsecutorCommand, int>
{
    public async Task<int> Handle(DiscloseToProsecutorCommand request, CancellationToken cancellationToken)
    {
        var (caseRecord, filing) = await CaseFilingSupport.LoadAsync(db, request.FilingId, cancellationToken);
        var userId = tenantProvider.GetUserId();
        await CaseFilingSupport.EnsureCanFileAsync(db, caseRecord, userId, currentUser, "disclose on", cancellationToken);
        // The packet carries the incident's narratives and people: refused, up front, to a reader who sees only the case.
        await CaseVisibility.EnsureIncidentSeenAsync(db, caseRecord.IncidentId, "Disclosing to the prosecutor", cancellationToken);
        await CaseFilingSupport.EnsureArrestReadableAsync(db, filing, cancellationToken);

        var onCase = await CaseDisclosableItems.ReadForAsync(db, images, caseRecord, filing, cancellationToken);
        var undisclosed = onCase.NotYetDisclosedTo(filing);
        if (undisclosed.Count == 0)
            throw new InvalidOperationException(onCase.LeftOut.HasUnread
                ? "The prosecutor already has everything this filing sends that you can read, as it is now."
                : "The prosecutor already has everything this filing sends, as it is now.");

        var now = DateTime.UtcNow;
        var disclosure = caseRecord.DiscloseToProsecutor(filing, request.Certified, undisclosed.Refs, userId, now);

        var packet = await FilingPacketBuilder.BuildAsync(
            db, directory, users, currentUser, caseRecord, filing, disclosure, undisclosed, onCase, userId, now, cancellationToken);
        db.CaseFilingPackets.Add(filing.StorePacket(disclosure.Number, packet.Serialize(), now));

        await CaseFilingSupport.SaveAsync(db, cancellationToken);
        return disclosure.Number;
    }
}
