using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Incidents.Review;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.RecordsChecks;

/// <summary>Where a report stands in Records' check after approval (post-MVP item 14).</summary>
public static class RecordsCheckStates
{
    /// <summary>The check does not cover the report: it is off, or the report is not approved, not open or closed, or approved before the check started.</summary>
    public const string NotCovered = "NotCovered";

    /// <summary>Records has not checked the report as it stands: never, or something changed since, or the officer answered.</summary>
    public const string Due = "Due";

    /// <summary>Records sent it back, and nothing has changed and nobody has answered since.</summary>
    public const string WithOfficer = "WithOfficer";

    /// <summary>Records checked it and nothing has changed since.</summary>
    public const string Checked = "Checked";
}

/// <summary>Something that happened to a report and that Records' check counts as a change (decision 3).</summary>
/// <param name="Kind">One of <see cref="RecordsCheckChangeKinds"/>.</param>
/// <param name="Reason">An amendment's reason; null for the other kinds.</param>
public sealed record RecordsCheckChange(string Kind, DateTime AtUtc, Guid? ByUserId, string? Reason);

public static class RecordsCheckChangeKinds
{
    public const string Approved = "Approved";
    public const string SupplementApproved = "SupplementApproved";
    public const string SupplementAdded = "SupplementAdded";
    public const string SupplementChanged = "SupplementChanged";
    public const string Amended = "Amended";
}

/// <summary>One report as Records' check reads it now.</summary>
/// <param name="State">One of <see cref="RecordsCheckStates"/>.</param>
/// <param name="LatestChangeUtc">How far the report's changes go: the basis of a check made now. Null for a report never approved.</param>
/// <param name="Last">Its latest row, if any.</param>
/// <param name="BeingChanged">Somebody holds a live lock on it, so under an amendment: it is not listed and cannot be checked meanwhile.</param>
/// <param name="Changes">Every change it counts, oldest first.</param>
public sealed record RecordsCheckReading(
    string State, DateTime? LatestChangeUtc, IncidentRecordsCheck? Last, bool BeingChanged,
    IReadOnlyList<RecordsCheckChange> Changes, IReadOnlyList<IncidentRecordsCheck> Rows)
{
    /// <summary>The changes later than the latest row looked at: what is new since the last check. All of them when there is no row.</summary>
    public IReadOnlyList<RecordsCheckChange> NewSinceLast =>
        Last is null ? Changes : [.. Changes.Where(c => c.AtUtc > Last.BasisUtc)];
}

/// <summary>
/// The one place that says when an approved incident report is due for Records' check (post-MVP item 14, decision 3,
/// <c>Documents/specs/records-review.md</c>), in two forms kept side by side: a query, for the lists and the marks, and a
/// reading of one report, for its page and the three commands. Nothing is stored about being due: it is worked out from
/// the report, its supplements, its amendments and the rows of <see cref="IncidentRecordsCheck"/>.
/// <para>
/// A report is covered when the check is on, the report is approved, open or closed, and was approved on or after the day
/// the check started. Its latest change is the latest of: its approval; a supplement's approval, or, for a supplement that
/// needs none, when it was added or its text last changed; a change saved in an amendment. It is due when it has no row,
/// when its latest row is the officer's answer, or when its latest change is later than what its latest row looked at. It is
/// with the officer when its latest row sent it back and nothing has changed since.
/// </para>
/// </summary>
public static class RecordsCheckDue
{
    /// <summary>The agency's check as the lists and commands need it: when it starts, and the oldest lock that is still live.</summary>
    /// <param name="FromUtc">The first instant of the day the check starts; null while it is off.</param>
    public sealed record Terms(DateTime? FromUtc, TimeSpan LockTimeout, DateTime UtcNow)
    {
        public bool On => FromUtc is not null;

        /// <summary>A lock taken after this is still held.</summary>
        public DateTime OldestLiveLockUtc => UtcNow - LockTimeout;
    }

    public static async Task<Terms> TermsAsync(IApplicationDbContext db, Guid agencyId, TimeProvider clock, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        return new Terms(
            RecordsReviewSetting.FromUtc(settings),
            LockTimeout.FromConfigValue(settings.Effective(ConfigurationKeys.LockTimeoutSeconds)),
            clock.GetUtcNow().UtcDateTime);
    }

