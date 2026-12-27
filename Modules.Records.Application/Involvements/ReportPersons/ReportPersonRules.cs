using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Involvements.ReportPersons;

/// <summary>Checks and helpers shared by the commands that write what a report says about a person.</summary>
internal static class ReportPersonRules
{
    /// <summary>The name record as it is now, with its primary address written out.</summary>
    public static async Task<ReportPersonSnapshot> CaptureAsync(
        IApplicationDbContext db,
        Name name,
        Guid userId,
        CancellationToken cancellationToken) =>
        ReportPersonSnapshot.Of(name, await PrimaryAddressAsync(db, name, cancellationToken), userId);

    public static async Task<string?> PrimaryAddressAsync(IApplicationDbContext db, Name name, CancellationToken cancellationToken)
    {
        if (name.PrimaryLocationId is not { } locationId)
            return null;

        var location = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == locationId, cancellationToken);
        return LocationAddressText.Format(location, PlaceWords.AsRecorded);
    }

    /// <summary>
    /// The report's own date, for the age at the time: when the incident occurred, the arrest was
    /// made or the citation was issued, on the calendar of the zone the report was entered in (#134).
    /// Each is read from its UTC instant and stored offset; an incident not yet backfilled is read in
    /// the agency's zone. Null when the report has no date yet (a draft incident).
    /// </summary>
    public static async Task<DateTime?> ReportLocalDateAsync(
        IApplicationDbContext db,
        string ownerType,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        switch (ownerType)
        {
            case InvolvementOwnerTypes.Incident:
                var incident = await db.Incidents.AsNoTracking()
                    .Where(x => x.Id == ownerId)
                    .Select(x => new { x.AgencyId, x.OccurredOn, x.OccurredOnOffsetMinutes, x.TimeZoneId })
                    .FirstOrDefaultAsync(cancellationToken);
                if (incident?.OccurredOn is not { } occurredUtc)
                    return null;
                if (AgencyLocalTime.FromStored(occurredUtc, incident.OccurredOnOffsetMinutes, incident.TimeZoneId) is { } stored)
                    return stored.Local.Date;
                var clock = await CaseCommandSupport.GetClockAsync(db, incident.AgencyId, DateTime.UtcNow, cancellationToken);
                return TimeZoneInfo.ConvertTimeFromUtc(CaseCommandSupport.AsUtc(occurredUtc), clock.TimeZone).Date;

            case InvolvementOwnerTypes.Arrest:
                var arrest = await db.Arrests.AsNoTracking()
                    .Where(x => x.Id == ownerId)
                    .Select(x => new { x.ArrestedAtUtc, x.ArrestedAtOffsetMinutes, x.ArrestedAt })
                    .FirstOrDefaultAsync(cancellationToken);
                return arrest is null ? null : RecordTimes.LocalDate(arrest.ArrestedAtUtc, arrest.ArrestedAtOffsetMinutes, arrest.ArrestedAt);

            case InvolvementOwnerTypes.Citation:
                var citation = await db.Citations.AsNoTracking()
                    .Where(x => x.Id == ownerId)
                    .Select(x => new { x.IssuedAtUtc, x.IssuedAtOffsetMinutes, x.IssueDate })
                    .FirstOrDefaultAsync(cancellationToken);
                return citation is null ? null : RecordTimes.LocalDate(citation.IssuedAtUtc, citation.IssuedAtOffsetMinutes, citation.IssueDate);

            default:
                return null;
        }
    }

    /// <summary>
    /// A report's people can change while the report is the user's agency's and is not voided
    /// (<see cref="InvolvementRules.ResolveWritableOwnerAgencyAsync"/>) or archived. Replacing the
    /// copy of a person is refused on a closed incident too: a closed report keeps what it said.
    /// </summary>
    public static async Task EnsureReportMayChangeAsync(
        IApplicationDbContext db,
        string ownerType,
        Guid ownerId,
        bool replacingCopy,
        CancellationToken cancellationToken)
    {
        await InvolvementRules.ResolveWritableOwnerAgencyAsync(db, ownerType, ownerId, cancellationToken);
        if (ownerType != InvolvementOwnerTypes.Incident)
            return;

        var status = await db.Incidents.AsNoTracking()
            .Where(x => x.Id == ownerId).Select(x => x.Status).FirstAsync(cancellationToken);
        if (status == RecordStatus.Archived)
            throw new InvalidOperationException("The incident is archived and can no longer be changed.");
        if (replacingCopy && status == RecordStatus.Closed)
            throw new InvalidOperationException("The incident is closed, so it keeps the details it was closed with.");
    }

    /// <summary>
    /// A tracked name involvement within the user's agency. An entry on a record whose seal is closed to the caller is no entry to them (3.3 D25): the
    /// answer of an id that nothing has, not the record's own "not found", which would say that an id kept from before the seal is of something.
    /// </summary>
    public static async Task<NameInvolvement> FindAsync(IApplicationDbContext db, Guid involvementId, CancellationToken cancellationToken)
    {
        var found = await db.NameInvolvements.FirstOrDefaultAsync(x => x.Id == involvementId, cancellationToken);
        var access = db.Access;
        if (found is null || (!SystemAccess.IsActive && !access.SeesEverySeal
                && await access.RestrictedRecords!.SealsClosedTo(access).AnyAsync(id => id == found.OwnerId, cancellationToken)))
            throw new InvalidOperationException("The person is not on this report.");
        return found;
    }
}
