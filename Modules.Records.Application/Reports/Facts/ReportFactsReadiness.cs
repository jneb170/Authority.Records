using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Reports.Facts;

/// <summary>Whether an agency's report facts may be read (roadmap 1.21, D34).</summary>
public enum ReportFactsStatus
{
    /// <summary>The first fill has not finished: every report answers "Figures are being prepared", never zeros.</summary>
    Building,

    /// <summary>Filled, with records still queued: outputs say "Figures are being refreshed", with no count.</summary>
    Refreshing,

    /// <summary>Filled, and nothing queued.</summary>
    Ready,
}

/// <summary>
/// The readiness answer every report, tile and output asks before it reads the facts (D34). An empty table must never read
/// as "no crime": until an agency's first fill has finished its reports are refused with
/// <see cref="ReportFactsBuildingException"/> (<c>report-facts-building</c>, 503), and a public output cannot be prepared
/// or issued while it has records queued.
/// </summary>
public static class ReportFactsReadiness
{
    /// <summary>The problem code a report answers with until the facts are built.</summary>
    public const string BuildingCode = "report-facts-building";

    public static async Task<ReportFactsStatus> ReadAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        if (agencyId == Guid.Empty)
            return ReportFactsStatus.Building;

        var state = await db.ReportFactsStates.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .Where(s => s.AgencyId == agencyId)
            .Select(s => new { s.JurisdictionId, s.FirstFillCompletedAtUtc })
            .FirstOrDefaultAsync(cancellationToken);
        if (state?.FirstFillCompletedAtUtc is null)
            return ReportFactsStatus.Building;
        return await HasQueuedAsync(db, state.JurisdictionId, agencyId, cancellationToken)
            ? ReportFactsStatus.Refreshing
            : ReportFactsStatus.Ready;
    }

    /// <summary>Refuses with <see cref="ReportFactsBuildingException"/> until the agency's first fill has finished.</summary>
    public static async Task<ReportFactsStatus> EnsureReadableAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var status = await ReadAsync(db, agencyId, cancellationToken);
        return status == ReportFactsStatus.Building ? throw new ReportFactsBuildingException() : status;
    }

    /// <summary>
    /// Whether anything that can reach the agency's facts is queued: a row of the agency's own, or a jurisdiction-wide one
    /// (a location or a charge, whose records are queued under their agencies once it is expanded).
    /// </summary>
    internal static Task<bool> HasQueuedAsync(IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, CancellationToken cancellationToken) =>
        db.ReportFactsQueue.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .AnyAsync(q => q.JurisdictionId == jurisdictionId && (q.AgencyId == agencyId || q.AgencyId == Guid.Empty), cancellationToken);
}

/// <summary>The agency's report facts are still being built for the first time: answered as <c>report-facts-building</c> (503).</summary>
public sealed class ReportFactsBuildingException()
    : InvalidOperationException("Figures are being prepared. Reports will be available once every record has been counted.")
{
    public string Code => ReportFactsReadiness.BuildingCode;
}
