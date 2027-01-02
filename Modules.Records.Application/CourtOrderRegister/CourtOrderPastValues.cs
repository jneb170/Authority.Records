using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.History;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>A past value that a line of an order closed.</summary>
/// <param name="Names">Whose it is: the name record it stands on, or where a merge since undone had brought it there, the one it was brought from.</param>
/// <param name="Field">One of <see cref="CourtOrders.NameFields"/>.</param>
internal sealed record CourtOrderClosedValue(Guid FactId, IReadOnlyList<Guid> Names, string Field);

/// <summary>A field of a name to clear, as the seal finds it.</summary>
/// <param name="Held">What it held until now; null where it was empty.</param>
public sealed record CourtOrderFieldToClose(Guid LineId, Guid NameId, string Field, string? Held);

/// <summary>
/// What the four fields of a name that a custodian decides before a seal (B7) held before, in the name's history (roadmap 1.29, D16). One answer covers the field, now and
/// past. What is cleared is closed with the line (<see cref="IndexFact.ClosedByOrderLineId"/>): only a custodian of the order's agency reads it, and it is no value
/// that the record shows again. It goes where the current value would: open again with the lift, to another line that still seals a record of the person, or deleted where
/// the line gives up what it kept because its record was removed.
/// </summary>
/// <remarks>
/// Written past the context's save, like all a court order does to a record: in the order's transaction, with the names held, so that the next read in it finds it and no
/// trail of the record tells of it.
/// </remarks>
public static class CourtOrderPastValues
{
    private static readonly IReadOnlyDictionary<string, string> KeyOf = CourtOrders.NameFields.ToDictionary(
        field => field, field => IndexFactCatalog.Of(typeof(Name)).Single(f => f.Parts is [{ } part] && part.Property == field).Key, StringComparer.Ordinal);

    private static readonly IReadOnlyDictionary<string, string> FieldOf = KeyOf.ToDictionary(k => k.Value, k => k.Key, StringComparer.Ordinal);

    private static readonly List<string> Keys = [.. KeyOf.Values];

    /// <summary>What a past value says.</summary>
    internal static string Of(IndexFact fact) => fact.Value ?? fact.Text!;

    private static IQueryable<IndexFact> All(IApplicationDbContext db) =>
        db.IndexFacts.Where(f => f.SubjectType == MasterIndexTypes.Name && f.ItemId == null && Keys.Contains(f.Field) && (f.Value != null || f.Text != null));

