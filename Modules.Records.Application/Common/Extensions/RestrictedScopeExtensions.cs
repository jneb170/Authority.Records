using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common.Extensions;

/// <summary>
/// Restricted access at a scope, decided record by record outside a query (roadmap 1.3, PR 5, second part): which of a
/// restricted record's categories a user does not qualify for by permission, once the restricted-access permissions they hold
/// at unit or division scope have covered the records their unit or division subtree owns, or no unit owns (D9). For the checks
/// that read a record's restrictions into memory (the audit viewer's redaction, the access log's basis); the queries apply the
/// same rule through <c>WhereVisibleTo</c> and the Visibility filter. The restriction requests do not use it: marking, lifting
/// and access lists need each category agency-wide (<c>RestrictableRecords.RequireQualifies</c>).
/// </summary>
/// <remarks>
/// A record's owning unit is read from the record itself, in the user's active agency, deleted records included
/// (<c>ReadToDecide</c>): it decides and is never shown. A record not found there (another agency's, or one that does not
/// exist) is qualified for agency-wide only, which fails closed. Who took part in the record (a grant, its access list) is the
/// caller's to add.
/// </remarks>
internal static class RestrictedScopeExtensions
{
    /// <summary>
    /// For each record of <paramref name="records"/> (its id, its type of <see cref="RestrictableRecordTypes"/> and its
    /// restriction flags), the categories the user does not qualify for on it by permission (<see cref="RecordAccess.UnqualifiedOn"/>).
    /// </summary>
    public static async Task<Dictionary<Guid, int>> UnqualifiedOnAsync(
        IApplicationDbContext db, RecordAccess access, IEnumerable<(Guid RecordId, string RecordType, int Restrictions)> records,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, int>();
        var byUnit = new List<(Guid RecordId, string RecordType, int Restrictions)>();
        foreach (var record in records)
        {
            var lacking = record.Restrictions & access.UnqualifiedRestrictions;
            result[record.RecordId] = lacking;
            // Only a category held for some units can be taken away by the record's unit.
            if (lacking != 0 && (lacking & (int)access.QualifiesInUnitSubtree) != 0)
                byUnit.Add(record);
        }
        if (byUnit.Count == 0)
            return result;

        var units = await OwningUnitsAsync(db, access, byUnit.Select(r => (r.RecordId, r.RecordType)), cancellationToken);
        foreach (var record in byUnit)
            if (units.TryGetValue(record.RecordId, out var unit))
                result[record.RecordId] = access.UnqualifiedOn(record.Restrictions, unit);
        return result;
    }

    /// <summary>The categories of <paramref name="restrictions"/> the user does not qualify for by permission on one record.</summary>
    public static async Task<int> UnqualifiedOnAsync(
        IApplicationDbContext db, RecordAccess access, string recordType, Guid recordId, int restrictions, CancellationToken cancellationToken)
        => (await UnqualifiedOnAsync(db, access, [(recordId, recordType, restrictions)], cancellationToken))[recordId];

    /// <summary>
    /// The owning unit of each record found among <paramref name="records"/> in the user's active agency (null: no unit), deleted
    /// ones included; a record not found there is left out.
    /// </summary>
    private static async Task<Dictionary<Guid, Guid?>> OwningUnitsAsync(
        IApplicationDbContext db, RecordAccess access, IEnumerable<(Guid RecordId, string RecordType)> records, CancellationToken cancellationToken)
    {
        var units = new Dictionary<Guid, Guid?>();
        foreach (var group in records.GroupBy(r => r.RecordType))
        {
            var ids = group.Select(r => r.RecordId).Distinct().ToList();
            var found = group.Key switch
            {
                RestrictableRecordTypes.Incident => await db.Incidents.ReadToDecide(access).Where(i => ids.Contains(i.Id))
                    .Select(i => new { i.Id, i.OwningUnitId }).ToListAsync(cancellationToken),
                RestrictableRecordTypes.Arrest => await db.Arrests.ReadToDecide(access).Where(a => ids.Contains(a.Id))
                    .Select(a => new { a.Id, a.OwningUnitId }).ToListAsync(cancellationToken),
                RestrictableRecordTypes.Citation => await db.Citations.ReadToDecide(access).Where(c => ids.Contains(c.Id))
                    .Select(c => new { c.Id, c.OwningUnitId }).ToListAsync(cancellationToken),
                RestrictableRecordTypes.FieldContact => await db.FieldContacts.ReadToDecide(access).Where(c => ids.Contains(c.Id))
                    .Select(c => new { c.Id, c.OwningUnitId }).ToListAsync(cancellationToken),
                _ => [],
            };
            foreach (var f in found)
                units[f.Id] = f.OwningUnitId;
        }
        return units;
    }
}
