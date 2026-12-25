using System.Security.Cryptography;
using System.Text;
using FluentValidation;
using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.Geofile;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Areas;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Geofile;

/// <summary>
/// An agency's area layers (roadmap 1.12 PR 5a) through the real pipeline and the real <c>AppDbContext</c>: a file becomes a draft, a draft the
/// boundaries in force from its date, one of the same date only in the other's place; whose they are, who may change them, and what the
/// audit log keeps.
/// </summary>
public sealed class GeofileFlowTests : MasterIndexHarness
{
    private static readonly DateOnly Past = new(2025, 1, 1), Later = new(2025, 7, 1), Ahead = new(2099, 1, 1);

    public GeofileFlowTests()
    {
        UserNames[UserA] = "Avery Admin";
        ActAs(UserA, AgencyA);
    }

    private static string Square(double west, double south) => FormattableString.Invariant(
        $"[[[{west},{south}],[{west + 0.1},{south}],[{west + 0.1},{south + 0.1}],[{west},{south + 0.1}],[{west},{south}]]]");

    /// <summary>Beats side by side from <paramref name="west"/>, by their codes; a code of "-" is a feature with no shape.</summary>
    private static byte[] GeoJson(double west, params string[] codes)
    {
        var features = codes.Select((code, n) => "{\"type\":\"Feature\",\"properties\":{\"BEAT\":\"" + code + "\",\"DIST\":\"D1\"},\"geometry\":"
            + (code == "-" ? "null" : "{\"type\":\"Polygon\",\"coordinates\":" + Square(west + n * 0.1, 33) + "}") + "}");
        return Encoding.UTF8.GetBytes("{\"type\":\"FeatureCollection\",\"features\":[" + string.Join(',', features) + "]}");
    }

    private Task<AreaLayerDto> LayerAsync(string name = "Patrol beats", string kind = AreaLayerKinds.Beat, Guid? within = null) =>
        Send(new CreateAreaLayerCommand(kind, name, within, false));

    private Task<AreaImportDto> ImportAsync(Guid layerId, DateOnly on, byte[]? file = null) =>
        Send(new ImportAreaVersionCommand(layerId, on, "geojson", "beats.geojson", file ?? GeoJson(-96.8, "101", "102"), "beat", null, "DIST"));

    private async Task<AreaVersionDto> InForceAsync(Guid layerId, DateOnly on, Guid? replaces = null) =>
        await Send(new ActivateAreaVersionCommand(layerId, (await ImportAsync(layerId, on)).Version.Id, replaces));

    private static async Task<string> RefusedAsync(Func<Task> act) => (await Assert.ThrowsAnyAsync<DomainException>(act)).Code;

    private static async Task<string> NotThereAsync(Func<Task> act) => (await Assert.ThrowsAsync<InvalidOperationException>(act)).Message;

    [Fact]
    public async Task A_file_is_a_draft_until_it_is_put_in_force_and_its_areas_are_read_with_or_without_their_shapes()
    {
        var layer = await LayerAsync();
        Assert.Equal((null, 0, 0), (layer.InForceVersionId, layer.Versions, layer.Drafts));
        var file = GeoJson(-96.8, "102", "-", "101");

        var import = await ImportAsync(layer.Id, Past, file);

        var draft = import.Version;
        Assert.Equal((AreaVersionStatuses.Draft, 2, 0, 1, false, null), (draft.Status, draft.AreaCount, draft.AddressRangeCount, draft.RefusedCount, draft.InForceToday, draft.InForceThrough));
        Assert.Equal(("beats.geojson", (long)file.Length, Convert.ToHexStringLower(SHA256.HashData(file)), "Avery Admin"), (draft.FileName, draft.FileBytes, draft.FileSha256, draft.LoadedBy));
        Assert.Equal((2, "It has no shape."), (Assert.Single(import.Refused).Number, import.Refused[0].Message));
        Assert.Equal((null, 0, 1), Standing(await OnlyLayerAsync()));

        var active = await Send(new ActivateAreaVersionCommand(layer.Id, draft.Id));

        Assert.Equal((AreaVersionStatuses.Active, true, "Avery Admin", 0), (active.Status, active.InForceToday, active.ActivatedBy, active.ReportsToRederive));
        Assert.Equal((draft.Id, 1, 0), Standing(await OnlyLayerAsync()));
        Assert.Equal(active with { ReportsToRederive = null }, Assert.Single(await Send(new GetAreaVersionsQuery(layer.Id))));
        var listed = await Send(new GetAreasQuery(layer.Id, draft.Id));
        Assert.Equal([("101", "101", "D1"), ("102", "102", "D1")], listed.Select(a => (a.Code, a.Name, a.ParentCode!)));
        Assert.All(listed, a => Assert.True(a is { Geometry: null, Box: not null, AddressRanges: 0 }));
        var shape = (await Send(new GetAreasQuery(layer.Id, draft.Id, IncludeGeometry: true)))[1].Geometry!;
        Assert.Equal(("MultiPolygon", 5, -96.8, 33d), (shape.Type, shape.Coordinates[0][0].Length, shape.Coordinates[0][0][0][0], shape.Coordinates[0][0][0][1]));

        static (Guid?, int, int) Standing(AreaLayerDto l) => (l.InForceVersionId, l.Versions, l.Drafts);
    }

