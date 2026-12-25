using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Running;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Application.Reports.Standard;

/// <summary>
/// A layer of the agency's that the standard reports count by beside the ZIP code and the city (roadmap 1.12, D24): its beats, its districts.
/// </summary>
/// <param name="Name">What the agency calls it.</param>
public sealed record ReportAreaLayer(Guid Id, string Name)
{
    private const string Prefix = "layer:";

    /// <summary>The layer as a choice of rows or columns: no other choice begins so. The catalog lists it among those.</summary>
    [JsonIgnore]
    public string Key => KeyOf(Id);

    public static string KeyOf(Guid layerId) => Prefix + layerId.ToString("N");

    /// <summary>The layer a choice of rows or columns names, or null for any other choice.</summary>
    public static Guid? IdOf(string? key) =>
        key is not null && key.StartsWith(Prefix, StringComparison.Ordinal) && Guid.TryParseExact(key[Prefix.Length..], "N", out var id) && KeyOf(id) == key
            ? id
            : null;
}

/// <summary>The agency's layers as choices of the standard reports: which it offers, and what a run by one is refused for.</summary>
internal static class ReportAreaLayers
{
    /// <summary>The agency's layers by name; with a day, only those that have had boundaries in force by it.</summary>
    public static async Task<IReadOnlyList<ReportAreaLayer>> ReadAsync(
        IApplicationDbContext db, Guid agencyId, DateOnly? inForceBy, CancellationToken cancellationToken)
    {
        var layers = db.AreaLayers.AsNoTracking().Where(l => l.AgencyId == agencyId);
        if (inForceBy is { } day)
            layers = layers.Where(l => db.AreaLayerVersions.Any(v => v.LayerId == l.Id && v.Status != AreaVersionStatuses.Draft && v.EffectiveOn <= day));
        return await layers.OrderBy(l => l.FoldedName).Select(l => new ReportAreaLayer(l.Id, l.Name)).ToListAsync(cancellationToken);
    }

    /// <summary>The report with the layers among its choices, wherever it offers the city.</summary>
    public static StandardReportDefinition With(this StandardReportDefinition report, IReadOnlyList<ReportAreaLayer> layers)
    {
        return layers.Count == 0
            ? report
            : report with { Rows = WithLayers(report.Rows), Columns = WithLayers(report.Columns), AreaLayers = report.TakesAreas ? layers : [] };

        IReadOnlyList<ReportChoice> WithLayers(IReadOnlyList<ReportChoice> choices)
        {
            var city = choices.ToList().FindIndex(c => c.Key == ReportDimensions.City);
            return city < 0
                ? choices
                : [.. choices.Take(city + 1), .. layers.Select(l => new ReportChoice(l.Key, l.Name, Permissions.LocationRead)), .. choices.Skip(city + 1)];
        }
    }

    /// <summary>Whether a report offers the agency's layers among these choices, as it does wherever it offers the city.</summary>
    public static bool OffersLayers(IReadOnlyList<ReportChoice> choices) => choices.Any(c => c.Key == ReportDimensions.City);

    /// <summary>
    /// The report with the agency's layers among its choices, for a reader who was found to read locations where the run asks for one. A layer that is
    /// not the agency's or has no boundaries in force yet, and a code none of its boundaries have had by today, are refused: counted as nothing, they would
    /// read as an area where nothing happened.
    /// </summary>
    public static async Task<StandardReportDefinition> OfferedAsync(
        StandardReportDefinition report, ReportChoices choices, ReportRunContext run, CancellationToken cancellationToken)
    {
        if (!run.Access.CanReadLocations || (!report.TakesAreas && !OffersLayers(report.Rows) && !OffersLayers(report.Columns)))
            return report;

        var layers = await ReadAsync(run.Db, run.AgencyId, run.Period.Today, cancellationToken);
        const string choose = "Choose a layer of your agency's whose boundaries are in force.";
        if (ReportAreaLayer.IdOf(choices.Rows) is { } rows && layers.All(l => l.Id != rows))
            throw Refused(nameof(ReportParameters.Rows), choose);
        if (ReportAreaLayer.IdOf(choices.Columns) is { } columns && layers.All(l => l.Id != columns))
            throw Refused(nameof(ReportParameters.Columns), choose);
        if (run.AreaLayerId is { } layerId)
        {
            var layer = layers.FirstOrDefault(l => l.Id == layerId) ?? throw Refused(nameof(ReportParameters.AreaLayerId), choose);
            var known = (await NamesAsync(run, layerId, cancellationToken)).Keys.ToHashSet(StringComparer.Ordinal);
            var unknown = run.Areas.Where(a => !known.Contains(a)).ToList();
            if (unknown.Count > 0)
                throw Refused(nameof(ReportParameters.Areas), $"{layer.Name} has no area {string.Join(", ", unknown)}.");
        }
        return report.With(layers);
    }

