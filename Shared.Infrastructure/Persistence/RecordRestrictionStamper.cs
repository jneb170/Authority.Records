using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Incidents;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;
using Shared.Infrastructure.Audit;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Keeps record restrictions and access grants current inside the save that changes them (roadmap 1.3, D12 to D14, D20,
/// D21). <see cref="Collect"/> notes, before the save, every incident, arrest, citation and field contact the save touched directly or
/// through a subject (a person on the report or the contact, an arrestee or defendant, a NIBRS offender, a link, a name's date of birth,
/// a merge or relink) and every part a user took in one. <see cref="ApplyAsync"/>, after the save and in its transaction,
/// recomputes the Juvenile flag of each of them, writes an audit row for each flag that turns on or off, and writes the
/// grants: author, contributor (the user saving), and the case's investigator and open-task assignees. If it fails, the
/// save fails, so no record is ever committed visible when it should be restricted.
/// </summary>
/// <remarks>
/// It reads past every query filter (it decides, it never shows) and runs outside the caller's access. A change to the
/// juvenile age or the restricting roles recomputes the agency in the same transaction as the setting.
/// </remarks>
internal static class RecordRestrictionStamper
{
    /// <summary>What a save touched that restrictions or grants depend on.</summary>
    internal sealed class Touched
    {
        public HashSet<Guid> Incidents { get; } = [];
        public HashSet<Guid> Arrests { get; } = [];
        public HashSet<Guid> Citations { get; } = [];
        public HashSet<Guid> FieldContacts { get; } = [];
        public HashSet<Guid> Names { get; } = [];
        public HashSet<Guid> Narratives { get; } = [];

        /// <summary>Every record touched, of each restrictable type.</summary>
        public IEnumerable<Guid> Records => Incidents.Concat(Arrests).Concat(Citations).Concat(FieldContacts);

        /// <summary>Incidents whose case's investigator or tasks changed, or which gained or lost a linked arrest or citation.</summary>
        public HashSet<Guid> CaseIncidents { get; } = [];

        /// <summary>Agencies whose juvenile age or restricting roles changed: every record of theirs is recomputed.</summary>
        public HashSet<Guid> Agencies { get; } = [];

        /// <summary>Records the saving user took part in: (record type, id).</summary>
        public HashSet<(string Type, Guid Id)> Contributed { get; } = [];

        /// <summary>Incidents, arrests, citations and field contacts this save creates.</summary>
        public HashSet<Guid> Created { get; } = [];

        /// <summary>
        /// The owning unit each incident, arrest, citation and field contact this save moved had when the save began (roadmap 1.3, PR 5,
        /// second part): a contributor grant asks whether its user could see the record then, which a unit or division grant
        /// decides by where it was.
        /// </summary>
        public Dictionary<Guid, Guid?> UnitsBefore { get; } = [];

        /// <summary>Notes the record's owning unit before this save when the save changes it.</summary>
        public void NoteUnitBefore(EntityEntry entry, Guid recordId)
        {
            if (entry.State == EntityState.Modified && entry.Property(nameof(IUnitOwned.OwningUnitId)) is { IsModified: true } unit)
                UnitsBefore.TryAdd(recordId, (Guid?)unit.OriginalValue);
        }

        /// <summary>Records whose access list changed (PR 4c): their access-list grants are set to the list.</summary>
        public HashSet<Guid> AccessLists { get; } = [];

        /// <summary>
        /// Records whose marks this save wrote itself, not through this stamper (a court order's: sealed, held, nondisclosure). The names
        /// on them can be closed by it or opened again (D15; 3.3 D18); the records' own flags are left as they were written.
        /// </summary>
        public HashSet<Guid> Marked { get; } = [];

        /// <summary>
        /// Records this save sealed, or whose seal it took off (roadmap 1.20; 3.3 D18): their photographs are no name's any more, or may be
        /// again, and the reports they are linked to count them no more, or do again.
        /// </summary>
        public HashSet<Guid> SealChanged { get; } = [];

        /// <summary>Records whose ledger changed (PR 4c): a list left with no active entry ends.</summary>
        public HashSet<Guid> Ledger { get; } = [];

        /// <summary>True for the rebuild and the backfill: every touched record's access-list grants are set to its list.</summary>
        public bool EveryAccessList { get; set; }

        /// <summary>
        /// Names whose place on a record the save changed or moved (D15): linked, unlinked, relinked by a merge, made a
        /// record's arrestee or defendant or no longer. With the names on every record the save touched, their juvenile-only
        /// rows are worked out again (<see cref="JuvenileOnlyNames"/>).
        /// </summary>
        public HashSet<Guid> NameIds { get; } = [];

        /// <summary>
        /// Names, each in <see cref="NameIds"/> too, that a field contact this transaction disposes of (roadmap 1.17, D20) or a record a court order destroys in it (1.20
        /// PR 7b-4) closed until now, with whose it was and what it carried. Each keeps that as a mark of its own, which closes it as the record did.
        /// </summary>
        public Dictionary<Guid, (Guid JurisdictionId, Guid AgencyId, RecordRestrictions Restrictions)> ClosedByDisposed { get; } = [];

        /// <summary>
        /// The records whose names are worked out again (D15): those the save touched itself, every record of an agency whose
        /// rule changed, and the incidents and arrests linked to them (an arrest's conduct date is its linked incident's date
        /// when earlier); not the other records of a name the save changed. Whether a name is only a juvenile subject rests on
        /// its own places, its own part, date of birth and merges, and on each of its records' facts (date, a linked incident's
        /// date, deletion, agency rule), never on another name on the record, so a change to one person (their date of birth,
        /// a merge) need not work out everyone they appear beside (review: a person with many reports beside many others would
        /// otherwise lock and read a large part of the index on each save of their record).
        /// </summary>
        public HashSet<Guid> SeedRecords { get; } = [];

        public bool Any =>
            Incidents.Count + Arrests.Count + Citations.Count + FieldContacts.Count + Names.Count + Narratives.Count
            + CaseIncidents.Count + Agencies.Count + Contributed.Count + AccessLists.Count + NameIds.Count + Marked.Count > 0;

        /// <summary>The name ids <paramref name="entry"/>'s <paramref name="property"/> holds now and held when it was read.</summary>
        public void AddNameIds(EntityEntry entry, string property)
        {
            var member = entry.Property(property);
            if (member.CurrentValue is Guid now && now != Guid.Empty)
                NameIds.Add(now);
            if (entry.State != EntityState.Added && member.OriginalValue is Guid before && before != Guid.Empty)
                NameIds.Add(before);
        }

        public void Add(string? ownerType, Guid ownerId, bool contributed)
        {
            switch (ownerType)
            {
                case RestrictableRecordTypes.Incident: Incidents.Add(ownerId); break;
                case RestrictableRecordTypes.Arrest: Arrests.Add(ownerId); break;
                case RestrictableRecordTypes.Citation: Citations.Add(ownerId); break;
                case RestrictableRecordTypes.FieldContact: FieldContacts.Add(ownerId); break;
                default: return;
            }
            if (contributed)
                Contributed.Add((ownerType!, ownerId));
        }
    }

    private static readonly HashSet<string> RecomputingKeys =
        [ConfigurationKeys.AdultCriminalAge, ConfigurationKeys.JuvenileRestrictionRoles, ConfigurationKeys.FieldContactJuvenileRestrictionRoles, ConfigurationKeys.AgencyState];

    /// <summary>
    /// Opening a record for editing is not taking part in it (D20's contributor is someone who changed the report): a
    /// save that only takes, renews, releases or takes over the record's lock, or opens an amendment with it, writes no
    /// contributor grant, so whoever pressed Modify and changed nothing does not keep the record once it is restricted.
    /// The same test the audit uses for "Modified by" (<see cref="AuditInterceptor.IsLockOnlyChange(EntityEntry{AggregateRoot})"/>).
    /// </summary>
    private static bool OnlyTakesTheLock(DbContext db, EntityEntry entry, AggregateRoot record) =>
        entry.State == EntityState.Modified
        && AuditInterceptor.IsLockOnlyChange(db.Entry(record), AuditInterceptor.IsAmendmentStart);

    /// <summary>
    /// A save that only holds a citation or an arrest as it was read, for a stop tied to it (<c>TouchConcurrencyToken</c>, roadmap 1.17
    /// PR 5), is no part in it either: a stop tied and untied again would leave whoever did it past the record's later restrictions.
    /// A change beside the record's row (its charges, its vehicle) moves the content version too, and is.
    /// </summary>
    private static bool OnlyHoldsTheRecord(DbContext db, EntityEntry entry, AggregateRoot record) =>
        entry.State == EntityState.Modified
        && !entry.Property(nameof(IContentVersioned.ContentVersion)).IsModified
        && AuditInterceptor.IsConcurrencyOnlyChange(db.Entry(record));

    /// <summary>Notes what the pending save touches. Call before the save, while the entries still have their states.</summary>
    public static Touched Collect(DbContext db, bool hasUser)
    {
        var touched = new Touched();
        foreach (var entry in db.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
                continue;
            switch (entry.Entity)
            {
                case Incident incident:
                    touched.Add(RestrictableRecordTypes.Incident, incident.Id, hasUser && !OnlyTakesTheLock(db, entry, incident));
                    if (entry.State == EntityState.Added) touched.Created.Add(incident.Id);
                    touched.NoteUnitBefore(entry, incident.Id);
                    break;
                case Arrest arrest:
                    touched.Add(RestrictableRecordTypes.Arrest, arrest.Id,
                        hasUser && !OnlyTakesTheLock(db, entry, arrest) && !OnlyHoldsTheRecord(db, entry, arrest));
                    if (entry.State == EntityState.Added) touched.Created.Add(arrest.Id);
                    touched.NoteUnitBefore(entry, arrest.Id);
                    touched.AddNameIds(entry, nameof(Arrest.NameId));
                    break;
                case Citation citation:
                    touched.Add(RestrictableRecordTypes.Citation, citation.Id,
                        hasUser && !OnlyTakesTheLock(db, entry, citation) && !OnlyHoldsTheRecord(db, entry, citation));
                    if (entry.State == EntityState.Added) touched.Created.Add(citation.Id);
                    touched.NoteUnitBefore(entry, citation.Id);
                    touched.AddNameIds(entry, nameof(Citation.DefendantNameId));
                    break;
                // A field contact (roadmap 1.17, D18) and its owned rows: whoever changes one took part, not who only moves its version (1.27) or puts it on hold (D19).
                case FieldContact contact:
                    touched.Add(RestrictableRecordTypes.FieldContact, contact.Id, hasUser && !OnlyTakesTheLock(db, entry, contact)
                        && !(entry.State == EntityState.Modified && db.Entry<AggregateRoot>(contact) is var row
                            && (AuditInterceptor.IsConcurrencyOnlyChange(row) || AuditInterceptor.IsContactHoldOnlyChange(row))));
                    if (entry.State == EntityState.Added) touched.Created.Add(contact.Id);
                    touched.NoteUnitBefore(entry, contact.Id);
                    break;
                case FieldContactPerson person:
                    touched.Add(RestrictableRecordTypes.FieldContact, person.FieldContactId, hasUser);
                    touched.AddNameIds(entry, nameof(FieldContactPerson.NameId));
                    break;
                case FieldContactVehicle vehicle:
                    touched.Add(RestrictableRecordTypes.FieldContact, vehicle.FieldContactId, hasUser);
                    break;
                case FieldContactActionTaken action:
                    touched.Add(RestrictableRecordTypes.FieldContact, action.FieldContactId, hasUser);
                    break;
                case FieldContactLink link:
                    touched.Add(RestrictableRecordTypes.FieldContact, link.FieldContactId, hasUser);
                    break;
                // A contact person's copy, corrected with the person's own row untouched: its date of birth decides the flag.
                case ReportPersonSnapshot when ContactOfSnapshot(db, entry) is { } copiedOn:
                    touched.Add(RestrictableRecordTypes.FieldContact, copiedOn, hasUser);
                    break;
                case IncidentOffender offender:
                    touched.Add(RestrictableRecordTypes.Incident, offender.IncidentId, hasUser);
                    touched.AddNameIds(entry, nameof(IncidentOffender.NameId));
                    break;
                // A NIBRS victim decides no restriction, but a name that is one is not only a juvenile subject (D15).
                case IncidentVictim victim:
                    touched.AddNameIds(entry, nameof(IncidentVictim.NameId));
                    break;
                case NameInvolvement involvement:
                    touched.Add(involvement.OwnerType, involvement.OwnerId, hasUser);
                    touched.AddNameIds(entry, nameof(NameInvolvement.NameId));
                    break;
                case InvolvementLink link:
                    // Locations, vehicles and property on a report decide nothing, but whoever puts them there took part.
                    if (hasUser)
                        touched.Add(link.OwnerType, link.OwnerId, contributed: true);
                    // A vehicle's driver or owner and a property item's owner are on the report (D15).
                    if (link is VehicleInvolvement)
                    {
                        touched.AddNameIds(entry, nameof(VehicleInvolvement.DriverNameId));
                        touched.AddNameIds(entry, nameof(VehicleInvolvement.OwnerNameId));
                    }
                    else if (link is PropertyInvolvement)
                        touched.AddNameIds(entry, nameof(PropertyInvolvement.OwnerNameId));
                    break;
                // A filing's defendant is on the incident's case (D15).
                case CaseFiling:
                    touched.AddNameIds(entry, nameof(CaseFiling.DefendantNameId));
                    break;
                case ArrestNameSnapshot snapshot:
                    touched.Arrests.Add(snapshot.ArrestId);
                    break;
                // A charge's offense date is conduct the juvenile rule reads (post-MVP item 5), so a line changed by itself counts.
                case ArrestChargeLink line:
                    touched.Add(RestrictableRecordTypes.Arrest, line.ArrestId, hasUser);
                    break;
                case CitationNameSnapshot snapshot:
                    touched.Citations.Add(snapshot.CitationId);
                    break;
                case IncidentArrestLink link:
                    touched.Add(RestrictableRecordTypes.Incident, link.IncidentId, hasUser && !link.KeepsHiddenIncident); // Kept on one hidden from them: no part of theirs (D44).
                    touched.Add(RestrictableRecordTypes.Arrest, link.ArrestId, hasUser);
                    touched.CaseIncidents.Add(link.IncidentId);
                    break;
                case IncidentCitationLink link:
                    touched.Add(RestrictableRecordTypes.Incident, link.IncidentId, hasUser);
                    touched.Add(RestrictableRecordTypes.Citation, link.CitationId, hasUser);
                    touched.CaseIncidents.Add(link.IncidentId);
                    break;
                // Taking, renewing, releasing or taking over a name's lock changes nothing a record's flags or D15 read.
                case Name name when entry.State == EntityState.Modified && !OnlyTakesTheLock(db, entry, name):
                    touched.Names.Add(name.Id);
                    // Merged into another, or unmerged: it follows another name's records now, or its own again (D15).
                    touched.NameIds.Add(name.Id);
                    touched.AddNameIds(entry, nameof(Name.MergedIntoNameId));
                    break;
                // A supplement's link whose concurrency token alone moves (its lock taken, renewed or taken over, which holds
                // the link as it was read: IncidentReviewFreeze) is no part in the record either (1.3 PR 6's review).
                case NarrativeLink link:
                    touched.Add(link.OwnerType, link.OwnerId,
                        hasUser && !(entry.State == EntityState.Modified && AuditInterceptor.IsConcurrencyOnlyChange(db.Entry<AggregateRoot>(link))));
                    break;
                // Opening a narrative for editing is no more taking part than opening the report (PR 4c, review): only a
                // narrative written or changed makes its writer a contributor to the records it is on.
                case Narrative narrative when hasUser && !OnlyTakesTheLock(db, entry, narrative):
                    touched.Narratives.Add(narrative.Id);
                    break;
                case Case @case:
                    touched.CaseIncidents.Add(@case.IncidentId);
                    break;
                // Naming a record's officers is taking part in it; the reporting or arresting officer's grant follows (post-MVP item 1).
                case OfficerOfRecord officer:
                    touched.Add(officer.OwnerType, officer.OwnerId, hasUser);
                    break;
                case CaseTask task:
                    touched.CaseIncidents.Add(task.IncidentId);
                    break;
                // A mark written past this stamper (a court order's): the names on its record (Touched.Marked).
                case RestrictedRecord marked:
                    touched.Marked.Add(marked.RecordId);
                    if (IsSealed(entry, now: true) != IsSealed(entry, now: false))
                        touched.SealChanged.Add(marked.RecordId);
                    break;
                // A person's restriction (the ledger) or the access list (PR 4c): the record's flags and its access-list grants.
                case RecordRestriction restriction:
                    touched.Add(restriction.RecordType, restriction.RecordId, contributed: false);
                    touched.Ledger.Add(restriction.RecordId);
                    break;
                case RecordAccessListEntry listed:
                    touched.Add(listed.RecordType, listed.RecordId, contributed: false);
                    touched.AccessLists.Add(listed.RecordId);
                    break;
                case AgencyConfiguration setting when RecomputingKeys.Contains(setting.Key):
                    touched.Agencies.Add(setting.AgencyId);
                    break;
            }
        }
        return touched;
    }

    /// <summary>Whether the marks <paramref name="entry"/> holds, after this save or before it, say that the record is sealed.</summary>
    private static bool IsSealed(EntityEntry entry, bool now)
    {
        if (entry.State == (now ? EntityState.Deleted : EntityState.Added))
            return false;
        var marks = entry.Property(nameof(RestrictedRecord.Restrictions));
        return ((int)(now ? marks.CurrentValue : marks.OriginalValue)! & (int)RecordRestrictions.Sealed) != 0;
    }

    /// <summary>The field contact whose person <paramref name="entry"/>, a person's copy, belongs to; null for a copy on a report.</summary>
    private static Guid? ContactOfSnapshot(DbContext db, EntityEntry entry)
    {
        if (entry.Metadata.FindOwnership() is not { } ownership || ownership.PrincipalEntityType.ClrType != typeof(FieldContactPerson))
            return null;
        // An owned row is tracked with its owner, so the person is in the change tracker, as deleted when it was taken off.
        var personId = entry.Property(ownership.Properties[0]).CurrentValue;
        return db.ChangeTracker.Entries<FieldContactPerson>().FirstOrDefault(p => p.Entity.Id.Equals(personId))?.Entity.FieldContactId;
    }

    /// <summary>
    /// Recomputes and writes what <paramref name="touched"/> depends on, and saves it with <paramref name="save"/> (the
    /// base save, which skips the persistence layer's own steps). Run after the save, inside its transaction.
    /// </summary>
    /// <param name="actor">
    /// What the saving user may see, for the contributor grants (<see cref="GrantWriter.SeenBeforeAsync"/>); null when
    /// the context has no access provider or no user is saving.
    /// </param>
    /// <param name="countOnly">Whether the flags changed are counted in the trail and not named (<see cref="AuditCounts"/>).</param>
    public static async Task ApplyAsync(
        AppDbContext db, Touched touched, Guid? userId, RecordAccess? actor, Func<CancellationToken, Task<int>> save, CancellationToken cancellationToken,
        bool countOnly = false)
    {
        var now = DateTime.UtcNow;
        await ExpandAsync(db, touched, cancellationToken);

        await LockRecordsAsync(db, [.. touched.Records.Union(touched.Marked)], cancellationToken);
        await EndOrphanedListsAsync(db, touched, userId, now, cancellationToken);

        var facts = new FactsCache(db);
        var changes = new List<FlagChange>();
        changes.AddRange(await StampAsync(db, facts, RestrictableRecordTypes.Incident, touched.Incidents, now, cancellationToken));
        changes.AddRange(await StampAsync(db, facts, RestrictableRecordTypes.Arrest, touched.Arrests, now, cancellationToken));
        changes.AddRange(await StampAsync(db, facts, RestrictableRecordTypes.Citation, touched.Citations, now, cancellationToken));
        changes.AddRange(await StampAsync(db, facts, RestrictableRecordTypes.FieldContact, touched.FieldContacts, now, cancellationToken));
        // The names on those records that are only a juvenile subject (D15), from the same facts.
        await JuvenileOnlyNames.StampAsync(db, touched, facts, now, cancellationToken);
        await SealedPhotographs.RefreshAsync(db, touched.SealChanged, cancellationToken);
        await SealedBesideReports.RefreshAsync(db, touched.SealChanged, cancellationToken);

        var grants = new GrantWriter(db, now);
        await grants.LoadAsync(touched.Records, cancellationToken);
        await grants.AddAuthorsAsync(touched, cancellationToken);
        if (userId is { } user && user != Guid.Empty)
        {
            foreach (var narrativeOwner in await NarrativeOwnersAsync(db, touched.Narratives, cancellationToken))
                touched.Contributed.Add(narrativeOwner);
            await grants.LoadAsync(touched.Contributed.Select(c => c.Id), cancellationToken);
            var seen = await grants.SeenBeforeAsync(touched, user, actor, cancellationToken);
            foreach (var (type, id) in touched.Contributed.Where(c => seen.Contains(c.Id)))
                await grants.EnsureAsync(type, id, user, RecordAccessReason.Contributor, cancellationToken);
        }
        await grants.SyncCaseGrantsAsync(touched.CaseIncidents, touched.Arrests, touched.Citations, cancellationToken);
        await grants.SyncOfficerGrantsAsync(RestrictableRecordTypes.Incident, touched.Incidents, cancellationToken);
        await grants.SyncOfficerGrantsAsync(RestrictableRecordTypes.Arrest, touched.Arrests, cancellationToken);
        await grants.SyncOfficerGrantsAsync(RestrictableRecordTypes.FieldContact, touched.FieldContacts, cancellationToken);
        // A record whose flags this save changes as well: a user listed for some categories only gains or loses the grant with them.
        var reflagged = db.ChangeTracker.Entries<RestrictedRecord>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).Select(e => e.Entity.RecordId);
        await SyncAccessListGrantsAsync(db, touched.EveryAccessList ? [.. touched.Records] : [.. touched.AccessLists.Union(reflagged)], now, cancellationToken);

        if (countOnly)
            AuditCounts(db, changes, userId, now);
        else
            foreach (var change in changes)
                db.AuditLogReadModels.Add(AuditRow(change, userId, now));
        AuditGrants(db, userId, now);

        await save(cancellationToken);
    }

    /// <summary>
    /// A change row for each grant the pending save writes or ends (PR 4c, "grants audited"): the record, the user who gains
    /// or loses sight of it through their part in it, and the part (author, contributor, investigator, task assignee, access
    /// list). The action that caused it (a save, an assignment, a link, a list change) has its own row; this one says who it
    /// let in or out. In system mode (the rebuild, the start-up backfill, the demo seeder), which restores grants rather than
    /// gives them, one row per agency counts them by part instead, so a rebuild does not write a row for every record. The draft the
    /// interface engine starts for an officer (roadmap 1G.0, D17) is saved in system mode too and gives its grant, so it has the row.
    /// </summary>
    private static void AuditGrants(AppDbContext db, Guid? userId, DateTime now)
    {
        var changed = db.ChangeTracker.Entries<RecordAccessGrant>()
            .Where(e => e.State is EntityState.Added or EntityState.Deleted)
            .Select(e => (Grant: e.Entity, Given: e.State == EntityState.Added))
            .ToList();
        if (changed.Count == 0)
            return;

        if (SystemAccess.IsActive && InterfaceEngineWork.DraftId is null)
        {
            foreach (var agency in changed.GroupBy(c => (c.Grant.JurisdictionId, c.Grant.AgencyId)))
                db.AuditLogReadModels.Add(GrantRow(
                    agency.Key.JurisdictionId, agency.Key.AgencyId, userId, now,
                    "RecordAccessGrantsRestored",
                    $"Access grants were set from the records: {agency.Count(c => c.Given)} written, {agency.Count(c => !c.Given)} ended.",
                    new
                    {
                        written = agency.Where(c => c.Given).GroupBy(c => c.Grant.Reason).ToDictionary(g => g.Key.ToString(), g => g.Count()),
                        ended = agency.Where(c => !c.Given).GroupBy(c => c.Grant.Reason).ToDictionary(g => g.Key.ToString(), g => g.Count()),
                    },
                    subjects: []));
            return;
        }

        foreach (var (grant, given) in changed)
        {
            var type = RestrictableRecordTypes.Noun(grant.RecordType);
            var part = GrantPart(grant.Reason, grant.RecordType);
            db.AuditLogReadModels.Add(GrantRow(
                grant.JurisdictionId, grant.AgencyId, userId, now,
                given ? "RecordAccessGranted" : "RecordAccessGrantEnded",
                given
                    ? $"A user may see the {type} as its {part}, whatever its restrictions."
                    : $"A user's sight of the {type} as its {part} ended.",
                new { grantedUserId = grant.UserId, reason = grant.Reason.ToString() },
                subjects: [new AuditSubject(grant.RecordType, grant.RecordId, null)]));
        }
    }

    /// <summary>
    /// A change row for each contributor grant the one-time clean-up ends (roadmap 1.3 PR 6, <see cref="StrayContributorGrantCleanup"/>):
    /// grants that only opening a narrative for editing had written, which nothing recorded explains. Shaped as the row for any
    /// grant ended (the record as subject, the user in the payload), by the system, so a grant ended in error can be found and
    /// given back.
    /// </summary>
    internal static void AuditStrayContributorGrantsEnded(AppDbContext db, IReadOnlyCollection<RecordAccessGrant> ended, DateTime now)
    {
        foreach (var grant in ended)
            db.AuditLogReadModels.Add(GrantRow(
                grant.JurisdictionId, grant.AgencyId, userId: null, now,
                "RecordAccessGrantEnded",
                $"A user's sight of the {RestrictableRecordTypes.Noun(grant.RecordType)} as its contributor ended: only opening a narrative for editing had given it.",
                new
                {
                    grantedUserId = grant.UserId,
                    reason = grant.Reason.ToString(),
                    cause = "A save that only took or released a narrative's lock wrote a contributor grant (roadmap 1.3, fixed in #512); "
                            + "nothing recorded explains this one, so the one-time clean-up of 1.3 PR 6 (StrayContributorGrantCleanup) ended it.",
                },
                subjects: [new AuditSubject(grant.RecordType, grant.RecordId, null)]));
    }

    private static string GrantPart(RecordAccessReason reason, string recordType) => reason switch
    {
        RecordAccessReason.Author => "author",
        RecordAccessReason.Contributor => "contributor",
        RecordAccessReason.Investigator => "case's investigator",
        RecordAccessReason.TaskAssignee => "case's task assignee",
        RecordAccessReason.AccessList => "access list's member",
        // The incident's or field contact's reporting officer, the arrest's arresting officer (post-MVP item 1).
        RecordAccessReason.OfficerOfRecord => OfficerOfRecordRoles.Part(OfficerOfRecordRoles.Answering(recordType)),
        _ => reason.ToString().ToLowerInvariant(),
    };

    private static AuditLogReadModel GrantRow(
        Guid jurisdictionId, Guid agencyId, Guid? userId, DateTime now, string action, string message, object payload, IReadOnlyList<AuditSubject> subjects) =>
        WithOrigin(AuditLogReadModel.CreateAccess(new AuditAccessEntry
        {
            Category = AuditCategories.Change,
            ActionType = action,
            EventType = action,
            Outcome = AuditOutcomes.Succeeded,
            Severity = "Information",
            OccurredOnUtc = now,
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            UserId = userId,
            Source = AuditSources.System,
            CorrelationId = AuditScope.Current?.CorrelationId,
            Subjects = subjects,
            Message = message,
            Payload = System.Text.Json.JsonSerializer.Serialize(payload),
        }, userDisplayName: null));

    /// <summary>
    /// The request's origin (source, client address, session) on a row the stamper adds: the save stamped its change rows
    /// before the stamper ran, so its own rows would otherwise carry only the correlation id.
    /// </summary>
    private static AuditLogReadModel WithOrigin(AuditLogReadModel row)
    {
        if (AuditScope.Current is { } scope)
            row.StampOrigin(scope.CorrelationId, scope.Source, scope.ClientAddress, scope.SessionId);
        return row;
    }

    /// <summary>Every record of <paramref name="jurisdictionId"/> and <paramref name="agencyIds"/>, either null for all (the start-up backfill and the rebuild).</summary>
    public static async Task<Touched> EverythingAsync(
        DbContext db, Guid? jurisdictionId, IReadOnlyCollection<Guid>? agencyIds, CancellationToken cancellationToken)
    {
        var touched = new Touched();
        var incidents = db.Set<Incident>().IgnoreQueryFilters().AsNoTracking();
        var arrests = db.Set<Arrest>().IgnoreQueryFilters().AsNoTracking();
        var citations = db.Set<Citation>().IgnoreQueryFilters().AsNoTracking();
        // One that was disposed of keeps no mark, grant or author (1.17, D20): nobody can open it.
        var contacts = db.Set<FieldContact>().IgnoreQueryFilters().AsNoTracking().Where(c => c.DisposedAtUtc == null);
        if (jurisdictionId is { } jid)
        {
            incidents = incidents.Where(x => x.JurisdictionId == jid);
            arrests = arrests.Where(x => x.JurisdictionId == jid);
            citations = citations.Where(x => x.JurisdictionId == jid);
            contacts = contacts.Where(x => x.JurisdictionId == jid);
        }
        if (agencyIds is not null)
        {
            incidents = incidents.Where(x => agencyIds.Contains(x.AgencyId));
            arrests = arrests.Where(x => agencyIds.Contains(x.AgencyId));
            citations = citations.Where(x => agencyIds.Contains(x.AgencyId));
            contacts = contacts.Where(x => agencyIds.Contains(x.AgencyId));
        }
        touched.Incidents.UnionWith(await incidents.Select(x => x.Id).ToListAsync(cancellationToken));
        touched.Arrests.UnionWith(await arrests.Select(x => x.Id).ToListAsync(cancellationToken));
        touched.Citations.UnionWith(await citations.Select(x => x.Id).ToListAsync(cancellationToken));
        touched.FieldContacts.UnionWith(await contacts.Select(x => x.Id).ToListAsync(cancellationToken));
        touched.CaseIncidents.UnionWith(touched.Incidents);
        // The rebuild and the backfill set every record's access-list grants to its list; a setting's recompute leaves them.
        touched.EveryAccessList = agencyIds is null;
        return touched;
    }

    /// <summary>
    /// Sets the <see cref="RecordAccessReason.AccessList"/> grants of <paramref name="recordIds"/> to the users on their
    /// access lists (PR 4c): a user added gets one, a user taken off loses it. Units on a list are read by the visibility
    /// rule directly, since who a unit covers changes with assignments. A grant lets its user past every restriction, so a user
    /// listed for some categories only (<see cref="RecordAccessListEntry.LimitedTo"/>, a copied list) has one while the record
    /// carries no other; the flags are read from the tracker, where <see cref="StampAsync"/> has just set them.
    /// </summary>
    private static async Task SyncAccessListGrantsAsync(AppDbContext db, IReadOnlyCollection<Guid> recordIds, DateTime now, CancellationToken cancellationToken)
    {
        if (recordIds.Count == 0)
            return;
        var ids = recordIds.ToList();
        // Entries this save is ending (EndOrphanedListsAsync) are still stored until it saves: they no longer count.
        var ending = db.ChangeTracker.Entries<RecordAccessListEntry>()
            .Where(e => e.State == EntityState.Deleted).Select(e => e.Entity.Id).ToHashSet();
        var flags = db.ChangeTracker.Entries<RestrictedRecord>()
            .Where(e => e.State is not (EntityState.Deleted or EntityState.Detached)).ToDictionary(e => e.Entity.RecordId, e => e.Entity.Restrictions);
        var listed = (await db.Set<RecordAccessListEntry>().IgnoreQueryFilters().AsNoTracking()
            .Where(e => ids.Contains(e.RecordId) && e.UserId != null)
            .Select(e => new { e.Id, e.JurisdictionId, e.AgencyId, e.RecordType, e.RecordId, UserId = e.UserId!.Value, e.LimitedTo })
            .ToListAsync(cancellationToken))
            .Where(e => !ending.Contains(e.Id))
            .Where(e => e.LimitedTo is not { } past || (flags.GetValueOrDefault(e.RecordId) & ~past) == 0)
            .ToList();
        var grants = await db.Set<RecordAccessGrant>()
            .Where(g => ids.Contains(g.RecordId) && g.Reason == RecordAccessReason.AccessList)
            .ToListAsync(cancellationToken);

        var wanted = listed.Select(e => (e.RecordId, e.UserId)).ToHashSet();
        foreach (var grant in grants.Where(g => !wanted.Contains((g.RecordId, g.UserId))))
            db.Set<RecordAccessGrant>().Remove(grant);
        var held = grants.Select(g => (g.RecordId, g.UserId)).ToHashSet();
        foreach (var entry in listed.Where(e => held.Add((e.RecordId, e.UserId))))
            db.Set<RecordAccessGrant>().Add(new RecordAccessGrant(
                entry.JurisdictionId, entry.AgencyId, entry.RecordType, entry.RecordId, entry.UserId, RecordAccessReason.AccessList, now));
    }

    /// <summary>
    /// The start-up backfill and the rebuild also restore the contributor grants that exist in other tables: who changed
    /// each incident (roadmap 1.1), who linked a person or a narrative, who submitted, reviewed or linked a field contact, so a
    /// record restricted later stays visible to them.
    /// </summary>
    public static async Task BackfillContributorsAsync(AppDbContext db, Touched touched, Func<CancellationToken, Task<int>> save, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var ids = touched.Records.ToList();
        var grants = new GrantWriter(db, now);
        await grants.LoadAsync(ids, cancellationToken);

        var contributors = await db.IncidentContributors.IgnoreQueryFilters().AsNoTracking()
            .Where(c => touched.Incidents.Contains(c.IncidentId))
            .Select(c => new { c.IncidentId, c.UserId })
            .ToListAsync(cancellationToken);
        foreach (var c in contributors)
            await grants.EnsureAsync(RestrictableRecordTypes.Incident, c.IncidentId, c.UserId, RecordAccessReason.Contributor, cancellationToken);

        var linkers = await db.Set<NameInvolvement>().IgnoreQueryFilters().AsNoTracking()
            .Where(i => ids.Contains(i.OwnerId))
            .Select(i => new { i.OwnerType, i.OwnerId, i.LinkedByUserId })
            .Distinct()
            .ToListAsync(cancellationToken);
        foreach (var l in linkers)
            await grants.EnsureAsync(l.OwnerType, l.OwnerId, l.LinkedByUserId, RecordAccessReason.Contributor, cancellationToken);

        var writers = await db.NarrativeLinks.IgnoreQueryFilters().AsNoTracking()
            .Where(l => ids.Contains(l.OwnerId))
            .Select(l => new { l.OwnerType, l.OwnerId, l.LinkedByUserId })
            .Distinct()
            .ToListAsync(cancellationToken);
        foreach (var w in writers)
            await grants.EnsureAsync(w.OwnerType, w.OwnerId, w.LinkedByUserId, RecordAccessReason.Contributor, cancellationToken);

        if (touched.FieldContacts.Count > 0)
        {
            var contacts = db.Set<FieldContact>().IgnoreQueryFilters().AsNoTracking().Where(c => touched.FieldContacts.Contains(c.Id));
            var parts = (await contacts.Where(c => c.SubmittedByUserId != null)
                    .Select(c => new { c.Id, UserId = c.SubmittedByUserId!.Value }).ToListAsync(cancellationToken))
                .Concat(await contacts.Where(c => c.ReviewedByUserId != null)
                    .Select(c => new { c.Id, UserId = c.ReviewedByUserId!.Value }).ToListAsync(cancellationToken))
                .Concat(await contacts.SelectMany(c => c.Links)
                    .Select(l => new { Id = l.FieldContactId, UserId = l.LinkedByUserId }).Distinct().ToListAsync(cancellationToken));
            foreach (var p in parts)
                await grants.EnsureAsync(RestrictableRecordTypes.FieldContact, p.Id, p.UserId, RecordAccessReason.Contributor, cancellationToken);
        }

        AuditGrants(db, userId: null, now);
        await save(cancellationToken);
    }

    /// <summary>
    /// Widens the touched records to every record whose restriction depends on them: the records a changed name is a
    /// subject of; the incidents an arrestee is a subject of (their arrests); the arrests whose conduct date is a linked
    /// incident's; and, for an agency whose setting changed, every record of the agency.
    /// </summary>
    private static async Task ExpandAsync(DbContext db, Touched touched, CancellationToken cancellationToken)
    {
        if (touched.Agencies.Count > 0)
        {
            var everything = await EverythingAsync(db, jurisdictionId: null, touched.Agencies, cancellationToken);
            touched.Incidents.UnionWith(everything.Incidents);
            touched.Arrests.UnionWith(everything.Arrests);
            touched.Citations.UnionWith(everything.Citations);
            touched.FieldContacts.UnionWith(everything.FieldContacts);
        }
        // The incidents and arrests linked to what the save touched: an arrest's conduct date is its linked incident's date
        // when earlier, so an incident's date, deletion or restoring changes whether its linked arrests' arrestees are juvenile
        // subjects (review), and those arrests are seeds of D15 as the touched records are.
        await AddLinkedAsync(db, touched, cancellationToken);
        touched.SeedRecords.UnionWith(touched.Records);

        if (touched.Names.Count > 0)
        {
            var names = touched.Names.ToList();
            foreach (var owner in await db.Set<NameInvolvement>().IgnoreQueryFilters().AsNoTracking()
                         .Where(i => names.Contains(i.NameId))
                         .Select(i => new { i.OwnerType, i.OwnerId })
                         .Distinct()
                         .ToListAsync(cancellationToken))
                touched.Add(owner.OwnerType, owner.OwnerId, contributed: false);
            touched.Arrests.UnionWith(await db.Set<Arrest>().IgnoreQueryFilters().AsNoTracking()
                .Where(a => a.NameId != null && names.Contains(a.NameId.Value)).Select(a => a.Id).ToListAsync(cancellationToken));
            touched.Citations.UnionWith(await db.Set<Citation>().IgnoreQueryFilters().AsNoTracking()
                .Where(c => c.DefendantNameId != null && names.Contains(c.DefendantNameId.Value)).Select(c => c.Id).ToListAsync(cancellationToken));
            touched.FieldContacts.UnionWith(await db.Set<FieldContact>().IgnoreQueryFilters().AsNoTracking()
                .SelectMany(c => c.Persons)
                .Where(p => p.NameId != null && names.Contains(p.NameId.Value))
                .Select(p => p.FieldContactId)
                .Distinct().ToListAsync(cancellationToken));
            touched.Incidents.UnionWith(await db.Set<Incident>().IgnoreQueryFilters().AsNoTracking()
                .SelectMany(i => i.Offenders)
                .Where(o => o.NameId != null && names.Contains(o.NameId.Value))
                .Select(o => o.IncidentId)
                .Distinct().ToListAsync(cancellationToken));
            // And the records linked to the person's records, for their flags only.
            await AddLinkedAsync(db, touched, cancellationToken);
        }
    }

    /// <summary>Adds to <paramref name="touched"/> the incidents linked to its arrests, then the arrests linked to its incidents.</summary>
    private static async Task AddLinkedAsync(DbContext db, Touched touched, CancellationToken cancellationToken)
    {
        if (touched.Arrests.Count > 0)
        {
            var arrests = touched.Arrests.ToList();
            touched.Incidents.UnionWith(await Links<IncidentArrestLink>(db)
                .Where(l => arrests.Contains(l.ArrestId)).Select(l => l.IncidentId).ToListAsync(cancellationToken));
        }

        if (touched.Incidents.Count > 0)
        {
            var incidents = touched.Incidents.ToList();
            touched.Arrests.UnionWith(await Links<IncidentArrestLink>(db)
                .Where(l => incidents.Contains(l.IncidentId)).Select(l => l.ArrestId).ToListAsync(cancellationToken));
        }
    }

    /// <summary>
    /// The incident-arrest or incident-citation links, read past the Jurisdiction filter: that filter asks the tenant
    /// provider for the jurisdiction, which throws where no user is signed in (the start-up backfill), and the ids the
    /// links are looked up by already belong to the records being recomputed. A deleted link stays out.
    /// </summary>
    private static IQueryable<TLink> Links<TLink>(DbContext db) where TLink : class =>
        db.Set<TLink>().IgnoreQueryFilters([QueryFilterNames.Jurisdiction]).AsNoTracking();

    private sealed record FlagChange(
        string RecordType, Guid RecordId, Guid JurisdictionId, Guid AgencyId, long? RecordNumber, bool Applied);

    /// <summary>The juvenile age of an agency, its restricting role ids on reports, and its restricting roles on field contacts (roadmap 1.17, D15).</summary>
    private sealed record AgencyRule(int JuvenileAge, IReadOnlySet<Guid> RoleIds, IReadOnlySet<FieldContactPersonRole> ContactRoles);

    private static async Task<Dictionary<Guid, AgencyRule>> RulesAsync(AppDbContext db, IEnumerable<(Guid Jurisdiction, Guid Agency)> agencies, CancellationToken cancellationToken)
    {
        var wanted = agencies.Distinct().ToList();
        // Any jurisdiction's: another agency's record may be recomputed, and no user may be signed in.
        var settingsOf = await AgencySettings.ReadAgenciesAsync(
            db, wanted.Select(a => a.Agency), [ConfigurationKeys.AdultCriminalAge, ConfigurationKeys.JuvenileRestrictionRoles,
                ConfigurationKeys.FieldContactJuvenileRestrictionRoles],
            anyJurisdiction: true, cancellationToken);
        var rules = new Dictionary<Guid, AgencyRule>();
        foreach (var (jurisdictionId, agencyId) in wanted)
        {
            var settings = settingsOf.For(agencyId);

            // D13: the larger of the setting and the state's age; the catalog never resolves one below the law.
            var juvenileAge = settings.EffectiveInt(ConfigurationKeys.AdultCriminalAge);
            var roles = ConfigurationKeys.JuvenileRestrictionRolesFrom(settings.Effective(ConfigurationKeys.JuvenileRestrictionRoles)).ToList();
            var roleIds = await db.Set<PicklistItem>().IgnoreQueryFilters().AsNoTracking()
                .Where(p => p.JurisdictionId == jurisdictionId
                            && (p.AgencyId == agencyId || p.AgencyId == Guid.Empty)
                            && p.PicklistType == PicklistTypes.NameInvolvementRole
                            && roles.Contains(p.Value))
                .Select(p => p.Id)
                .ToListAsync(cancellationToken);
            // The persons a contact is about always restrict it, whatever is stored (Family Code 58.008; D15's floor).
            var contactRoles = FieldContactSettings.JuvenileRestrictionRoles
                .FromSetting(settings.Effective(ConfigurationKeys.FieldContactJuvenileRestrictionRoles)).ToHashSet();
            rules[agencyId] = new AgencyRule(juvenileAge, roleIds.ToHashSet(), contactRoles);
        }
        return rules;
    }

    /// <summary>
    /// The conduct dates when only a UTC instant is known: its date and the day before, so no agency's local date is
    /// missed. None for an instant never stamped (<see cref="DateTime.MinValue"/>): an unknown date decides nothing.
    /// </summary>
    private static DateTime?[] AroundUtc(DateTime utc) =>
        utc.Date <= DateTime.MinValue.Date ? [] : [utc.Date, utc.Date.AddDays(-1)];

    /// <summary>
    /// The conduct dates of an incident's occurrence, which is stored as a UTC instant: its date in the zone it was
    /// entered in when the offset is recorded (an evening occurrence is the next day in UTC, which would count a
    /// juvenile as a day older, an adult on the eve of the birthday), else as <see cref="AroundUtc"/>.
    /// </summary>
    private static DateTime?[] OccurrenceDates(DateTime occurredUtc, short? offsetMinutes)
    {
        if (offsetMinutes is not { } offset)
            return occurredUtc.Date <= DateTime.MinValue.Date ? [occurredUtc.Date] : AroundUtc(occurredUtc);

        // An instant at the very edge of the calendar cannot be shifted; its own date decides, as it did.
        var ticks = occurredUtc.Ticks + offset * TimeSpan.TicksPerMinute;
        return ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks
            ? [occurredUtc.Date]
            : [new DateTime(ticks).Date];
    }

    private static async Task<IReadOnlyList<FlagChange>> StampAsync(
        AppDbContext db, FactsCache cache, string recordType, IReadOnlyCollection<Guid> ids, DateTime now, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
            return [];
        var idList = ids.ToList();

        var juvenile = await cache.GetAsync(recordType, idList, cancellationToken);

        var existing = await db.Set<RestrictedRecord>().Where(r => idList.Contains(r.RecordId)).ToDictionaryAsync(r => r.RecordId, cancellationToken);

        // The categories people applied (PR 4c): the ledger's entries not lifted. Written by this save already, since the
        // stamps run after its base save; read past the filters, as nobody may be signed in (the rebuild, the backfill).
        var applied = new Dictionary<Guid, RecordRestrictions>();
        foreach (var entry in await db.Set<RecordRestriction>().IgnoreQueryFilters().AsNoTracking()
                     .Where(r => idList.Contains(r.RecordId) && r.LiftedAtUtc == null)
                     .Select(r => new { r.RecordId, r.Category })
                     .ToListAsync(cancellationToken))
            applied[entry.RecordId] = applied.GetValueOrDefault(entry.RecordId) | (RecordRestrictions)entry.Category;

        var changes = new List<FlagChange>();
        foreach (var (id, facts) in juvenile)
        {
            existing.TryGetValue(id, out var row);
            var before = row?.Flags ?? RecordRestrictions.None;
            // Juvenile computed and the ledger's categories; every other bit as it stands (Sealed is 1.20's, and a mark a
            // later track adds is its own), so this never clears what it does not decide.
            var after = (facts.IsJuvenile ? RecordRestrictions.Juvenile : RecordRestrictions.None)
                        | applied.GetValueOrDefault(id)
                        | (before & ~Decided);
            if (after == before)
                continue;

            if (row is null)
                db.Set<RestrictedRecord>().Add(new RestrictedRecord(id, facts.JurisdictionId, facts.AgencyId, recordType, after, now));
            else if (after == RecordRestrictions.None)
                db.Set<RestrictedRecord>().Remove(row);
            else
                row.Set(after, now);
            // The Juvenile flag's own row; a person's restriction is audited by the request that applies or lifts it.
            if (((before ^ after) & RecordRestrictions.Juvenile) != 0)
                changes.Add(new FlagChange(recordType, id, facts.JurisdictionId, facts.AgencyId, facts.RecordNumber, facts.IsJuvenile));
        }
        return changes;
    }

    /// <summary>
    /// What decides a record's Juvenile flag and its names' juvenile-only rows (D15): whether it is Juvenile, whether it is
    /// deleted, and its juvenile subjects (the names whose own part made it Juvenile: a person in a restricting role, a NIBRS
    /// offender, an arrestee or defendant, the arrestee of an arrest linked to an incident, under the juvenile age then).
    /// </summary>
    internal sealed record RecordFacts(
        Guid JurisdictionId, Guid AgencyId, long? RecordNumber, bool IsJuvenile, bool IsDeleted, IReadOnlySet<Guid> JuvenileSubjects);

    private static readonly IReadOnlySet<Guid> NoSubjects = new HashSet<Guid>();

    /// <summary>The facts of the records one save stamps or reads, each worked out once.</summary>
    internal sealed class FactsCache(AppDbContext db)
    {
        private readonly Dictionary<Guid, RecordFacts> _known = [];
        private readonly HashSet<Guid> _missing = [];

        /// <summary>The facts of <paramref name="ids"/>, records of <paramref name="recordType"/>; a record that does not exist has none.</summary>
        public async Task<Dictionary<Guid, RecordFacts>> GetAsync(string recordType, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
        {
            var wanted = ids.Where(id => !_known.ContainsKey(id) && !_missing.Contains(id)).Distinct().ToList();
            if (wanted.Count > 0)
            {
                var found = recordType switch
                {
                    RestrictableRecordTypes.Incident => await JuvenileIncidentsAsync(db, wanted, cancellationToken),
                    RestrictableRecordTypes.Arrest => await JuvenileArrestsAsync(db, wanted, cancellationToken),
                    RestrictableRecordTypes.Citation => await JuvenileCitationsAsync(db, wanted, cancellationToken),
                    RestrictableRecordTypes.FieldContact => await JuvenileFieldContactsAsync(db, wanted, cancellationToken),
                    _ => throw new InvalidOperationException($"No juvenile rule for {recordType}."),
                };
                foreach (var id in wanted)
                {
                    if (found.TryGetValue(id, out var f))
                        _known[id] = f;
                    else
                        _missing.Add(id);
                }
            }
            return ids.Distinct().Where(_known.ContainsKey).ToDictionary(id => id, id => _known[id]);
        }
    }

    /// <summary>
    /// Ends, under the stamper's lock, the access list of a record this save touched that has no restriction a person
    /// applied (PR 4c): a list exists only while one is on the record. The requests keep that rule, but two of them at once
    /// (lifting both categories, or lifting the last while the list is set) each decide before the other commits; this
    /// reads what both committed. Its change is audited, and the grants follow the list.
    /// </summary>
    private static async Task EndOrphanedListsAsync(AppDbContext db, Touched touched, Guid? userId, DateTime now, CancellationToken cancellationToken)
    {
        var ids = touched.Ledger.Concat(touched.AccessLists).Distinct().ToList();
        if (ids.Count == 0)
            return;
        var orphaned = await db.Set<RecordAccessListEntry>().IgnoreQueryFilters()
            .Where(e => ids.Contains(e.RecordId)
                        && !db.Set<RecordRestriction>().IgnoreQueryFilters().Any(r => r.RecordId == e.RecordId && r.LiftedAtUtc == null))
            .ToListAsync(cancellationToken);
        foreach (var record in orphaned.GroupBy(e => e.RecordId))
        {
            db.Set<RecordAccessListEntry>().RemoveRange(record);
            touched.AccessLists.Add(record.Key);
            var first = record.First();
            db.AuditLogReadModels.Add(AuditLogReadModel.CreateAccess(new AuditAccessEntry
            {
                Category = AuditCategories.Change,
                ActionType = "RecordAccessListChanged",
                EventType = "RecordAccessListChanged",
                Outcome = AuditOutcomes.Succeeded,
                Severity = "Information",
                OccurredOnUtc = now,
                JurisdictionId = first.JurisdictionId,
                AgencyId = first.AgencyId,
                UserId = userId,
                Source = AuditSources.System,
                CorrelationId = AuditScope.Current?.CorrelationId,
                Subjects = [new AuditSubject(first.RecordType, first.RecordId, null)],
                Message = $"The {RestrictableRecordTypes.Noun(first.RecordType)}'s access list ended: no restriction a person applied is on it.",
                Payload = System.Text.Json.JsonSerializer.Serialize(new
                {
                    usersAdded = Array.Empty<Guid>(),
                    usersRemoved = record.Where(e => e.UserId is not null).Select(e => e.UserId),
                    unitsAdded = Array.Empty<Guid>(),
                    unitsRemoved = record.Where(e => e.UnitId is not null).Select(e => e.UnitId),
                }),
            }, userDisplayName: null));
        }
    }

    /// <summary>The first key of the stamper's advisory locks; other locks in this database use other numbers.</summary>
    internal const int StampLockSpace = 0x13C4;

    /// <summary>Above this many records a save locks the flags table instead of each record (PostgreSQL's lock table is small).</summary>
    internal const int MostRecordLocks = 256;

    /// <summary>
    /// Serialises the stamps of a record for the rest of the save's transaction (PostgreSQL only; SQLite, the tests'
    /// database, writes one transaction at a time). Each save reads the ledger and the flags row only once it holds the
    /// lock, so two saves that change one record's restrictions at once (one lifting Sensitive while another applies
    /// Internal, or a Juvenile recompute beside either) are stamped one after the other, and the second reads what the
    /// first committed. An ordinary save takes the flags table in ROW EXCLUSIVE mode (which other saves share) and an
    /// advisory lock per record, in key order; a save over more records than <see cref="MostRecordLocks"/> (a setting's
    /// recompute of an agency, the rebuild, the backfill) takes the table in EXCLUSIVE mode instead, which waits for the
    /// ordinary saves under way and holds the next ones back before they read, without a lock per record.
    /// </summary>
    internal static async Task LockRecordsAsync(AppDbContext db, IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken)
    {
        if (recordIds.Count == 0 || !db.Database.IsNpgsql())
            return;
        if (recordIds.Count > MostRecordLocks)
        {
            await db.Database.ExecuteSqlRawAsync("LOCK TABLE \"RestrictedRecords\" IN EXCLUSIVE MODE", cancellationToken);
            return;
        }
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE \"RestrictedRecords\" IN ROW EXCLUSIVE MODE", cancellationToken);
        var keys = recordIds.Select(id => id.GetHashCode()).Distinct().Order().ToArray();
        await db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock({0}, k) FROM (SELECT k FROM unnest({1}) AS k ORDER BY k) AS ordered",
            [StampLockSpace, keys], cancellationToken);
    }

    /// <summary>The bits the stamper decides: Juvenile from the record, Sensitive and Internal from the ledger.</summary>
    private const RecordRestrictions Decided = RecordRestrictions.Juvenile | RecordRestrictions.Sensitive | RecordRestrictions.Internal;

    private static async Task<Dictionary<Guid, RecordFacts>> JuvenileIncidentsAsync(AppDbContext db, List<Guid> ids, CancellationToken cancellationToken)
    {
        var incidents = await db.Set<Incident>().IgnoreQueryFilters().AsNoTracking()
            .Where(i => ids.Contains(i.Id))
            .Select(i => new { i.Id, i.JurisdictionId, i.AgencyId, i.RecordNumber, i.OccurredOn, i.OccurredOnOffsetMinutes, i.CreatedAt, i.IsDeleted })
            .ToListAsync(cancellationToken);
        if (incidents.Count == 0)
            return [];

        var rules = await RulesAsync(db, incidents.Select(i => (i.JurisdictionId, i.AgencyId)), cancellationToken);

        var involvements = await db.Set<NameInvolvement>().IgnoreQueryFilters().AsNoTracking()
            .Where(i => i.OwnerType == RestrictableRecordTypes.Incident && ids.Contains(i.OwnerId) && !i.IsDeleted)
            .Select(i => new { i.OwnerId, i.NameId, i.RoleId, Born = i.Snapshot != null ? i.Snapshot.DateOfBirth : null, i.EstimatedAgeHigh })
            .ToListAsync(cancellationToken);
        var offenders = await db.Set<Incident>().IgnoreQueryFilters().AsNoTracking()
            .Where(i => ids.Contains(i.Id))
            .SelectMany(i => i.Offenders)
            .Select(o => new { o.IncidentId, o.NameId, o.Age })
            .ToListAsync(cancellationToken);
        var arrestees = await (
                from link in db.Set<IncidentArrestLink>().AsNoTracking()
                join arrest in db.Set<Arrest>().IgnoreQueryFilters().AsNoTracking() on link.ArrestId equals arrest.Id
                where ids.Contains(link.IncidentId) && !arrest.IsDeleted
                select new { link.IncidentId, arrest.Id, arrest.NameId })
            .ToListAsync(cancellationToken);
        var arrestIds = arrestees.Select(a => a.Id).ToList();
        var arresteeCopies = await db.Set<ArrestNameSnapshot>().IgnoreQueryFilters().AsNoTracking()
            .Where(s => arrestIds.Contains(s.ArrestId))
            .Select(s => new { s.ArrestId, s.DateOfBirth })
            .ToListAsync(cancellationToken);

        var births = await BirthsAsync(db,
            involvements.Select(i => (Guid?)i.NameId).Concat(offenders.Select(o => o.NameId)).Concat(arrestees.Select(a => a.NameId)),
            cancellationToken);

        // Grouped once: the rebuild and a setting change recompute every record of an agency in one call.
        var involvementsOf = involvements.ToLookup(i => i.OwnerId);
        var offendersOf = offenders.ToLookup(o => o.IncidentId);
        var arresteesOf = arrestees.ToLookup(a => a.IncidentId);
        var arresteeCopiesOf = arresteeCopies.ToLookup(s => s.ArrestId, s => s.DateOfBirth);

        var result = new Dictionary<Guid, RecordFacts>();
        foreach (var incident in incidents)
        {
            var rule = rules[incident.AgencyId];
            var conduct = incident.OccurredOn is { } occurred
                ? OccurrenceDates(occurred, incident.OccurredOnOffsetMinutes)
                : AroundUtc(incident.CreatedAt);

            var juvenileInvolvements = involvementsOf[incident.Id].Where(i => rule.RoleIds.Contains(i.RoleId))
                .Where(i => JuvenileRule.IsJuvenile([i.Born, births.GetValueOrDefault(i.NameId)], i.EstimatedAgeHigh, conduct, rule.JuvenileAge))
                .ToList();
            var juvenileOffenders = offendersOf[incident.Id]
                .Where(o => JuvenileRule.IsJuvenile(
                    [o.NameId is { } n ? births.GetValueOrDefault(n) : null], NibrsAgeHigh(o.Age), conduct, rule.JuvenileAge))
                .ToList();
            var juvenileArrestees = arresteesOf[incident.Id]
                .Where(a => JuvenileRule.IsJuvenile(
                    [a.NameId is { } n ? births.GetValueOrDefault(n) : null, .. arresteeCopiesOf[a.Id]],
                    null, conduct, rule.JuvenileAge))
                .ToList();
            var juvenile = juvenileInvolvements.Count + juvenileOffenders.Count + juvenileArrestees.Count > 0;
            var subjects = juvenileInvolvements.Select(i => (Guid?)i.NameId)
                .Concat(juvenileOffenders.Select(o => o.NameId))
                .Concat(juvenileArrestees.Select(a => a.NameId))
                .OfType<Guid>()
                .ToHashSet();
            result[incident.Id] = new RecordFacts(incident.JurisdictionId, incident.AgencyId, incident.RecordNumber, juvenile,
                incident.IsDeleted, subjects.Count == 0 ? NoSubjects : subjects);
        }
        return result;
    }

    private static async Task<Dictionary<Guid, RecordFacts>> JuvenileArrestsAsync(AppDbContext db, List<Guid> ids, CancellationToken cancellationToken)
    {
        var arrests = await db.Set<Arrest>().IgnoreQueryFilters().AsNoTracking()
            .Where(a => ids.Contains(a.Id))
            .Select(a => new { a.Id, a.JurisdictionId, a.AgencyId, a.RecordNumber, a.NameId, a.ArrestedAt, a.IsDeleted })
            .ToListAsync(cancellationToken);
        if (arrests.Count == 0)
            return [];

        var rules = await RulesAsync(db, arrests.Select(a => (a.JurisdictionId, a.AgencyId)), cancellationToken);
        var copies = await db.Set<ArrestNameSnapshot>().IgnoreQueryFilters().AsNoTracking()
            .Where(s => ids.Contains(s.ArrestId))
            .Select(s => new { s.ArrestId, s.DateOfBirth })
            .ToListAsync(cancellationToken);
        // The conduct is the incident's, not the arrest's (Texas Family Code 51.02(2)): the earliest linked occurrence.
        var occurred = await (
                from link in db.Set<IncidentArrestLink>().AsNoTracking()
                join incident in db.Set<Incident>().IgnoreQueryFilters().AsNoTracking() on link.IncidentId equals incident.Id
                where ids.Contains(link.ArrestId) && !incident.IsDeleted
                select new { link.ArrestId, incident.OccurredOn, incident.OccurredOnOffsetMinutes })
            .ToListAsync(cancellationToken);
        var births = await BirthsAsync(db, arrests.Select(a => a.NameId), cancellationToken);
        var occurredOf = occurred.Where(o => o.OccurredOn is not null)
            .ToLookup(o => o.ArrestId, o => OccurrenceDates(o.OccurredOn!.Value, o.OccurredOnOffsetMinutes));
        // And the date of each offense the arrest is for, which no linked incident may say (post-MVP item 5).
        var offenses = (await db.Set<ArrestChargeLink>().IgnoreQueryFilters().AsNoTracking()
                .Where(l => ids.Contains(l.ArrestId) && !l.IsDeleted && l.OffenseDate != null)
                .Select(l => new { l.ArrestId, l.OffenseDate })
                .ToListAsync(cancellationToken))
            .ToLookup(l => l.ArrestId, l => (DateTime?)l.OffenseDate!.Value.ToDateTime(TimeOnly.MinValue));
        var copiesOf = copies.ToLookup(c => c.ArrestId, c => c.DateOfBirth);

        var result = new Dictionary<Guid, RecordFacts>();
        foreach (var arrest in arrests)
        {
            var rule = rules[arrest.AgencyId];
            DateTime?[] conduct = [arrest.ArrestedAt, .. occurredOf[arrest.Id].SelectMany(dates => dates), .. offenses[arrest.Id]];
            DateTime?[] born = [arrest.NameId is { } n ? births.GetValueOrDefault(n) : null, .. copiesOf[arrest.Id]];
            var juvenile = JuvenileRule.IsJuvenile(born, null, conduct, rule.JuvenileAge);
            result[arrest.Id] = new RecordFacts(arrest.JurisdictionId, arrest.AgencyId, arrest.RecordNumber, juvenile, arrest.IsDeleted,
                juvenile && arrest.NameId is { } arrestee ? new HashSet<Guid> { arrestee } : NoSubjects);
        }
        return result;
    }

    private static async Task<Dictionary<Guid, RecordFacts>> JuvenileCitationsAsync(AppDbContext db, List<Guid> ids, CancellationToken cancellationToken)
    {
        var citations = await db.Set<Citation>().IgnoreQueryFilters().AsNoTracking()
            .Where(c => ids.Contains(c.Id))
            .Select(c => new { c.Id, c.JurisdictionId, c.AgencyId, c.RecordNumber, c.DefendantNameId, c.IssueDate, c.IsDeleted })
            .ToListAsync(cancellationToken);
        if (citations.Count == 0)
            return [];

        var rules = await RulesAsync(db, citations.Select(c => (c.JurisdictionId, c.AgencyId)), cancellationToken);
        var copies = await db.Set<CitationNameSnapshot>().IgnoreQueryFilters().AsNoTracking()
            .Where(s => ids.Contains(s.CitationId))
            .Select(s => new { s.CitationId, s.DateOfBirth })
            .ToListAsync(cancellationToken);
        var births = await BirthsAsync(db, citations.Select(c => c.DefendantNameId), cancellationToken);
        var copiesOf = copies.ToLookup(c => c.CitationId, c => c.DateOfBirth);

        var result = new Dictionary<Guid, RecordFacts>();
        foreach (var citation in citations)
        {
            var rule = rules[citation.AgencyId];
            // A citation is written at the offense, so the issue date is the conduct date.
            DateTime?[] born = [citation.DefendantNameId is { } n ? births.GetValueOrDefault(n) : null, .. copiesOf[citation.Id]];
            var juvenile = JuvenileRule.IsJuvenile(born, null, [citation.IssueDate], rule.JuvenileAge);
            result[citation.Id] = new RecordFacts(citation.JurisdictionId, citation.AgencyId, citation.RecordNumber, juvenile,
                citation.IsDeleted, juvenile && citation.DefendantNameId is { } defendant ? new HashSet<Guid> { defendant } : NoSubjects);
        }
        return result;
    }

    /// <summary>
    /// A field contact (roadmap 1.17, D15; Texas Family Code 58.008): juvenile when a person on it, in one of the agency's
    /// restricting roles, was under the juvenile age on the contact's date, by the name record's date of birth, the copy's, or
    /// the high end of the estimated age. Only those persons are its juvenile subjects; the adult driver beside them is not.
    /// </summary>
    private static async Task<Dictionary<Guid, RecordFacts>> JuvenileFieldContactsAsync(AppDbContext db, List<Guid> ids, CancellationToken cancellationToken)
    {
        var contacts = await db.Set<FieldContact>().IgnoreQueryFilters().AsNoTracking()
            .Where(c => ids.Contains(c.Id) && c.DisposedAtUtc == null)
            .Select(c => new { c.Id, c.JurisdictionId, c.AgencyId, c.RecordNumber, c.ContactedAtUtc, c.ContactedAtOffsetMinutes, c.IsDeleted })
            .ToListAsync(cancellationToken);
        if (contacts.Count == 0)
            return [];

        var rules = await RulesAsync(db, contacts.Select(c => (c.JurisdictionId, c.AgencyId)), cancellationToken);
        var persons = await db.Set<FieldContact>().IgnoreQueryFilters().AsNoTracking()
            .Where(c => ids.Contains(c.Id))
            .SelectMany(c => c.Persons)
            .Select(p => new { p.FieldContactId, p.Role, p.NameId, Born = p.Snapshot != null ? p.Snapshot.DateOfBirth : null, p.EstimatedAgeHigh })
            .ToListAsync(cancellationToken);
        var births = await BirthsAsync(db, persons.Select(p => p.NameId), cancellationToken);
        var personsOf = persons.ToLookup(p => p.FieldContactId);

        var result = new Dictionary<Guid, RecordFacts>();
        foreach (var contact in contacts)
        {
            var rule = rules[contact.AgencyId];
            var conduct = OccurrenceDates(contact.ContactedAtUtc, contact.ContactedAtOffsetMinutes);
            var juveniles = personsOf[contact.Id].Where(p => rule.ContactRoles.Contains(p.Role))
                .Where(p => JuvenileRule.IsJuvenile(
                    [p.Born, p.NameId is { } n ? births.GetValueOrDefault(n) : null], p.EstimatedAgeHigh, conduct, rule.JuvenileAge))
                .ToList();
            var subjects = juveniles.Select(p => p.NameId).OfType<Guid>().ToHashSet();
            result[contact.Id] = new RecordFacts(contact.JurisdictionId, contact.AgencyId, contact.RecordNumber, juveniles.Count > 0,
                contact.IsDeleted, subjects.Count == 0 ? NoSubjects : subjects);
        }
        return result;
    }

    /// <summary>Each name's date of birth, deleted names included: a deleted name still holds a true date of birth.</summary>
    private static async Task<Dictionary<Guid, DateTime?>> BirthsAsync(DbContext db, IEnumerable<Guid?> nameIds, CancellationToken cancellationToken)
    {
        var ids = nameIds.OfType<Guid>().Distinct().ToList();
        if (ids.Count == 0)
            return [];
        return await db.Set<Name>().IgnoreQueryFilters().AsNoTracking()
            .Where(n => ids.Contains(n.Id))
            .ToDictionaryAsync(n => n.Id, n => n.DateOfBirth, cancellationToken);
    }

    /// <summary>The high end of a reported NIBRS offender age ("16", "1517"); null when unknown or unreadable.</summary>
    private static int? NibrsAgeHigh(string? age) =>
        Modules.Records.Domain.Common.Nibrs.NibrsAge.TryParse(age, allowInfantCodes: false, out var parsed, out _) ? parsed?.High : null;

    private static async Task<IReadOnlyList<(string Type, Guid Id)>> NarrativeOwnersAsync(AppDbContext db, HashSet<Guid> narratives, CancellationToken cancellationToken)
    {
        if (narratives.Count == 0)
            return [];
        var ids = narratives.ToList();
        var owners = await db.NarrativeLinks.IgnoreQueryFilters().AsNoTracking()
            .Where(l => ids.Contains(l.NarrativeId))
            .Select(l => new { l.OwnerType, l.OwnerId })
            .Distinct()
            .ToListAsync(cancellationToken);
        return owners.Where(o => RestrictableRecordTypes.All.Contains(o.OwnerType)).Select(o => (o.OwnerType, o.OwnerId)).ToList();
    }

    /// <summary>
    /// One change row per agency that counts the flags changed and names no record: for the stamps of the records that stay when
    /// a court order removes another (roadmap 1.20 D21, D25). A row for each would tell whoever reads the trail, beside the
    /// order's, which record the order reached.
    /// </summary>
    private static void AuditCounts(AppDbContext db, List<FlagChange> changes, Guid? userId, DateTime now)
    {
        foreach (var agency in changes.GroupBy(c => (c.JurisdictionId, c.AgencyId)))
            db.AuditLogReadModels.Add(GrantRow(
                agency.Key.JurisdictionId, agency.Key.AgencyId, userId, now,
                "RecordRestrictionsRecomputed",
                $"Computed restrictions were set again from the records: {agency.Count()} changed.",
                new { changed = agency.Count() },
                subjects: []));
    }

    private static AuditLogReadModel AuditRow(FlagChange change, Guid? userId, DateTime now)
    {
        var action = change.Applied ? "RecordRestrictionApplied" : "RecordRestrictionLifted";
        var type = RestrictableRecordTypes.Noun(change.RecordType);
        return AuditLogReadModel.CreateAccess(new AuditAccessEntry
        {
            Category = AuditCategories.Change,
            ActionType = action,
            EventType = action,
            Outcome = AuditOutcomes.Succeeded,
            Severity = "Information",
            OccurredOnUtc = now,
            JurisdictionId = change.JurisdictionId,
            AgencyId = change.AgencyId,
            UserId = userId,
            Source = AuditSources.System,
            // Read with the request that caused it: its access row and the change rows of the same save carry this id.
            CorrelationId = AuditScope.Current?.CorrelationId,
            Subjects = [new AuditSubject(change.RecordType, change.RecordId, change.RecordNumber)],
            Message = change.Applied
                ? change.RecordType == RestrictableRecordTypes.FieldContact
                    ? $"The {type} became a juvenile record: a person on it was under the juvenile age at the contact."
                    : $"The {type} became a juvenile record: a subject was under the juvenile age at the conduct."
                : $"The {type} is no longer a juvenile record.",
            Payload = System.Text.Json.JsonSerializer.Serialize(new { restriction = nameof(RecordRestrictions.Juvenile), computed = true }),
        }, userDisplayName: null);
    }

    /// <summary>Adds the grants a save calls for, once each, against the rows already stored.</summary>
    private sealed class GrantWriter(AppDbContext db, DateTime now)
    {
        private readonly HashSet<(Guid RecordId, Guid UserId, RecordAccessReason Reason)> _known = [];
        private readonly HashSet<Guid> _loaded = [];
        private readonly Dictionary<Guid, (Guid JurisdictionId, Guid AgencyId)?> _owners = [];

        public async Task LoadAsync(IEnumerable<Guid> recordIds, CancellationToken cancellationToken)
        {
            var ids = recordIds.Where(_loaded.Add).ToList();
            if (ids.Count == 0)
                return;
            foreach (var g in await db.Set<RecordAccessGrant>().AsNoTracking()
                         .Where(g => ids.Contains(g.RecordId))
                         .Select(g => new { g.RecordId, g.UserId, g.Reason })
                         .ToListAsync(cancellationToken))
                _known.Add((g.RecordId, g.UserId, g.Reason));
        }

        public async Task EnsureAsync(string recordType, Guid recordId, Guid userId, RecordAccessReason reason, CancellationToken cancellationToken)
        {
            if (userId == Guid.Empty || !RestrictableRecordTypes.All.Contains(recordType) || !_known.Add((recordId, userId, reason)))
                return;
            if (await OwnerAsync(recordType, recordId, cancellationToken) is not { } owner)
                return;
            db.Set<RecordAccessGrant>().Add(new RecordAccessGrant(owner.JurisdictionId, owner.AgencyId, recordType, recordId, userId, reason, now));
        }

        /// <summary>
        /// The records among the save's contributions that its user could see when the save began (D21). A contributor
        /// grant is for taking part in a record one can see, so that it is not lost when the record becomes restricted;
        /// it is never a way to come to see one. A save can touch records its user cannot see: a name merge moves the
        /// person's links on every record, another agency's and a restricted one included, and a projection may write a
        /// record on the user's behalf. Seen: a record this save creates; or one of the user's active agency, of a type
        /// they can read, that carried no restriction they do not qualify for, or on which they already held a grant.
        /// </summary>
        /// <param name="actor">The saving user's access; null for a context without an access provider, whose queries see every record.</param>
        public async Task<HashSet<Guid>> SeenBeforeAsync(Touched touched, Guid userId, RecordAccess? actor, CancellationToken cancellationToken)
        {
            var ids = touched.Contributed.Select(c => c.Id).Distinct().ToList();
            if (actor is null)
                return [.. ids];

            var seen = new HashSet<Guid>();
            if (ids.Count == 0)
                return seen;

            // As stored: this save's own stamps are not written yet, so these are the restrictions of when it began.
            var restrictedBefore = await db.Set<RestrictedRecord>().AsNoTracking()
                .Where(r => ids.Contains(r.RecordId))
                .ToDictionaryAsync(r => r.RecordId, r => r.Restrictions, cancellationToken);
            var unqualified = actor.UnqualifiedRestrictions;
            foreach (var (type, id) in touched.Contributed)
            {
                if (touched.Created.Contains(id))
                {
                    seen.Add(id);
                    continue;
                }
                if (actor.AgencyId == Guid.Empty || !actor.CanReadOwner(type)
                    || await OwnerAsync(type, id, cancellationToken) is not { } owner || owner.AgencyId != actor.AgencyId)
                    continue;

                // What they do not qualify for on it by permission: a category held at unit or division scope (roadmap 1.3, PR 5,
                // second part) covers a record owned within their unit or division subtree, or by no unit, where it was when the
                // save began: the unit a move in this save replaced (the save is written by now), else the unit as stored.
                var lacking = restrictedBefore.TryGetValue(id, out var restrictions) ? restrictions & unqualified : 0;
                if (lacking != 0 && (lacking & (int)actor.QualifiesInUnitSubtree) != 0)
                    lacking = actor.UnqualifiedOn(restrictions,
                        touched.UnitsBefore.TryGetValue(id, out var before) ? before : await OwningUnitAsync(type, id, cancellationToken));
                if (lacking == 0 || _known.Any(g => g.RecordId == id && g.UserId == userId)
                    || await CoveredByListedUnitAsync(id, lacking, actor, cancellationToken))
                    seen.Add(id);
            }
            return seen;
        }

        /// <summary>
        /// True when a unit on the record's access list covers the user (PR 4c): they saw it through the list, as the
        /// visibility rule lets them. An entry a unit's default wrote covers them past its own category only (PR 4c, third
        /// part), as the rule reads it: <paramref name="lacking"/> is what they do not qualify for on the record by permission.
        /// Asked only for a record hidden from them otherwise, so the agency's structure is read only then.
        /// </summary>
        private async Task<bool> CoveredByListedUnitAsync(Guid recordId, int lacking, RecordAccess actor, CancellationToken cancellationToken)
        {
            var units = actor.CoveringUnitIds.ToList();
            if (units.Count == 0)
                return false;
            var listed = await db.Set<RecordAccessListEntry>().AsNoTracking()
                .Where(l => l.RecordId == recordId && l.UnitId != null && units.Contains(l.UnitId.Value))
                .Select(l => l.LimitedTo)
                .ToListAsync(cancellationToken);
            return listed.Any(only => only is not { } limited || (lacking & ~limited) == 0);
        }

        /// <summary>The record's owning unit as stored (null: none, or no such record), past every filter.</summary>
        private async Task<Guid?> OwningUnitAsync(string recordType, Guid recordId, CancellationToken cancellationToken) => recordType switch
        {
            RestrictableRecordTypes.Incident => await db.Set<Incident>().IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.Id == recordId).Select(x => x.OwningUnitId).FirstOrDefaultAsync(cancellationToken),
            RestrictableRecordTypes.Arrest => await db.Set<Arrest>().IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.Id == recordId).Select(x => x.OwningUnitId).FirstOrDefaultAsync(cancellationToken),
            RestrictableRecordTypes.Citation => await db.Set<Citation>().IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.Id == recordId).Select(x => x.OwningUnitId).FirstOrDefaultAsync(cancellationToken),
            RestrictableRecordTypes.FieldContact => await db.Set<FieldContact>().IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.Id == recordId).Select(x => x.OwningUnitId).FirstOrDefaultAsync(cancellationToken),
            _ => throw new InvalidOperationException($"No owning unit for {recordType}."),
        };

        public async Task AddAuthorsAsync(Touched touched, CancellationToken cancellationToken)
        {
            foreach (var (type, ids) in new[]
                     {
                         (RestrictableRecordTypes.Incident, touched.Incidents),
                         (RestrictableRecordTypes.Arrest, touched.Arrests),
                         (RestrictableRecordTypes.Citation, touched.Citations),
                         (RestrictableRecordTypes.FieldContact, touched.FieldContacts),
                     })
            {
                if (ids.Count == 0)
                    continue;
                var idList = ids.ToList();
                var authors = type switch
                {
                    RestrictableRecordTypes.Incident => await db.Set<Incident>().IgnoreQueryFilters().AsNoTracking()
                        .Where(x => idList.Contains(x.Id)).Select(x => new Author(x.Id, x.JurisdictionId, x.AgencyId, x.CreatedBy)).ToListAsync(cancellationToken),
                    RestrictableRecordTypes.Arrest => await db.Set<Arrest>().IgnoreQueryFilters().AsNoTracking()
                        .Where(x => idList.Contains(x.Id)).Select(x => new Author(x.Id, x.JurisdictionId, x.AgencyId, x.CreatedBy)).ToListAsync(cancellationToken),
                    RestrictableRecordTypes.Citation => await db.Set<Citation>().IgnoreQueryFilters().AsNoTracking()
                        .Where(x => idList.Contains(x.Id)).Select(x => new Author(x.Id, x.JurisdictionId, x.AgencyId, x.CreatedBy)).ToListAsync(cancellationToken),
                    _ => await db.Set<FieldContact>().IgnoreQueryFilters().AsNoTracking()
                        .Where(x => idList.Contains(x.Id) && x.DisposedAtUtc == null).Select(x => new Author(x.Id, x.JurisdictionId, x.AgencyId, x.CreatedBy)).ToListAsync(cancellationToken),
                };
                foreach (var author in authors)
                {
                    _owners[author.Id] = (author.JurisdictionId, author.AgencyId);
                    await EnsureAsync(type, author.Id, author.CreatedBy, RecordAccessReason.Author, cancellationToken);
                }
            }
        }

        private sealed record Author(Guid Id, Guid JurisdictionId, Guid AgencyId, Guid CreatedBy);

        /// <summary>
        /// Sets the investigator and task-assignee grants of each incident's case, and of the live arrests and citations
        /// linked to the incident, to who holds those parts now (the previous investigator's and closed tasks' rows end).
        /// An arrest or citation linked to several incidents gets the parts of each. The arrests and citations the save
        /// touched are set too: one it unlinked from an incident is touched and no longer linked, and the parts of the
        /// case it left end on it.
        /// </summary>
        public async Task SyncCaseGrantsAsync(
            IReadOnlyCollection<Guid> incidentIds,
            IReadOnlyCollection<Guid> touchedArrests,
            IReadOnlyCollection<Guid> touchedCitations,
            CancellationToken cancellationToken)
        {
            if (incidentIds.Count == 0)
                return;
            var incidents = incidentIds.ToList();

            var arrestIds = (await Links<IncidentArrestLink>(db)
                    .Where(l => incidents.Contains(l.IncidentId)).Select(l => l.ArrestId).Distinct().ToListAsync(cancellationToken))
                .Union(touchedArrests).ToList();
            var citationIds = (await Links<IncidentCitationLink>(db)
                    .Where(l => incidents.Contains(l.IncidentId)).Select(l => l.CitationId).Distinct().ToListAsync(cancellationToken))
                .Union(touchedCitations).ToList();

            // Every incident each of those records is linked to, for the union of their cases' parts.
            var arrestLinks = (await Links<IncidentArrestLink>(db)
                    .Where(l => arrestIds.Contains(l.ArrestId)).Select(l => new { RecordId = l.ArrestId, l.IncidentId }).ToListAsync(cancellationToken))
                .ToLookup(l => l.RecordId, l => l.IncidentId);
            var citationLinks = (await Links<IncidentCitationLink>(db)
                    .Where(l => citationIds.Contains(l.CitationId)).Select(l => new { RecordId = l.CitationId, l.IncidentId }).ToListAsync(cancellationToken))
                .ToLookup(l => l.RecordId, l => l.IncidentId);
            var allIncidents = incidents
                .Concat(arrestLinks.SelectMany(g => g))
                .Concat(citationLinks.SelectMany(g => g))
                .Distinct().ToList();

            var investigators = (await db.Set<Case>().IgnoreQueryFilters().AsNoTracking()
                    .Where(c => allIncidents.Contains(c.IncidentId) && !c.IsDeleted && c.PrimaryInvestigatorUserId != null)
                    .Select(c => new { c.IncidentId, UserId = c.PrimaryInvestigatorUserId!.Value })
                    .ToListAsync(cancellationToken))
                .ToLookup(c => c.IncidentId, c => c.UserId);
            var assignees = (await db.Set<CaseTask>().IgnoreQueryFilters().AsNoTracking()
                    .Where(t => allIncidents.Contains(t.IncidentId) && t.Status == CaseTaskStatus.Open)
                    .Select(t => new { t.IncidentId, UserId = t.AssigneeUserId })
                    .ToListAsync(cancellationToken))
                .ToLookup(t => t.IncidentId, t => t.UserId);

            // An arrest or citation with no link left has no incident, so no part of a case reaches it any more.
            var targets = new List<(string Type, Guid Id, IReadOnlyList<Guid> Incidents)>();
            targets.AddRange(incidents.Select(i => (RestrictableRecordTypes.Incident, i, (IReadOnlyList<Guid>)[i])));
            targets.AddRange(arrestIds.Select(id => (RestrictableRecordTypes.Arrest, id, (IReadOnlyList<Guid>)arrestLinks[id].Distinct().ToList())));
            targets.AddRange(citationIds.Select(id => (RestrictableRecordTypes.Citation, id, (IReadOnlyList<Guid>)citationLinks[id].Distinct().ToList())));

            var targetIds = targets.Select(t => t.Id).ToList();
            var stored = (await db.Set<RecordAccessGrant>()
                    .Where(g => targetIds.Contains(g.RecordId)
                                && (g.Reason == RecordAccessReason.Investigator || g.Reason == RecordAccessReason.TaskAssignee))
                    .ToListAsync(cancellationToken))
                .ToLookup(g => g.RecordId);

            foreach (var (type, id, linked) in targets)
            {
                var wanted = linked.SelectMany(i => investigators[i]).Select(userId => (UserId: userId, Reason: RecordAccessReason.Investigator))
                    .Concat(linked.SelectMany(i => assignees[i]).Select(userId => (UserId: userId, Reason: RecordAccessReason.TaskAssignee)))
                    .ToHashSet();
                foreach (var row in stored[id])
                {
                    if (!wanted.Remove((row.UserId, row.Reason)))
                    {
                        db.Set<RecordAccessGrant>().Remove(row);
                        _known.Remove((row.RecordId, row.UserId, row.Reason));
                    }
                    else
                    {
                        _known.Add((row.RecordId, row.UserId, row.Reason));
                    }
                }
                foreach (var (userId, reason) in wanted)
                    await EnsureAsync(type, id, userId, reason, cancellationToken);
            }
        }

        /// <summary>
        /// Sets the <see cref="RecordAccessReason.OfficerOfRecord"/> grant of each incident and field contact to its reporting
        /// officer, and of each arrest to its arresting officer (PR 2), now (post-MVP item 1): one named gets it, one replaced loses it. Read as this
        /// save wrote the officers, past every filter: it decides, it never shows. Whoever names such an officer was refused if
        /// that officer could not see the record already (D21: a grant is never a way to come to see a record), so this only
        /// keeps the named officer's sight of it.
        /// </summary>
        public async Task SyncOfficerGrantsAsync(string recordType, IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken)
        {
            if (recordIds.Count == 0)
                return;
            var ids = recordIds.ToList();
            var answering = OfficerOfRecordRoles.Answering(recordType);
            var named = (await db.Set<OfficerOfRecord>().IgnoreQueryFilters().AsNoTracking()
                    .Where(o => ids.Contains(o.OwnerId) && o.OwnerType == recordType
                                && o.Role == answering && o.UserId != null)
                    .Select(o => new { o.OwnerId, UserId = o.UserId!.Value })
                    .ToListAsync(cancellationToken))
                .ToLookup(o => o.OwnerId, o => o.UserId);
            var stored = (await db.Set<RecordAccessGrant>()
                    .Where(g => ids.Contains(g.RecordId) && g.Reason == RecordAccessReason.OfficerOfRecord)
                    .ToListAsync(cancellationToken))
                .ToLookup(g => g.RecordId);

            foreach (var id in ids)
            {
                var wanted = named[id].ToHashSet();
                foreach (var row in stored[id])
                {
                    if (!wanted.Remove(row.UserId))
                    {
                        db.Set<RecordAccessGrant>().Remove(row);
                        _known.Remove((row.RecordId, row.UserId, row.Reason));
                    }
                    else
                    {
                        _known.Add((row.RecordId, row.UserId, row.Reason));
                    }
                }
                foreach (var userId in wanted)
                    await EnsureAsync(recordType, id, userId, RecordAccessReason.OfficerOfRecord, cancellationToken);
            }
        }

        private async Task<(Guid JurisdictionId, Guid AgencyId)?> OwnerAsync(string recordType, Guid recordId, CancellationToken cancellationToken)
        {
            if (_owners.TryGetValue(recordId, out var known))
                return known;
            var owner = recordType switch
            {
                RestrictableRecordTypes.Incident => await db.Set<Incident>().IgnoreQueryFilters().AsNoTracking()
                    .Where(x => x.Id == recordId).Select(x => new { x.JurisdictionId, x.AgencyId }).FirstOrDefaultAsync(cancellationToken),
                RestrictableRecordTypes.Arrest => await db.Set<Arrest>().IgnoreQueryFilters().AsNoTracking()
                    .Where(x => x.Id == recordId).Select(x => new { x.JurisdictionId, x.AgencyId }).FirstOrDefaultAsync(cancellationToken),
                RestrictableRecordTypes.Citation => await db.Set<Citation>().IgnoreQueryFilters().AsNoTracking()
                    .Where(x => x.Id == recordId).Select(x => new { x.JurisdictionId, x.AgencyId }).FirstOrDefaultAsync(cancellationToken),
                RestrictableRecordTypes.FieldContact => await db.Set<FieldContact>().IgnoreQueryFilters().AsNoTracking()
                    .Where(x => x.Id == recordId && x.DisposedAtUtc == null).Select(x => new { x.JurisdictionId, x.AgencyId }).FirstOrDefaultAsync(cancellationToken),
                _ => throw new InvalidOperationException($"No owner for {recordType}."),
            };
            return _owners[recordId] = owner is null ? null : (owner.JurisdictionId, owner.AgencyId);
        }
    }
}
