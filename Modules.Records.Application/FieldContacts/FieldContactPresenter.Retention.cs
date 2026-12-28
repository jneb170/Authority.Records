using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.FieldContacts.Queries;
using Modules.Records.Application.Printing;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.FieldContacts;

// How long a contact is kept and what holds it (roadmap 1.17, D19), for the people who answer for that.
public sealed partial class FieldContactPresenter
{
    /// <summary>A contact's retention for its view; null for a reader who does not answer for it.</summary>
    private async Task<FieldContactRetentionDto?> RetentionOfAsync(
        FieldContact contact, bool expired, AgencySettings settings, ScreenSubstitution screen, CancellationToken cancellationToken)
    {
        if (!db.Access.ManagesFieldContactRetention)
            return null;
        var holds = await db.FieldContactHolds.AsNoTracking().Where(h => h.FieldContactId == contact.Id)
            .OrderByDescending(h => h.PlacedAtUtc).ThenBy(h => h.Id).ToListAsync(cancellationToken);
        var names = await HoldNamesAsync(holds, contact.JurisdictionId, cancellationToken);
        var today = db.Access.FieldContactCutoffs.Today;
        var ends = FieldContactRules.RetentionOf(settings)
            .LastDayKept(contact.ContactedAtUtc, (await JuvenileAsync([contact.Id], cancellationToken)).Contains(contact.Id));
        return new FieldContactRetentionDto
        {
            PeriodEndsOn = ends,
            PeriodIsPast = ends < today,
            IsExpired = expired,
            KeptOtherwise = ends < today && !expired && !holds.Any(h => h.IsInForce(today)),
            Holds = holds.Select(h => HoldOf(h, today, names, screen)).ToList(),
        };
    }

    /// <summary>Rows of the retention queue, in their order, each with the hold that lasts longest of those nobody released.</summary>
    /// <param name="view">The list of the queue the rows are of.</param>
    internal async Task<IReadOnlyList<FieldContactRetentionRowDto>> RetentionRowsAsync(
        IReadOnlyList<FieldContactReadModel> rows, FieldContactRetentionView view, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
            return [];
        var ids = rows.Select(r => r.Id).ToList();
        var items = await RowsAsync(rows, cancellationToken, queue: view);
        var settings = await AgencySettings.ReadAsync(db, tenant.GetAgencyId(), cancellationToken);
        var retention = FieldContactRules.RetentionOf(settings);
        var juvenile = await JuvenileAsync(ids, cancellationToken);
        var today = db.Access.FieldContactCutoffs.Today;

        var holds = (await db.FieldContactHolds.AsNoTracking().Where(h => ids.Contains(h.FieldContactId) && h.ReleasedAtUtc == null)
                .ToListAsync(cancellationToken))
            .GroupBy(h => h.FieldContactId)
            .Select(c => c.OrderByDescending(h => h.ReviewOn).ThenByDescending(h => h.PlacedAtUtc).ThenBy(h => h.Id).First())
            .ToDictionary(h => h.FieldContactId);
        var names = await HoldNamesAsync(holds.Values, tenant.GetJurisdictionId(), cancellationToken);
        var incidents = await PrintPseudonyms.IncidentsOfContactsAsync(db, holds.Keys, cancellationToken);
        var screens = await ScreenPseudonyms.LoadAsync(db, currentUser, incidents.Values.SelectMany(i => i).Cast<Guid?>(), cancellationToken);
        var proposed = view == FieldContactRetentionView.Expired
            ? await FieldContactDisposalRules.OpenProposalsOfAsync(db, ids, cancellationToken)
            : [];
        return rows.Zip(items, (row, item) => new FieldContactRetentionRowDto(
            item,
            retention.LastDayKept(row.ContactedAtUtc, juvenile.Contains(row.Id)),
            holds.TryGetValue(row.Id, out var hold)
                ? HoldOf(hold, today, names, screens.For(incidents.GetValueOrDefault(row.Id, []).Cast<Guid?>()))
                : null,
            proposed.TryGetValue(row.Id, out var disposal) ? disposal : null)).ToList();
    }

    private static FieldContactHoldDto HoldOf(
        FieldContactHold hold, DateOnly today, IReadOnlyDictionary<Guid, string> names, ScreenSubstitution screen) => new(
        hold.Id,
        hold.ReviewOn,
        hold.IsInForce(today),
        screen.Text(hold.Reason) ?? string.Empty,
        hold.PlacedAtUtc,
        names.GetValueOrDefault(hold.PlacedByUserId),
        hold.ReleasedAtUtc,
        hold.ReleasedByUserId is { } released ? names.GetValueOrDefault(released) : null,
        screen.Text(hold.ReleaseReason));

    private async Task<IReadOnlyDictionary<Guid, string>> HoldNamesAsync(
        IEnumerable<FieldContactHold> holds, Guid jurisdictionId, CancellationToken cancellationToken)
    {
        var ids = holds.SelectMany(h => new[] { h.PlacedByUserId, h.ReleasedByUserId }).OfType<Guid>().Distinct().ToList();
        return ids.Count == 0 ? new Dictionary<Guid, string>() : await users.GetNamesInJurisdictionAsync(ids, jurisdictionId, cancellationToken);
    }

    /// <summary>Which of the contacts are a juvenile's, whose period is the shorter one: by the mark on them, as their expiry is.</summary>
    private async Task<HashSet<Guid>> JuvenileAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        (await db.RestrictedRecords.AsNoTracking()
            .Where(r => ids.Contains(r.RecordId) && (r.Restrictions & (int)RecordRestrictions.Juvenile) != 0)
            .Select(r => r.RecordId).ToListAsync(cancellationToken)).ToHashSet();
}
