using System.Globalization;
using System.Text;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Geofile;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The demo agency's geofile (roadmap 1.12, "Demo data"): two patrol districts over downtown Plano and the four beats in them, loaded and
/// put in force through the commands an administrator uses. The lines are made up; no real department's beats are shown. The beats
/// have two versions: ten days ago the line between beats 21 and 22 moved a block east, so Marlow St from Marlow Court to the Brass Finch Pub
/// is in 21 now and was in 22 before. Juniper Gate Storage, south of the downtown blocks, is in no area, as a place outside an agency's boundaries is.
/// Runs once per jurisdiction: when a layer exists, nothing is added.
/// </summary>
internal static class DemoAreas
{
    private const double South = 33.0150, DistrictLine = 33.0210, North = 33.0350;
    private const double West = -96.7150, Middle = -96.7012, MovedLine = -96.6995, East = -96.6900;

    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, ILogger logger)
    {
        try
        {
            if (await db.AreaLayers.IgnoreQueryFilters().AnyAsync(l => l.JurisdictionId == jurisdictionId))
                return;

            var sender = sp.GetRequiredService<ISender>();
            var today = DateOnly.FromDateTime(sp.GetRequiredService<IAgencyWallClock>().Now);

            var districts = await sender.Send(new CreateAreaLayerCommand(AreaLayerKinds.District, "Patrol districts", null, false));
            await LoadAsync(sender, districts.Id, today.AddDays(-30), "patrol-districts.geojson",
                new("1", "North district", null, DistrictLine, North, West, East),
                new("2", "South district", null, South, DistrictLine, West, East));

            var beats = await sender.Send(new CreateAreaLayerCommand(AreaLayerKinds.Beat, "Patrol beats", districts.Id, false));
            await LoadAsync(sender, beats.Id, today.AddDays(-30), "patrol-beats.geojson", Beats(Middle));
            await LoadAsync(sender, beats.Id, today.AddDays(-10), "patrol-beats-marlow-street.geojson", Beats(MovedLine));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not add the seeded districts and beats.");
        }
    }

    private static Block[] Beats(double southernLine) =>
    [
        new("11", "Park Blvd west", "1", DistrictLine, North, West, Middle),
        new("12", "Park Blvd east", "1", DistrictLine, North, Middle, East),
        new("21", "Downtown west", "2", South, DistrictLine, West, southernLine),
        new("22", "Downtown east", "2", South, DistrictLine, southernLine, East),
    ];

    private static async Task LoadAsync(ISender sender, Guid layerId, DateOnly effectiveOn, string fileName, params Block[] blocks)
    {
        var file = $$"""{"type":"FeatureCollection","features":[{{string.Join(',', blocks.Select(b => b.Feature))}}]}""";
        var draft = await sender.Send(new ImportAreaVersionCommand(
            layerId, effectiveOn, AreaFileFormats.GeoJson, fileName, Encoding.UTF8.GetBytes(file), "CODE", "NAME", "DISTRICT"));
        await sender.Send(new ActivateAreaVersionCommand(layerId, draft.Version.Id));
    }

    /// <summary>One area of the demo's files: a block between two parallels and two meridians.</summary>
    private sealed record Block(string Code, string Name, string? District, double South, double North, double West, double East)
    {
        public string Feature => string.Create(CultureInfo.InvariantCulture,
            $$$"""
            {"type":"Feature","properties":{"CODE":"{{{Code}}}","NAME":"{{{Name}}}","DISTRICT":{{{(District is null ? "null" : $"\"{District}\"")}}}},"geometry":{"type":"Polygon","coordinates":[[[{{{West}}},{{{South}}}],[{{{East}}},{{{South}}}],[{{{East}}},{{{North}}}],[{{{West}}},{{{North}}}],[{{{West}}},{{{South}}}]]]}}
            """);
    }
}
