using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Printing;

/// <summary>
/// What an internal print or export says when it holds a record under an order of nondisclosure (roadmap 1.20; 3.3 D15): the
/// record stays in use inside the agency, and the paper has to say that it may not be given to the public. Printed after the
/// agency's own marking. A paper made to be read outside, such as a citation form, an evidence receipt or a chain of custody, does
/// not carry it: it would tell the reader that the order exists.
/// </summary>
internal static class NondisclosureMarking
{
    public const string Restricted = "Under a court order restricting disclosure";
    public const string NotForRelease = "Not for release to the public.";

    /// <summary>The marking with the line after it, when there is one.</summary>
    public static string After(string marking, string? line) => line is null ? marking : $"{marking} {line}".Trim();

    /// <summary>
    /// The line for a print of one record with what it shows of the records linked to it: a report's arrests and citations, a case's
    /// report, an arrest's reports. Only of those the caller can see: the line would otherwise tell them of one they cannot (D25).
    /// </summary>
    public static async Task<string?> ForRecordAsync(IApplicationDbContext db, Guid recordId, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var reportOfCase = db.Cases.AsNoTracking().ReadToDecide(access).Where(c => c.Id == recordId).Select(c => c.IncidentId);
        var reports = await db.Incidents.AsNoTracking().WhereVisibleTo(access)
            .Where(i => i.Id == recordId || reportOfCase.Contains(i.Id)
                        || db.IncidentArrestLinks.Any(l => l.ArrestId == recordId && l.IncidentId == i.Id)
                        || db.IncidentCitationLinks.Any(l => l.CitationId == recordId && l.IncidentId == i.Id))
            .Select(i => i.Id)
            .ToListAsync(cancellationToken);
        var arrests = await db.Arrests.AsNoTracking().WhereVisibleTo(access)
            .Where(a => db.IncidentArrestLinks.Any(l => l.ArrestId == a.Id && (l.IncidentId == recordId || reportOfCase.Contains(l.IncidentId))))
            .Select(a => a.Id)
            .ToListAsync(cancellationToken);
        var citations = await db.Citations.AsNoTracking().WhereVisibleTo(access)
            .Where(c => db.IncidentCitationLinks.Any(l => l.CitationId == c.Id && (l.IncidentId == recordId || reportOfCase.Contains(l.IncidentId))))
            .Select(c => c.Id)
            .ToListAsync(cancellationToken);
        return await ForRecordsAsync(db, [recordId, .. reports, .. arrests, .. citations], cancellationToken);
    }

    /// <summary>
    /// The line when any of the records is under such an order, with the law the order rests on; else null. The caller holds only
    /// records the reader was shown. A case is under its report's order. When one of them is sealed the line is the seal's
    /// (<see cref="SealedMarking"/>).
    /// </summary>
    public static async Task<string?> ForRecordsAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken)
    {
        // A sealed record says so instead (amendment B9): the stricter of the two lines, and the only one such a paper carries.
        if (await SealedMarking.ForRecordsAsync(db, recordIds, cancellationToken) is { } sealedLine)
            return sealedLine;
        var access = db.Access;
        if (recordIds.Count == 0 || !access.Qualifies.HasFlag(RecordRestrictions.Nondisclosed))
            return null;
        var ids = recordIds.Distinct().ToList();
        ids.AddRange(await db.Cases.AsNoTracking().ReadToDecide(access).Where(c => ids.Contains(c.Id)).Select(c => c.IncidentId).ToListAsync(cancellationToken));
        // Not a name's own mark: it says for whom the name is closed, and the name is under no order of its own (RestrictedRecord.NameStillClosed).
        var restricted = await db.RestrictedRecords.AsNoTracking()
            .Where(r => ids.Contains(r.RecordId) && r.RecordType != CourtOrders.NameRecord && (r.Restrictions & (int)RecordRestrictions.Nondisclosed) != 0)
            .Select(r => r.RecordId)
            .ToListAsync(cancellationToken);
        if (restricted.Count == 0)
            return null;

        var orders = await db.CourtOrders.AsNoTracking().ReadToDecide(access).WhereNotLifted()
            .Where(o => o.ScopeLines.Any(l => l.Disposition == CourtOrders.Restrict && l.DoneAtUtc != null && restricted.Contains(l.RecordId)))
            .Select(o => new { o.KindCode, o.Authority })
            .Distinct()
            .ToListAsync(cancellationToken);
        var laws = orders.Select(o => CourtOrderKinds.FindAny(o.KindCode)?.Authority ?? o.Authority).OfType<string>()
            .Distinct().Order(StringComparer.Ordinal).ToList();
        return laws.Count == 0 ? $"{Restricted}. {NotForRelease}" : $"{Restricted} ({string.Join("; ", laws)}). {NotForRelease}";
    }
}
