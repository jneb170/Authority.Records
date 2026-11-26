using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Narratives;

/// <summary>
/// Applies <see cref="IncidentNarrativeRules"/> in the narrative commands (issue #123): adding a
/// narrative to an incident, and taking the lock on, editing, deleting or restoring one that is
/// attached to an incident. A narrative on an arrest or a citation is frozen with its record once that
/// record is closed, archived or void, the states its page cannot be edited in (edit mode needs the
/// record's lock, which those states refuse).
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
            await EnsureOwnerRecordOpenAsync(db, ownerType, ownerId, cancellationToken);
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
        else if (!MayEditReport(currentUser))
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
            .Select(l => new { l.OwnerType, l.OwnerId, l.IsSupplement })
            .ToListAsync(cancellationToken);

        foreach (var other in allLinks.Where(l => l.OwnerType != NarrativeOwnerTypes.Incident))
            await EnsureOwnerRecordOpenAsync(db, other.OwnerType, other.OwnerId, cancellationToken);

        foreach (var link in allLinks.Where(l => l.OwnerType == NarrativeOwnerTypes.Incident))
        {
            var incident = await LoadIncidentStateAsync(db, link.OwnerId, cancellationToken);
            if (incident is null)
                continue;

            IncidentNarrativeRules.EnsureCanChange(incident.Status, link.IsSupplement);

            // Past the rule above, a narrative on a closed report is a supplement, and only the case page writes there.
            if (incident.Status != RecordStatus.Closed && MayEditReport(currentUser))
                continue;

            if (change == NarrativeChange.Remove)
                throw incident.Status == RecordStatus.Closed
                    ? new DomainException(
                        "incident.supplement.remove",
                        "Supplements on a closed report can't be deleted or restored. Ask a supervisor to reopen the report.")
                    : NotEditingTheReport();

            if (!await WorksTheCaseAsync(db, currentUser, userId, link.OwnerId, cancellationToken))
                throw incident.Status == RecordStatus.Closed ? NotOnTheCase(incident.Status) : NotEditingTheReport();

            if (createdBy != userId)
                throw new DomainException(
                    "incident.supplement.author",
                    "Only the user who wrote this narrative can change it from the case page.");
        }
    }

    /// <summary>The incident page's way: the caller may edit incidents, as editing the report on that page requires.</summary>
    private static bool MayEditReport(ICurrentUserContext currentUser) =>
        currentUser.HasPermission(Permissions.IncidentWrite);

    /// <summary>A permission refusal (a 403), as the incident page's own lock refuses a role without <see cref="Permissions.IncidentWrite"/>.</summary>
    private static UnauthorizedAccessException NotEditingTheReport() => new(
        "Changing this report's narratives needs permission to edit incidents, or, for a narrative you wrote, to work its case.");

    private static DomainException NotOnTheCase(RecordStatus status) => new(
        "incident.supplement.case",
        status == RecordStatus.Closed
            ? "This report is closed. Supplements are written from the case page by the case's primary investigator or a supervisor, while the case is open."
            : "Supplements are written from the case page by the case's primary investigator or a supervisor, while the case is open.");

    /// <summary>
    /// The caller works the incident's case, as the case page requires before it lets anyone write there: the case is
    /// not closed, and the caller is its primary investigator or holds <see cref="Permissions.CaseSupervise"/>.
    /// </summary>
    private static async Task<bool> WorksTheCaseAsync(
        IApplicationDbContext db, ICurrentUserContext currentUser, Guid userId, Guid incidentId, CancellationToken cancellationToken)
    {
        var supervises = currentUser.HasPermission(Permissions.CaseSupervise);
        return await db.Cases
            .AsNoTracking()
            .AnyAsync(c =>
                c.IncidentId == incidentId &&
                c.Status != CaseStatus.Closed &&
                (supervises || c.PrimaryInvestigatorUserId == userId),
                cancellationToken);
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
            .Select(i => new IncidentState(i.Status, i.IsDeleted, i.LockedByUserId))
            .FirstOrDefaultAsync(cancellationToken);

    private sealed record IncidentState(RecordStatus Status, bool IsDeleted, Guid? LockedByUserId);

    /// <summary>
    /// An arrest's or citation's narratives change only while the record itself could be edited on its page: not once
    /// it is closed, archived or void. A record the caller cannot see is left to the caller's own access check.
    /// </summary>
    private static async Task EnsureOwnerRecordOpenAsync(
        IApplicationDbContext db, string ownerType, Guid ownerId, CancellationToken cancellationToken)
    {
        RecordStatus? status = ownerType switch
        {
            NarrativeOwnerTypes.Arrest => await db.Arrests.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(a => a.Id == ownerId).Select(a => (RecordStatus?)a.Status).FirstOrDefaultAsync(cancellationToken),
            NarrativeOwnerTypes.Citation => await db.Citations.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(c => c.Id == ownerId).Select(c => (RecordStatus?)c.Status).FirstOrDefaultAsync(cancellationToken),
            _ => null,
        };

        if (status is RecordStatus.Closed or RecordStatus.Archived or RecordStatus.Voided)
        {
            var what = ownerType == NarrativeOwnerTypes.Arrest ? "arrest" : "citation";
            throw new DomainException(
                $"{what}.narrative.{status.Value.ToString().ToLowerInvariant()}",
                $"This {what} is {(status == RecordStatus.Voided ? "void" : status.Value.ToString().ToLowerInvariant())}, so its narratives can't be changed.");
        }
    }
}

/// <summary>What a command does to an existing narrative, for <see cref="IncidentNarrativeGuard.EnsureCanChangeAsync"/>.</summary>
public enum NarrativeChange
{
    /// <summary>Lock it, take its lock over, or edit it.</summary>
    Edit,

    /// <summary>Delete or restore it.</summary>
    Remove,
}
