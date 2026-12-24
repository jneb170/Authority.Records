using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// The areas reports are stamped with (roadmap 1.12, D19 to D22): by which version a report is placed, what makes its stamp stand no longer,
/// what a re-derive keeps of it, and what a pass over many of them says of itself.
/// </summary>
public sealed class ReportAreaStampTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid(), Agency = Guid.NewGuid(), User = Guid.NewGuid(), Place = Guid.NewGuid(), Saved = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 24, 15, 0, 0, DateTimeKind.Utc);
    private static readonly AreaPlacement InBeat = AreaPlacement.ByPoint("101");

    private static AreaLayer Layer() => AreaLayer.Create(Jurisdiction, Agency, AreaLayerKinds.Beat, "Patrol beats", null, false, []);

    private static List<AreaLayerVersion> Versions(params string[] effectiveOn) => Versions(Layer(), effectiveOn);

    private static List<AreaLayerVersion> Versions(AreaLayer layer, params string[] effectiveOn)
    {
        var versions = new List<AreaLayerVersion>();
        foreach (var date in effectiveOn)
            Activate(layer, date, versions);
        return versions;
    }

    private static AreaLayerVersion Draft(AreaLayer layer, string effectiveOn) => AreaLayerVersion.Load(
        layer, DateOnly.Parse(effectiveOn), new(AreaFileFormats.GeoJson, "beats.geojson", 1200, new string('a', 64)),
        [new AreaContent("101", "Beat 101", "D1", "{}", new AreaBox(33, -97, 33.1, -96.9))], [], 0, User, Now);

    private static AreaLayerVersion Activate(AreaLayer layer, string effectiveOn, List<AreaLayerVersion> versions)
    {
        var version = Draft(layer, effectiveOn);
        versions.Add(version);
        version.Activate(layer, versions, null, User, Now);
        return version;
    }

    private static StampedReport Report(string day, Guid? location) =>
        new(RestrictableRecordTypes.Incident, Guid.NewGuid(), Jurisdiction, Agency, location, DateOnly.Parse(day));

    [Theory]
    [InlineData("2025-12-31", 0, true)] // before the first boundaries
    [InlineData("2026-01-01", 0, false)]
    [InlineData("2026-06-30", 0, false)]
    [InlineData("2026-07-01", 1, false)]
    [InlineData("2027-01-01", 1, false)]
    public void A_report_goes_by_the_boundaries_of_its_own_day_and_one_older_than_them_by_the_first(string day, int version, bool retro)
    {
        var versions = Versions("2026-07-01", "2026-01-01").OrderBy(v => v.EffectiveOn).ToList();
        var report = Report(day, Place);

        var placedBy = ReportAreaStamp.Due(null, report, Saved, versions);

        Assert.Same(versions[version], placedBy);
        Assert.Equal(retro, new ReportAreaStamp(report, placedBy!, Saved, InBeat, "Beat 101", Now).Retro);
    }

    [Fact]
    public void A_layer_with_only_drafts_places_no_report() =>
        Assert.Null(AreaLayerVersion.ForReportOn([Draft(Layer(), "2026-01-01")], new DateOnly(2026, 1, 1)));

    [Fact]
    public void A_stamp_stands_when_the_boundaries_change_and_falls_with_the_reports_place_or_day()
    {
        var layer = Layer();
        var versions = Versions(layer, "2026-01-01");
        var report = Report("2026-08-15", Place);
        var stamp = new ReportAreaStamp(report, versions[0], Saved, InBeat, "Beat 101", Now);
        Assert.Null(ReportAreaStamp.Due(stamp, report, Saved, versions));

        // Redistricted since July, told in August: the report keeps January's.
        var july = Activate(layer, "2026-07-01", versions);
        Assert.Null(ReportAreaStamp.Due(stamp, report, Saved, versions));

        // Its location was corrected: the same place, better described, by the boundaries it had.
        Assert.Same(versions[0], ReportAreaStamp.Due(stamp, report, Guid.NewGuid(), versions));
        // Another place, or none, or another day is another report as far as an area goes.
        Assert.Same(july, ReportAreaStamp.Due(stamp, report with { LocationId = Guid.NewGuid() }, Saved, versions));
        Assert.Same(july, ReportAreaStamp.Due(stamp, report with { LocationId = null }, null, versions));
        Assert.Same(july, ReportAreaStamp.Due(stamp, report with { EventDate = new(2026, 8, 14) }, Saved, versions));
        Assert.Same(versions[0], ReportAreaStamp.Due(stamp, report with { EventDate = new(2026, 6, 14) }, Saved, versions));
    }

    [Fact]
    public void A_stamp_says_the_areas_name_only_when_it_is_in_one_and_is_never_another_reports()
    {
        var versions = Versions("2026-01-01");
        var report = Report("2026-08-15", Place);
        var stamp = new ReportAreaStamp(report, versions[0], Saved, InBeat, "Beat 101", Now);
        Assert.Equal(("101", "Beat 101", versions[0].Id, versions[0].LayerId, Agency, Saved),
            (stamp.AreaCode, stamp.AreaName, stamp.VersionId, stamp.LayerId, stamp.AgencyId, stamp.LocationVersion));

        stamp.Place(report with { LocationId = null }, versions[0], null, AreaPlacement.NoCoordinates, "Beat 101", Now.AddDays(1));
        Assert.Equal((AreaAssignmentMethods.NoCoordinates, null, null, null), (stamp.Method, stamp.AreaCode, stamp.AreaName, stamp.LocationId));
        Assert.Equal(Now.AddDays(1), stamp.StampedAtUtc);

        Assert.Throws<ArgumentException>(() => stamp.Place(report with { OwnerId = Guid.NewGuid() }, versions[0], Saved, InBeat, "Beat 101", Now));
        Assert.Throws<ArgumentException>(() => stamp.Place(report, Versions("2026-01-01")[0], Saved, InBeat, "Beat 101", Now));
    }

    [Fact]
    public void What_a_rederive_changes_is_kept_as_it_was()
    {
        var versions = Versions("2026-01-01");
        var report = Report("2025-08-15", Place);
        var stamp = new ReportAreaStamp(report, versions[0], Saved, InBeat, "Beat 101", Now);
        Assert.True(stamp.Says(versions[0], InBeat));
        Assert.False(stamp.Says(versions[0], AreaPlacement.ByPoint("102")));
        Assert.False(stamp.Says(versions[0], AreaPlacement.ByAddress("101")));
        Assert.False(stamp.Says(Versions("2026-01-01")[0], InBeat));

        var run = Guid.NewGuid();
        var before = new ReportAreaStampHistory(stamp, run, Now.AddDays(1));
        stamp.Place(report, versions[0], Saved, AreaPlacement.ByPoint("102"), "Beat 102", Now.AddDays(1));

        Assert.Equal((run, report.OwnerId, report.OwnerType, stamp.LayerId, Jurisdiction, Agency),
            (before.RunId, before.OwnerId, before.OwnerType, before.LayerId, before.JurisdictionId, before.AgencyId));
        Assert.Equal((versions[0].Id, AreaAssignmentMethods.Polygon, true, "101", "Beat 101", Place, report.EventDate, Now, Now.AddDays(1)),
            (before.VersionId, before.Method, before.Retro, before.AreaCode, before.AreaName, before.LocationId!.Value, before.EventDate, before.StampedAtUtc, before.ReplacedAtUtc));
    }

    [Fact]
    public void The_first_pass_says_how_many_reports_it_went_over_and_a_rederive_for_which_days_and_why()
    {
        var layer = Layer();
        var first = AreaStampRun.First(layer, 1204, Now, Now.AddMinutes(2));
        Assert.Equal((true, 1204, Now, Now.AddMinutes(2)), (first.IsFirst, first.Reports!.Value, first.RequestedAtUtc, first.CompletedAtUtc!.Value));
        var stamped = Assert.IsType<ReportsFirstStampedDomainEvent>(Assert.Single(first.DomainEvents));
        Assert.Equal((first.Id, layer.Id, Agency, "Patrol beats", 1204), (stamped.AreaStampRunId, stamped.AreaLayerId, stamped.AgencyId, stamped.LayerName, stamped.Reports));

        var run = AreaStampRun.Rederive(layer, new(2026, 1, 1), new(2026, 6, 30), "  Two beats were swapped. ", 17, User, Now);
        Assert.Equal((false, null, null, User, "Two beats were swapped."), (run.IsFirst, run.CompletedAtUtc, run.Reports, run.RequestedByUserId!.Value, run.Reason));
        var asked = Assert.IsType<ReportAreasRederiveRequestedDomainEvent>(Assert.Single(run.DomainEvents));
        Assert.Equal((new DateOnly(2026, 1, 1), new DateOnly(2026, 6, 30), "Two beats were swapped.", 17), (asked.FromDate, asked.ToDate, asked.RederiveReason, asked.Reports));

        // How many it changed counts reports hidden from whoever asked, so it is kept and not told: no event.
        run.Complete(20, Now.AddMinutes(1));
        Assert.Equal((20, Now.AddMinutes(1)), (run.Reports!.Value, run.CompletedAtUtc!.Value));
        Assert.Single(run.DomainEvents);
    }

    [Theory]
    [InlineData("2026-06-30", "2026-01-01", "Why", AreaStampRun.RangeCode)]
    [InlineData("2026-01-01", "2026-06-30", " ", AreaStampRun.ReasonCode)]
    [InlineData("2026-01-01", "2026-06-30", null, AreaStampRun.ReasonCode)]
    public void A_rederive_needs_its_days_in_order_and_a_reason(string from, string to, string? reason, string code) =>
        Assert.Equal(code, Assert.Throws<DomainException>(
            () => AreaStampRun.Rederive(Layer(), DateOnly.Parse(from), DateOnly.Parse(to), reason, 0, User, Now)).Code);
}