    /// <summary>
    /// The heading of each area any boundaries of the layer have had by today, by its code in capitals as the facts keep it: its code and name in the
    /// latest that had it, so a report over a year in which an area was renamed has one row for it.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, string>> NamesAsync(ReportRunContext run, Guid layerId, CancellationToken cancellationToken)
    {
        var (db, today) = (run.Db, run.Period.Today);
        var areas = await (
                from area in db.Areas.AsNoTracking()
                join version in db.AreaLayerVersions on area.VersionId equals version.Id
                where version.LayerId == layerId && version.Status != AreaVersionStatuses.Draft && version.EffectiveOn <= today
                select new { area.Code, area.Name, version.EffectiveOn, Replaced = version.ReplacedByVersionId != null })
            .ToListAsync(cancellationToken);
        return areas
            .GroupBy(a => a.Code.ToUpperInvariant(), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.EffectiveOn).ThenBy(a => a.Replaced).Select(a => Heading(a.Code, a.Name)).First(), StringComparer.Ordinal);
    }

    /// <summary>"11 (Park Blvd west)"; the name alone where it says the code ("Beat 11"), or is it.</summary>
    internal static string Heading(string code, string name) =>
        ReportAreaCodes.Words().Split(name).Contains(code, StringComparer.OrdinalIgnoreCase) || string.Equals(code, name, StringComparison.OrdinalIgnoreCase)
            ? name
            : $"{code} ({name})";

    private static ValidationException Refused(string property, string message) =>
        new([new ValidationFailure("Parameters." + property, message)]);
}

internal static partial class ReportAreaCodes
{
    /// <summary>The order people count codes in: 2 before 11, and A2 before A11.</summary>
    public static string Sorted(string code) => Digits().Replace(code, m => m.Value.PadLeft(Area.CodeMaxLength, '0'));

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    internal static partial Regex Words();
}

/// <summary>
/// Which row, or column, of a report by area each of the records it counts is in: by ZIP code or city (1.21, D6), or by the areas of a layer
/// (1.12, D24). A record whose location the reader cannot read is on a row of its own, whatever the area, so the rows still add up to the total.
/// </summary>
internal sealed class ReportAreaRows
{
    public const string NoCoordinates = "no-coordinates";
    public const string Outside = "outside";
    public const string NotPlaced = "not-placed";

    private readonly IReadOnlySet<Guid> _unreadable;
    private readonly IReadOnlyDictionary<string, LayerRows> _layers;

    private sealed record LayerRows(IReadOnlyDictionary<Guid, string> RowOf, IReadOnlyDictionary<string, string> Headings);

    private ReportAreaRows(IReadOnlySet<Guid> unreadable, IReadOnlyDictionary<string, LayerRows> layers) => (_unreadable, _layers) = (unreadable, layers);

    /// <summary>Whether a choice of rows or columns is an area.</summary>
    public static bool Is(string? choice) => choice is ReportDimensions.Zip or ReportDimensions.City || ReportAreaLayer.IdOf(choice) is not null;

    /// <param name="records">The records the run counts and their locations: read already through the reader's visibility, which this does not ask again.</param>
    public static async Task<ReportAreaRows> ReadAsync(
        ReportRunContext run, ReportChoices choices, IEnumerable<(Guid Id, Guid? LocationId)> records, CancellationToken cancellationToken)
    {
        string[] areas = [.. new[] { choices.Rows, choices.Columns }.Where(Is).Distinct()];
        var layers = new Dictionary<string, LayerRows>(StringComparer.Ordinal);
        if (areas.Length == 0)
            return new(new HashSet<Guid>(), layers);

        var counted = records.Distinct().ToList();
        var unreadable = await ReportLabels.UnreadableLocationsAsync(run, counted.Select(r => r.LocationId), cancellationToken);
        var ids = counted.Where(r => r.LocationId is { } at && !unreadable.Contains(at)).Select(r => r.Id).Distinct().ToList();
        foreach (var key in areas)
        {
            if (ReportAreaLayer.IdOf(key) is not { } layerId)
                continue;
            var rowOf = ids.Count == 0
                ? []
                : (await run.Db.AreasIn(run.Access, layerId).Where(a => ids.Contains(a.RecordId))
                    .Select(a => new { a.RecordId, a.AreaCode, a.Method }).ToListAsync(cancellationToken))
                .ToDictionary(a => a.RecordId, a => a.AreaCode ?? (a.Method == AreaAssignmentMethods.NoCoordinates ? NoCoordinates : Outside));
            layers[key] = new(rowOf, await ReportAreaLayers.NamesAsync(run, layerId, cancellationToken));
        }
        return new(unreadable, layers);
    }

    /// <summary>The row of a record in one of the areas chosen.</summary>
    public string Of(string choice, Guid recordId, Guid? locationId, string? zip, string? city) =>
        _layers.TryGetValue(choice, out var layer)
            ? ReportLabels.AreaKey(locationId, layer.RowOf.GetValueOrDefault(recordId, NotPlaced), _unreadable)
            : ReportLabels.AreaKey(locationId, choice == ReportDimensions.City ? city : zip, _unreadable);

