using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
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
        return LocationAddressText.Format(location);
    }

    /// <summary>
    /// The date the report is about, used as the involved date when none is given: when the
    /// incident occurred, the arrest was made or the citation was issued.
    /// </summary>
    public static async Task<DateTime?> ReportDateAsync(
        IApplicationDbContext db,
        string ownerType,
        Guid ownerId,
        CancellationToken cancellationToken) => ownerType switch
    {
        InvolvementOwnerTypes.Incident => await db.Incidents.AsNoTracking()
            .Where(x => x.Id == ownerId).Select(x => x.OccurredOn).FirstOrDefaultAsync(cancellationToken),
        InvolvementOwnerTypes.Arrest => await db.Arrests.AsNoTracking()
            .Where(x => x.Id == ownerId).Select(x => (DateTime?)x.ArrestedAt).FirstOrDefaultAsync(cancellationToken),
        InvolvementOwnerTypes.Citation => await db.Citations.AsNoTracking()
            .Where(x => x.Id == ownerId).Select(x => (DateTime?)x.IssueDate).FirstOrDefaultAsync(cancellationToken),
        _ => null
    };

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

    /// <summary>A tracked name involvement within the user's agency.</summary>
    public static async Task<NameInvolvement> FindAsync(IApplicationDbContext db, Guid involvementId, CancellationToken cancellationToken) =>
        await db.NameInvolvements.FirstOrDefaultAsync(x => x.Id == involvementId, cancellationToken)
        ?? throw new InvalidOperationException("The person is not on this report.");
}
