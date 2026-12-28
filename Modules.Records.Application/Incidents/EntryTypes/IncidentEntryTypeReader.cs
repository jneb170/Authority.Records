using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Incidents.EntryTypes;

/// <summary>
/// Reads the type a draft began from for the draft's own screen (roadmap 4.13, entry by type, E5). The one place a report's
/// answer gets it: past Draft the answer carries none, so nothing that reads a finished report can come to depend on it.
/// </summary>
internal static class IncidentEntryTypeReader
{
    /// <summary>
    /// The type of <paramref name="incident"/>, a report its reader has already been allowed to see; null unless it is a draft
    /// that began from a type. The name is the type's as it is now, the pattern the one kept with the report.
    /// </summary>
    public static async Task<IncidentEntryTypeDto?> OfDraftAsync(IApplicationDbContext db, IncidentDto incident, CancellationToken cancellationToken)
    {
        if (incident.Status != nameof(RecordStatus.Draft))
            return null;
        var kept = await db.Incidents.AsNoTracking()
            .Where(i => i.Id == incident.Id && i.Status == RecordStatus.Draft && i.EntryTypeId != null)
            .Select(i => new { i.EntryTypeId, i.EntryPattern })
            .FirstOrDefaultAsync(cancellationToken);
        if (kept?.EntryTypeId is not { } typeId || kept.EntryPattern is not { } pattern)
            return null;
        var name = await db.ReportEntryTypes.AsNoTracking().Where(t => t.Id == typeId).Select(t => t.Name).FirstOrDefaultAsync(cancellationToken);
        // A type is never deleted; one that cannot be read (another agency's, after a transfer) gives no name to show, so nothing is shown.
        return name is null ? null : new IncidentEntryTypeDto(typeId, name, pattern);
    }
}
