using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Incidents;

/// <summary>
/// Which incidents an arrest or a citation may be linked to or unlinked from (the conductor's ruling after QA's test of
/// arrest links, 1.25 PR 8): not a voided one, which is kept read-only with its reason, and not an archived one, the
/// permanent record. The incident's own modify rule refuses both for the rest of what it says
/// (<c>DefaultAuthorizationPolicy.EnsureCanModify</c>: its offenses, victims, offenders and charge links), with the same
/// codes, <c>record.voided</c> and <c>record.archived</c>. Every path that adds or removes an
/// <see cref="Domain.Entities.IncidentArrestLink"/> asks it (the arrest create and save, which the pages and the API
/// send, and the link and unlink commands, which nothing sends today), for only the links it actually adds or removes.
/// The citation paths (<see cref="Domain.Entities.IncidentCitationLink"/>) are the citations session's to add.
/// </summary>
internal static class IncidentLinkRules
{
    public static async Task EnsureLinksMayChangeAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> incidentIds, CancellationToken cancellationToken)
    {
        if (incidentIds.Count == 0)
            return;

        var frozen = await db.Incidents
            .AsNoTracking()
            .Where(i => incidentIds.Contains(i.Id) && (i.Status == RecordStatus.Voided || i.Status == RecordStatus.Archived))
            .Select(i => new { i.RecordNumber, i.Status })
            .FirstOrDefaultAsync(cancellationToken);
        if (frozen is null)
            return;

        throw frozen.Status == RecordStatus.Voided
            ? new DomainException("record.voided",
                $"Incident {frozen.RecordNumber} has been voided: no arrest or citation can be linked to it or unlinked from it.")
            : new DomainException("record.archived",
                $"Incident {frozen.RecordNumber} is archived: no arrest or citation can be linked to it or unlinked from it.");
    }
}