    private async Task<AreaLayerDto> OnlyLayerAsync() => Assert.Single(await Send(new GetAreaLayersQuery()));

    [Fact]
    public async Task Address_ranges_are_loaded_with_the_areas_they_name()
    {
        var layer = await LayerAsync();
        var table = Encoding.UTF8.GetBytes(
            "StreetName,StreetType,FromNumber,ToNumber,Side,City,AreaCode,AreaName\nMain,St,1,99,Both,Plano,101,Downtown\nMain,St,100,199,Both,Plano,101,\nElm,St,1,99,Odd,Plano,102,\n");

        var import = await Send(new ImportAreaVersionCommand(layer.Id, Past, "AddressRanges", "ranges.csv", table));

        Assert.Equal((2, 3, 0), (import.Version.AreaCount, import.Version.AddressRangeCount, import.Version.RefusedCount));
        Assert.Null(import.Version.Box);
        Assert.False(import.Version.FarFromAgency);
        Assert.Equal([("101", "Downtown", 2), ("102", "102", 1)], (await Send(new GetAreasQuery(layer.Id, import.Version.Id, true))).Select(a => (a.Code, a.Name, a.AddressRanges)));
        await using var db = CreateDb();
        Assert.Equal(["ELM", "MAIN"], (await db.AreaAddressRanges.Select(r => r.StreetKey).Distinct().ToListAsync()).Select(k => k.Contains("ELM", StringComparison.Ordinal) ? "ELM" : "MAIN").Order());
    }

    /// <summary>The owner, 22 December 2026: any date; in force is the latest not after the day; the same date only in the other's place.</summary>
    [Fact]
    public async Task Versions_follow_their_dates_and_one_of_the_same_date_takes_the_others_place()
    {
        var layer = await LayerAsync();
        var second = await InForceAsync(layer.Id, Later);
        var ahead = await InForceAsync(layer.Id, Ahead);
        var first = await InForceAsync(layer.Id, Past);

        Assert.Equal((AreaVersionStatuses.Superseded, Later.AddDays(-1), false), (first.Status, first.InForceThrough!.Value, first.InForceToday));
        Assert.Equal(second.Id, (await OnlyLayerAsync()).InForceVersionId);

        var draft = (await ImportAsync(layer.Id, Later)).Version;
        Assert.Equal(AreaLayerVersion.DateTakenCode, await RefusedAsync(() => Send(new ActivateAreaVersionCommand(layer.Id, draft.Id))));
        Assert.Equal(AreaLayerVersion.ReplacesCode, await RefusedAsync(() => Send(new ActivateAreaVersionCommand(layer.Id, draft.Id, first.Id))));
        await Send(new ActivateAreaVersionCommand(layer.Id, draft.Id, second.Id));

        var all = (await Send(new GetAreaVersionsQuery(layer.Id))).ToDictionary(v => v.Id);
        Assert.Equal([ahead.Id, draft.Id, second.Id, first.Id], all.Keys);
        Assert.Equal((AreaVersionStatuses.Superseded, true, Ahead.AddDays(-1)), (all[draft.Id].Status, all[draft.Id].InForceToday, all[draft.Id].InForceThrough!.Value));
        Assert.Equal((AreaVersionStatuses.Superseded, false, null, draft.Id), (all[second.Id].Status, all[second.Id].InForceToday, all[second.Id].InForceThrough, all[second.Id].ReplacedByVersionId!.Value));
        Assert.Equal((AreaVersionStatuses.Active, false), (all[ahead.Id].Status, all[ahead.Id].InForceToday));
        // The one replaced keeps its areas: what a report was once placed by can still be shown.
        Assert.Equal(2, (await Send(new GetAreasQuery(layer.Id, second.Id))).Count);
    }

