using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;

namespace Shared.Infrastructure.Audit;

/// <summary>
/// Stamps each audit row a save adds with the restrictable record it is about (roadmap 1.3, PR 4c,
/// <see cref="AuditLogReadModel.RestrictedRecordId"/>), while what the row is about can still be read as it was: an
/// incident, arrest, citation or field contact named by id is stamped when the row is built; this finds the rest. A row naming its
/// record by number only is resolved in the row's agency; one of no agency (a platform administrator's) stays unstamped, because the stamp would
/// tell whoever typed the number that there is such a record and what it carries, and the audit viewer tells it by the number; a row whose payload names an owner or an incident, arrest,
/// citation or field contact takes that; a row about a part of a record (a case, its task, activity entry or filing, a narrative, a person
/// or item on a report, a photo, an attachment, a victim's pseudonym, a release copy) takes the part's record as it is now, so a refused
/// command naming only the part is withheld as a refused view of the record is (roadmap 1.4, #500). A row about a detail of a name in the
/// index takes the record the detail was learned from (roadmap 1.20; 3.3 D25), as its content names it. A row about no
/// record (a setting, a unit, a name in the index and nothing it was learned from) stays unstamped. The row of a list or an export is
/// marked, too, with each record on it that a court had sealed by then (<see cref="MarkSealedAsync"/>).
/// </summary>
/// <remarks>
/// The audit viewer withholds a row's text from a reader who may not see the stamped record, as it does for every record it
/// finds in the row when read, so a row keeps naming its record after the part that led to it is unlinked or moved. Read
/// past every query filter: the save may be the system's, or the audit writer's own context, and what is read only decides.
/// </remarks>
internal static class AuditRecordStamp
{
    /// <summary>Row types that are a part of a restrictable record and name only themselves.</summary>
    private static readonly HashSet<string> PartTypes =
    [
        AuditSubjects.Case, AuditSubjects.CaseFiling, AuditSubjects.CaseTask, AuditSubjects.CaseActivity, AuditSubjects.Narrative,
        AuditSubjects.Involvement, AuditSubjects.Mugshot, AuditSubjects.VictimPseudonym, AuditSubjects.ReleaseCopy,
        AuditSubjects.Attachment,
    ];

    public static async Task ApplyAsync(DbContext db, CancellationToken cancellationToken)
    {
        var added = db.ChangeTracker.Entries<AuditLogReadModel>().Where(e => e.State == EntityState.Added).Select(e => e.Entity).ToList();
        await StampAsync(db, added.Where(r => r.RestrictedRecordId is null).ToList(), cancellationToken);
        foreach (var row in added.Where(r => r.Category is AuditCategories.List or AuditCategories.Export))
            await MarkSealedAsync(db, row, cancellationToken);
    }

    private static async Task StampAsync(DbContext db, List<AuditLogReadModel> rows, CancellationToken cancellationToken)
    {
        var byNumber = new List<AuditLogReadModel>();
        var parts = new List<AuditLogReadModel>();
        foreach (var row in rows)
        {
            var payload = Properties(row.Payload);
            if (RestrictableRecordTypes.All.Contains(row.RecordType))
            {
                // A row typed as a record is about that record: the one its payload names as its own first, since a link's
                // or an output's row carries the link's or the output's id as its aggregate (round 2 of review), else its
                // subject, else its number.
                if (OwnId(payload, row.RecordType) is { } own)
                    row.StampRestrictedRecord(own);
                else if (row.AggregateId != Guid.Empty)
                    row.StampRestrictedRecord(row.AggregateId);
                else if (row.RecordNumber is not null && row.AgencyId is not null)
                    byNumber.Add(row);
                continue;
            }
            if (Owner(payload) is { } named)
                row.StampRestrictedRecord(named);
            else if (PartTypes.Contains(row.RecordType) && row.AggregateId != Guid.Empty)
                parts.Add(row);
        }

        await StampByNumberAsync(db, byNumber, cancellationToken);
        await StampPartsAsync(db, parts, cancellationToken);
    }

