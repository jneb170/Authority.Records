using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Scopes;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// Who may change a record's attachments, and while the record is in what state (roadmap 1.8, D6, D7 and D8 with A9). A file on
/// a report is part of the report (D2), so it changes only as the report's own content does:
/// <list type="bullet">
/// <item>an incident as its narratives (<c>IncidentNarrativeGuard</c>): by a holder of <c>incident.write</c> at a scope that
/// covers it, while it is a draft or open; once closed, archived or void it is frozen, and later material goes on its
/// case;</item>
/// <item>an arrest or citation as its photos: by a holder of its write permission at a scope that covers it, free on a draft
/// no one else holds, the editor's lock afterwards; frozen once closed, archived or void;</item>
/// <item>a case as the case page decides who may work it (A9): its primary investigator holding <c>case.work</c>, or a holder
/// of <c>case.supervise</c> at a scope that covers it; a closed case, <c>case.supervise</c> only. A case has no lock.</item>
/// </list>
/// A deleted record takes no change to its files (builder's choice: stricter than a narrative's rule on a deleted incident,
/// and the same for every owner): restoring the record lets its files change again. 1.1's review freeze is applied when the
/// change is saved (<c>IncidentReviewFreeze</c>, <c>ArrestReviewFreeze</c>, A3).
/// </summary>
/// <remarks>
/// The record must already have passed the owner check (<c>AgencyRecordAccess.CanAccessOwnerAsync</c>, D10): a record the
/// user may not see is "not found" before any rule here says anything about it.
/// </remarks>
internal static class AttachmentOwnerRules
{
    /// <summary>
    /// The owner type's write permission (D6), asked before the record is looked up, so the refusal is the same for any id.
    /// Its scope is asked once the record is found (<see cref="EnsureMayChangeAsync"/>).
    /// </summary>
    public static void EnsureMayWrite(ICurrentUserContext currentUser, string ownerType)
    {
        var (allowed, what) = ownerType switch
        {
            AttachmentOwnerTypes.Incident => (currentUser.HasPermission(Permissions.IncidentWrite), "permission to edit incidents"),
            AttachmentOwnerTypes.Arrest => (currentUser.HasPermission(Permissions.ArrestWrite), "permission to edit arrests"),
            AttachmentOwnerTypes.Citation => (currentUser.HasPermission(Permissions.CitationWrite), "permission to edit citations"),
            AttachmentOwnerTypes.Case => (currentUser.HasPermission(Permissions.CaseWork) || currentUser.HasPermission(Permissions.CaseSupervise),
                "permission to work or supervise cases"),
            _ => (false, null),
        };
        if (what is null)
            throw new DomainException(UnsupportedOwnerCode, UnsupportedOwnerMessage);
        if (!allowed)
            throw new UnauthorizedAccessException($"Changing this record's attachments needs {what}.");
    }

    public const string UnsupportedOwnerCode = "attachment.owner";

    /// <summary>The first half of 1.8 takes files on the four reports only (A1); names, locations, items and vehicles follow.</summary>
    public const string UnsupportedOwnerMessage =
        "Files can be attached to incidents, arrests, citations and cases. Files on this kind of record come later.";

