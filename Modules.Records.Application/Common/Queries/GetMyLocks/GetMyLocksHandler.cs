using Modules.Records.Application.Release.Pseudonyms;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.PropertyItems;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Common.Queries.GetMyLocks;

/// <summary>
/// Reads <see cref="GetMyLocksQuery"/>: the lock columns of the user's own records (the aggregates, the only place that
/// keeps when a lock was taken), then each record's number and status from its read model through
/// <c>WhereVisibleTo</c>, so a type the user cannot read, a switched-off module and a restricted record they may not
/// see are left out as on the lists.
/// </summary>
public sealed class GetMyLocksHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    IModificationContext modificationContext,
    ICurrentUserContext currentUser)
    : IRequestHandler<GetMyLocksQuery, MyLocksDto>
{
    public async Task<MyLocksDto> Handle(GetMyLocksQuery request, CancellationToken cancellationToken)
    {
        var me = modificationContext.UserId;
        // No user, no locks: never anyone else's.
        if (me == Guid.Empty)
            return new MyLocksDto([]);

        var jurisdictionId = tenantProvider.GetJurisdictionId();
        var agencyId = tenantProvider.GetAgencyId();
        var access = db.Access;
        var timeout = await LockTimeoutResolver.ResolveAsync(db, agencyId, cancellationToken);
        var now = DateTime.UtcNow;
        // A lock older than this has lapsed: free for the next user and cleared by the sweep.
        var oldestLive = now - timeout;

        // The shared indices (locations, narratives, property, vehicles) keep the agency a lock was taken under, which also
        // decides its timeout: a lock taken as another agency of a user with two memberships is not listed here.
        // The contexts are not thread-safe, so every read runs after the one before.
        var incidentLocks = await db.Incidents.AsNoTracking()
            .Where(x => x.LockedByUserId == me && x.LockedAtUtc != null && x.LockedAtUtc > oldestLive)
            .Select(x => new HeldLock(x.Id, x.LockedAtUtc!.Value)).ToListAsync(cancellationToken);
        var arrestLocks = await db.Arrests.AsNoTracking()
            .Where(x => x.LockedByUserId == me && x.LockedAtUtc != null && x.LockedAtUtc > oldestLive)
            .Select(x => new HeldLock(x.Id, x.LockedAtUtc!.Value)).ToListAsync(cancellationToken);
        var citationLocks = await db.Citations.AsNoTracking()
            .Where(x => x.LockedByUserId == me && x.LockedAtUtc != null && x.LockedAtUtc > oldestLive)
            .Select(x => new HeldLock(x.Id, x.LockedAtUtc!.Value)).ToListAsync(cancellationToken);
        var nameLocks = await db.Names.AsNoTracking()
            .Where(x => x.LockedByUserId == me && x.LockedAtUtc != null && x.LockedAtUtc > oldestLive)
            .Select(x => new HeldLock(x.Id, x.LockedAtUtc!.Value)).ToListAsync(cancellationToken);

        var locationLocks = await db.Locations.AsNoTracking()
            .Where(x => x.LockedByUserId == me && x.LockedByAgencyId == agencyId && x.LockedAtUtc != null && x.LockedAtUtc > oldestLive)
            .Select(x => new HeldLock(x.Id, x.LockedAtUtc!.Value)).ToListAsync(cancellationToken);
        var narrativeLocks = await db.Narratives.AsNoTracking().WhereVisibleTo(access)
            .Where(x => x.LockedByUserId == me && x.LockedByAgencyId == agencyId && x.LockedAtUtc != null && x.LockedAtUtc > oldestLive)
            .Select(x => new HeldLock(x.Id, x.LockedAtUtc!.Value)).ToListAsync(cancellationToken);
        var propertyLocks = await db.PropertyItems.AsNoTracking()
            .Where(x => x.LockedByUserId == me && x.LockedByAgencyId == agencyId && x.LockedAtUtc != null && x.LockedAtUtc > oldestLive)
            .Select(x => new HeldLock(x.Id, x.LockedAtUtc!.Value)).ToListAsync(cancellationToken);
        var vehicleLocks = await db.Vehicles.AsNoTracking()
            .Where(x => x.LockedByUserId == me && x.LockedByAgencyId == agencyId && x.LockedAtUtc != null && x.LockedAtUtc > oldestLive)
            .Select(x => new HeldLock(x.Id, x.LockedAtUtc!.Value)).ToListAsync(cancellationToken);
        var orderLocks = await db.ProtectionOrders.AsNoTracking()
            .Where(x => x.LockedByUserId == me && x.LockedAtUtc != null && x.LockedAtUtc > oldestLive)
            .Select(x => new HeldLock(x.Id, x.LockedAtUtc!.Value)).ToListAsync(cancellationToken);
        var warrantLocks = await db.Warrants.AsNoTracking()
            .Where(x => x.LockedByUserId == me && x.LockedAtUtc != null && x.LockedAtUtc > oldestLive)
            .Select(x => new HeldLock(x.Id, x.LockedAtUtc!.Value)).ToListAsync(cancellationToken);

        var contactLocks = await db.FieldContacts.AsNoTracking()
            .Where(x => x.LockedByUserId == me && x.LockedAtUtc != null && x.LockedAtUtc > oldestLive)
            .Select(x => new HeldLock(x.Id, x.LockedAtUtc!.Value)).ToListAsync(cancellationToken);

        MyLockDto Row(string type, Guid id, long number, string identifier, string? description, string? status,
            IReadOnlyDictionary<Guid, DateTime> at) =>
            new(type, id, number, identifier, description, status, at[id], at[id] + timeout);

        var rows = new List<MyLockDto>();
        if (incidentLocks.Count > 0)
        {
            var at = incidentLocks.ToDictionary(l => l.Id, l => l.AtUtc);
            var ids = at.Keys.ToList();
            var incidents = await db.IncidentReadModels.AsNoTracking().WhereVisibleTo(access)
                .Where(r => r.JurisdictionId == jurisdictionId && !r.IsDeleted && ids.Contains(r.Id))
                .Select(r => new { r.Id, r.RecordNumber, r.IncidentNum, r.Description, r.Status })
                .ToListAsync(cancellationToken);
            // Victim pseudonyms (roadmap 1.27): a description naming one, replaced for a caller who may not see the name.
            var screens = await ScreenPseudonyms.LoadAsync(db, currentUser, incidents.Select(r => (Guid?)r.Id), cancellationToken);
            rows.AddRange(incidents.Select(r => Row("Incident", r.Id, r.RecordNumber, NumberOr(r.IncidentNum, r.RecordNumber),
                screens.For(r.Id).Text(r.Description), r.Status, at)));
        }
        if (arrestLocks.Count > 0)
        {
            var at = arrestLocks.ToDictionary(l => l.Id, l => l.AtUtc);
            var ids = at.Keys.ToList();
            rows.AddRange((await db.ArrestReadModels.AsNoTracking().WhereVisibleTo(access)
                    .Where(r => r.JurisdictionId == jurisdictionId && ids.Contains(r.Id))
                    .Select(r => new { r.Id, r.RecordNumber, r.ArrestNum, r.Status })
                    .ToListAsync(cancellationToken))
                .Select(r => Row("Arrest", r.Id, r.RecordNumber, NumberOr(r.ArrestNum, r.RecordNumber), null, r.Status, at)));
        }
        if (citationLocks.Count > 0)
        {
            var at = citationLocks.ToDictionary(l => l.Id, l => l.AtUtc);
            var ids = at.Keys.ToList();
            rows.AddRange((await db.CitationReadModels.AsNoTracking().WhereVisibleTo(access)
                    .Where(r => r.JurisdictionId == jurisdictionId && ids.Contains(r.Id))
                    .Select(r => new { r.Id, r.RecordNumber, r.CitationNum, r.Description, r.IsIssued })
                    .ToListAsync(cancellationToken))
                .Select(r => Row("Citation", r.Id, r.RecordNumber, NumberOr(r.CitationNum, r.RecordNumber), r.Description,
                    r.IsIssued ? "Issued" : "Pending", at)));
        }
        if (nameLocks.Count > 0)
        {
            var at = nameLocks.ToDictionary(l => l.Id, l => l.AtUtc);
            var ids = at.Keys.ToList();
            rows.AddRange((await db.NameReadModels.AsNoTracking().WhereVisibleTo(access)
                    .Where(r => r.JurisdictionId == jurisdictionId && r.MergedIntoNameId == null && ids.Contains(r.Id))
                    .Select(r => new { r.Id, r.RecordNumber, r.NameType, r.FirstName, r.LastOrBusinessName })
                    .ToListAsync(cancellationToken))
                .Select(r => Row("Name", r.Id, r.RecordNumber, NameIdentifier(r.NameType, r.FirstName, r.LastOrBusinessName, r.RecordNumber),
                    null, null, at)));
        }

        if (locationLocks.Count > 0)
        {
            var at = locationLocks.ToDictionary(l => l.Id, l => l.AtUtc);
            var ids = at.Keys.ToList();
            var locations = await db.LocationReadModels.AsNoTracking().WhereVisibleTo(access)
                .Where(r => r.JurisdictionId == jurisdictionId && ids.Contains(r.Id))
                .ToListAsync(cancellationToken);
            // A place that a protected person's name is in, without it for a caller who may not see it (roadmap 1.12).
            var words = await ScreenPseudonyms.ForPlacesAsync(db, currentUser, locations, cancellationToken);
            rows.AddRange(locations.Select(r => Row("Location", r.Id, r.RecordNumber, LocationAddressText.Identifier(r, words), null, null, at)));
        }
        if (narrativeLocks.Count > 0)
        {
            var at = narrativeLocks.ToDictionary(l => l.Id, l => l.AtUtc);
            var ids = at.Keys.ToList();
            // A narrative is readable through its owner records, as its own page decides; a few rows, so one check each.
            var readable = new List<Guid>();
            foreach (var id in ids)
                if (await AgencyRecordAccess.CanAccessNarrativeAsync(db, id, cancellationToken))
                    readable.Add(id);
            var narratives = await db.NarrativeReadModels.AsNoTracking()
                .Where(r => r.JurisdictionId == jurisdictionId && readable.Contains(r.Id))
                .Select(r => new { r.Id, r.RecordNumber, r.Title })
                .ToListAsync(cancellationToken);
            // Victim pseudonyms (roadmap 1.27): a title naming one, replaced for a caller who may not see the name.
            var titles = await ScreenPseudonyms.TitlesAsync(db, currentUser, narratives.ToDictionary(r => r.Id, r => r.Title), cancellationToken);
            rows.AddRange(narratives.Select(r =>
                Row("Narrative", r.Id, r.RecordNumber, FirstText(titles.GetValueOrDefault(r.Id, r.Title)) ?? $"#{r.RecordNumber}", null, null, at)));
        }
        if (propertyLocks.Count > 0 && access.CanReadProperty)
        {
            var at = propertyLocks.ToDictionary(l => l.Id, l => l.AtUtc);
            var ids = at.Keys.ToList();
            rows.AddRange((await db.PropertyItems.AsNoTracking()
                    .Where(r => r.JurisdictionId == jurisdictionId && ids.Contains(r.Id))
                    .Select(r => new { r.Id, r.RecordNumber, r.PropertyDescriptionCode })
                    .ToListAsync(cancellationToken))
                .Select(r => Row("PropertyItem", r.Id, r.RecordNumber,
                    $"{PropertyItemRules.DescriptionLabel(r.PropertyDescriptionCode)} #{r.RecordNumber}", null, null, at)));
        }
        if (vehicleLocks.Count > 0 && access.CanReadVehicles)
        {
            var at = vehicleLocks.ToDictionary(l => l.Id, l => l.AtUtc);
            var ids = at.Keys.ToList();
            rows.AddRange((await db.Vehicles.AsNoTracking()
                    .Where(r => r.JurisdictionId == jurisdictionId && ids.Contains(r.Id))
                    .Select(r => new { r.Id, r.RecordNumber, r.ModelYear, r.Model })
                    .ToListAsync(cancellationToken))
                .Select(r => Row("Vehicle", r.Id, r.RecordNumber, VehicleIdentifier(r.RecordNumber, r.ModelYear, r.Model), null, null, at)));
        }
        if (orderLocks.Count > 0)
        {
            var at = orderLocks.ToDictionary(l => l.Id, l => l.AtUtc);
            var ids = at.Keys.ToList();
            // No status: an order's standing is derived from its dates and the agency's rules, not stored.
            rows.AddRange((await db.ProtectionOrders.AsNoTracking().WhereVisibleTo(access)
                    .Where(r => r.JurisdictionId == jurisdictionId && ids.Contains(r.Id))
                    .Select(r => new { r.Id, r.RecordNumber, r.CourtCaseNumber })
                    .ToListAsync(cancellationToken))
                .Select(r => Row("ProtectionOrder", r.Id, r.RecordNumber, FirstText(r.CourtCaseNumber) ?? $"#{r.RecordNumber}", null, null, at)));
        }
        if (warrantLocks.Count > 0)
        {
            var at = warrantLocks.ToDictionary(l => l.Id, l => l.AtUtc);
            var ids = at.Keys.ToList();
            rows.AddRange((await db.Warrants.AsNoTracking().WhereVisibleTo(access)
                    .Where(r => r.JurisdictionId == jurisdictionId && ids.Contains(r.Id))
                    .Select(r => new { r.Id, r.RecordNumber, r.WarrantNumber, r.WarrantStatus })
                    .ToListAsync(cancellationToken))
                .Select(r => Row("Warrant", r.Id, r.RecordNumber, FirstText(r.WarrantNumber) ?? $"#{r.RecordNumber}", null,
                    r.WarrantStatus.ToString(), at)));
        }
        if (contactLocks.Count > 0)
        {
            var at = contactLocks.ToDictionary(l => l.Id, l => l.AtUtc);
            var ids = at.Keys.ToList();
            rows.AddRange((await db.FieldContactReadModels.AsNoTracking().WhereVisibleTo(access)
                    .Where(r => r.JurisdictionId == jurisdictionId && !r.IsDeleted && ids.Contains(r.Id))
                    .Select(r => new { r.Id, r.RecordNumber, r.ContactStatus })
                    .ToListAsync(cancellationToken))
                .Select(r => Row(nameof(FieldContact), r.Id, r.RecordNumber, $"#{r.RecordNumber}", null, r.ContactStatus.ToString(), at)));
        }

        return new MyLocksDto(rows.OrderBy(l => l.LockedAtUtc).ThenBy(l => l.RecordType, StringComparer.Ordinal)
            .ThenBy(l => l.RecordNumber).ToList());
    }

    private static string NumberOr(string? number, long recordNumber) =>
        string.IsNullOrWhiteSpace(number) ? $"#{recordNumber}" : number.Trim();

    private static string NameIdentifier(string nameType, string? first, string last, long recordNumber)
    {
        last = last.Trim();
        if (string.IsNullOrWhiteSpace(last))
            return $"#{recordNumber}";
        if (nameType.Equals("Business", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(first))
            return last;
        return $"{last}, {first.Trim()}";
    }

    private static string? FirstText(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    private static string VehicleIdentifier(long recordNumber, int? year, string? model)
    {
        var text = string.Join(' ', new[] { year?.ToString(System.Globalization.CultureInfo.InvariantCulture), model?.Trim() }
            .Where(v => !string.IsNullOrWhiteSpace(v)));
        return text.Length == 0 ? $"#{recordNumber}" : $"{text} #{recordNumber}";
    }

    private sealed record HeldLock(Guid Id, DateTime AtUtc);
}
