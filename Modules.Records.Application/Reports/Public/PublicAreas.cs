using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Reports.Standard;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Reports.Public;

/// <summary>
/// What an output for the public gives as the area of a place, where it gives no street (1.21, D42): its ZIP code, or the area of the agency's layer
/// that <c>PublicAreaLayer</c> names (1.12, D24). A layer is used only when the agency said that its areas are large enough to be printed, it is the
/// one layer of its kind of which that was said, its boundaries are in force, and every report has been gone over by them once; else the ZIP code
/// stands, so that a setting made before its boundaries are ready changes nothing.
/// </summary>
/// <remarks>
/// An area is printed by its kind and its code ("Beat 11"), never by its name, which somebody typed. A report that is in none of the areas has none to
/// print, as one without a ZIP code has not: a ZIP code beside the others' beats would say that the place is where no beat is.
/// </remarks>
internal sealed class PublicAreas
{
    /// <summary>By ZIP code, as every agency's outputs are until it chooses a layer.</summary>
    public static readonly PublicAreas ByZip = new(null, "ZIP code", "ZIP code");

    private readonly Guid? _layerId;
    private readonly string _title;
    private readonly string _noun;

    private PublicAreas(Guid? layerId, string title, string noun) => (_layerId, _title, _noun) = (layerId, title, noun);

    public static async Task<PublicAreas> ReadAsync(IApplicationDbContext db, ReportSettings settings, CancellationToken cancellationToken)
    {
        var kind = settings.PublicAreaLayer;
        if (kind == ReportSettingValues.ZipArea)
            return ByZip;

        var agencyId = db.Access.AgencyId;
        var today = PublicOutputRules.Today(settings);
        var layers = await db.AreaLayers.AsNoTracking()
            .Where(l => l.AgencyId == agencyId && l.Kind == kind && l.UsableInPublicOutputs
                        && db.AreaLayerVersions.Any(v => v.LayerId == l.Id && v.Status != AreaVersionStatuses.Draft && v.EffectiveOn <= today))
            .Select(l => new { l.Id, GoneOver = db.AreaStampRuns.Any(r => r.LayerId == l.Id && r.IsFirst) })
            .Take(2)
            .ToListAsync(cancellationToken);
        return layers is [{ GoneOver: true } layer] ? new(layer.Id, AreaLayerKinds.Title(kind), AreaLayerKinds.Title(kind).ToLowerInvariant()) : ByZip;
    }

    /// <summary>What the outputs print for an area: "ZIP code 78701", "Beat 11".</summary>
    public string Label(string area) => $"{_title} {area}";

    /// <summary>The heading of the reports in no area.</summary>
    public string NoneLabel => $"No {_noun} recorded";

    /// <summary>The order the areas are listed in.</summary>
    public IEnumerable<string> InOrder(IEnumerable<string> areas) =>
        areas.Distinct(StringComparer.Ordinal).OrderBy(a => _layerId is null ? a : ReportAreaCodes.Sorted(a), StringComparer.Ordinal).ThenBy(a => a, StringComparer.Ordinal);

    /// <summary>What an output says an area is.</summary>
    public string Explained => _layerId is null
        ? "The area is the ZIP code of the report's location."
        : $"The area is the agency's {_noun} that the report's location was in on the day it happened, by the boundaries in force that day or, " +
          "for a day before there were any, the first there were.";

    /// <summary>Whether <see cref="Explained"/> says more than the ZIP code that is on the page already.</summary>
    public bool IsLayer => _layerId is not null;

    /// <summary>
    /// Whether no area of the agency's reports is still to be worked out again: by a re-derive it asked for, or because a report's place was saved
    /// after the report was placed by it, which the report's own stamp says, whatever became of the job since. Asked before whether its facts are
    /// ready (<see cref="PublicOutputAccess.RequireReadyAsync"/>), since the job queues a report's facts in the save that places it.
    /// </summary>
    public async Task<bool> AreSettledAsync(IApplicationDbContext db, CancellationToken cancellationToken)
    {
        if (_layerId is not { } layerId)
            return true;
        if (await db.AreaStampRuns.AnyAsync(r => r.LayerId == layerId && r.CompletedAtUtc == null, cancellationToken))
            return false;
        var agencyId = db.Access.AgencyId;
        // As the job finds them (ReportStampWork.StampMovedAsync), of the reports that an output can hold.
        var moved = from stamp in db.ReportAreaStamps
                    join location in db.Locations.IgnoreQueryFilters([QueryFilterNames.SoftDelete]) on stamp.LocationId equals location.Id
                    where stamp.AgencyId == agencyId && stamp.LayerId == layerId && stamp.LocationVersion != location.ContentVersion
                    select stamp.OwnerId;
        return !await moved.AnyAsync(
            id => db.IncidentFacts.Any(f => f.IncidentId == id) || db.ArrestFacts.Any(f => f.ArrestId == id), cancellationToken);
    }

    /// <summary>The area of each of the records, by its id and the ZIP code its facts hold; null for one in none.</summary>
    /// <param name="recordIds">Records the output reads already, by its own rules: this asks nothing about them.</param>
    public async Task<Func<Guid, string?, string?>> OfAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken)
    {
        if (_layerId is not { } layerId)
            return (_, zip) => string.IsNullOrWhiteSpace(zip) ? null : zip;
        var agencyId = db.Access.AgencyId;
        var codes = await db.ReportFactAreas.AsNoTracking()
            .Where(a => a.AgencyId == agencyId && a.LayerId == layerId && a.AreaCode != null && recordIds.Contains(a.RecordId))
            .ToDictionaryAsync(a => a.RecordId, a => a.AreaCode!, cancellationToken);
        return (id, _) => codes.GetValueOrDefault(id);
    }
}
