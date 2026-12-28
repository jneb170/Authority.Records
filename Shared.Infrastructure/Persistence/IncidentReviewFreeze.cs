using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Audit;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// The pending-review freeze and contributor tracking of roadmap 1.1, enforced once at save time ("The freeze
/// and contributor tracking" in <c>Documents/specs/1.1-report-approval.md</c>). Most commands that change an
/// incident's children never load the incident, so a check in each handler would leak; every save passes here.
/// <list type="bullet">
/// <item>A save that changes an incident report, or one of its children, while the report waits for review is
/// refused (<c>incident.review.pending</c>), except the review transition itself.</item>
/// <item>A save that changes what an approved report says needs the acting user's open amendment on it (1.1 PR 3c,
/// <c>incident.amendment.required</c>); its first change is noted on the amendment ("changed after approval") and,
/// where the agency requires re-approval after an amendment, sends the report back for approval. An approved report's
/// own narratives are fixed even in an amendment (<c>incident.narrative.approved</c>); supplements add to it, and a file
/// may be attached, changed, removed or restored inside one (roadmap 1.8, A3). An
/// exceptional clearance (a case closure clears the report) is a disposition recorded and audited as such, not an
/// amendment.</item>
/// <item>A supplement (1.1 PR 6) is a report of its own: its text is refused a change while it waits for review
/// (<c>supplement.review.pending</c>) and once it is approved (<c>incident.supplement.approved</c>), and whoever changes
/// it is recorded as one of its writers.</item>
/// <item>The acting user is recorded as a contributor to each report whose content the save changes: the
/// contributors since the last approval are among the report's authors, who may not decide its review.</item>
/// <item>A request to reopen a closed report (1.1 PR 8), its decline or its withdrawal is a step of the report's review,
/// as a submission is: no change to what it says, so neither frozen as content nor an amendment of an approved report,
/// and its actor becomes no author. An approval of the request is a reopen, a status change.</item>
/// </list>
/// Exempt: saves with no signed-in user (backfills, rebuilds, lock cleanup) and the saves listed in
/// <see cref="ReviewFreezeExemptions"/>. Linking an arrest or citation counts as a touch (frozen while pending)
/// but not as a change to what the report says.
/// </summary>
internal static class IncidentReviewFreeze
{
    /// <summary>
    /// The child entity types mapped to an incident that <see cref="ApplyAsync"/> handles, each with its own case
    /// below (involvements through their base, <see cref="InvolvementLink"/>). A test checks the EF model against
    /// it; keep the two in step.
    /// </summary>
    internal static readonly IReadOnlyList<Type> CoveredChildTypes =
    [
        typeof(IncidentOffense), typeof(IncidentVictim), typeof(IncidentOffender),
        typeof(IncidentChargeLink), typeof(IncidentArrestLink), typeof(IncidentCitationLink), typeof(Arrest),
        typeof(InvolvementLink), typeof(NarrativeLink), typeof(Narrative),
        typeof(PropertyInvolvementDrug), typeof(PropertyReportItemNumber), typeof(ReportVehicleNumber), typeof(IncidentTexasSexOffense),
        typeof(IncidentTexasPrecursor), typeof(Attachment), typeof(OfficerOfRecord),
        typeof(IncidentFamilyViolence), typeof(IncidentFilledAnswer),
    ];

    private static readonly HashSet<Type> ReviewTransitionEvents =
    [
        typeof(IncidentReviewSubmittedDomainEvent), typeof(IncidentReviewApprovedDomainEvent),
        typeof(IncidentReviewReturnedDomainEvent), typeof(IncidentReviewWithdrawnDomainEvent),
    ];

    /// <summary>
    /// A request to reopen the report (1.1 PR 8) and how it ends. Asking, declining or withdrawing changes nothing the
    /// report says; its approval comes with the reopen, a status change.
    /// </summary>
    internal static readonly HashSet<Type> ReopenRequestEvents =
    [
        typeof(IncidentReopenRequestedDomainEvent), typeof(IncidentReopenRequestApprovedDomainEvent),
        typeof(IncidentReopenRequestDeclinedDomainEvent), typeof(IncidentReopenRequestWithdrawnDomainEvent),
    ];

