using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Audit;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// The pending-review freeze and contributor tracking for arrest reports (roadmap 1.1 PR 7, "Arrests" in
/// <c>Documents/specs/1.1-report-approval.md</c>), enforced once at save time as <see cref="IncidentReviewFreeze"/> is for
/// incidents: most commands that change what an arrest keeps beside it (charges, people, property, narratives, photos,
/// attached files) never load the arrest.
/// <list type="bullet">
/// <item>A save that changes an arrest, or what it keeps beside it, while it waits for review is refused
/// (<c>arrest.review.pending</c>), except the review transition itself.</item>
/// <item>A change to an approved arrest's content is refused unless the acting user holds an open amendment of it
/// (<c>arrest.amendment.required</c>, the owner's ruling on #501), and is noted on the amendment: where the agency
/// reviews arrest reports and requires re-approval after a change (<c>ReportAmendmentMode</c>), an open arrest goes back
/// for approval (Amended).</item>
/// <item>The acting user is recorded as a contributor to each arrest whose content the save changes, whatever the
/// agency's setting, so an arrest reviewed later knows its writers.</item>
/// </list>
/// Exempt: saves with no signed-in user (backfills, rebuilds, lock cleanup) and the saves listed in
/// <see cref="ReviewFreezeExemptions"/> (a name merge relinks an arrest without changing what it says). Linking an
/// incident, finalizing, closing, deleting or moving the arrest to another unit is frozen while pending but is not
/// authorship.
/// </summary>
internal static class ArrestReviewFreeze
{
    /// <summary>
    /// The entity types kept beside an arrest that <see cref="ApplyAsync"/> handles. A test checks the EF model's
    /// arrest-owned types against it; keep the two in step.
    /// </summary>
    internal static readonly IReadOnlyList<Type> CoveredChildTypes =
    [
        typeof(ArrestChargeLink), typeof(ArrestNameSnapshot), typeof(IncidentArrestLink), typeof(InvolvementLink),
        typeof(NarrativeLink), typeof(Narrative), typeof(MugshotLink),
        typeof(PropertyInvolvementDrug), typeof(PropertyReportItemNumber), typeof(ReportVehicleNumber), typeof(Attachment),
        typeof(OfficerOfRecord),
    ];

    private static readonly HashSet<Type> ReviewTransitionEvents =
    [
        typeof(ArrestReviewSubmittedDomainEvent), typeof(ArrestReviewApprovedDomainEvent),
        typeof(ArrestReviewReturnedDomainEvent), typeof(ArrestReviewWithdrawnDomainEvent),
    ];

    private static readonly HashSet<Type> StatusChangeEvents =
    [
        typeof(LifecycleStatusChangedDomainEvent<Arrest>), typeof(ArrestFinalizedDomainEvent),
        typeof(ArrestSoftDeletedDomainEvent), typeof(ArrestRestoredDomainEvent),
        typeof(LockAcquiredDomainEvent<Arrest>), typeof(LockReleasedDomainEvent<Arrest>), typeof(LockOverriddenDomainEvent<Arrest>),
        // Moving the arrest to another unit (roadmap 1.3) is routing, not authorship.
        typeof(RecordOwningUnitChangedDomainEvent),
    ];

    /// <summary>
    /// The save moves the arrest through its review (a submission, withdrawal, approval or return): the review's step, not
    /// a change to what the arrest says, so its actor becomes neither an author nor, for "My recent work", one who changed it.
    /// </summary>
    internal static bool IsReviewTransition(Arrest arrest) =>
        arrest.DomainEvents.Any(e => ReviewTransitionEvents.Contains(e.GetType()));

    /// <summary>The save only moves the arrest's status, finality or unit (and its lock), changing nothing it says.</summary>
    private static bool IsStatusChangeOnly(Arrest arrest) =>
        arrest.DomainEvents.Count > 0 &&
        arrest.DomainEvents.Any(e => e is LifecycleStatusChangedDomainEvent<Arrest> or ArrestFinalizedDomainEvent
                                     or ArrestSoftDeletedDomainEvent or ArrestRestoredDomainEvent or RecordOwningUnitChangedDomainEvent) &&
        arrest.DomainEvents.All(e => StatusChangeEvents.Contains(e.GetType()));

