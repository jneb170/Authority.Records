using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Common;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Locations.PremiseNotes;

/// <summary>
/// The one place where an agency's hazard notes are read for another (roadmap 1.12, D17): those of the jurisdiction's agencies whose
/// <see cref="ConfigurationKeys.PremiseNotesSharedInJurisdiction"/> is On. Only the kind of hazard, the remarks, the review day and the
/// agency's name leave this class, never the note's id, who wrote it or where it was learned. The viewer's own agency's are never read here. A note
/// is shown for as long as its own agency shows it. One learned from a report that a court sealed is passed over (roadmap 1.20; 3.3 D25), whoever looks: a seal is closed to
/// every other agency, as <see cref="Vehicles.VehicleStatusNotices"/> has it. So is one that came from a report and names none: a court order that removes
/// the report empties the source, and what the seal kept back must not come back with it.
/// </summary>
internal static class SharedPremiseNotes
{
    /// <param name="Remarks">As recorded: the reader's answer hides the names in it that the location's own words would hide.</param>
    public sealed record Note(string CategoryCode, string Category, string? Remarks, DateOnly ReviewOn, bool IsDue, string AgencyName);

    public static async Task<IReadOnlyList<Note>> WithAsync(
        IApplicationDbContext db, ICaseAssigneeDirectory directory, Guid locationId, Guid viewerAgencyId, CancellationToken cancellationToken)
    {
        // Settings are per agency but readable in the jurisdiction, and only there: a choice stored in another one never speaks here.
        var settings = await AgencySettings.ReadEveryAgencyAsync(
            db, [ConfigurationKeys.PremiseNotesSharedInJurisdiction, ConfigurationKeys.PremiseNoteLapseDays, ConfigurationKeys.TimeZoneId],
            anyJurisdiction: false, cancellationToken);
        var agencies = settings.AgencyIds
            .Where(a => a != viewerAgencyId
                && settings.For(a).Effective(ConfigurationKeys.PremiseNotesSharedInJurisdiction) == AttachmentSettingValues.On)
            .ToList();
        if (agencies.Count == 0)
            return [];

        // The agency filter is lifted for this one question; the jurisdiction's stays on, and nothing but what is selected leaves the query.
        var sealedRecords = SealedRecords.Ids(db);
        var notes = await db.PremiseNotes.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .Where(n => n.LocationId == locationId && agencies.Contains(n.AgencyId) && n.RemovedAtUtc == null
                        && (n.SourceType != PremiseNoteSources.Report
                            || (n.SourceOwnerId != null && !sealedRecords.Contains(n.SourceOwnerId.Value))))
            .Select(n => new { n.AgencyId, n.CategoryCode, n.Remarks, n.ReviewOn, n.WrittenAtUtc })
            .ToListAsync(cancellationToken);

        var shown = notes
            .Select(n => (Note: n, Today: Today(settings.For(n.AgencyId))))
            .Where(x => x.Note.ReviewOn > PremiseNote.LastLapsedReviewDay(
                x.Today, settings.For(x.Note.AgencyId).EffectiveInt(ConfigurationKeys.PremiseNoteLapseDays)))
            .ToList();
        if (shown.Count == 0)
            return [];

        // The kinds are the writing agencies' own picklist items, so their words and their order are theirs.
        var writers = shown.Select(x => x.Note.AgencyId).Distinct().ToList();
        var kinds = (await db.PicklistItems.AsNoTracking()
                .Where(p => writers.Contains(p.AgencyId) && p.PicklistType == PicklistTypes.PremiseHazard)
                .Select(p => new { p.AgencyId, p.Value, p.Label, p.SortOrder })
                .ToListAsync(cancellationToken))
            .ToLookup(p => (p.AgencyId, p.Value));
        var names = new Dictionary<Guid, string>();
        foreach (var agencyId in writers)
            names[agencyId] = await directory.GetAgencyNameAsync(agencyId, cancellationToken) ?? "Another agency";

        return shown
            .Select(x => (x.Note, x.Today, Kind: kinds[(x.Note.AgencyId, x.Note.CategoryCode)].FirstOrDefault(), Agency: names[x.Note.AgencyId]))
            .OrderBy(x => x.Agency, StringComparer.Ordinal)
            .ThenBy(x => x.Kind?.SortOrder ?? int.MaxValue)
            .ThenByDescending(x => x.Note.WrittenAtUtc)
            .Select(x => new Note(x.Note.CategoryCode, x.Kind?.Label ?? x.Note.CategoryCode, x.Note.Remarks, x.Note.ReviewOn,
                PremiseNote.IsDueOn(x.Note.ReviewOn, x.Today), x.Agency))
            .ToList();
    }

    private static DateOnly Today(AgencySettings settings) => DateOnly.FromDateTime(
        IncidentNibrsSupport.ToAgencyDate(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId))));
}