    private static readonly HashSet<Type> StatusChangeEvents =
    [
        typeof(IncidentReopenRequestApprovedDomainEvent), typeof(IncidentReopenRequestWithdrawnDomainEvent),
        typeof(LifecycleStatusChangedDomainEvent<Incident>), typeof(IncidentReopenedDomainEvent),
        typeof(IncidentVoidedDomainEvent), typeof(IncidentSoftDeletedDomainEvent), typeof(IncidentRestoredDomainEvent),
        typeof(LockAcquiredDomainEvent<Incident>), typeof(LockReleasedDomainEvent<Incident>), typeof(LockOverriddenDomainEvent<Incident>),
        // Moving the report to another unit (roadmap 1.3) is routing, not authorship.
        typeof(RecordOwningUnitChangedDomainEvent),
        // Correcting its number (the owner's ruling of 14 December 2026) is a records act, audited as such, not authorship
        // or an amendment of an approved report.
        typeof(IncidentNumberCorrectedDomainEvent),
    ];

    private static readonly HashSet<Type> LockEvents =
    [
        typeof(LockAcquiredDomainEvent<Incident>), typeof(LockReleasedDomainEvent<Incident>), typeof(LockOverriddenDomainEvent<Incident>),
    ];

    /// <summary>
    /// The incident row's change is an exceptional clearance (and its lock): a disposition a case closure records on
    /// the report, audited by its own event. Content while a review is pending, but no amendment of an approved report.
    /// </summary>
    private static bool IsClearanceOnly(Incident incident) =>
        incident.DomainEvents.Any(e => e is IncidentExceptionalClearanceChangedDomainEvent) &&
        incident.DomainEvents.All(e => e is IncidentExceptionalClearanceChangedDomainEvent || LockEvents.Contains(e.GetType()));

    /// <summary>
    /// The save moves the report through its review (a submission, withdrawal, approval or return, or only a request to
    /// reopen the closed report, its decline or withdrawal: <see cref="IsReopenRequestOnly"/>): the review's step, not
    /// a change to what the report says, so its actor becomes neither an author nor, for "My recent work", one who
    /// changed it (<see cref="UserRecordChangeRecorder"/>).
    /// </summary>
    internal static bool IsReviewTransition(Incident incident) =>
        incident.DomainEvents.Any(e => ReviewTransitionEvents.Contains(e.GetType())) || IsReopenRequestOnly(incident);

    /// <summary>
    /// The save only asks for the report to be reopened, declines or withdraws that request (1.1 PR 8): a step of its
    /// review on a closed report, which changes nothing it says.
    /// </summary>
    internal static bool IsReopenRequestOnly(Incident incident) =>
        incident.DomainEvents.Count > 0 && incident.DomainEvents.All(e => ReopenRequestEvents.Contains(e.GetType()));

    /// <summary>The save only moves the report's status (and its lock), routes it or corrects its number: no change to what it says.</summary>
    private static bool IsStatusChangeOnly(Incident incident) =>
        incident.DomainEvents.Count > 0 &&
        incident.DomainEvents.Any(e => e is LifecycleStatusChangedDomainEvent<Incident> or IncidentReopenedDomainEvent
                                       or IncidentVoidedDomainEvent or IncidentSoftDeletedDomainEvent or IncidentRestoredDomainEvent
                                       or RecordOwningUnitChangedDomainEvent or IncidentNumberCorrectedDomainEvent) &&
        incident.DomainEvents.All(e => StatusChangeEvents.Contains(e.GetType()));