    /// <summary>
    /// The values that no report explains, by name and field: what a decision on the field covers beside what it holds now. One that came from a report is closed with
    /// that report, or is the report's to tell. One that a merge had given, and that its undoing took away, was never this person's.
    /// </summary>
    internal static async Task<ILookup<(Guid NameId, string Field), IndexFact>> ReadAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> names, CancellationToken cancellationToken) =>
        (names.Count == 0 ? [] : await All(db).AsNoTracking().Where(f => names.Contains(f.SubjectId) && f.ClosedByOrderLineId == null).ToListAsync(cancellationToken))
            .Where(IsAskedOf).ToLookup(f => (f.SubjectId, FieldOf[f.Field]));

    private static bool IsAskedOf(IndexFact fact) => fact is { UndoneAtUtc: null, SourceOwnerId: null, AlsoSourceOwnerId: null };

    /// <summary>
    /// Closes the past values of each field that is cleared, with the line that said so first. All that say what was decided: a value that stood there for a report that stays open as
    /// well, or the history would go on telling the number that was taken off. And what a merge since undone had brought of them to another name record.
    /// </summary>
    /// <returns>The fields that had any.</returns>
    public static async Task<IReadOnlySet<(Guid NameId, string Field)>> CloseAsync(
        IApplicationDbContext db, IReadOnlyCollection<CourtOrderFieldToClose> fields, CancellationToken cancellationToken)
    {
        var closing = await ToCloseAsync(db, fields, cancellationToken);
        foreach (var line in closing.GroupBy(c => c.Field.LineId))
        {
            var (id, facts) = (line.Key, line.Select(c => c.FactId).ToList());
            await db.IndexFacts.Where(f => facts.Contains(f.Id)).ExecuteUpdateAsync(s => s.SetProperty(f => f.ClosedByOrderLineId, id), cancellationToken);
        }
        return closing.Select(c => (c.Field.NameId, c.Field.Field)).ToHashSet();
    }

    /// <summary>Whether <see cref="CloseAsync"/> would find any.</summary>
    public static async Task<bool> HasAnyAsync(
        IApplicationDbContext db, IReadOnlyCollection<CourtOrderFieldToClose> fields, CancellationToken cancellationToken) =>
        (await ToCloseAsync(db, fields, cancellationToken)).Count > 0;

    private static async Task<IReadOnlyList<(Guid FactId, CourtOrderFieldToClose Field)>> ToCloseAsync(
        IApplicationDbContext db, IReadOnlyCollection<CourtOrderFieldToClose> fields, CancellationToken cancellationToken)
    {
        var of = fields.DistinctBy(f => (f.NameId, f.Field)).ToDictionary(f => (f.NameId, f.Field));
        if (of.Count == 0)
            return [];
        var names = of.Keys.Select(k => k.NameId).Distinct().ToList();
        var own = (await All(db).AsNoTracking().Where(f => names.Contains(f.SubjectId) && f.ClosedByOrderLineId == null).ToListAsync(cancellationToken))
            .ToLookup(f => (NameId: f.SubjectId, Field: FieldOf[f.Field]));
        var found = new Dictionary<Guid, CourtOrderFieldToClose>();
        foreach (var (key, field) in of)
        {
            var decided = own[key].Where(IsAskedOf).Select(Of).Append(field.Held).ToHashSet(StringComparer.Ordinal);
            foreach (var fact in own[key].Where(f => decided.Contains(Of(f))))
                found.TryAdd(fact.Id, field);
        }

        var merges = (await db.NameMerges.AsNoTracking().Where(m => names.Contains(m.RetiredNameId) && m.UnmergedAtUtc != null)
            .Select(m => new { m.Id, m.RetiredNameId }).ToListAsync(cancellationToken)).ToDictionary(m => m.Id, m => m.RetiredNameId);
        var undone = merges.Keys.ToList();
        foreach (var fact in await All(db).AsNoTracking()
                     .Where(f => f.UndoneAtUtc != null && f.ClosedByOrderLineId == null
                                 && ((f.RefersToNameId != null && names.Contains(f.RefersToNameId.Value)) || (f.MergeId != null && undone.Contains(f.MergeId.Value))))
                     .ToListAsync(cancellationToken))
            foreach (var name in new[] { fact.RefersToNameId, fact.MergeId is { } merge && merges.TryGetValue(merge, out var retired) ? retired : null })
                if (name is { } from && of.TryGetValue((from, FieldOf[fact.Field]), out var field))
                    found.TryAdd(fact.Id, field);
        return [.. found.Select(f => (f.Key, f.Value))];
    }

    /// <summary>
    /// The past values of contact rows that <paramref name="record"/> gave of one of <paramref name="people"/> while their name record was merged, by mistake, into
    /// another's: the row, and so the value, named that one then (<see cref="IndexFactNames"/>). They are the person's, so they go when an order takes the person
    /// out of the record (1.29, D15).
    /// </summary>
    /// <param name="access">Of the order's agency. Not the context's own: after a restore the check repeats the order, and nobody is signed in.</param>
    public static async Task<IReadOnlyList<Guid>> TypedAsContactAsync(
        IApplicationDbContext db, RecordAccess access, Guid record, IReadOnlySet<Guid> people, CancellationToken cancellationToken)
    {
        // Each of the two has an index of its own.
        var naming = db.IndexFacts.AsNoTracking().Where(f => f.SubjectType == MasterIndexTypes.Name && f.ItemId != null && f.RefersToNameId != null);
        var said = await naming.Where(f => f.SourceOwnerId == record).Select(f => f.ItemId!.Value).ToListAsync(cancellationToken);
        said.AddRange(await naming.Where(f => f.AlsoSourceOwnerId == record).Select(f => f.ItemId!.Value).ToListAsync(cancellationToken));
        return [.. (await TypedOnContactsAsync(db, access, said, people, cancellationToken)).Where(f => f.Fact.SourceOwnerId == record || f.Fact.AlsoSourceOwnerId == record)
            .Select(f => f.Fact.Id)];
    }

    /// <summary>
    /// The same of every report, for an order that removes the name records themselves. The merges go with them, and with those what told that the value was ever theirs:
    /// left, it would be read as the other one's.
    /// </summary>
    /// <param name="merges">The merges that go.</param>
    /// <param name="names">The name records that go.</param>
    /// <returns>By past value, which of the name records it is of.</returns>
    public static async Task<IReadOnlyList<(Guid FactId, Guid NameId)>> TypedAsContactAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<Guid> merges, IReadOnlySet<Guid> names, CancellationToken cancellationToken)
    {
        if (merges.Count == 0 || names.Count == 0)
            return [];
        var pointed = await db.NameMerges.AsNoTracking().Where(m => merges.Contains(m.Id))
            .SelectMany(m => m.Entries.Where(e => e.Kind == NameMergeEntryKinds.OrganizationContactReference && e.ItemId != null), (_, e) => e.ItemId!.Value)
            .ToListAsync(cancellationToken);
        return [.. (await TypedOnContactsAsync(db, access, pointed, names, cancellationToken)).Select(f => (f.Fact.Id, f.NameId))];
    }

    private static async Task<IReadOnlyList<(IndexFact Fact, Guid NameId)>> TypedOnContactsAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<Guid> details, IReadOnlySet<Guid> people, CancellationToken cancellationToken)
    {
        if (details.Count == 0)
            return [];
        var contacts = await db.Names.AsNoTracking().ReadToDecide(access).SelectMany(n => n.OrganizationContacts).Where(c => details.Contains(c.Id))
            .Select(c => new { c.Id, c.ContactNameId }).ToDictionaryAsync(c => c.Id, c => (Guid?)c.ContactNameId, cancellationToken);
        if (contacts.Count == 0)
            return [];
        var rows = contacts.Keys.ToList();
        var facts = await db.IndexFacts.AsNoTracking().Where(f => f.ItemId != null && rows.Contains(f.ItemId.Value)).ToListAsync(cancellationToken);
        var meant = await IndexFactNames.MeantAsync(db, facts, contacts, cancellationToken);
        return [.. facts.Where(f => meant.TryGetValue(f.Id, out var of) && people.Contains(of.NameId)).Select(f => (f, meant[f.Id].NameId))];
    }

    /// <summary>What these lines closed.</summary>
    /// <param name="onlyNames">Of these name records alone; null for all.</param>
    internal static async Task<IReadOnlyList<CourtOrderClosedValue>> ClosedByAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> lines, IReadOnlySet<Guid>? onlyNames, CancellationToken cancellationToken)
    {
        if (lines.Count == 0)
            return [];
        var facts = await All(db).AsNoTracking().Where(f => f.ClosedByOrderLineId != null && lines.Contains(f.ClosedByOrderLineId.Value))
            .Select(f => new { f.Id, f.SubjectId, f.Field, f.UndoneAtUtc, f.MergeId, f.RefersToNameId }).ToListAsync(cancellationToken);
        var merges = facts.Where(f => f.UndoneAtUtc is not null).Select(f => f.MergeId).OfType<Guid>().Distinct().ToList();
        var retired = merges.Count == 0 ? []
            : await db.NameMerges.AsNoTracking().Where(m => merges.Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.RetiredNameId, cancellationToken);
        return [.. facts.Select(f => new CourtOrderClosedValue(f.Id,
                f.UndoneAtUtc is null ? [f.SubjectId]
                    : [.. new[] { f.RefersToNameId, f.MergeId is { } merge && retired.TryGetValue(merge, out var from) ? from : null }.OfType<Guid>().Distinct().DefaultIfEmpty(f.SubjectId)],
                FieldOf[f.Field]))
            .Where(f => onlyNames is null || f.Names.Any(onlyNames.Contains))];
    }

    /// <summary>Closes them with the line that takes them over, and opens the others again or deletes them, as the field's own value is put back or given up.</summary>
    internal static async Task PassOnAsync(
        IApplicationDbContext db, IReadOnlyCollection<(Guid FactId, Guid? ToLineId)> values, bool putsBack, CancellationToken cancellationToken)
    {
        foreach (var to in values.GroupBy(v => v.ToLineId).ToList())
        {
            var (line, facts) = (to.Key, to.Select(v => v.FactId).ToList());
            if (line is not null || putsBack)
                await db.IndexFacts.Where(f => facts.Contains(f.Id)).ExecuteUpdateAsync(s => s.SetProperty(f => f.ClosedByOrderLineId, line), cancellationToken);
            else
            {
                // One that corrected another goes on without it, as when an order takes the other (the store catalog's rule).
                await db.IndexFacts.Where(f => f.CorrectsFactId != null && facts.Contains(f.CorrectsFactId.Value))
                    .ExecuteUpdateAsync(s => s.SetProperty(f => f.CorrectsFactId, (Guid?)null), cancellationToken);
                await db.IndexFacts.Where(f => facts.Contains(f.Id)).ExecuteDeleteAsync(cancellationToken);
            }
        }
    }
}