    /// <summary>
    /// Of <paramref name="incidents"/>, the reports the check covers. The caller has already narrowed them to what the user
    /// may see (<c>WhereVisibleTo</c>, a scope, the agency); the soft-delete filter keeps deleted reports out.
    /// </summary>
    public static IQueryable<Incident> Covered(IQueryable<Incident> incidents, DateTime fromUtc) =>
        incidents.Where(i => i.ReviewStatus == ReviewStatuses.Approved
                             && (i.Status == RecordStatus.Open || i.Status == RecordStatus.Closed)
                             && i.ApprovedAtUtc >= fromUtc);

    /// <summary>
    /// The rows that nothing on their report is newer than, apart from a later approval, which the callers compare
    /// against the incident row itself. It depends on the row alone, so the database can work it out once for a list
    /// instead of once per report.
    /// </summary>
    private static IQueryable<IncidentRecordsCheck> WithNothingLater(IApplicationDbContext db) =>
        db.IncidentRecordsChecks.Where(c =>
            !db.NarrativeLinks.Any(l =>
                l.OwnerType == NarrativeOwnerTypes.Incident && l.OwnerId == c.IncidentId && l.IsSupplement
                && db.Narratives.Any(n => n.Id == l.NarrativeId
                    && ((l.ReviewStatus == ReviewStatuses.Approved && l.ApprovedAtUtc > c.BasisUtc)
                        || (l.ReviewStatus == ReviewStatuses.NotRequired && (l.LinkedAtUtc > c.BasisUtc || n.ModifiedAt > c.BasisUtc)))))
            // IncidentAmendment.LatestChangeUtc, in a form the database reads.
            && !db.Incidents.Where(x => x.Id == c.IncidentId).SelectMany(x => x.Amendments).Any(a =>
                (a.LastChangedAtUtc ?? (a.FirstChangedAtUtc == null ? null : (a.EndedAtUtc ?? a.FirstChangedAtUtc))) > c.BasisUtc));

    /// <summary>
    /// The covered reports Records has not checked as they stand (the mark "Not yet checked by Records"): no row settles
    /// them. A row settles its report when it checked it or sent it back, nothing changed later than it looked at, and the
    /// officer has not answered since.
    /// </summary>
    public static IQueryable<Incident> NotChecked(IApplicationDbContext db, IQueryable<Incident> covered)
    {
        var settling = WithNothingLater(db).Where(c =>
            c.Outcome != RecordsCheckOutcomes.Answered
            && !db.IncidentRecordsChecks.Any(a =>
                a.IncidentId == c.IncidentId && a.Outcome == RecordsCheckOutcomes.Answered && a.Id != c.Id && a.AtUtc >= c.AtUtc));
        return covered.Where(i => !settling.Any(c => c.IncidentId == i.Id && c.BasisUtc >= i.ApprovedAtUtc));
    }

    /// <summary>
    /// Records' list "To check": <see cref="NotChecked"/> less the reports somebody is changing right now. A live lock on an
    /// approved report is held under an amendment (the lock is refused without one), whose changes are not finished.
    /// </summary>
    public static IQueryable<Incident> Due(IApplicationDbContext db, IQueryable<Incident> covered, Terms terms)
    {
        var oldestLive = terms.OldestLiveLockUtc;
        return NotChecked(db, covered)
            .Where(i => i.LockedByUserId == null || i.LockedAtUtc == null || i.LockedAtUtc <= oldestLive);
    }

    /// <summary>
    /// The rows that have their report with the officer: the latest row of the report, it sent the report back, and
    /// nothing changed later than it looked at. <see cref="WithOfficer"/> still compares the approval.
    /// </summary>
    public static IQueryable<IncidentRecordsCheck> WaitingRows(IApplicationDbContext db) =>
        WithNothingLater(db).Where(c =>
            c.Outcome == RecordsCheckOutcomes.SentBack
            && !db.IncidentRecordsChecks.Any(a => a.IncidentId == c.IncidentId && a.Id != c.Id && a.AtUtc >= c.AtUtc));

    /// <summary>
    /// The covered reports that are with the officer. A report has at most one waiting row (its latest), so the join
    /// lists each report once; written as a join, not as "a report with such a row", so the database starts from the few
    /// waiting rows instead of reading every report.
    /// </summary>
    public static IQueryable<Incident> WithOfficer(IApplicationDbContext db, IQueryable<Incident> covered) =>
        from c in WaitingRows(db)
        join i in covered on c.IncidentId equals i.Id
        where c.BasisUtc >= i.ApprovedAtUtc
        select i;

