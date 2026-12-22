using Microsoft.EntityFrameworkCore;
using Modules.Records.Domain.Common;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Holds the row of an incident, an arrest or a citation for what a save adds beside it with no foreign key, as a foreign key
/// would: nothing deletes the row until the save's transaction ends. It reads the reports' own tables and changes none.
/// </summary>
internal static class ReportRowLock
{
    /// <summary>The table of a kind of report.</summary>
    /// <param name="ownerType">One of <see cref="InvolvementOwnerTypes"/>.</param>
    public static string TableOf(string ownerType) => ownerType switch
    {
        InvolvementOwnerTypes.Incident => "Incidents",
        InvolvementOwnerTypes.Arrest => "Arrests",
        InvolvementOwnerTypes.Citation => "Citations",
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
}
