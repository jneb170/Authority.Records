using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Incidents;

/// <summary>
/// Which incidents an arrest or a citation may be linked to or unlinked from (the conductor's ruling after QA's test of
/// arrest links, 1.25 PR 8): not a voided one, which is kept read-only with its reason, and not an archived one, the
/// permanent record, as the incident's own modify rule refuses both for the rest of what it says
/// (<c>DefaultAuthorizationPolicy.EnsureCanModify</c>: its offenses, victims, offenders and charge links). The refusal
/// has codes of its own, <see cref="IncidentLinkRefusedException.VoidedCode"/> and
/// <see cref="IncidentLinkRefusedException.ArchivedCode"/>, and names the incident, so a screen can tell "the incident
/// you are linking" from the record it is saving (the Arrests (web) review). Every path that adds or removes an
/// <see cref="Domain.Entities.IncidentArrestLink"/> or <see cref="Domain.Entities.IncidentCitationLink"/> asks it (the
/// arrest and citation creates and saves, which the pages and the API send, and the link and unlink commands, which
/// nothing sends today), for only the links it actually adds or removes. Not the one an arrest's page save adds to keep the
/// arrest on a primary incident hidden from its user (<see cref="Arrests.ArrestPrimaryIncident"/>): a refusal would tell of it.
/// </summary>
internal static class IncidentLinkRules
{
    /// <summary>
    /// Unlinking touches the incident, so each of <paramref name="incidentIds"/> must be one the user can see (roadmap
    /// 1.3), as for linking: an incident hidden from them by a record restriction (D17) or deleted (D30) is not found,
    /// whether the record is linked to it or not, so a page save cannot end a link its user is not shown. A deleted
    /// incident counts as seen for a user who may see deleted incidents: the page lists it for them, with its unlink.
    /// </summary>
    public static async Task EnsureVisibleAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> incidentIds, CancellationToken cancellationToken)
    {
        if (incidentIds.Count == 0)
            return;

        var visible = await db.Incidents
            .AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .WhereVisibleTo(db.Access)
            .CountAsync(i => incidentIds.Contains(i.Id), cancellationToken);
        if (visible != incidentIds.Count)
            throw new InvalidOperationException("One or more linked incidents were not found.");
    }

    /// <summary>
    /// The rules of ending the links of an arrest or a citation to <paramref name="incidentIds"/>: those of any change to them, and
    /// that no evidence is on hold through them, or its release is recorded with their end (roadmap 1.11, D11 and D26).
    /// </summary>
    public static async Task EndLinksAsync(IApplicationDbContext db, EvidenceLinkHolds? linkHolds,
        string ownerType, Guid ownerId, IReadOnlyCollection<Guid> incidentIds, CancellationToken cancellationToken)
    {
        await EnsureLinksMayChangeAsync(db, incidentIds, cancellationToken);
        await EvidenceReportGuard.EndLinksAsync(db, linkHolds, ownerType, [ownerId], incidentIds, cancellationToken);
    }

    /// <param name="refused">What may not happen to the incident, for the message: by default its links.</param>
    public static async Task EnsureLinksMayChangeAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> incidentIds, CancellationToken cancellationToken,
        string refused = "no arrest or citation can be linked to it or unlinked from it")
    {
        if (incidentIds.Count == 0)
            return;

        var frozen = await db.Incidents
            .AsNoTracking()
            .Where(i => incidentIds.Contains(i.Id) && (i.Status == RecordStatus.Voided || i.Status == RecordStatus.Archived))
            .OrderBy(i => i.RecordNumber)
            .Select(i => new { i.Id, i.RecordNumber, i.Status })
            .FirstOrDefaultAsync(cancellationToken);
        if (frozen is null)
            return;

        throw frozen.Status == RecordStatus.Voided
            ? new IncidentLinkRefusedException(IncidentLinkRefusedException.VoidedCode, frozen.Id, frozen.RecordNumber,
                $"Incident {frozen.RecordNumber} has been voided: {refused}.")
            : new IncidentLinkRefusedException(IncidentLinkRefusedException.ArchivedCode, frozen.Id, frozen.RecordNumber,
                $"Incident {frozen.RecordNumber} is archived: {refused}.");
    }
}

/// <summary>
/// A link to or from an incident refused because of the incident (<see cref="IncidentLinkRules"/>): its id and record
/// number name it, so the HTTP API's 422 carries them (<c>incidentId</c>, <c>incidentRecordNumber</c>). The caller sent
/// the id, or holds it from the record's own links, and the message already gave the number.
/// </summary>
public sealed class IncidentLinkRefusedException(string code, Guid incidentId, long incidentRecordNumber, string message)
    : DomainException(code, message)
{
    /// <summary>The incident is voided.</summary>
    public const string VoidedCode = "incident.link.voided";

    /// <summary>The incident is archived.</summary>
    public const string ArchivedCode = "incident.link.archived";

    public Guid IncidentId { get; } = incidentId;

    public long IncidentRecordNumber { get; } = incidentRecordNumber;
}