    /// <summary>
    /// Refuses a change to the owner's attachments (an upload, a new label, a removal or a restore) unless the user may make it
    /// on the record as it stands (D6, A9). The record has passed the owner check.
    /// </summary>
    public static Task EnsureMayChangeAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, IModificationContext context, string ownerType, Guid ownerId,
        CancellationToken cancellationToken) => ownerType switch
    {
        AttachmentOwnerTypes.Incident => IncidentAsync(db, currentUser, ownerId, cancellationToken),
        AttachmentOwnerTypes.Arrest => ArrestAsync(db, currentUser, context, ownerId, cancellationToken),
        AttachmentOwnerTypes.Citation => CitationAsync(db, currentUser, context, ownerId, cancellationToken),
        AttachmentOwnerTypes.Case => CaseAsync(db, currentUser, context.UserId, ownerId, cancellationToken),
        _ => throw new DomainException(UnsupportedOwnerCode, UnsupportedOwnerMessage),
    };

    private static async Task IncidentAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, Guid incidentId, CancellationToken cancellationToken)
    {
        // As the incident page's narratives (IncidentNarrativeGuard): incident.write at a scope that covers the report.
        if (!await RecordScopeCheck.HoldsForAsync(db, currentUser, Permissions.IncidentWrite, RecordTarget.Incident(incidentId), cancellationToken))
            throw new UnauthorizedAccessException("Changing this report's attachments needs permission to edit incidents.");

        var state = await db.Incidents.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                        .Where(i => i.Id == incidentId).Select(i => new { i.Status, i.IsDeleted }).FirstOrDefaultAsync(cancellationToken)
                    ?? throw new InvalidOperationException("Incident record not found.");
        EnsureNotFinished("incident", state.IsDeleted, state.Status,
            " Add later material to its case, or ask a supervisor to reopen the report.");
    }

    private static async Task ArrestAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, IModificationContext context, Guid arrestId, CancellationToken cancellationToken)
    {
        if (!await RecordScopeCheck.HoldsForAsync(db, currentUser, Permissions.ArrestWrite, RecordTarget.Arrest(arrestId), cancellationToken))
            throw new UnauthorizedAccessException("Changing this arrest's attachments needs permission to edit arrests.");

        var arrest = await db.Arrests.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                         .FirstOrDefaultAsync(a => a.Id == arrestId, cancellationToken)
                     ?? throw new InvalidOperationException("Arrest record not found.");
        EnsureNotFinished("arrest", arrest.IsDeleted, arrest.Status, string.Empty);
        arrest.EnsureCanChangeAttachments(context);
    }

    private static async Task CitationAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, IModificationContext context, Guid citationId, CancellationToken cancellationToken)
    {
        if (!await RecordScopeCheck.HoldsForAsync(db, currentUser, Permissions.CitationWrite, RecordTarget.Citation(citationId), cancellationToken))
            throw new UnauthorizedAccessException("Changing this citation's attachments needs permission to edit citations.");

        var citation = await db.Citations.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                           .FirstOrDefaultAsync(c => c.Id == citationId, cancellationToken)
                       ?? throw new InvalidOperationException("Citation record not found.");
        EnsureNotFinished("citation", citation.IsDeleted, citation.Status, string.Empty);
        citation.EnsureCanChangeAttachments(context);
    }

    private static async Task CaseAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, Guid userId, Guid caseId, CancellationToken cancellationToken)
    {
        var caseRecord = await CaseCommandSupport.LoadAsync(db, caseId, cancellationToken, "Case record not found.");
        // A case follows its incident (roadmap 1.3, D30): a holder who may see the deleted incident still finds the case, but
        // its files do not change until the incident is restored.
        if (await db.Incidents.ReadToDecide(db.Access).AnyAsync(i => i.Id == caseRecord.IncidentId && i.IsDeleted, cancellationToken))
            throw new DomainException("case.attachment.deleted", "This case's incident has been deleted, so the case's attachments can't change.");

        if (await CaseCommandSupport.SupervisesAsync(db, currentUser, caseRecord, cancellationToken))
            return;
        if (caseRecord.Status == CaseStatus.Closed)
            throw new UnauthorizedAccessException("This case is closed. Only a supervisor can change its attachments.");
        if (caseRecord.PrimaryInvestigatorUserId != userId
            || !await RecordScopeCheck.HoldsForAsync(db, currentUser, Permissions.CaseWork, RecordTarget.Case(caseId), cancellationToken))
            throw new UnauthorizedAccessException("Only the case's investigator or a supervisor can change this case's attachments.");
    }

    /// <summary>A deleted, closed, archived or void report takes no change to its files.</summary>
    private static void EnsureNotFinished(string what, bool isDeleted, RecordStatus status, string closedHint)
    {
        if (isDeleted)
            throw new DomainException($"{what}.attachment.deleted", $"This {what} has been deleted, so its attachments can't change.");
        var state = status switch
        {
            RecordStatus.Closed => "closed",
            RecordStatus.Archived => "archived",
            RecordStatus.Voided => "void",
            _ => null,
        };
        if (state is not null)
            throw new DomainException(
                $"{what}.attachment.{status.ToString().ToLowerInvariant()}",
                $"This {what} is {state}, so its attachments can't change.{(status == RecordStatus.Closed ? closedHint : string.Empty)}");
    }
}
