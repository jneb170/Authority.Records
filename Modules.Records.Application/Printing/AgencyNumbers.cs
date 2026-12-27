using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Numbering;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Printing;

/// <summary>
/// Reserves the next number of a per-agency, per-year sequence (output numbers, 1.7; records request numbers, 1.19), in
/// its own save, as record numbers are: a number skipped by a later failure is harmless, a number used twice is not.
/// The year is the agency's, not UTC's. Call it before making any other change on the context: its save commits
/// whatever the context already tracks.
/// </summary>
public static class AgencyNumbers
{
    public static async Task<(int Year, long Number)> ReserveAsync(
        IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider timeZones, string key, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var agencyId = tenant.GetAgencyId();
        if (agencyId == Guid.Empty)
            throw new UnauthorizedAccessException("Numbering needs an agency.");

        var year = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), timeZones.GetTimeZone(agencyId)).Year;

        return (year, await AgencySequences.TakeAsync(db, jurisdictionId, agencyId, key, year, after: null, cancellationToken));
    }
}