    [Fact]
    public async Task A_draft_is_deleted_with_its_areas_and_what_was_put_in_force_never_is()
    {
        var layer = await LayerAsync();
        var kept = await InForceAsync(layer.Id, Past);
        var draft = (await ImportAsync(layer.Id, Later)).Version;

        await Send(new DeleteAreaVersionCommand(layer.Id, draft.Id));

        Assert.Equal("Area version not found.", await NotThereAsync(() => Send(new GetAreasQuery(layer.Id, draft.Id))));
        Assert.Equal(AreaLayerVersion.NotDraftCode, await RefusedAsync(() => Send(new DeleteAreaVersionCommand(layer.Id, kept.Id))));
        Assert.Equal(AreaLayerVersion.NotDraftCode, await RefusedAsync(() => Send(new ActivateAreaVersionCommand(layer.Id, kept.Id))));
        await using var db = CreateDb();
        Assert.All(await db.Areas.IgnoreQueryFilters().ToListAsync(), a => Assert.Equal(kept.Id, a.VersionId));
        Assert.Equal(1, await db.AreaLayerVersions.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task Another_agencys_layers_are_not_there_and_their_names_are_free()
    {
        var theirs = await LayerAsync();
        var version = await InForceAsync(theirs.Id, Past);
        ActAs(UserB, AgencyB);

        Assert.Empty(await Send(new GetAreaLayersQuery()));
        foreach (var act in new Func<Task>[]
                 {
                     () => Send(new GetAreaVersionsQuery(theirs.Id)),
                     () => Send(new UpdateAreaLayerCommand(theirs.Id, "Beat", "Taken over", null, true, theirs.Version)),
                     () => ImportAsync(theirs.Id, Later),
                     () => Send(new ActivateAreaVersionCommand(theirs.Id, version.Id)),
                     () => Send(new DeleteAreaVersionCommand(theirs.Id, version.Id)),
                 })
            Assert.Equal("Area layer not found.", await NotThereAsync(act));
        Assert.Equal("Area version not found.", await NotThereAsync(() => Send(new GetAreasQuery(theirs.Id, version.Id, true))));

        var mine = await LayerAsync();
        // Their version under my layer is no way in, and their layer is no parent for mine.
        Assert.Equal("Area version not found.", await NotThereAsync(() => Send(new GetAreasQuery(mine.Id, version.Id))));
        Assert.Equal("Area version not found.", await NotThereAsync(() => Send(new ActivateAreaVersionCommand(mine.Id, version.Id))));
        Assert.Equal(AreaLayer.ParentCode, await RefusedAsync(() => LayerAsync("Within theirs", within: theirs.Id)));
        await using var db = CreateDb();
        Assert.Equal((0, 0), (await db.Areas.CountAsync(), await db.AreaLayerVersions.CountAsync()));
    }

    /// <summary>The tables that are not aggregates have their filters written by hand, and every handler names the agency too: here, only the filters.</summary>
    [Fact]
    public async Task What_a_version_holds_is_filtered_by_agency_and_by_jurisdiction()
    {
        var layer = await LayerAsync();
        await ImportAsync(layer.Id, Past);
        await Send(new ImportAreaVersionCommand(layer.Id, Past, "AddressRanges", "ranges.csv", "StreetName,FromNumber,ToNumber,Side,City,AreaCode\nMain,1,99,Both,Plano,101"u8.ToArray()));

        await using var mine = CreateDb();
        Assert.Equal((3, 1), await HeldAsync(mine));
        // Work with no user is the whole jurisdiction's, so only the other filter is left to keep another jurisdiction out.
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(mine.Database.GetDbConnection()).Options;
        await using var ours = new AppDbContext(options, new TestTenantProvider(JurisdictionId), new TestDomainEventDispatcher());
        Assert.Equal((3, 1), await HeldAsync(ours));
        await using var elsewhere = new AppDbContext(options, new TestTenantProvider(Guid.NewGuid()), new TestDomainEventDispatcher());
        Assert.Equal((0, 0), await HeldAsync(elsewhere));
        ActAs(UserB, AgencyB);
        await using var theirs = CreateDb();
        Assert.Equal((0, 0), await HeldAsync(theirs));

        static async Task<(int, int)> HeldAsync(AppDbContext db) => (await db.Areas.CountAsync(), await db.AreaAddressRanges.CountAsync());
    }

    [Fact]
    public async Task A_layers_name_is_the_agencys_only_one_and_a_change_from_an_older_copy_is_refused()
    {
        var districts = await LayerAsync("Districts", AreaLayerKinds.District);
        var beats = await LayerAsync(within: districts.Id);

        Assert.Equal("area-layer.name-taken", await RefusedAsync(() => LayerAsync(" patrol  BEATS ")));
        Assert.Equal("area-layer.name-taken", await RefusedAsync(() => Send(new UpdateAreaLayerCommand(districts.Id, "District", "Patrol Beats", null, false, districts.Version))));
        Assert.Equal(AreaLayer.ParentCode, await RefusedAsync(() => Send(new UpdateAreaLayerCommand(districts.Id, "District", "Districts", beats.Id, false, districts.Version))));

        var changed = await Send(new UpdateAreaLayerCommand(beats.Id, "Zone", "Zones", null, true, beats.Version));
        Assert.Equal(("Zone", "Zones", null, true), (changed.Kind, changed.Name, changed.ParentLayerId, changed.UsableInPublicOutputs));
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new UpdateAreaLayerCommand(beats.Id, "Beat", "Beats", null, false, beats.Version)));
        Assert.Equal(["Districts", "Zones"], (await Send(new GetAreaLayersQuery())).Select(l => l.Name));

        // Boundaries put in force in between change nothing the layer says of itself, so they stop no change of it.
        await InForceAsync(beats.Id, Past);
        Assert.Equal("Beats", (await Send(new UpdateAreaLayerCommand(beats.Id, "Beat", "Beats", null, false, changed.Version))).Name);
    }

