using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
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
        ("ReportAreaStamps", "OwnerId"),
        ("ReportAreaStampHistory", "OwnerId"),
        ("RestrictedRecords", "RecordId"),
        ("RecordRestrictionLedger", "RecordId"),
        ("RecordAccessGrants", "RecordId"),
        ("RecordAccessListEntries", "RecordId"),
        ("JuvenileOnlyNameRecords", "RecordId"),
    ];

    /// <summary>
    /// The tables that go on naming a contact, and why: its reporting officer, whom the record of the stop keeps (the officers beside them go);
    /// and the disposal itself.
    /// </summary>
    internal static readonly IReadOnlyList<string> KeptBesides = ["OfficersOfRecord", "FieldContactDisposalLines"];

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
    /// caller's next read sees what they saved; whoever read it before and saves after finds that it moved.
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

            var closed = await ClosedByAsync(ids, names, cancellationToken);

            foreach (var contact in contacts)
                contact.RemovePersonalData(nowUtc, agencyZone);
            await db.SaveDisposedAsync(cancellationToken);

            var tables = new CourtOrderTables(db);
            foreach (var (table, column) in Beside)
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

            // Who may find each person now: a name left on juveniles' records alone closes with this, and a child's that nothing else is said of
            // stays closed, or destroying their contact would show them to everybody.
            if (names.Count > 0)
            {
                var touched = new RecordRestrictionStamper.Touched();
                touched.NameIds.UnionWith(names);
                foreach (var (nameId, by) in closed)
                    touched.ClosedByDisposed[nameId] = by;
                await RecordRestrictionStamper.ApplyAsync(db, touched, userId: null, actor: null, db.SaveStampsAsync, cancellationToken);
            }

            await tombstones.ReplaceAsync(db, new AuditTombstoneRequest(jurisdictionId)
            {
                Removed = gone.ToDictionary(id => id),
                Numbers = contacts.ToDictionary(c => (RestrictableRecordTypes.FieldContact, c.RecordNumber), c => c.Id),
            }, cancellationToken);
        }

        /// <summary>The people of the contacts whose names one of the contacts closes now (D15), each with whose contact it is and the marks it carries.</summary>
        private async Task<Dictionary<Guid, (Guid JurisdictionId, Guid AgencyId, RecordRestrictions Restrictions)>> ClosedByAsync(
            List<Guid> ids, HashSet<Guid> names, CancellationToken cancellationToken)
        {
            var rows = await db.Set<JuvenileOnlyNameRecord>().IgnoreQueryFilters().AsNoTracking()
                .Where(j => ids.Contains(j.RecordId) && names.Contains(j.NameId))
                .Join(db.Set<RestrictedRecord>().IgnoreQueryFilters(), j => j.RecordId, r => r.RecordId,
                    (j, r) => new { j.NameId, r.JurisdictionId, r.AgencyId, r.Restrictions })
                .ToListAsync(cancellationToken);
            return rows.GroupBy(r => r.NameId).ToDictionary(g => g.Key, g => (
                g.First().JurisdictionId, g.First().AgencyId, (RecordRestrictions)g.Aggregate(0, (all, r) => all | r.Restrictions)));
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