    public static async Task ApplyAsync(AppDbContext db, Guid? actorUserId, string? exemption, CancellationToken cancellationToken)
    {
        if (actorUserId is not { } actor || exemption is not null)
            return;

        var content = new HashSet<Guid>();
        // Of the content, what an amendment covers: everything but a clearance-only change to the incident row.
        var amended = new HashSet<Guid>();
        // Of the content, the report's own narratives, which an approved report never changes.
        var narrativeContent = new HashSet<Guid>();
        var links = new HashSet<Guid>();
        var transitions = new HashSet<Guid>();
        var changedNarratives = new HashSet<Guid>();
        var lockedNarratives = new HashSet<Guid>();
        var heldLockNarratives = new HashSet<Guid>();
        var drugInvolvements = new HashSet<Guid>();
        var removedSupplements = new List<NarrativeLink>();

        foreach (var entry in db.ChangeTracker.Entries()
                     .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            switch (entry.Entity)
            {
                case Incident incident when entry.State != EntityState.Added:
                    if (IsReviewTransition(incident))
                        transitions.Add(incident.Id);
                    else if (IsStatusChangeOnly(incident))
                        // Closing, reopening, archiving, voiding, deleting, re-routing or renumbering the report is a supervisory act, not
                        // authorship: still frozen while pending (the aggregate refuses it first), but the actor
                        // doesn't become an author who may not approve.
                        links.Add(incident.Id);
                    // Taking the lock, and opening an amendment of the approved report with it, changes nothing it says.
                    else if (!AuditInterceptor.IsLockOnlyChange(db.Entry<AggregateRoot>(incident), e => e is IncidentAmendmentStartedDomainEvent))
                    {
                        content.Add(incident.Id);
                        if (!IsClearanceOnly(incident))
                            amended.Add(incident.Id);
                    }
                    break;

                case IncidentOffense or IncidentVictim or IncidentOffender:
                    var segmentOwner = (Guid)entry.Property(nameof(IncidentOffense.IncidentId)).CurrentValue!;
                    content.Add(segmentOwner);
                    amended.Add(segmentOwner);
                    break;

                case IncidentChargeLink charge:
                    content.Add(charge.IncidentId);
                    amended.Add(charge.IncidentId);
                    break;

                // Its officers of record (post-MVP item 1): who wrote and assisted is part of what the report says.
                case OfficerOfRecord officer when officer.OwnerType == RestrictableRecordTypes.Incident:
                    content.Add(officer.OwnerId);
                    amended.Add(officer.OwnerId);
                    break;

                // Texas sexual assault segment lines (roadmap 1.2, DPS segment 9).
                case IncidentTexasSexOffense texasSexOffense:
                    content.Add(texasSexOffense.IncidentId);
                    amended.Add(texasSexOffense.IncidentId);
                    break;

                // Texas drug seizure precursor chemicals (roadmap 1.10N, DPS segment 8): what the report says, with no
                // exemption (D16). The domain's save raises an event that moves the incident's version as well; this case
                // holds for a row changed without one.
                case IncidentTexasPrecursor texasPrecursor:
                    content.Add(texasPrecursor.IncidentId);
                    amended.Add(texasPrecursor.IncidentId);
                    break;

                // Its family violence section (post-MVP item 7), whose victims' rows change only with it. The save raises an event that moves
                // the incident's version as well, as a precursor's does.
                case IncidentFamilyViolence familyViolence:
                    content.Add(familyViolence.IncidentId);
                    amended.Add(familyViolence.IncidentId);
                    break;

                // Which of its state answers were filled in and are not the officer's own yet (roadmap 4.13, entry by type, E13). The
                // list changes with the entries it names, each a case of its own above, or with the report's type, a change to its
                // row; this case holds for a row changed without either.
                case IncidentFilledAnswer filledAnswer:
                    content.Add(filledAnswer.IncidentId);
                    amended.Add(filledAnswer.IncidentId);
                    break;

                case IncidentArrestLink arrestLink:
                    links.Add(arrestLink.IncidentId);
                    break;

                case IncidentCitationLink citationLink:
                    links.Add(citationLink.IncidentId);
                    break;

                case Arrest when entry.State == EntityState.Modified:
                    // The arrest page's primary incident is a link to that incident, old and new.
                    var primary = entry.Property(nameof(Arrest.PrimaryIncidentId));
                    if (primary.IsModified)
                    {
                        if (primary.OriginalValue is Guid before) links.Add(before);
                        if (primary.CurrentValue is Guid after) links.Add(after);
                    }
                    break;

                case InvolvementLink involvement when involvement.OwnerType == InvolvementOwnerTypes.Incident:
                    content.Add(involvement.OwnerId);
                    amended.Add(involvement.OwnerId);
                    break;

                // Property on the report (roadmap 1.10). A drug-line change marks its involvement changed
                // today, but the line finds its report through the involvement all the same, so a save
                // that touches only the line can never slip past.
                case PropertyInvolvementDrug drug:
                    drugInvolvements.Add(drug.PropertyInvolvementId);
                    break;

                case PropertyReportItemNumber number when number.OwnerType == InvolvementOwnerTypes.Incident:
                    content.Add(number.OwnerId);
                    amended.Add(number.OwnerId);
                    break;

                // A vehicle on the report (roadmap 1.9, D14): its number register, as the property item numbers.
                case ReportVehicleNumber vehicleNumber when vehicleNumber.OwnerType == InvolvementOwnerTypes.Incident:
                    content.Add(vehicleNumber.OwnerId);
                    amended.Add(vehicleNumber.OwnerId);
                    break;

                // A file on the report (roadmap 1.8, A3): part of what it says, as a narrative is (D2), but unlike the report's own
                // narratives one may be added, changed, removed or restored on an approved report inside the user's amendment.
                case Attachment attachment when attachment.OwnerType == AttachmentOwnerTypes.Incident:
                    content.Add(attachment.OwnerId);
                    amended.Add(attachment.OwnerId);
                    break;

                // A supplement taken off its report: as a change to its text (1.1 PR 6).
                case NarrativeLink { IsSupplement: true } supplementLink when entry.State == EntityState.Deleted:
                    removedSupplements.Add(supplementLink);
                    break;

                case NarrativeLink narrativeLink when narrativeLink.OwnerType == NarrativeOwnerTypes.Incident && !narrativeLink.IsSupplement:
                    content.Add(narrativeLink.OwnerId);
                    narrativeContent.Add(narrativeLink.OwnerId);
                    break;

                case Narrative narrative when entry.State != EntityState.Added:
                    // Taking or releasing a narrative's lock is not a change to what the report says: frozen while
                    // pending, but not counted as authorship, as for the incident row itself.
                    if (AuditInterceptor.IsLockOnlyChange(db.Entry<AggregateRoot>(narrative)))
                    {
                        lockedNarratives.Add(narrative.Id);
                        // Acquiring, renewing or taking over a lock (never releasing one) also contends with a
                        // supplement's submission so a concurrent submit and lock cannot both land.
                        if (narrative.IsLocked)
                            heldLockNarratives.Add(narrative.Id);
                    }
                    else
                    {
                        changedNarratives.Add(narrative.Id);
                    }
                    break;
            }
        }

        // A narrative's own row doesn't name its report: its links do. Supplements are reports of their own.
        if (changedNarratives.Count > 0 || lockedNarratives.Count > 0)
        {
            var owners = await db.NarrativeLinks.AsNoTracking().IgnoreQueryFilters()
                .Where(l => (changedNarratives.Contains(l.NarrativeId) || lockedNarratives.Contains(l.NarrativeId))
                            && l.OwnerType == NarrativeOwnerTypes.Incident && !l.IsSupplement)
                .Select(l => new { l.NarrativeId, l.OwnerId })
                .ToListAsync(cancellationToken);
            var narrativeOwners = owners.Where(o => changedNarratives.Contains(o.NarrativeId)).Select(o => o.OwnerId).ToList();
            content.UnionWith(narrativeOwners);
            narrativeContent.UnionWith(narrativeOwners);
            links.UnionWith(owners.Where(o => lockedNarratives.Contains(o.NarrativeId)).Select(o => o.OwnerId));
        }

        // Supplements are reports of their own (1.1 PR 6): their text and edit locks are fixed while they wait for
        // review and once they are approved, and whoever changes their text is one of their writers.
        if (changedNarratives.Count > 0 || heldLockNarratives.Count > 0 || removedSupplements.Count > 0)
            await ApplySupplementRulesAsync(db, actor, changedNarratives, heldLockNarratives, removedSupplements, cancellationToken);

        if (drugInvolvements.Count > 0)
        {
            var drugOwners = await db.PropertyInvolvements.AsNoTracking().IgnoreQueryFilters()
                .Where(p => drugInvolvements.Contains(p.Id) && p.OwnerType == InvolvementOwnerTypes.Incident)
                .Select(p => p.OwnerId)
                .ToListAsync(cancellationToken);
            content.UnionWith(drugOwners);
            amended.UnionWith(drugOwners);
        }

        content.ExceptWith(transitions);
        amended.ExceptWith(transitions);
        narrativeContent.ExceptWith(transitions);
        links.ExceptWith(transitions);
        var touched = content.Union(links).ToList();
        if (touched.Count == 0)
            return;

        var incidents = await db.Incidents.AsNoTracking().IgnoreQueryFilters()
            .Where(i => touched.Contains(i.Id))
            .Select(i => new
            {
                i.Id, i.ReviewStatus, i.JurisdictionId, i.AgencyId,
                // The actor changed the report in an amendment since its last approval (post-MVP item 14, below).
                AmendedByActor = i.Amendments.Any(a => a.UserId == actor && a.FirstChangedAtUtc != null && a.FirstChangedAtUtc >= i.ApprovedAtUtc),
            })
            .ToListAsync(cancellationToken);

        // The reports changed by one of their writers: not approved when the change was saved. A change to an approved report
        // is its amender's, and so is what the amender goes on to change once their amendment sent the report back for approval
        // (post-MVP item 14: who amended a report may check it for Records, who wrote it may not).
        var written = new HashSet<Guid>();
        foreach (var incident in incidents)
        {
            // The state before this save: a tracked incident may already carry this save's change.
            var tracked = db.ChangeTracker.Entries<Incident>().FirstOrDefault(e => e.Entity.Id == incident.Id);
            var statusBefore = tracked is null
                ? incident.ReviewStatus
                : (string)tracked.Property(nameof(Incident.ReviewStatus)).OriginalValue!;
            if (statusBefore != ReviewStatuses.Approved && !(statusBefore == ReviewStatuses.Amended && incident.AmendedByActor))
                written.Add(incident.Id);

            if (statusBefore == ReviewStatuses.Pending)
            {
                throw new DomainException(
                    "incident.review.pending",
                    "This report is waiting for review, so it can't be changed. Its author can withdraw the submission.");
            }

            // The narratives approved with the report stay as approved, also once an amendment has sent it back for
            // approval (Amended): supplements add to them.
            if (statusBefore is ReviewStatuses.Approved or ReviewStatuses.Amended && narrativeContent.Contains(incident.Id))
            {
                throw new DomainException(
                    "incident.narrative.approved",
                    "This report is approved, so its narratives are fixed. Add a supplement to the case instead.");
            }

            // An amended report is back in review, edited as a reopened one is until it is approved again.
            if (statusBefore == ReviewStatuses.Approved && amended.Contains(incident.Id))
                await NoteAmendmentAsync(db, actor, incident.Id, incident.AgencyId, tracked?.Entity, cancellationToken);
        }

        await RecordContributorsAsync(db, actor, incidents.Where(i => content.Contains(i.Id))
            .Select(i => (i.Id, i.JurisdictionId, i.AgencyId, written.Contains(i.Id))).ToList(), cancellationToken);
    }