    /// <summary>
    /// One report as the check reads it now: the same rule as the queries above, worked out from the report's own rows.
    /// <paramref name="incident"/> is one the caller may see, read through the query filters.
    /// </summary>
    public static async Task<RecordsCheckReading> ReadAsync(
        IApplicationDbContext db, Incident incident, Terms terms, CancellationToken cancellationToken)
    {
        var rows = await db.IncidentRecordsChecks.AsNoTracking()
            .Where(c => c.IncidentId == incident.Id)
            .OrderBy(c => c.AtUtc).ThenBy(c => c.Id)
            .ToListAsync(cancellationToken);
        var changes = await ChangesAsync(db, incident, cancellationToken);
        var latest = changes.Count == 0 ? (DateTime?)null : changes.Max(c => c.AtUtc);
        // The latest row: of two written in the same instant, an answer is the later, as the queries take it.
        var last = rows.Count == 0 ? null
            : rows.OrderBy(c => c.AtUtc).ThenBy(c => c.Outcome == RecordsCheckOutcomes.Answered ? 1 : 0).Last();
        var beingChanged = incident.IsLocked && incident.IsLockActive(terms.LockTimeout);

        var covered = terms.FromUtc is { } from && !incident.IsDeleted
                      && incident.ReviewStatus == ReviewStatuses.Approved
                      && incident.Status is RecordStatus.Open or RecordStatus.Closed
                      && incident.ApprovedAtUtc >= from;
        var state =
            !covered ? RecordsCheckStates.NotCovered
            : last is null || last.Outcome == RecordsCheckOutcomes.Answered || latest > last.BasisUtc ? RecordsCheckStates.Due
            : last.Outcome == RecordsCheckOutcomes.SentBack ? RecordsCheckStates.WithOfficer
            : RecordsCheckStates.Checked;
        return new RecordsCheckReading(state, latest, last, beingChanged, changes, rows);
    }

    /// <summary>Every change of the report that the check counts (decision 3), oldest first.</summary>
    private static async Task<IReadOnlyList<RecordsCheckChange>> ChangesAsync(
        IApplicationDbContext db, Incident incident, CancellationToken cancellationToken)
    {
        var changes = new List<RecordsCheckChange>();
        if (incident.ApprovedAtUtc is { } approved)
            changes.Add(new(RecordsCheckChangeKinds.Approved, approved, incident.ApprovedByUserId, null));

        // The supplements whose narrative still stands: one taken off the report, or deleted, is no change.
        var supplements = await (
            from l in db.NarrativeLinks.AsNoTracking()
            where l.OwnerType == NarrativeOwnerTypes.Incident && l.OwnerId == incident.Id && l.IsSupplement
            join n in db.Narratives.AsNoTracking() on l.NarrativeId equals n.Id
            select new { l.ReviewStatus, l.ApprovedAtUtc, l.ApprovedByUserId, l.LinkedAtUtc, l.LinkedByUserId, n.CreatedAt, n.ModifiedAt, n.ModifiedBy })
            .ToListAsync(cancellationToken);
        foreach (var s in supplements)
        {
            if (s.ReviewStatus == ReviewStatuses.Approved && s.ApprovedAtUtc is { } supplementApproved)
                changes.Add(new(RecordsCheckChangeKinds.SupplementApproved, supplementApproved, s.ApprovedByUserId, null));
            else if (s.ReviewStatus == ReviewStatuses.NotRequired)
            {
                // The save that wrote it stamps its text an instant after its link was made: one act, told once. A later
                // stamp on the text is a change to it (taking its lock does not move the stamp).
                var added = s.CreatedAt > s.LinkedAtUtc ? s.CreatedAt : s.LinkedAtUtc;
                changes.Add(new(RecordsCheckChangeKinds.SupplementAdded, added, s.LinkedByUserId == Guid.Empty ? null : s.LinkedByUserId, null));
                if (s.ModifiedAt is { } modified && modified > added)
                    changes.Add(new(RecordsCheckChangeKinds.SupplementChanged, modified, s.ModifiedBy, null));
            }
        }

        foreach (var amendment in incident.Amendments)
        {
            if (amendment.LatestChangeUtc is { } changed)
                changes.Add(new(RecordsCheckChangeKinds.Amended, changed, amendment.UserId, amendment.Reason));
        }
        return [.. changes.OrderBy(c => c.AtUtc)];
    }