    public static async Task ApplyAsync(AppDbContext db, Guid? actorUserId, string? exemption, CancellationToken cancellationToken)
    {
        if (actorUserId is not { } actor || exemption is not null)
            return;

        var content = new HashSet<Guid>();
        var links = new HashSet<Guid>();
        var transitions = new HashSet<Guid>();
        var changedNarratives = new HashSet<Guid>();
        var sameNarratives = new HashSet<Guid>();
        var drugInvolvements = new HashSet<Guid>();
        var narrativeLinks = new List<(Guid NarrativeId, Guid ArrestId)>();

        foreach (var entry in db.ChangeTracker.Entries()
                     .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            switch (entry.Entity)
            {
                case Arrest arrest when entry.State != EntityState.Added:
                    var asAggregate = db.Entry<AggregateRoot>(arrest);
                    if (IsReviewTransition(arrest))
                        transitions.Add(arrest.Id);
                    else if (IsStatusChangeOnly(arrest))
                        links.Add(arrest.Id);
                    // Taking or releasing the lock (and opening an amendment of the approved report with it), or another
                    // record's write holding this one as it read it, says nothing.
                    else if (!AuditInterceptor.IsLockOnlyChange(asAggregate, e => e is ArrestAmendmentStartedDomainEvent)
                             && !AuditInterceptor.IsConcurrencyOnlyChange(asAggregate))
                        content.Add(arrest.Id);
                    break;

                case ArrestChargeLink charge:
                    content.Add(charge.ArrestId);
                    break;

                case ArrestNameSnapshot snapshot:
                    content.Add(snapshot.ArrestId);
                    break;

                // Linking an incident from either side: frozen while the arrest waits, but not a change to what it says.
                // Whether the incident reports the arrest as its arrestee is the arrest's NIBRS data, written under the
                // arrest's edit rules: a change to it is.
                case IncidentArrestLink incidentLink:
                    if (entry.State == EntityState.Modified && entry.Property(nameof(IncidentArrestLink.ReportAsArrestee)).IsModified)
                        content.Add(incidentLink.ArrestId);
                    else
                        links.Add(incidentLink.ArrestId);
                    break;

                case InvolvementLink involvement when involvement.OwnerType == InvolvementOwnerTypes.Arrest:
                    content.Add(involvement.OwnerId);
                    break;

                case PropertyInvolvementDrug drug:
                    drugInvolvements.Add(drug.PropertyInvolvementId);
                    break;

                case PropertyReportItemNumber number when number.OwnerType == InvolvementOwnerTypes.Arrest:
                    content.Add(number.OwnerId);
                    break;

                case ReportVehicleNumber vehicleNumber when vehicleNumber.OwnerType == InvolvementOwnerTypes.Arrest:
                    content.Add(vehicleNumber.OwnerId);
                    break;

                // Decided below: the link of an affidavit's statement is no part of the report.
                case NarrativeLink narrativeLink when narrativeLink.OwnerType == NarrativeOwnerTypes.Arrest:
                    narrativeLinks.Add((narrativeLink.NarrativeId, narrativeLink.OwnerId));
                    break;

                case Narrative narrative when entry.State != EntityState.Added:
                    var narrativeAsAggregate = db.Entry<AggregateRoot>(narrative);
                    // Nor does its version moved alone say anything: the arrest is taken off an incident whose pseudonym was
                    // replaced in it (roadmap 1.27), as whoever takes it off writes nothing.
                    if (AuditInterceptor.IsLockOnlyChange(narrativeAsAggregate) || AuditInterceptor.IsConcurrencyOnlyChange(narrativeAsAggregate))
                        sameNarratives.Add(narrative.Id);
                    else
                        changedNarratives.Add(narrative.Id);
                    break;

                case MugshotLink mugshot when mugshot.OwnerType == MugshotOwnerTypes.Arrest:
                    content.Add(mugshot.OwnerId);
                    break;

                // A file on the arrest report (roadmap 1.8, A3): part of what it says, as a photo is.
                case Attachment attachment when attachment.OwnerType == AttachmentOwnerTypes.Arrest:
                    content.Add(attachment.OwnerId);
                    break;

                // The arrest's officers of record (post-MVP item 1; an arrest's are named from its second PR).
                case OfficerOfRecord officer when officer.OwnerType == RestrictableRecordTypes.Arrest:
                    content.Add(officer.OwnerId);
                    break;
            }
        }

        // The probable cause affidavit (post-MVP item 12, PR 2) never waits for the report: the magistrate's clock does not stop for a
        // review, so its statement is written, changed and linked while the arrest waits and after it is approved, as the custody
        // record is. It makes nobody a contributor, and is not part of what a reviewer approves. Every other narrative stays frozen.
        if (narrativeLinks.Count > 0 || changedNarratives.Count > 0 || sameNarratives.Count > 0)
        {
            var asked = narrativeLinks.Select(l => l.NarrativeId).Concat(changedNarratives).Concat(sameNarratives).Distinct().ToList();
            var ofAffidavits = db.ChangeTracker.Entries<ArrestAffidavit>().Select(e => e.Entity.NarrativeId).Where(asked.Contains).ToHashSet();
            ofAffidavits.UnionWith(await db.ArrestAffidavits.AsNoTracking().IgnoreQueryFilters()
                .Where(a => asked.Contains(a.NarrativeId)).Select(a => a.NarrativeId).ToListAsync(cancellationToken));
            content.UnionWith(narrativeLinks.Where(l => !ofAffidavits.Contains(l.NarrativeId)).Select(l => l.ArrestId));
            changedNarratives.ExceptWith(ofAffidavits);
            sameNarratives.ExceptWith(ofAffidavits);
        }

        // A narrative's own row doesn't name its record: its links do.
        if (changedNarratives.Count > 0 || sameNarratives.Count > 0)
        {
            var owners = await db.NarrativeLinks.AsNoTracking().IgnoreQueryFilters()
                .Where(l => (changedNarratives.Contains(l.NarrativeId) || sameNarratives.Contains(l.NarrativeId))
                            && l.OwnerType == NarrativeOwnerTypes.Arrest)
                .Select(l => new { l.NarrativeId, l.OwnerId })
                .ToListAsync(cancellationToken);
            content.UnionWith(owners.Where(o => changedNarratives.Contains(o.NarrativeId)).Select(o => o.OwnerId));
            links.UnionWith(owners.Where(o => sameNarratives.Contains(o.NarrativeId)).Select(o => o.OwnerId));
        }

        if (drugInvolvements.Count > 0)
        {
            content.UnionWith(await db.PropertyInvolvements.AsNoTracking().IgnoreQueryFilters()
                .Where(p => drugInvolvements.Contains(p.Id) && p.OwnerType == InvolvementOwnerTypes.Arrest)
                .Select(p => p.OwnerId)
                .ToListAsync(cancellationToken));
        }

        content.ExceptWith(transitions);
        links.ExceptWith(transitions);
        var touched = content.Union(links).ToList();
        if (touched.Count == 0)
            return;

        var arrests = await db.Arrests.AsNoTracking().IgnoreQueryFilters()
            .Where(a => touched.Contains(a.Id))
            .Select(a => new { a.Id, a.ReviewStatus, a.JurisdictionId, a.AgencyId })
            .ToListAsync(cancellationToken);

        var policies = new Dictionary<Guid, ReportReviewPolicy>();
        foreach (var arrest in arrests)
        {
            // The state before this save: a tracked arrest may already carry this save's change.
            var tracked = db.ChangeTracker.Entries<Arrest>().FirstOrDefault(e => e.Entity.Id == arrest.Id);
            var statusBefore = tracked is null
                ? arrest.ReviewStatus
                : (string)tracked.Property(nameof(Arrest.ReviewStatus)).OriginalValue!;

            if (statusBefore == ReviewStatuses.Pending)
            {
                throw new DomainException(
                    "arrest.review.pending",
                    "This arrest report is waiting for review, so it can't be changed. Its author can withdraw the submission.");
            }

            if (statusBefore == ReviewStatuses.Approved && content.Contains(arrest.Id))
            {
                // Read when the change is saved; sent back only where the agency still reviews arrest reports.
                if (!policies.TryGetValue(arrest.AgencyId, out var policy))
                    policies[arrest.AgencyId] = policy = await Modules.Records.Application.Arrests.Review.ArrestReviewSupport.GetPolicyAsync(db, arrest.AgencyId, cancellationToken);
                var entity = tracked?.Entity ?? await db.Arrests.IgnoreQueryFilters().FirstAsync(a => a.Id == arrest.Id, cancellationToken);
                // Refused without an open amendment (arrest.amendment.required), as for an approved incident report.
                entity.NoteAmendmentChange(actor, policy.ApprovalRequired && policy.AmendmentRequiresReapproval);
            }
        }

        await RecordContributorsAsync(db, actor, arrests.Where(a => content.Contains(a.Id))
            .Select(a => (a.Id, a.JurisdictionId, a.AgencyId)).ToList(), cancellationToken);
    }

    private static async Task RecordContributorsAsync(
        AppDbContext db, Guid actor, IReadOnlyList<(Guid Id, Guid JurisdictionId, Guid AgencyId)> arrests, CancellationToken cancellationToken)
    {
        if (arrests.Count == 0)
            return;

        var ids = arrests.Select(a => a.Id).ToList();
        var existing = await db.ArrestContributors.IgnoreQueryFilters()
            .Where(c => ids.Contains(c.ArrestId) && c.UserId == actor)
            .ToListAsync(cancellationToken);

        var now = DateTime.UtcNow;
        foreach (var (id, jurisdictionId, agencyId) in arrests)
        {
            if (existing.FirstOrDefault(c => c.ArrestId == id) is { } row)
                row.Touch(now);
            else
                db.ArrestContributors.Add(new ArrestContributor(jurisdictionId, agencyId, id, actor, now));
        }
    }
}
