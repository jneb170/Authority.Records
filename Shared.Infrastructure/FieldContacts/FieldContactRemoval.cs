using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.CourtOrderRegister;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.FieldContacts;

/// <inheritdoc cref="IFieldContactRemoval"/>
public sealed class FieldContactRemoval(IAuditTombstones tombstones) : IFieldContactRemoval
{
    /// <summary>
    /// The tables that keep something of a contact beside its own, each with the column that names it: every row of these goes. The contact's own
    /// tables are emptied through the contact (<see cref="FieldContact.RemovePersonalData"/>). A test holds this list, with
    /// <see cref="KeptBesides"/>, against <see cref="CourtOrderStoreCatalog"/>.
    /// </summary>
    internal static readonly IReadOnlyList<(string Table, string Column)> Beside =
    [
        ("FieldContactHolds", "FieldContactId"),
        ("FieldContactReadModels", "Id"),
        ("RestrictedRecords", "RecordId"),
        ("RecordRestrictionLedger", "RecordId"),
        ("RecordAccessGrants", "RecordId"),
        ("RecordAccessListEntries", "RecordId"),
        ("JuvenileOnlyNameRecords", "RecordId"),
        ("WorkNotices", "RecordId"),
        .. Areas,
    ];

    /// <summary>What the background job writes of a contact without its row: emptied last, under the job's own lock.</summary>
    private static IReadOnlyList<(string Table, string Column)> Areas => [("ReportAreaStamps", "OwnerId"), ("ReportAreaStampHistory", "OwnerId")];

    /// <summary>
    /// The tables that go on naming a contact, and why: its reporting officer, whom the record of the stop keeps (the officers beside them go);
    /// the disposal itself; and the log of lookups in the state and national files, which the state may audit and which is kept as long as the
    /// access log is, whatever becomes of the record a lookup was run for (roadmap 1G.1, D20).
    /// </summary>
    internal static readonly IReadOnlyList<string> KeptBesides = ["OfficersOfRecord", "FieldContactDisposalLines", "Lookups"];

    /// <summary>The requests that list the contacts of a person, a vehicle or an address, on its own page: their entries are about that one.</summary>
    private static readonly string[] PagesThatList =
        [nameof(GetFieldContactsForNameQuery), nameof(GetFieldContactsForVehicleQuery), nameof(GetFieldContactsForLocationQuery)];