    /// <summary>A payload's top-level properties, matched without letter case (payloads are written in either); none when it is not a JSON object.</summary>
    private static Dictionary<string, JsonElement> Properties(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload) || payload[0] != '{')
            return [];
        try
        {
            using var document = JsonDocument.Parse(payload);
            return document.RootElement.EnumerateObject()
                .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Value.Clone(), StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// The record a row typed <paramref name="recordType"/> names as its own in its payload: <c>{type}Id</c> (an arrest's
    /// link row names its <c>ArrestId</c>), or <c>SubjectId</c> with <c>SubjectRecordType</c> the row's type (a print or a
    /// release of the record).
    /// </summary>
    private static Guid? OwnId(Dictionary<string, JsonElement> properties, string recordType) =>
        Id(properties, recordType + "Id")
        ?? (properties.TryGetValue("SubjectRecordType", out var subjectType) && subjectType.ValueKind == JsonValueKind.String
            && subjectType.GetString() == recordType
                ? Id(properties, "SubjectId")
                : null);

    /// <summary>
    /// The restrictable record a row's payload names at its top level: an owner of a restrictable type (a person, narrative
    /// or photo on a report), else an incident, arrest, citation or field contact id (a case's task, a release copy, a link), else the
    /// report a name's detail or description was learned from.
    /// </summary>
    private static Guid? Owner(Dictionary<string, JsonElement> properties) =>
        OwnerAt(properties, "OwnerType", "OwnerId")
        ?? Id(properties, "IncidentId") ?? Id(properties, "ArrestId") ?? Id(properties, "CitationId") ?? Id(properties, "FieldContactId")
        ?? OwnerAt(properties, "SourceOwnerType", "SourceOwnerId");

    private static Guid? OwnerAt(Dictionary<string, JsonElement> properties, string type, string id) =>
        properties.TryGetValue(type, out var ownerType) && ownerType.ValueKind == JsonValueKind.String
        && RestrictableRecordTypes.All.Contains(ownerType.GetString()!)
            ? Id(properties, id)
            : null;

    private static Guid? Id(Dictionary<string, JsonElement> properties, string name) =>
        properties.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String
        && Guid.TryParse(value.GetString(), out var id) && id != Guid.Empty
            ? id
            : null;

    /// <summary>The most ids one query is given.</summary>
    private const int IdsPerQuery = 5_000;

    /// <summary>
    /// Marks the row of a list or an export with the records on it that a court has sealed (roadmap 1.20; 3.3 D25): each it names, by id or by
    /// number, and the record of each part of one that it names (a case, a file, an evidence item), as the audit viewer reads a row about it.
    /// Now, because a seal says nothing later of when it was put on, and what a list held before it was on everybody's. So is each name on it that nothing
    /// but sealed records closes (roadmap 1.20 PR 10d): how many the list held would tell of that one as of a sealed record.
    /// <para>
    /// Not the report of a victim's pseudonym, which the row notes because the list showed the true name
    /// (<see cref="IAuditScope.ProtectedShown"/>) and not because the report was on it: a mark for that one would tell whoever looks the
    /// person up that they are on a sealed report.
    /// </para>
    /// </summary>
    private static async Task MarkSealedAsync(DbContext db, AuditLogReadModel row, CancellationToken cancellationToken)
    {
        List<(string Type, Guid? Id, long? Number)> named =
            [(row.RecordType, row.AggregateId == Guid.Empty ? null : row.AggregateId, row.RecordNumber),
             .. row.ListedSubjects.Where(s => s.RecordType != AuditSubjects.VictimPseudonym).Select(s => (s.RecordType, s.RecordId, s.RecordNumber))];
        var ids = named.Select(n => n.Id).Append(row.RestrictedRecordId).OfType<Guid>().ToHashSet();
        foreach (var byNumber in named.Where(n => n.Id is null && n.Number is not null && RestrictableRecordTypes.All.Contains(n.Type)).GroupBy(n => n.Type))
            ids.UnionWith((await ByNumberAsync(db, byNumber.Key, row.AgencyId, byNumber.Select(n => n.Number!.Value).Distinct().ToList(), cancellationToken)).Values);
        foreach (var some in named.Where(n => n.Id is not null).Select(n => (n.Type, Id: n.Id!.Value)).Distinct().Chunk(IdsPerQuery))
        {
            List<Guid> Ids(string type) => some.Where(n => n.Type == type).Select(n => n.Id).ToList();
            ids.UnionWith((await StoredOwnersAsync(db, Ids, cancellationToken)).Select(o => o.Record));
            ids.UnionWith((await EvidenceOwnersAsync(db, Ids, cancellationToken)).Select(o => o.Record));
        }

        var marked = new List<Guid>();
        foreach (var some in ids.Chunk(IdsPerQuery))
            marked.AddRange(await db.Set<RestrictedRecord>().IgnoreQueryFilters().AsNoTracking()
                .Where(r => (r.Restrictions & (int)RecordRestrictions.Sealed) != 0 && r.RecordType != CourtOrders.NameRecord && some.Contains(r.RecordId))
                .Select(r => r.RecordId).ToListAsync(cancellationToken));
        var names = named.Where(n => n.Type == AuditSubjects.Name && n.Id is not null).Select(n => n.Id!.Value).Distinct();
        var seals = db.Set<RestrictedRecord>().IgnoreQueryFilters().Where(r => (r.Restrictions & (int)RecordRestrictions.Sealed) != 0).Select(r => r.RecordId);
        var onRecords = db.Set<JuvenileOnlyNameRecord>().IgnoreQueryFilters().AsNoTracking();
        foreach (var some in names.Chunk(IdsPerQuery))
            marked.AddRange(await onRecords.Where(n => some.Contains(n.NameId) && seals.Contains(n.RecordId)
                    && !onRecords.Any(other => other.NameId == n.NameId && !other.RecordDeleted && !seals.Contains(other.RecordId)))
                .Select(n => n.NameId).Distinct().ToListAsync(cancellationToken));
        if (marked.Count > 0)
            db.AddRange(row.MarkSealed(marked));
    }

    /// <summary>The report that evidence was taken in on: an item's, that of a hold on it or on the report, and those of a request to dispose of items.</summary>
    private static async Task<List<(Guid Part, Guid Record)>> EvidenceOwnersAsync(
        DbContext db, Func<string, List<Guid>> idsOf, CancellationToken cancellationToken)
    {
        var owners = new List<(Guid Part, Guid Record)>();
        var items = db.Set<EvidenceItem>().IgnoreQueryFilters().AsNoTracking();
        if (idsOf(AuditSubjects.EvidenceItem) is { Count: > 0 } itemIds)
            owners.AddRange((await items.Where(i => itemIds.Contains(i.Id)).Select(i => new { i.Id, i.OwnerId }).ToListAsync(cancellationToken))
                .Select(i => (i.Id, i.OwnerId)));
        if (idsOf(AuditSubjects.EvidenceHold) is { Count: > 0 } holdIds)
        {
            var holds = db.Set<EvidenceHold>().IgnoreQueryFilters().AsNoTracking().Where(h => holdIds.Contains(h.Id));
            owners.AddRange((await holds.Where(h => h.OwnerId != null).Select(h => new { h.Id, OwnerId = h.OwnerId!.Value }).ToListAsync(cancellationToken))
                .Concat(await holds.Join(items, h => h.EvidenceItemId, i => (Guid?)i.Id, (h, i) => new { h.Id, i.OwnerId }).ToListAsync(cancellationToken))
                .Select(h => (h.Id, h.OwnerId)));
        }
        if (idsOf(AuditSubjects.EvidenceDisposition) is { Count: > 0 } requestIds)
            owners.AddRange((await db.Set<EvidenceDispositionItem>().IgnoreQueryFilters().AsNoTracking()
                    .Where(d => requestIds.Contains(d.EvidenceDispositionRequestId))
                    .Join(items, d => d.EvidenceItemId, i => i.Id, (d, i) => new { Id = d.EvidenceDispositionRequestId, i.OwnerId })
                    .Distinct().ToListAsync(cancellationToken))
                .Select(d => (d.Id, d.OwnerId)));
        return owners;
    }

    /// <summary>A row naming an incident, arrest, citation or field contact by number only, resolved in the row's own agency.</summary>
    private static async Task StampByNumberAsync(DbContext db, List<AuditLogReadModel> rows, CancellationToken cancellationToken)
    {
        foreach (var group in rows.GroupBy(r => (r.RecordType, r.AgencyId)))
        {
            var found = await ByNumberAsync(
                db, group.Key.RecordType, group.Key.AgencyId, group.Select(r => r.RecordNumber!.Value).Distinct().ToList(), cancellationToken);
            foreach (var row in group)
                if (found.TryGetValue(row.RecordNumber!.Value, out var id))
                    row.StampRestrictedRecord(id);
        }
    }

    /// <summary>The records of a restrictable type that have these numbers, by number: those of <paramref name="agencyId"/>, or of any agency.</summary>
    private static async Task<Dictionary<long, Guid>> ByNumberAsync(
        DbContext db, string recordType, Guid? agencyId, List<long> numbers, CancellationToken cancellationToken)
    {
        var found = recordType switch
        {
            RestrictableRecordTypes.Incident => await db.Set<Incident>().IgnoreQueryFilters().AsNoTracking()
                .Where(x => (agencyId == null || x.AgencyId == agencyId) && numbers.Contains(x.RecordNumber))
                .Select(x => new { Number = (long)x.RecordNumber, x.Id }).ToListAsync(cancellationToken),
            RestrictableRecordTypes.Arrest => await db.Set<Arrest>().IgnoreQueryFilters().AsNoTracking()
                .Where(x => (agencyId == null || x.AgencyId == agencyId) && numbers.Contains(x.RecordNumber))
                .Select(x => new { Number = (long)x.RecordNumber, x.Id }).ToListAsync(cancellationToken),
            RestrictableRecordTypes.FieldContact => await db.Set<FieldContact>().IgnoreQueryFilters().AsNoTracking()
                .Where(x => (agencyId == null || x.AgencyId == agencyId) && numbers.Contains(x.RecordNumber))
                .Select(x => new { Number = (long)x.RecordNumber, x.Id }).ToListAsync(cancellationToken),
            _ => await db.Set<Citation>().IgnoreQueryFilters().AsNoTracking()
                .Where(x => (agencyId == null || x.AgencyId == agencyId) && numbers.Contains(x.RecordNumber))
                .Select(x => new { Number = (long)x.RecordNumber, x.Id }).ToListAsync(cancellationToken),
        };
        return found.GroupBy(f => f.Number).ToDictionary(g => g.Key, g => g.First().Id);
    }

    /// <summary>
    /// A row about a part of a record, stamped with the part's record: the first of a restrictable type it is on, as stored
    /// or as this save adds it. A part on no restrictable record (a narrative on a name only) leaves the row unstamped.
    /// </summary>
    private static async Task StampPartsAsync(DbContext db, List<AuditLogReadModel> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
            return;
        List<Guid> Ids(string type) => rows.Where(r => r.RecordType == type).Select(r => r.AggregateId).Distinct().ToList();
        var owners = new List<(Guid Part, Guid Record)>();
        string[] restrictable = [.. RestrictableRecordTypes.All];

        // What this save adds is not stored yet: a narrative linked, a person put on a report or a photo uploaded to one in the
        // same save.
        owners.AddRange(db.ChangeTracker.Entries<NarrativeLink>().Where(e => e.State == EntityState.Added && restrictable.Contains(e.Entity.OwnerType))
            .Select(e => (e.Entity.NarrativeId, e.Entity.OwnerId)));
        owners.AddRange(db.ChangeTracker.Entries<InvolvementLink>().Where(e => e.State == EntityState.Added && restrictable.Contains(e.Entity.OwnerType))
            .Select(e => (e.Entity.Id, e.Entity.OwnerId)));
        owners.AddRange(db.ChangeTracker.Entries<MugshotLink>().Where(e => e.State == EntityState.Added && restrictable.Contains(e.Entity.OwnerType))
            .SelectMany(e => new[] { (e.Entity.Id, e.Entity.OwnerId), (e.Entity.MugshotId, e.Entity.OwnerId) }));
        owners.AddRange(db.ChangeTracker.Entries<CaseTask>().Where(e => e.State == EntityState.Added).Select(e => (e.Entity.Id, e.Entity.IncidentId)));
        owners.AddRange(db.ChangeTracker.Entries<CaseActivity>().Where(e => e.State == EntityState.Added).Select(e => (e.Entity.Id, e.Entity.IncidentId)));
        owners.AddRange(db.ChangeTracker.Entries<VictimPseudonym>().Where(e => e.State == EntityState.Added && restrictable.Contains(e.Entity.OwnerType))
            .Select(e => (e.Entity.Id, e.Entity.OwnerId)));
        owners.AddRange(db.ChangeTracker.Entries<ReleaseCopy>().Where(e => e.State == EntityState.Added && restrictable.Contains(e.Entity.RecordType))
            .Select(e => (e.Entity.Id, e.Entity.RecordId)));
        owners.AddRange(await StoredOwnersAsync(db, Ids, cancellationToken));

        var ownerOf = owners.Where(o => o.Record != Guid.Empty).GroupBy(o => o.Part).ToDictionary(g => g.Key, g => g.First().Record);
        foreach (var row in rows)
            if (ownerOf.TryGetValue(row.AggregateId, out var record))
                row.StampRestrictedRecord(record);
    }

    /// <summary>Each restrictable record that the named parts of records are on, as stored, the first one put on it first.</summary>
    /// <param name="idsOf">The ids of the parts of a kind (<see cref="PartTypes"/>).</param>
    private static async Task<List<(Guid Part, Guid Record)>> StoredOwnersAsync(
        DbContext db, Func<string, List<Guid>> idsOf, CancellationToken cancellationToken)
    {
        var owners = new List<(Guid Part, Guid Record)>();
        string[] restrictable = [.. RestrictableRecordTypes.All];
        if (idsOf(AuditSubjects.Case) is { Count: > 0 } cases)
            owners.AddRange((await db.Set<Case>().IgnoreQueryFilters().AsNoTracking().Where(c => cases.Contains(c.Id))
                .Select(c => new { c.Id, c.IncidentId }).ToListAsync(cancellationToken)).Select(c => (c.Id, c.IncidentId)));
        // A filing's change row is typed Case, with the filing's id (one moved to another name says no incident of its own).
        if (idsOf(AuditSubjects.CaseFiling).Concat(idsOf(AuditSubjects.Case)).ToList() is { Count: > 0 } filings)
            owners.AddRange((await db.Set<CaseFiling>().IgnoreQueryFilters().AsNoTracking().Where(f => filings.Contains(f.Id))
                .Select(f => new { f.Id, f.IncidentId }).ToListAsync(cancellationToken)).Select(f => (f.Id, f.IncidentId)));
        // A case's task or activity entry carries its incident, as its change rows do.
        if (idsOf(AuditSubjects.CaseTask) is { Count: > 0 } tasks)
            owners.AddRange((await db.Set<CaseTask>().IgnoreQueryFilters().AsNoTracking().Where(t => tasks.Contains(t.Id))
                .Select(t => new { t.Id, t.IncidentId }).ToListAsync(cancellationToken)).Select(t => (t.Id, t.IncidentId)));
        if (idsOf(AuditSubjects.CaseActivity) is { Count: > 0 } activities)
            owners.AddRange((await db.Set<CaseActivity>().IgnoreQueryFilters().AsNoTracking().Where(a => activities.Contains(a.Id))
                .Select(a => new { a.Id, a.IncidentId }).ToListAsync(cancellationToken)).Select(a => (a.Id, a.IncidentId)));
        if (idsOf(AuditSubjects.VictimPseudonym) is { Count: > 0 } pseudonyms)
            owners.AddRange((await db.Set<VictimPseudonym>().IgnoreQueryFilters().AsNoTracking()
                .Where(p => pseudonyms.Contains(p.Id) && restrictable.Contains(p.OwnerType))
                .Select(p => new { p.Id, p.OwnerId }).ToListAsync(cancellationToken)).Select(p => (p.Id, p.OwnerId)));
        if (idsOf(AuditSubjects.ReleaseCopy) is { Count: > 0 } copies)
            owners.AddRange((await db.Set<ReleaseCopy>().IgnoreQueryFilters().AsNoTracking()
                .Where(c => copies.Contains(c.Id) && restrictable.Contains(c.RecordType))
                .Select(c => new { c.Id, c.RecordId }).ToListAsync(cancellationToken)).Select(c => (c.Id, c.RecordId)));
        if (idsOf(AuditSubjects.Narrative) is { Count: > 0 } narratives)
            owners.AddRange((await db.Set<NarrativeLink>().IgnoreQueryFilters().AsNoTracking()
                .Where(l => narratives.Contains(l.NarrativeId) && restrictable.Contains(l.OwnerType))
                .OrderBy(l => l.CreatedAt)
                .Select(l => new { l.NarrativeId, l.OwnerId }).ToListAsync(cancellationToken)).Select(l => (l.NarrativeId, l.OwnerId)));
        if (idsOf(AuditSubjects.Involvement) is { Count: > 0 } involvements)
        {
            owners.AddRange(await InvolvementOwnersAsync<NameInvolvement>(db, involvements, restrictable, cancellationToken));
            owners.AddRange(await InvolvementOwnersAsync<PropertyInvolvement>(db, involvements, restrictable, cancellationToken));
            owners.AddRange(await InvolvementOwnersAsync<VehicleInvolvement>(db, involvements, restrictable, cancellationToken));
            owners.AddRange(await InvolvementOwnersAsync<LocationInvolvement>(db, involvements, restrictable, cancellationToken));
        }
        if (idsOf(AuditSubjects.Mugshot) is { Count: > 0 } mugshots)
            owners.AddRange((await db.Set<MugshotLink>().IgnoreQueryFilters().AsNoTracking()
                .Where(l => (mugshots.Contains(l.Id) || mugshots.Contains(l.MugshotId)) && restrictable.Contains(l.OwnerType))
                .OrderBy(l => l.CreatedAt)
                .Select(l => new { l.Id, l.MugshotId, l.OwnerId }).ToListAsync(cancellationToken))
                .SelectMany(l => new[] { (l.Id, l.OwnerId), (l.MugshotId, l.OwnerId) }));

        if (idsOf(AuditSubjects.Attachment) is { Count: > 0 } attachments)
            owners.AddRange(await AttachmentOwnersAsync(db, attachments, restrictable, cancellationToken));
        return owners;
    }

    /// <summary>
    /// The record each attachment is on (roadmap 1.8, D34), as this save adds it or as stored, removed or not: its incident,
    /// arrest or citation, or for a case's file the case's incident, so a row about a case's attachment (its title and
    /// description among the change rows) is withheld as a row about the case is. A file on the index stays unstamped.
    /// </summary>
    private static async Task<IEnumerable<(Guid Part, Guid Record)>> AttachmentOwnersAsync(
        DbContext db, List<Guid> ids, string[] restrictable, CancellationToken cancellationToken)
    {
        var files = db.ChangeTracker.Entries<Attachment>()
            .Where(e => e.State == EntityState.Added && ids.Contains(e.Entity.Id))
            .Select(e => (e.Entity.Id, e.Entity.OwnerType, e.Entity.OwnerId))
            .ToList();
        var stored = ids.Except(files.Select(f => f.Id)).ToList();
        if (stored.Count > 0)
            files.AddRange((await db.Set<Attachment>().IgnoreQueryFilters().AsNoTracking()
                    .Where(a => stored.Contains(a.Id))
                    .Select(a => new { a.Id, a.OwnerType, a.OwnerId }).ToListAsync(cancellationToken))
                .Select(a => (a.Id, a.OwnerType, a.OwnerId)));

        var owners = files.Where(f => restrictable.Contains(f.OwnerType)).Select(f => (f.Id, f.OwnerId)).ToList();
        var onCases = files.Where(f => f.OwnerType == AttachmentOwnerTypes.Case).ToList();
        if (onCases.Count > 0)
        {
            var caseIds = onCases.Select(f => f.OwnerId).Distinct().ToList();
            var incidentOf = await db.Set<Case>().IgnoreQueryFilters().AsNoTracking().Where(c => caseIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => c.IncidentId, cancellationToken);
            owners.AddRange(onCases.Where(f => incidentOf.ContainsKey(f.OwnerId)).Select(f => (f.Id, incidentOf[f.OwnerId])));
        }
        return owners;
    }

    private static async Task<IEnumerable<(Guid Part, Guid Record)>> InvolvementOwnersAsync<T>(
        DbContext db, List<Guid> ids, string[] restrictable, CancellationToken cancellationToken) where T : InvolvementLink =>
        (await db.Set<T>().IgnoreQueryFilters().AsNoTracking()
            .Where(i => ids.Contains(i.Id) && restrictable.Contains(i.OwnerType))
            .Select(i => new { i.Id, i.OwnerId }).ToListAsync(cancellationToken))
        .Select(i => (i.Id, i.OwnerId));
}
