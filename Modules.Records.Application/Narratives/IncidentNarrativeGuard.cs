using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common;

using Modules.Records.Application.Common.Scopes;
using Modules.Records.Application.Release.Pseudonyms;

namespace Modules.Records.Application.Narratives;

/// <summary>
/// Applies <see cref="IncidentNarrativeRules"/> in the narrative commands (issue #123): adding a
/// narrative to an incident, and taking the lock on, editing, deleting or restoring one that is
/// attached to an incident. A narrative on an arrest or a citation is changed only by a user who may
/// edit that record, and is frozen with it once it is closed, archived, void or deleted, the states its
/// page cannot be edited in (edit mode needs the record's lock, which those states refuse).
/// A narrative attached to an incident is part of that report, so a closed (or archived, or void)
/// report freezes it wherever it is opened, including from another record it is also linked to;
/// otherwise the finished report's text could change through a side door. Today every narrative
/// has one owner (only <c>CreateNarrativeCommand</c> links them), so this matters once narratives
/// are shared.
/// <para>
/// The guard also holds who may write on a report, which used to live only in the pages' controls; a
/// client of the HTTP API is not behind them, so the commands decide. Narratives are written on a report two ways:
/// <list type="bullet">
/// <item>As the report itself, while the user edits a draft or open report on the incident page, which needs
/// <see cref="Permissions.IncidentWrite"/> at a scope that covers it: adding report narratives, and changing or deleting any
/// narrative. Each narrative's own lock keeps two writers apart, so the guard asks for the permission, not for the incident's
/// lock.</item>
/// <item>As a supplement, on an open or closed report, from the incident page or the case page, by those the agency's
/// <see cref="ConfigurationKeys.SupplementWriting"/> admits (<see cref="SupplementWriting"/>; post-MVP item 3): adding
/// supplements, and changing the ones they wrote themselves (the case's workers, as before, any narrative they wrote).
/// Never a delete.</item>
/// </list>
/// A closed report is written only the second way.
/// </para>
/// </summary>
public static class IncidentNarrativeGuard
{
    /// <summary>Before a narrative is added to an owner. Only incidents have rules.</summary>
    public static async Task EnsureCanAddAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, Guid userId,
        string ownerType, Guid ownerId, bool asSupplement, CancellationToken cancellationToken)
    {
        if (ownerType != NarrativeOwnerTypes.Incident)
        {
            if (asSupplement)
                throw new InvalidOperationException("Supplements are written on incidents only.");
            await EnsureMayWriteOwnerRecordAsync(db, currentUser, ownerType, ownerId, cancellationToken);
            return;
        }

        var incident = await LoadIncidentStateAsync(db, ownerId, cancellationToken)
            ?? throw new InvalidOperationException("Incident record not found.");

        IncidentNarrativeRules.EnsureCanAdd(incident.Status, incident.IsDeleted, asSupplement);

        // A supplement is written by those the agency's choice admits, on an open report as on a closed one; a report
        // narrative by those who may edit the report.
        if (asSupplement)
        {
            var choice = await SupplementWriting.ChoiceAsync(db, incident.AgencyId, cancellationToken);
            if (await SupplementWriting.WayAsync(db, currentUser, userId, ownerId, choice, cancellationToken) == SupplementWriting.Way.None)
                throw NotASupplementWriter(choice, incident.Status);
        }
        else if (!await MayEditReportAsync(db, currentUser, ownerId, cancellationToken))
        {
            throw NotEditingTheReport();
        }
    }

    /// <summary>Before an existing narrative is locked, edited, deleted or restored.</summary>
    /// <param name="createdBy">The user who wrote the narrative.</param>
    public static async Task EnsureCanChangeAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, Guid userId,
        Guid narrativeId, Guid createdBy, NarrativeChange change, CancellationToken cancellationToken)
    {
        var allLinks = await db.NarrativeLinks
            .AsNoTracking()
            .Where(l => l.NarrativeId == narrativeId)
            .Select(l => new { l.OwnerType, l.OwnerId, l.IsSupplement, l.ReviewStatus })
            .ToListAsync(cancellationToken);

        foreach (var other in allLinks.Where(l => l.OwnerType != NarrativeOwnerTypes.Incident))
            await EnsureMayWriteOwnerRecordAsync(db, currentUser, other.OwnerType, other.OwnerId, cancellationToken);

        // The statement of a sworn affidavit is locked (post-MVP item 12, PR 2): no edit, no lock and no delete, whoever asks.
        await EnsureNotSwornAffidavitAsync(db, narrativeId, cancellationToken);

        foreach (var link in allLinks.Where(l => l.OwnerType == NarrativeOwnerTypes.Incident))
        {
            var incident = await LoadIncidentStateAsync(db, link.OwnerId, cancellationToken);
            if (incident is null)
            {
                if (link.IsSupplement)
                    EnsureSupplementReviewAllowsChange(link.ReviewStatus);
                continue;
            }

            IncidentNarrativeRules.EnsureCanChange(incident.Status, link.IsSupplement);

            // A deleted incident is read-only on its page: its narratives may be deleted or restored with it (as
            // IncidentNarrativeRules intends), but not edited.
            if (incident.IsDeleted && change == NarrativeChange.Edit)
                throw new DomainException("incident.narrative.deleted", "This incident has been deleted, so its narratives can't be edited.");

            if (link.IsSupplement)
                EnsureSupplementReviewAllowsChange(link.ReviewStatus);

            // Past the rule above, a narrative on a closed report is a supplement, written only as one.
            if (incident.Status != RecordStatus.Closed && await MayEditReportAsync(db, currentUser, link.OwnerId, cancellationToken))
                continue;

            if (change == NarrativeChange.Remove)
                throw incident.Status == RecordStatus.Closed
                    ? new DomainException(
                        "incident.supplement.remove",
                        "Supplements on a closed report can't be deleted or restored. Ask a supervisor to reopen the report.")
                    : NotEditingTheReport(removing: true);

            // A supplement writer changes what they wrote: the case's workers any narrative of theirs (as the case page always
            // let them), the others only their supplements, since the report's own text is its editors'.
            var choice = await SupplementWriting.ChoiceAsync(db, incident.AgencyId, cancellationToken);
            var way = await SupplementWriting.WayAsync(db, currentUser, userId, link.OwnerId, choice, cancellationToken);
            if (way == SupplementWriting.Way.None || (way != SupplementWriting.Way.Case && !link.IsSupplement))
                throw incident.Status == RecordStatus.Closed ? NotASupplementWriter(choice, incident.Status) : NotEditingTheReport();

            if (createdBy != userId)
                throw new DomainException(
                    "incident.supplement.author",
                    link.IsSupplement
                        ? "Only the user who wrote this supplement can change it."
                        : "Only the user who wrote this narrative can change it.");
        }
    }

    /// <summary>
    /// Refuses a change to the narrative that is the statement of a sworn affidavit (post-MVP item 12, PR 2): what was sworn to stays
    /// as it was signed, and a correction is a new affidavit that replaces it. A deleted affidavit's row still says so.
    /// </summary>
    public static async Task EnsureNotSwornAffidavitAsync(IApplicationDbContext db, Guid narrativeId, CancellationToken cancellationToken)
    {
        var affidavit = await db.ArrestAffidavits.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .FirstOrDefaultAsync(a => a.NarrativeId == narrativeId, cancellationToken);
        affidavit?.EnsureNotSworn();
    }

    /// <summary>
    /// Refuses the restore of an affidavit's statement where another affidavit was started since to replace the same sworn one: two would
    /// correct it, and nothing would say which counts.
    /// </summary>
    public static async Task EnsureReplacesAloneAsync(IApplicationDbContext db, Guid narrativeId, CancellationToken cancellationToken)
    {
        var replaced = await db.ArrestAffidavits.AsNoTracking().Where(a => a.NarrativeId == narrativeId).Select(a => a.ReplacesAffidavitId).FirstOrDefaultAsync(cancellationToken);
        if (replaced is not { } id)
            return;
        var others = db.ArrestAffidavits.AsNoTracking().Where(a => a.ReplacesAffidavitId == id && a.NarrativeId != narrativeId).Select(a => a.NarrativeId);
        if (await db.Narratives.AsNoTracking().AnyAsync(n => others.Contains(n.Id), cancellationToken))
            throw new DomainException(Domain.Entities.ArrestAffidavit.CodePrefix + "replaces.already", "Another affidavit was written since to replace the same one, so this one can't be restored.");
    }

    /// <summary>
    /// Before an affidavit is started, printed or marked on an arrest: the caller may edit arrests at a scope that covers it, and the
    /// arrest is not closed, archived, void or deleted. Its review does not matter (the affidavit never waits for the report).
    /// </summary>
    public static Task EnsureMayWriteArrestAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, Guid arrestId, CancellationToken cancellationToken) =>
        EnsureMayWriteOwnerRecordAsync(db, currentUser, NarrativeOwnerTypes.Arrest, arrestId, cancellationToken);

    /// <summary>Before renewing a narrative's edit lock: refused if the narrative is a Pending or Approved supplement.</summary>
    public static async Task EnsureSupplementNotFrozenAsync(
        IApplicationDbContext db, Guid narrativeId, CancellationToken cancellationToken)
    {
        var statuses = await db.NarrativeLinks
            .AsNoTracking()
            .Where(l => l.NarrativeId == narrativeId && l.OwnerType == NarrativeOwnerTypes.Incident && l.IsSupplement)
            .Select(l => l.ReviewStatus)
            .ToListAsync(cancellationToken);

        foreach (var status in statuses)
            EnsureSupplementReviewAllowsChange(status);
    }

    private static void EnsureSupplementReviewAllowsChange(string reviewStatus)
    {
        if (reviewStatus == ReviewStatuses.Pending)
            throw new DomainException(
                "supplement.review.pending",
                "This supplement is waiting for review, so it can't be changed. Its author can withdraw the submission.");
        if (reviewStatus == ReviewStatuses.Approved)
            throw new DomainException(
                "incident.supplement.approved",
                "This supplement is approved, so it can't be changed. Write a new supplement to add to it or correct it.");
    }

    /// <summary>
    /// The incident page's way: the caller may edit the incident, as editing the report on that page requires: they hold
    /// <see cref="Permissions.IncidentWrite"/> at a scope that covers it (roadmap 1.3, PR 5).
    /// </summary>
    private static Task<bool> MayEditReportAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, Guid incidentId, CancellationToken cancellationToken) =>
        RecordScopeCheck.HoldsForAsync(db, currentUser, Permissions.IncidentWrite, RecordTarget.Incident(incidentId), cancellationToken);

    /// <summary>A permission refusal (a 403), as the incident page's own lock refuses a role without <see cref="Permissions.IncidentWrite"/>.</summary>
    private static UnauthorizedAccessException NotEditingTheReport(bool removing = false) => new(removing
        ? "Deleting or restoring this report's narratives needs permission to edit incidents."
        : "Changing this report's narratives needs permission to edit incidents, or, for a supplement you wrote, to write supplements on it.");

    /// <summary>The agency's choice leaves the user out (<see cref="SupplementWriting"/>): a 422 in the choice's own words.</summary>
    private static DomainException NotASupplementWriter(string choice, RecordStatus status) =>
        new(SupplementWriting.RefusalCode(choice), SupplementWriting.WhoMayWrite(choice, status));

    /// <summary>
    /// Before an incident is closed: no narrative of the report itself may be open for editing,
    /// or its author's save would be refused once the report is closed and their text lost.
    /// Supplements stay editable after the close, so they don't block it. A lock past the
    /// narrative lock timeout of the agency that took it counts as free, as everywhere else. The
    /// refusal gives the title as <paramref name="currentUser"/> is shown it (roadmap 1.27).
    /// </summary>
    public static async Task EnsureNoReportNarrativeBeingEditedAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, Guid incidentId, CancellationToken cancellationToken)
    {
        var locked = await (
                from link in db.NarrativeLinks.AsNoTracking()
                where link.OwnerType == NarrativeOwnerTypes.Incident && link.OwnerId == incidentId && !link.IsSupplement
                join narrative in db.Narratives.AsNoTracking() on link.NarrativeId equals narrative.Id
                where narrative.LockedByUserId != null && narrative.LockedAtUtc != null
                select new { narrative.Id, narrative.Title, narrative.LockedAtUtc, narrative.LockedByAgencyId })
            .ToListAsync(cancellationToken);

        foreach (var n in locked)
        {
            var timeout = n.LockedByAgencyId is { } agencyId
                ? await LockTimeoutResolver.ResolveAsync(
                    db, agencyId,
                    ConfigurationKeys.NarrativeLockTimeoutSeconds,
                    ConfigurationKeys.DefaultNarrativeLockTimeoutSeconds,
                    cancellationToken)
                : TimeSpan.FromSeconds(ConfigurationKeys.DefaultNarrativeLockTimeoutSeconds);

            if (n.LockedAtUtc!.Value + timeout > DateTime.UtcNow)
            {
                var title = await ScreenPseudonyms.TitleAsync(db, currentUser, n.Id, n.Title, cancellationToken);
                throw new DomainException(
                    "incident.close.narrative-being-edited",
                    $"The narrative \"{title}\" is being edited. Save or cancel it, then close the report.");
            }
        }
    }

    private static Task<IncidentState?> LoadIncidentStateAsync(
        IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken) =>
        db.Incidents
            .AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(i => i.Id == incidentId)
            .Select(i => new IncidentState(i.Status, i.IsDeleted, i.AgencyId))
            .FirstOrDefaultAsync(cancellationToken);

    private sealed record IncidentState(RecordStatus Status, bool IsDeleted, Guid AgencyId);

    /// <summary>
    /// An arrest's or citation's narratives change only as its page changes them, in edit mode: by a user who may edit
    /// that kind of record (<see cref="Permissions.ArrestWrite"/>, <see cref="Permissions.CitationWrite"/>, which taking
    /// the record's lock needs), and only while the record could be edited, so not once it is closed, archived, void
    /// or deleted. A record the caller cannot see is left to the caller's own access check.
    /// </summary>
    private static async Task EnsureMayWriteOwnerRecordAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, string ownerType, Guid ownerId, CancellationToken cancellationToken)
    {
        var (what, permission) = ownerType switch
        {
            NarrativeOwnerTypes.Arrest => ("arrest", Permissions.ArrestWrite),
            NarrativeOwnerTypes.Citation => ("citation", Permissions.CitationWrite),
            _ => (null, null),
        };
        if (what is null || permission is null)
            return;

        // At a scope that covers the record (roadmap 1.3, PR 5).
        if (!await RecordScopeCheck.HoldsForAsync(db, currentUser, permission, RecordTarget.Owner(ownerType, ownerId), cancellationToken))
            throw new UnauthorizedAccessException($"Changing this {what}'s narratives needs permission to edit {what}s.");

        var state = ownerType == NarrativeOwnerTypes.Arrest
            ? await db.Arrests.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(a => a.Id == ownerId).Select(a => new OwnerState(a.Status, a.IsDeleted)).FirstOrDefaultAsync(cancellationToken)
            : await db.Citations.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(c => c.Id == ownerId).Select(c => new OwnerState(c.Status, c.IsDeleted)).FirstOrDefaultAsync(cancellationToken);
        if (state is null)
            return;

        if (state.IsDeleted)
            throw new DomainException($"{what}.narrative.deleted", $"This {what} has been deleted, so its narratives can't be changed.");

        if (state.Status is RecordStatus.Closed or RecordStatus.Archived or RecordStatus.Voided)
            throw new DomainException(
                $"{what}.narrative.{state.Status.ToString().ToLowerInvariant()}",
                $"This {what} is {(state.Status == RecordStatus.Voided ? "void" : state.Status.ToString().ToLowerInvariant())}, so its narratives can't be changed.");
    }

    private sealed record OwnerState(RecordStatus Status, bool IsDeleted);
}

/// <summary>What a command does to an existing narrative, for <see cref="IncidentNarrativeGuard.EnsureCanChangeAsync"/>.</summary>
public enum NarrativeChange
{
    /// <summary>Lock it, take its lock over, or edit it.</summary>
    Edit,

    /// <summary>Delete or restore it.</summary>
    Remove,
}