    public async Task<IFieldContactRemovalRun> BeginAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> contactIds, CancellationToken cancellationToken)
    {
        var context = db as AppDbContext
            ?? throw new InvalidOperationException("Field contacts are disposed of on the records database's own context.");
        if (context.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("A disposal is carried out in a transaction of its own.");
        var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await OrBusyAsync(() => HoldAsync(context, contactIds, cancellationToken));
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
        return new Run(context, transaction, tombstones);
    }

    /// <summary>
    /// Moves the concurrency token of each contact, and of each deleted report one is tied to. The write waits for whoever has the row now, so the
    /// caller's next read sees what they saved; whoever read it before and saves after finds that it moved. Then takes the lock that a contact's marks
    /// are written under: a save that changes them without the contact's row, a birth date corrected on a person's own record, comes first or finds
    /// nobody on the contact. After the rows, as in every other save.
    /// </summary>
    private static async Task HoldAsync(AppDbContext db, IReadOnlyCollection<Guid> contactIds, CancellationToken cancellationToken)
    {
        var token = Guid.NewGuid().ToByteArray();
        await db.FieldContacts.IgnoreQueryFilters().Where(c => contactIds.Contains(c.Id) && c.DisposedAtUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.RowVersion, token), cancellationToken);

        var links = await db.FieldContacts.IgnoreQueryFilters().AsNoTracking().Where(c => contactIds.Contains(c.Id))
            .SelectMany(c => c.Links).Select(l => new { l.RecordType, l.RecordId }).Distinct().ToListAsync(cancellationToken);
        await Hold(db.Incidents, InvolvementOwnerTypes.Incident);
        await Hold(db.Arrests, InvolvementOwnerTypes.Arrest);
        await Hold(db.Citations, InvolvementOwnerTypes.Citation);
        await RecordRestrictionStamper.LockRecordsAsync(db, contactIds, cancellationToken);

        async Task Hold<T>(IQueryable<T> reports, string type) where T : AggregateRoot
        {
            var ids = links.Where(l => l.RecordType == type).Select(l => l.RecordId).ToList();
            if (ids.Count > 0)
                await reports.IgnoreQueryFilters().Where(r => ids.Contains(r.Id) && r.IsDeleted)
                    .ExecuteUpdateAsync(set => set.SetProperty(r => r.RowVersion, token), cancellationToken);
        }
    }

    /// <summary>
    /// A disposal that waits for somebody who waits for it, or whose contact somebody saved first, is undone whole, and may be confirmed again.
    /// </summary>
    private static async Task OrBusyAsync(Func<Task> step)
    {
        try
        {
            await step();
        }
        catch (Exception exception) when (exception is DbUpdateConcurrencyException || AppDbContextAuditWriter.IsBusy(exception))
        {
            throw new DomainException(FieldContactDisposal.BusyCode,
                "Somebody saved something about one of these field contacts at the same moment. Nothing was removed. Try again.");
        }
    }

    private sealed class Run(AppDbContext db, IDbContextTransaction transaction, IAuditTombstones tombstones) : IFieldContactRemovalRun
    {
        public Task RemoveAsync(
            IReadOnlyCollection<FieldContact> contacts, TimeZoneInfo agencyZone, DateTime nowUtc, CancellationToken cancellationToken) =>
            OrBusyAsync(() => RemoveThemAsync(contacts, agencyZone, nowUtc, cancellationToken));

        private async Task RemoveThemAsync(
            IReadOnlyCollection<FieldContact> contacts, TimeZoneInfo agencyZone, DateTime nowUtc, CancellationToken cancellationToken)
        {
            var ids = contacts.Select(c => c.Id).ToList();
            var jurisdictionId = contacts.Select(c => c.JurisdictionId).Distinct().Single();
            // Read while the contacts still say it. The people and vehicles as the audit log and the messages may name them: by their lines.
            var names = contacts.SelectMany(c => c.Persons).Select(p => p.NameId).OfType<Guid>().ToHashSet();
            var gone = ids.Concat(contacts.SelectMany(c => c.Persons).Select(p => p.Id))
                .Concat(contacts.SelectMany(c => c.Vehicles).Select(v => v.Id))
                .Concat(await db.FieldContactHolds.IgnoreQueryFilters().AsNoTracking()
                    .Where(h => ids.Contains(h.FieldContactId)).Select(h => h.Id).ToListAsync(cancellationToken))
                .ToHashSet();

            var about = await AboutAsync(contacts, cancellationToken);
            var closed = await ClosedByAsync(contacts, cancellationToken);

            foreach (var contact in contacts)
                contact.RemovePersonalData(nowUtc, agencyZone);
            await db.SaveDisposedAsync(cancellationToken);

            var tables = new CourtOrderTables(db);
            foreach (var (table, column) in Beside.Except(Areas))
                await tables.DeleteAsync(tables[table], tables[table].Column(column), ids, cancellationToken);
            await db.OfficersOfRecord.IgnoreQueryFilters()
                .Where(o => ids.Contains(o.OwnerId) && o.OwnerType == RestrictableRecordTypes.FieldContact && o.Role != OfficerOfRecordRoles.Reporting)
                .ExecuteDeleteAsync(cancellationToken);
            // What a merge moved: the person's line, and the contact it was on. Undoing the merge passes over the contact.
            var written = ids.Select(id => id.ToString("D")).ToList();
            await db.Set<NameMergeEntry>()
                .Where(e => e.Kind == NameMergeEntryKinds.FieldContactPerson && written.Contains(e.Detail!))
                .ExecuteDeleteAsync(cancellationToken);

            // An event of the contact still to be delivered, or one that could not be, holds what was typed about it.
            foreach (var messages in CourtOrderStoreCatalog.All.Where(s => CourtOrderStoreRules.For(s, CourtOrders.Remove) == CourtOrderStoreEffect.Searched))
            {
                var table = tables[messages.Table];
                var found = await tables.SearchAsync(
                    table, table.Column("Content"), table.Columns("AggregateId").FirstOrDefault(), gone, cancellationToken);
                if (found.Count > 0)
                    await tables.DeleteAsync(table, table.KeyColumns[0], found.Select(f => f.Id).Distinct().ToList(), cancellationToken);
            }

            // Who may find each person now: a name left on juveniles' records alone closes with this, and one that a contact closed stays closed
            // by itself, or destroying a child's contact would show the child to everybody.
            if (names.Count > 0)
            {
                var touched = new RecordRestrictionStamper.Touched();
                touched.NameIds.UnionWith(names.Concat(closed.Keys));
                foreach (var (nameId, by) in closed)
                    touched.ClosedByDisposed[nameId] = by;
                await RecordRestrictionStamper.ApplyAsync(db, touched, userId: null, actor: null, db.SaveStampsAsync, cancellationToken);
            }

            // The job that gives reports their areas saves its own before this deletes them, or comes after the commit and finds no contact.
            await ReportAreaStamping.LockAsync(db, ids, cancellationToken);
            foreach (var (table, column) in Areas)
                await tables.DeleteAsync(tables[table], tables[table].Column(column), ids, cancellationToken);

            await tombstones.ReplaceAsync(db, new AuditTombstoneRequest(jurisdictionId)
            {
                Removed = gone.ToDictionary(id => id),
                Numbers = contacts.ToDictionary(c => (RestrictableRecordTypes.FieldContact, c.RecordNumber), c => c.Id),
                People = about,
                WithWhatWasAsked = true,
            }, cancellationToken);
        }

        /// <summary>
        /// Whom, which vehicles and which addresses the contacts were about: an entry of the audit log that names one of them beside the contact says of
        /// them that there was one. Those that are on it, and those whose own page listed it before a merge or a correction took them off it.
        /// </summary>
        private async Task<List<AuditPersonOnRecord>> AboutAsync(IReadOnlyCollection<FieldContact> contacts, CancellationToken cancellationToken)
        {
            var ids = contacts.Select(c => c.Id).ToList();
            var listed = await db.Set<AuditEntrySubjectReadModel>().IgnoreQueryFilters().AsNoTracking()
                .Where(s => s.RecordType == AuditSubjects.FieldContact && ids.Contains(s.RecordId!.Value))
                .Join(db.AuditLogReadModels.IgnoreQueryFilters().Where(e => PagesThatList.Contains(e.EventType) && e.AggregateId != Guid.Empty), s => s.AuditEntryId, e => e.Id,
                    (s, e) => new { Of = e.AggregateId, Contact = s.RecordId!.Value })
                .Distinct().ToListAsync(cancellationToken);
            return contacts.SelectMany(c => c.Persons.Select(p => p.NameId).Concat(c.Vehicles.Select(v => v.VehicleId)).Append(c.LocationId).OfType<Guid>()
                    .Select(of => new AuditPersonOnRecord(of, c.Id, c.Id)))
                .Concat(listed.Select(l => new AuditPersonOnRecord(l.Of, l.Contact, l.Contact))).Distinct().ToList();
        }

        /// <summary>
        /// The names the contacts close (D15), each with whose contact it is and the marks it carries: a contact's juvenile subjects, and everybody on it
        /// once it is marked as anything else. Where a merge moved the person's line to the name that was kept, it is the name that was on the contact:
        /// it closes the other for as long as the merge stands, and is closed itself once it is undone, when the contact is no longer there to go back.
        /// </summary>
        private async Task<Dictionary<Guid, (Guid JurisdictionId, Guid AgencyId, RecordRestrictions Restrictions)>> ClosedByAsync(
            IReadOnlyCollection<FieldContact> contacts, CancellationToken cancellationToken)
        {
            var closed = new Dictionary<Guid, (Guid JurisdictionId, Guid AgencyId, RecordRestrictions Restrictions)>();
            var ids = contacts.Select(c => c.Id).ToList();
            var marks = await db.Set<RestrictedRecord>().IgnoreQueryFilters().AsNoTracking()
                .Where(r => ids.Contains(r.RecordId)).ToDictionaryAsync(r => r.RecordId, r => r.Flags, cancellationToken);
            if (marks.Count == 0)
                return closed;

            var facts = await new RecordRestrictionStamper.FactsCache(db).GetAsync(RestrictableRecordTypes.FieldContact, marks.Keys, cancellationToken);
            var closing = (from contact in contacts
                           where marks.ContainsKey(contact.Id)
                           from person in contact.Persons
                           where person.NameId is { } name && ((marks[contact.Id] & ~RecordRestrictions.Juvenile) != RecordRestrictions.None
                                                               || facts[contact.Id].JuvenileSubjects.Contains(name))
                           select (Contact: contact, Line: person.Id, Name: person.NameId!.Value)).ToList();
            var lines = closing.Select(c => c.Line).ToList();
            var moved = (await db.Set<NameMergeEntry>().AsNoTracking()
                    .Where(e => e.Kind == NameMergeEntryKinds.FieldContactPerson && lines.Contains(e.ItemId!.Value))
                    .Join(db.Set<NameMerge>().Where(m => m.UnmergedAtUtc == null), e => e.MergeId, m => m.Id,
                        (e, m) => new { Line = e.ItemId!.Value, m.RetiredNameId, m.MergedAtUtc })
                    .ToListAsync(cancellationToken))
                .ToLookup(m => m.Line);
            // By any name of it: a second merge leaves the line on a name it retires where the contact names the one it keeps on another line.
            var familyOf = (await JuvenileOnlyNames.FamiliesAsync(db, closing.Select(c => c.Name), cancellationToken)).Values
                .SelectMany(family => family, (family, member) => (member, family)).ToDictionary(f => f.member, f => f.family);
            foreach (var (contact, line, name) in closing)
            {
                // The first merge moved the line from the name it was written with, unless it was given to somebody else since.
                var was = moved[line].OrderBy(m => m.MergedAtUtc).Select(m => (Guid?)m.RetiredNameId)
                    .FirstOrDefault(retired => familyOf[name].Contains(retired!.Value)) ?? name;
                closed[was] = (contact.JurisdictionId, contact.AgencyId, marks[contact.Id] | (closed.TryGetValue(was, out var also) ? also.Restrictions : RecordRestrictions.None));
            }
            return closed;
        }

        public async Task CommitAsync(CancellationToken cancellationToken)
        {
            await OrBusyAsync(() => transaction.CommitAsync(cancellationToken));
            // The disposal's own change row, now that it is there to stay.
            AuditScope.Current?.MarkChangeRowsWritten();
        }

        public async ValueTask DisposeAsync() => await transaction.DisposeAsync();
    }
}
