using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Common;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Holds the row of an incident, an arrest, a citation or a field contact for what a save adds beside it with no foreign key, as a foreign key
/// would: nothing deletes the row until the save's transaction ends. It reads the reports' own tables and changes none.
/// </summary>
internal static class ReportRowLock
{
    /// <summary>The table of a kind of report.</summary>
    /// <param name="ownerType">One of <see cref="RestrictableRecordTypes"/>.</param>
    public static string TableOf(string ownerType) => ownerType switch
    {
        InvolvementOwnerTypes.Incident => "Incidents",
        InvolvementOwnerTypes.Arrest => "Arrests",
        InvolvementOwnerTypes.Citation => "Citations",
        RestrictableRecordTypes.FieldContact => "FieldContacts",
        _ => throw new InvalidOperationException($"There is no report of the kind {ownerType}."),
    };

    /// <summary>Holds the rows until the save's transaction ends.</summary>
    /// <param name="reports">Each by its table, which <see cref="TableOf"/> named: never text from outside.</param>
    /// <exception cref="DbUpdateConcurrencyException">A report is no longer there.</exception>
    public static async Task HoldAsync(AppDbContext db, IReadOnlyList<(string Table, Guid Id)> reports, CancellationToken cancellationToken)
    {
        foreach (var (table, id) in reports)
        {
#pragma warning disable EF1002
            var there = await db.Database.SqlQueryRaw<Guid>($"SELECT \"Id\" AS \"Value\" FROM \"{table}\" WHERE \"Id\" = {{0}} FOR KEY SHARE", id)
                .ToListAsync(cancellationToken);
#pragma warning restore EF1002
            if (there.Count == 0)
                throw new DbUpdateConcurrencyException("The report was removed at the same moment. Read it again.");
        }
    }

    /// <summary>
    /// Holds those of the rows that are there, and returns them. One that another transaction holds whole is left out, not waited for, as a
    /// court order holds those it removes and those it seals: a background job must never stand in the way of one. The caller comes back to it.
    /// </summary>
    public static async Task<IReadOnlyCollection<(string OwnerType, Guid OwnerId)>> HoldThoseThereAsync(
        AppDbContext db, IReadOnlyCollection<(string OwnerType, Guid OwnerId)> reports, CancellationToken cancellationToken)
    {
        var held = new List<(string, Guid)>(reports.Count);
        foreach (var type in reports.GroupBy(r => r.OwnerType, r => r.OwnerId))
        {
#pragma warning disable EF1002
            var there = await db.Database.SqlQueryRaw<Guid>(
                    $"SELECT \"Id\" AS \"Value\" FROM \"{TableOf(type.Key)}\" WHERE \"Id\" = ANY({{0}}) FOR KEY SHARE SKIP LOCKED", type.Distinct().ToArray())
                .ToListAsync(cancellationToken);
#pragma warning restore EF1002
            held.AddRange(there.Select(id => (type.Key, id)));
        }
        return held;
    }
}