    [Fact]
    public async Task Whoever_reads_locations_reads_the_layers_and_changes_nothing()
    {
        var layer = await LayerAsync();
        var version = await InForceAsync(layer.Id, Past);
        ActInRole(RoleNames.Officer);

        Assert.Equal(layer.Id, (await OnlyLayerAsync()).Id);
        Assert.Single(await Send(new GetAreaVersionsQuery(layer.Id)));
        Assert.Equal(2, (await Send(new GetAreasQuery(layer.Id, version.Id, true))).Count);
        foreach (var act in new Func<Task>[]
                 {
                     () => LayerAsync("Mine"),
                     () => Send(new UpdateAreaLayerCommand(layer.Id, "Beat", "Mine", null, true, layer.Version)),
                     () => ImportAsync(layer.Id, Later),
                     () => Send(new ActivateAreaVersionCommand(layer.Id, version.Id)),
                     () => Send(new DeleteAreaVersionCommand(layer.Id, version.Id)),
                 })
            await Assert.ThrowsAsync<UnauthorizedAccessException>(act);

        ActWith(new HashSet<string>([Permissions.IncidentRead]));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetAreaLayersQuery()));
    }

    [Fact]
    public async Task A_visitor_to_the_demo_loads_no_file_whatever_role_they_were_given()
    {
        var layer = await LayerAsync();
        ActWith(RolePermissions.For(RoleNames.Admin));
        ActAsDemoVisitor();

        Assert.Equal("area.import-demo", await RefusedAsync(() => ImportAsync(layer.Id, Past)));
        await using var db = CreateDb();
        Assert.Equal(0, await db.AreaLayerVersions.CountAsync());
    }

    [Fact]
    public async Task A_layer_keeps_ten_drafts_and_an_agency_fifty_layers()
    {
        var layer = await LayerAsync();
        for (var n = 0; n < 10; n++)
            await ImportAsync(layer.Id, Past, GeoJson(-96.8, "101"));

        Assert.Equal("area.version-too-many-drafts", await RefusedAsync(() => ImportAsync(layer.Id, Past)));
        var one = (await Send(new GetAreaVersionsQuery(layer.Id)))[0];
        await Send(new ActivateAreaVersionCommand(layer.Id, one.Id));
        await ImportAsync(layer.Id, Later);

        for (var n = 1; n < AreaLayer.MaxPerAgency; n++)
            await LayerAsync($"Layer {n}");
        Assert.Equal("area-layer.too-many", await RefusedAsync(() => LayerAsync("One more")));
    }

    [Fact]
    public async Task Nothing_is_kept_of_a_file_that_is_refused_and_the_answer_says_why()
    {
        var layer = await LayerAsync();

        var refused = await Assert.ThrowsAsync<AreaImportRefusedException>(() => ImportAsync(layer.Id, Past, GeoJson(-96.8, "-", "-")));
        // No feature with a usable shape: each is named.
        Assert.Equal([1, 2], refused.Problems.Select(p => p.Number));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new ImportAreaVersionCommand(layer.Id, Past, "GeoJson", "beats.geojson", "{}"u8.ToArray(), "")));
        await using var db = CreateDb();
        Assert.Equal((0, 0), (await db.AreaLayerVersions.CountAsync(), await db.Areas.CountAsync()));
    }

    [Fact]
    public async Task A_file_far_from_where_the_agencys_map_opens_says_so_and_is_taken()
    {
        await using (var db = CreateDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, ConfigurationKeys.MapStartCoordinates, "33.0198,-96.6989"));
            await db.SaveChangesAsync();
        }
        var layer = await LayerAsync();

        Assert.False((await ImportAsync(layer.Id, Past, GeoJson(-96.8, "101"))).Version.FarFromAgency);
        // Houston.
        Assert.True((await ImportAsync(layer.Id, Past, GeoJson(-90.4, "101"))).Version.FarFromAgency);
    }

    /// <summary>D23: the log says who loaded and put in force which file, by its name, size, digest and counts, and never what it held.</summary>
    [Fact]
    public async Task The_audit_log_names_the_layer_and_the_file_and_holds_nothing_of_its_content()
    {
        var layer = await LayerAsync();
        var file = GeoJson(-96.8, "ZULU77", "-");
        var draft = (await ImportAsync(layer.Id, Past, file)).Version;
        await Send(new ActivateAreaVersionCommand(layer.Id, draft.Id));
        await Send(new DeleteAreaVersionCommand(layer.Id, (await ImportAsync(layer.Id, Later, file)).Version.Id));

        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().ToListAsync();
        var changes = rows.Where(r => r.RecordType == "AreaLayer").ToList();
        Assert.Equal(5, changes.Count);
        Assert.All(changes, r => Assert.Equal(AgencyA, r.AgencyId));
        var digest = Convert.ToHexStringLower(SHA256.HashData(file));
        Assert.Contains(changes, r => r.Message.Contains("\"Patrol beats\" added", StringComparison.Ordinal));
        Assert.Contains(changes, r => r.Severity == "Warning" && r.Message.Contains("put in force (1 areas, 1 refused)", StringComparison.Ordinal) && r.Message.Contains($"File of {file.Length} bytes, SHA-256 {digest}, named \"beats.geojson\"", StringComparison.Ordinal));
        Assert.Contains(changes, r => r.Message.Contains("deleted while it was a draft", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, r => (r.Message + r.Payload).Contains("ZULU77", StringComparison.Ordinal) || (r.Message + r.Payload).Contains("coordinates", StringComparison.Ordinal));
    }
}