    /// <summary>
    /// A save that changes, deletes or restores a supplement's text, acquires/renews/takes over its edit lock, or takes
    /// the supplement off its report: refused while it waits for review or once it is approved, read from its link (the
    /// aggregate, never a read model); otherwise a text change records the actor as one of its writers, and the link's
    /// concurrency token takes part in the save so a concurrent submission cannot land beside it.
    /// </summary>
    private static async Task ApplySupplementRulesAsync(
        AppDbContext db,
        Guid actor,
        IReadOnlySet<Guid> changedNarratives,
        IReadOnlySet<Guid> heldLockNarratives,
        IReadOnlyList<NarrativeLink> removed,
        CancellationToken cancellationToken)
    {
        foreach (var link in removed)
            link.EnsureSupplementTextMayChange();

        if (changedNarratives.Count == 0 && heldLockNarratives.Count == 0)
            return;

        var checkedNarratives = changedNarratives.Count == 0
            ? heldLockNarratives
            : heldLockNarratives.Count == 0
                ? changedNarratives
                : new HashSet<Guid>(changedNarratives.Concat(heldLockNarratives));

        // Tracked, so the writer recorded here and the concurrency-token touch are saved with the change.
        var supplements = await db.NarrativeLinks.IgnoreQueryFilters()
            .Where(l => checkedNarratives.Contains(l.NarrativeId) && l.IsSupplement)
            .ToListAsync(cancellationToken);
        var now = DateTime.UtcNow;
        foreach (var link in supplements)
        {
            link.EnsureSupplementTextMayChange();
            if (changedNarratives.Contains(link.NarrativeId))
                link.NoteSupplementWriter(actor, now);
            // The link takes part in this save, so a submission committing meanwhile (which moves its token) fails this
            // change or lock, or this save fails the submission, rather than both landing together.
            if (db.Entry(link).State is EntityState.Unchanged or EntityState.Modified)
                db.TouchConcurrencyToken(link);
        }
    }