    /// <summary>The headings of the areas found, in order, then of the rows that keep the area rows adding up to the total.</summary>
    public IReadOnlyList<ReportHeading> Headings(string choice, IEnumerable<string> keys)
    {
        if (!_layers.TryGetValue(choice, out var layer))
            return ReportLabels.Areas(keys, choice);

        var found = keys.ToHashSet(StringComparer.Ordinal);
        (string Key, string Label)[] others =
        [
            (Outside, "Outside the areas"), (NoCoordinates, "No coordinates"), (NotPlaced, "Area not worked out yet"),
            (ReportLabels.UnreadableLocation, ReportLabels.UnreadableLocationLabel),
        ];
        return
        [
            .. found.Where(k => k != ReportLabels.NoLocation && others.All(o => o.Key != k))
                .OrderBy(ReportAreaCodes.Sorted, StringComparer.Ordinal).ThenBy(k => k, StringComparer.Ordinal)
                .Select(k => new ReportHeading(k, layer.Headings.GetValueOrDefault(k, k))),
            .. others.Where(o => found.Contains(o.Key)).Select(o => new ReportHeading(o.Key, o.Label)),
            new ReportHeading(ReportLabels.NoLocation, ReportLabels.NoLocationLabel),
        ];
    }

    /// <summary>
    /// What a run by the areas of layers says of them: by which boundaries a record is placed, when they changed between the first and the last day it
    /// counts, how many of the records counted, in the periods it compares with too, are placed by boundaries later than they are (D21), and that the
    /// background job has not come to every report, when a filter would leave out those it has not come to and say nothing.
    /// </summary>
    public static async Task<IReadOnlyList<string>> CaptionsAsync(
        ReportRunContext run, StandardReportDefinition report, ReportChoices choices, ReportEvaluation evaluation, CancellationToken cancellationToken)
    {
        List<Guid> layerIds = [.. new[] { ReportAreaLayer.IdOf(choices.Rows), ReportAreaLayer.IdOf(choices.Columns), run.AreaLayerId }.OfType<Guid>().Distinct()];
        if (layerIds.Count == 0)
            return [];

        var ranges = run.Period.Ranges;
        // Nor, of a period that ends ahead, the boundaries that are dated ahead: they have changed nothing yet.
        var (first, last) = (DateOnly.FromDayNumber(ranges.Min(r => r.FromDay)),
            DateOnly.FromDayNumber(Math.Min(ranges.Max(r => r.ToDay), run.Period.Today.DayNumber)));
        // A record whose location the reader cannot read is on that row: that it is in an area at all is not said of it.
        var counted = StandardReportRuns.CountedRecords(
                evaluation.Table.Items.Where(i => i.Row != ReportLabels.UnreadableLocation && i.Column != ReportLabels.UnreadableLocation),
                evaluation.Table.Measures, ranges)
            .Select(r => r.Id).Distinct().ToList();
        var captions = new List<string>();
        foreach (var layer in layerIds.Select(id => report.AreaLayers.First(l => l.Id == id)))
        {
            var changes = await run.Db.AreaLayerVersions.AsNoTracking()
                .Where(v => v.LayerId == layer.Id && v.Status != AreaVersionStatuses.Draft && v.EffectiveOn > first && v.EffectiveOn <= last)
                .Select(v => v.EffectiveOn).Distinct().OrderBy(d => d).ToListAsync(cancellationToken);
            // The first boundaries change nothing: what is before them is placed by them too.
            changes.Remove(await run.Db.AreaLayerVersions.AsNoTracking()
                .Where(v => v.LayerId == layer.Id && v.Status != AreaVersionStatuses.Draft).MinAsync(v => v.EffectiveOn, cancellationToken));
            captions.Add($"{layer.Name}: each record is in the area it happened in by the boundaries of that day"
                         + (changes.Count == 0 ? "." : $", which changed on {string.Join(", ", changes.Select(ReportLabels.Day))}."));

            var retro = counted.Count == 0
                ? 0
                : await run.Db.AreasIn(run.Access, layer.Id).CountAsync(
                    a => a.Retro && a.Method != AreaAssignmentMethods.NoCoordinates && counted.Contains(a.RecordId), cancellationToken);
            if (retro > 0)
                captions.Add($"{layer.Name}: {retro} of the records counted{(ranges.Count > 1 ? ", the comparison's among them," : "")} happened before there were boundaries for that day, and {(retro == 1 ? "is" : "are")} placed by the first there were.");

            var runs = await run.Db.AreaStampRuns.AsNoTracking().Where(r => r.LayerId == layer.Id && (r.IsFirst || r.CompletedAtUtc == null))
                .Select(r => new { r.IsFirst, Waiting = r.CompletedAtUtc == null }).ToListAsync(cancellationToken);
            if (runs.All(r => !r.IsFirst))
                captions.Add($"{layer.Name}: the areas of the agency's reports are still being worked out, so these figures are not complete yet.");
            else if (runs.Any(r => r.Waiting))
                captions.Add($"{layer.Name}: the areas of some reports are being worked out again, so these figures may change.");
        }
        return captions;
    }
}