    /// <summary>
    /// The people a report sent back goes to (decision 5), as <c>ReturnedReports</c> names them for a returned report: its
    /// reporting officer, its creator, and whoever submitted the version that was approved.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> OfficersAsync(IApplicationDbContext db, Incident incident, CancellationToken cancellationToken)
    {
        var officers = new HashSet<Guid>(await db.OfficersOfRecord.AsNoTracking()
            .Where(o => o.OwnerType == RestrictableRecordTypes.Incident && o.OwnerId == incident.Id
                        && o.Role == OfficerOfRecordRoles.Reporting && o.UserId != null)
            .Select(o => o.UserId!.Value)
            .ToListAsync(cancellationToken));
        if (incident.CreatedBy != Guid.Empty)
            officers.Add(incident.CreatedBy);
        if (ApprovedSubmitter(incident) is { } submitter)
            officers.Add(submitter);
        return officers;
    }

    /// <summary>Who submitted the version of the report that was last approved.</summary>
    public static Guid? ApprovedSubmitter(Incident incident) =>
        incident.Reviews.Where(r => r.Outcome == ReviewOutcomes.Approved).MaxBy(r => r.DecidedAtUtc)?.SubmittedByUserId;

    /// <summary>
    /// Why <paramref name="userId"/> may not check the report for Records, or null when they may (decision 7): not one of
    /// its writers, not the submitter of its approved version and not its approver, unless the agency allows
    /// self-approval. A writer is its creator, its reporting officer, and anyone who changed it while it was not approved
    /// (<see cref="IncidentContributor.WroteAtUtc"/>); someone who only amended it after approval is not, so Records may
    /// correct a report and then check it (decision 6).
    /// </summary>
    public static async Task<string?> CannotCheckReasonAsync(
        IApplicationDbContext db, Incident incident, Guid userId, CancellationToken cancellationToken)
    {
        var policy = await IncidentReviewSupport.GetPolicyAsync(db, incident.AgencyId, ReportApprovalTypes.Incident, cancellationToken);
        if (policy.AllowsSelfApproval)
            return null;
        if (incident.ApprovedByUserId == userId)
            return ApprovedIt;
        var wrote = incident.CreatedBy == userId
                    || ApprovedSubmitter(incident) == userId
                    || await db.IncidentContributors.AsNoTracking()
                        .AnyAsync(c => c.IncidentId == incident.Id && c.UserId == userId && c.WroteAtUtc != null, cancellationToken)
                    || await db.OfficersOfRecord.AsNoTracking()
                        .AnyAsync(o => o.OwnerType == RestrictableRecordTypes.Incident && o.OwnerId == incident.Id
                                       && o.Role == OfficerOfRecordRoles.Reporting && o.UserId == userId, cancellationToken);
        return wrote ? WroteIt : null;
    }

    /// <summary><see cref="CannotCheckReasonAsync"/> for a page of reports, in three reads.</summary>
    public static async Task<IReadOnlyDictionary<Guid, string>> CannotCheckReasonsAsync(
        IApplicationDbContext db, Guid agencyId, IReadOnlyList<Incident> incidents, Guid userId, CancellationToken cancellationToken)
    {
        var reasons = new Dictionary<Guid, string>();
        if (incidents.Count == 0)
            return reasons;
        var policy = await IncidentReviewSupport.GetPolicyAsync(db, agencyId, ReportApprovalTypes.Incident, cancellationToken);
        if (policy.AllowsSelfApproval)
            return reasons;
        var ids = incidents.Select(i => i.Id).ToList();
        var wrote = (await db.IncidentContributors.AsNoTracking()
            .Where(c => ids.Contains(c.IncidentId) && c.UserId == userId && c.WroteAtUtc != null)
            .Select(c => c.IncidentId).ToListAsync(cancellationToken)).ToHashSet();
        var reporting = (await db.OfficersOfRecord.AsNoTracking()
            .Where(o => o.OwnerType == RestrictableRecordTypes.Incident && ids.Contains(o.OwnerId)
                        && o.Role == OfficerOfRecordRoles.Reporting && o.UserId == userId)
            .Select(o => o.OwnerId).ToListAsync(cancellationToken)).ToHashSet();
        foreach (var incident in incidents)
        {
            if (incident.ApprovedByUserId == userId)
                reasons[incident.Id] = ApprovedIt;
            else if (incident.CreatedBy == userId || ApprovedSubmitter(incident) == userId || wrote.Contains(incident.Id) || reporting.Contains(incident.Id))
                reasons[incident.Id] = WroteIt;
        }
        return reasons;
    }

    private const string ApprovedIt = "You approved this report, so someone else checks it for Records.";
    private const string WroteIt = "You wrote or submitted this report, so someone else checks it for Records.";
}