    /// <summary>
    /// The change to the approved report is made under the actor's open amendment, or refused. Read from the aggregate,
    /// never a read model. The amendment notes its first change, and a change sends the report back for approval where
    /// the agency requires approval and re-approval after an amendment, read when the change is saved.
    /// </summary>
    private static async Task NoteAmendmentAsync(
        AppDbContext db, Guid actor, Guid incidentId, Guid agencyId, Incident? tracked, CancellationToken cancellationToken)
    {
        // Tracked so the amendment's stamp and a move to Amended are saved with this change, and any event is dispatched.
        var incident = tracked ?? await db.Incidents.IgnoreQueryFilters().FirstAsync(i => i.Id == incidentId, cancellationToken);
        var policy = await Modules.Records.Application.Incidents.Review.IncidentReviewSupport.GetPolicyAsync(
            db, agencyId, ReportApprovalTypes.Incident, cancellationToken);
        // Sent back only where the agency still requires approval of incident reports: otherwise nobody would review it.
        incident.NoteAmendmentChange(actor, policy.ApprovalRequired && policy.AmendmentRequiresReapproval);
    }

    private static async Task RecordContributorsAsync(
        AppDbContext db, Guid actor, IReadOnlyList<(Guid Id, Guid JurisdictionId, Guid AgencyId, bool AsWriter)> incidents,
        CancellationToken cancellationToken)
    {
        if (incidents.Count == 0)
            return;

        var ids = incidents.Select(i => i.Id).ToList();
        var existing = await db.IncidentContributors.IgnoreQueryFilters()
            .Where(c => ids.Contains(c.IncidentId) && c.UserId == actor)
            .ToListAsync(cancellationToken);

        var now = DateTime.UtcNow;
        foreach (var (id, jurisdictionId, agencyId, asWriter) in incidents)
        {
            if (existing.FirstOrDefault(c => c.IncidentId == id) is { } row)
                row.Touch(now, asWriter);
            else
                db.IncidentContributors.Add(new IncidentContributor(jurisdictionId, agencyId, id, actor, now, asWriter));
        }
    }
}
