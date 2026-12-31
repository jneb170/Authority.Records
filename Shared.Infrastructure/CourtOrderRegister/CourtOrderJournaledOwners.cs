using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// Who drove or owned a vehicle, or owned an item, on a record that an order left without its person: the journal says of which of them the order emptied the
/// name, and never whose it was. For somebody who was on the record in no other way that is all the journal has of them there, and no row of theirs comes back.
/// </summary>
internal static class CourtOrderJournaledOwners
{
    private const string Vehicles = "VehicleInvolvements";
    private const string Items = "PropertyInvolvements";

    /// <summary>One of those that names somebody.</summary>
    /// <param name="ChangedAtUtc">When somebody last saved the vehicle or the item on the record. An order writes past that, so a name entered after one is newer than its entry.</param>
    public sealed record Named(string Table, string Column, Guid Id, Guid NameId, DateTime ChangedAtUtc)
    {
        /// <summary>Whether it is as it was before the order, whose entry was written then: nobody saved it since, and it does not name whom the order put in the person's place.</summary>
        public bool IsFromBefore(DateTime writtenAtUtc, Guid? substitute) => ChangedAtUtc <= writtenAtUtc && NameId != substitute;
    }

    /// <summary>How many of these edits take a name off one.</summary>
    public static int Count(IEnumerable<CourtOrderEdit> edits) =>
        edits.SelectMany(e => e.Columns.Where(c => IsOne(e.Table, c) && e.Set[c] is null).Select(c => (e.Table, c, e.Id))).Distinct().Count();

    public static IEnumerable<(string Table, string Column, Guid Id)> In(IEnumerable<CourtOrderJournalContent> contents) =>
        contents.SelectMany(c => c.Emptied).Where(e => IsOne(e.Table, e.Column)).SelectMany(e => e.Ids.Select(id => (e.Table, e.Column, Guid.Parse(id)))).Distinct();

    /// <summary>Of those that the journal says were emptied, the ones that name somebody.</summary>
    public static async Task<IReadOnlyList<Named>> NamedAsync(
        AppDbContext db, IEnumerable<CourtOrderJournalContent> contents, CancellationToken cancellationToken)
    {
        var emptied = In(contents).ToHashSet();
        if (emptied.Count == 0)
            return [];
        var vehicles = emptied.Where(e => e.Table == Vehicles).Select(e => e.Id).Distinct().ToList();
        var items = emptied.Where(e => e.Table == Items).Select(e => e.Id).Distinct().ToList();
        var ofVehicles = await db.VehicleInvolvements.IgnoreQueryFilters().AsNoTracking()
            .Where(v => vehicles.Contains(v.Id) && (v.DriverNameId != null || v.OwnerNameId != null))
            .Select(v => new { v.Id, v.DriverNameId, v.OwnerNameId, ChangedAt = v.ModifiedAt ?? v.CreatedAt }).ToListAsync(cancellationToken);
        var ofItems = await db.PropertyInvolvements.IgnoreQueryFilters().AsNoTracking().Where(p => items.Contains(p.Id) && p.OwnerNameId != null)
            .Select(p => new { p.Id, p.OwnerNameId, ChangedAt = p.ModifiedAt ?? p.CreatedAt }).ToListAsync(cancellationToken);
        return ofVehicles.SelectMany(v => new[] { (Column: nameof(VehicleInvolvement.DriverNameId), Name: v.DriverNameId), (Column: nameof(VehicleInvolvement.OwnerNameId), Name: v.OwnerNameId) }
                .Where(c => c.Name is not null).Select(c => new Named(Vehicles, c.Column, v.Id, c.Name!.Value, v.ChangedAt)))
            .Concat(ofItems.Select(p => new Named(Items, nameof(PropertyInvolvement.OwnerNameId), p.Id, p.OwnerNameId!.Value, p.ChangedAt)))
            .Where(n => emptied.Contains((n.Table, n.Column, n.Id))).ToList();
    }

    /// <summary>Of those that the line emptied, the ones that name somebody as they did before: each held against the entry that says it was emptied.</summary>
    /// <param name="substitute">Whom the order put in the person's place, who may be named since.</param>
    public static async Task<IReadOnlyList<Named>> AsBeforeAsync(
        AppDbContext db, CourtOrderJournaledLine line, Guid? substitute, CancellationToken cancellationToken)
    {
        var emptiedAt = line.Entries.SelectMany(e => In([e.Content]).Select(thing => (Thing: thing, e.WrittenAtUtc)))
            .GroupBy(e => e.Thing).ToDictionary(g => g.Key, g => g.Max(e => e.WrittenAtUtc));
        return (await NamedAsync(db, line.Contents, cancellationToken)).Where(n => n.IsFromBefore(emptiedAt[(n.Table, n.Column, n.Id)], substitute)).ToList();
    }

    private static bool IsOne(string table, string column) =>
        (table, column) is (Vehicles, nameof(VehicleInvolvement.DriverNameId) or nameof(VehicleInvolvement.OwnerNameId)) or (Items, nameof(PropertyInvolvement.OwnerNameId));
}
