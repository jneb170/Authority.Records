using System.Text;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Geofile;
using Modules.Records.Application.Locations.Commands.CreateLocation;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.Geofile;

/// <summary>
/// An agency with layers of areas and places on both sides of their lines (roadmap 1.12 PR 5b and 6a), through the real pipeline, and the
/// worker's pass over them as the host runs it.
/// </summary>
public abstract class AreaFlowHarness : MasterIndexHarness
{
    /// <summary>What the worker knows of its earlier passes; a new one is a restart of the host.</summary>
    protected AreaWorkMemory Memory { get; set; } = new();

    protected AreaFlowHarness()
    {
        UserNames[UserA] = "Avery Admin";
        ActAs(UserA, AgencyA);
    }

    /// <summary>Beats side by side, a tenth of a degree wide, from <paramref name="west"/> and from latitude 33.</summary>
    protected static byte[] Shapes(double west, params string[] codes) => Encoding.UTF8.GetBytes(
        "{\"type\":\"FeatureCollection\",\"features\":[" + string.Join(',', codes.Select((code, n) =>
        {
            var (w, e) = (Math.Round(west + n * 0.1, 1), Math.Round(west + n * 0.1 + 0.1, 1));
            return FormattableString.Invariant(
                $"{{\"type\":\"Feature\",\"properties\":{{\"BEAT\":\"{code}\",\"NAME\":\"Beat {code}\",\"DIST\":\"D1\"}},\"geometry\":{{\"type\":\"Polygon\",\"coordinates\":[[[{w},33],[{e},33],[{e},33.1],[{w},33.1],[{w},33]]]}}}}");
        })) + "]}");

    private const string Streets = "StreetName,StreetType,FromNumber,ToNumber,Side,City,Zip,AreaCode\n";

    protected async Task<Guid> LayerAsync(string name = "Patrol beats", string kind = AreaLayerKinds.Beat) =>
        (await Send(new CreateAreaLayerCommand(kind, name, null, false))).Id;

    protected async Task<AreaVersionDto> ActivatedAsync(Guid layerId, DateOnly on, byte[] file, Guid? replaces = null)
    {
        var draft = await Send(new ImportAreaVersionCommand(layerId, on, "GeoJson", "beats.geojson", file, "BEAT", "NAME", "DIST"));
        return await Send(new ActivateAreaVersionCommand(layerId, draft.Version.Id, replaces));
    }

    protected async Task<Guid> InForceAsync(Guid layerId, DateOnly on, byte[] file, Guid? replaces = null) => (await ActivatedAsync(layerId, on, file, replaces)).Id;

    protected async Task<Guid> InForceAsync(Guid layerId, DateOnly on, string lines)
    {
        var draft = await Send(new ImportAreaVersionCommand(layerId, on, "AddressRanges", "ranges.csv", Encoding.UTF8.GetBytes(Streets + lines)));
        return (await Send(new ActivateAreaVersionCommand(layerId, draft.Version.Id))).Id;
    }

    protected async Task<Guid> PlaceAsync(string number, double? longitude, string? zip = "75074", Guid? stateId = null)
    {
        var recordNumber = await Send(new CreateLocationCommand(
            "Main St", "Plano", number, StateId: stateId, Zip: zip, Kind: LocationKinds.Address,
            Latitude: longitude is null ? null : 33.05, Longitude: longitude, CoordinateSource: longitude is null ? null : "Gps"));
        await using var db = CreateDb();
        return await db.Locations.Where(l => l.RecordNumber == recordNumber).Select(l => l.Id).SingleAsync();
    }

    /// <summary>One pass of the worker, as the host runs it: with no signed-in user.</summary>
    protected async Task<AreaWorkPass> RunWorkerAsync(DateTime? nowUtc = null)
    {
        var (user, agency, _) = Acting;
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            await using var db = CreateDb();
            return await AreaWork.RunAsync(db, JurisdictionId, nowUtc ?? DateTime.UtcNow, Memory, default);
        }
        finally
        {
            ActAs(user, agency);
        }
    }
}
