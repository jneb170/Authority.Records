using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common;

/// <summary>
/// The records a court sealed (roadmap 1.20; 3.3 D18), for what is kept or decided once for everybody beside one: a report's counts of
/// arrests and citations, its case's filing clock, whether it may close, what the state's checks advise. Of a sealed record nothing is
/// told there, to its custodian either: a count is the count without it (3.3 D25). What one reader is shown asks whose seals are closed to
/// them instead (<c>AgencyScopeExtensions.SealsClosedTo</c>).
/// </summary>
public static class SealedRecords
{
    /// <summary>Their ids, of every type and agency.</summary>
    public static IQueryable<Guid> Ids(IApplicationDbContext db) =>
        db.RestrictedRecords.Where(r => (r.Restrictions & (int)RecordRestrictions.Sealed) != 0).Select(r => r.RecordId);
}
