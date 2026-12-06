using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common;

using Modules.Records.Application.Common.Scopes;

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
/// client of the HTTP API is not behind them, so the commands decide. Two pages write an incident's
/// narratives:
/// <list type="bullet">
/// <item>The incident page, while the user edits a draft or open report, which needs
/// <see cref="Permissions.IncidentWrite"/>: adding report narratives, and changing or deleting any
/// narrative. Each narrative's own lock keeps two writers apart, so the guard asks for the permission,
/// not for the incident's lock.</item>
/// <item>The case page, for the case's primary investigator or a holder of
/// <see cref="Permissions.CaseSupervise"/> while the case is open: adding supplements (the only page
/// that does), and changing the narratives they wrote themselves, on an open or closed report. Never
/// a delete.</item>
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

        // A supplement is the case page's, on an open report as on a closed one; a report narrative the incident page's.
        if (asSupplement)
        {
            if (!await WorksTheCaseAsync(db, currentUser, userId, ownerId, cancellationToken))
                throw NotOnTheCase(incident.Status);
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

            // Past the rule above, a narrative on a closed report is a supplement, and only the case page writes there.
            if (incident.Status != RecordStatus.Closed && await MayEditReportAsync(db, currentUser, link.OwnerId, cancellationToken))
                continue;

            if (change == NarrativeChange.Remove)
                throw incident.Status == RecordStatus.Closed
                    ? new DomainException(
                        "incident.supplement.remove",
                        "Supplements on a closed report can't be deleted or restored. Ask a supervisor to reopen the report.")
                    : NotEditingTheReport(removing: true);

            if (!await WorksTheCaseAsync(db, currentUser, userId, link.OwnerId, cancellationToken))
                throw incident.Status == RecordStatus.Closed ? NotOnTheCase(incident.Status) : NotEditingTheReport();

            if (createdBy != userId)
                throw new DomainException(
                    "incident.supplement.author",
                    "Only the user who wrote this narrative can change it from the case page.");
        }
    }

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
        : "Changing this report's narratives needs permission to edit incidents, or, for a narrative you wrote, to work its case.");

    private static DomainException NotOnTheCase(RecordStatus status) => new(
        "incident.supplement.case",
        status == RecordStatus.Closed
            ? "This report is closed. Supplements are written from the case page by the case's primary investigator or a supervisor, while the case is open."
            : "Supplements are written from the case page by the case's primary investigator or a supervisor, while the case is open.");

    /// <summary>
    /// The caller works the incident's case, as the case page requires before it lets anyone write there: the case is
    /// not closed, and the caller holds <see cref="Permissions.CaseSupervise"/>, or is its primary investigator and
    /// holds <see cref="Permissions.CaseWork"/> (an agency can take case work from a role whose user is still assigned).
    /// </summary>
    private static async Task<bool> WorksTheCaseAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, Guid userId, Guid incidentId, CancellationToken cancellationToken)
    {
        // As the case page decides who may write there: a supervisor, or the primary investigator, who works cases. Each
        // permission at a scope that covers the case (roadmap 1.3, PR 5).
        if (!currentUser.HasPermission(Permissions.CaseSupervise) && !currentUser.HasPermission(Permissions.CaseWork))
            return false;

        var cases = await db.Cases
            .AsNoTracking()
            .Where(c => c.IncidentId == incidentId && c.Status != CaseStatus.Closed)
            .Select(c => new { c.Id, c.PrimaryInvestigatorUserId })
            .ToListAsync(cancellationToken);
        foreach (var openCase in cases)
        {
            if (await RecordScopeCheck.HoldsForAsync(db, currentUser, Permissions.CaseSupervise, RecordTarget.Case(openCase.Id), cancellationToken))
                return true;
            if (openCase.PrimaryInvestigatorUserId == userId
                && await RecordScopeCheck.HoldsForAsync(db, currentUser, Permissions.CaseWork, RecordTarget.Case(openCase.Id), cancellationToken))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Before an incident is closed: no narrative of the report itself may be open for editing,
    /// or its author's save would be refused once the report is closed and their text lost.
    /// Supplements stay editable after the close, so they don't block it. A lock past the
    /// narrative lock timeout of the agency that took it counts as free, as everywhere else.
    /// </summary>
    public static async Task EnsureNoReportNarrativeBeingEditedAsync(
        IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken)
    {
        var locked = await (
                from link in db.NarrativeLinks.AsNoTracking()
                where link.OwnerType == NarrativeOwnerTypes.Incident && link.OwnerId == incidentId && !link.IsSupplement
                join narrative in db.Narratives.AsNoTracking() on link.NarrativeId equals narrative.Id
                where narrative.LockedByUserId != null && narrative.LockedAtUtc != null
                select new { narrative.Title, narrative.LockedAtUtc, narrative.LockedByAgencyId })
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
                throw new DomainException(
                    "incident.close.narrative-being-edited",
                    $"The narrative \"{n.Title}\" is being edited. Save or cancel it, then close the report.");
            }
        }
    }

    private static Task<IncidentState?> LoadIncidentStateAsync(
        IApplicationDbContext db, Guid incidentId, CancellationToken cancellationToken) =>
        db.Incidents
            .AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(i => i.Id == incidentId)
            .Select(i => new IncidentState(i.Status, i.IsDeleted))
            .FirstOrDefaultAsync(cancellationToken);

    private sealed record IncidentState(RecordStatus Status, bool IsDeleted);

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
