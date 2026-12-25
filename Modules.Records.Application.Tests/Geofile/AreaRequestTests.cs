using System.Security.Cryptography;
using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Geofile;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.Application.Tests.Geofile;

/// <summary>The geofile's requests (roadmap 1.12 PR 5a): what the validators refuse and on which field, who may send them, and what the trail keeps of a file.</summary>
public sealed class AreaRequestTests
{
    private static readonly CreateAreaLayerCommand Layer = new("Beat", "Patrol beats", null, false);

    private static readonly ImportAreaVersionCommand GeoJson = new(
        Guid.NewGuid(), new DateOnly(2026, 1, 1), "GeoJson", "beats.geojson", "{\"secret\":1}"u8.ToArray(), "BEAT");

    private static readonly ImportAreaVersionCommand Ranges = GeoJson with { Format = "AddressRanges", CodeProperty = null };

    private static string[] Refused<T>(AbstractValidator<T> validator, T request) =>
        [.. validator.Validate(request).Errors.Select(e => e.PropertyName).Distinct()];

    private static string[] Refused(ImportAreaVersionCommand request) => Refused(new ImportAreaVersionValidator(), request);

    [Fact]
    public void A_layer_has_a_kind_and_a_name_and_a_change_says_what_it_was_made_from()
    {
        var create = new CreateAreaLayerValidator();
        Assert.Empty(Refused(create, Layer));
        Assert.Empty(Refused(create, Layer with { Kind = "beat", ParentLayerId = Guid.NewGuid() }));
        Assert.Equal(["Kind"], Refused(create, Layer with { Kind = "Patrol" }));
        Assert.Equal(["Kind"], Refused(create, Layer with { Kind = null }));
        Assert.Equal(["Name"], Refused(create, Layer with { Name = " " }));
        Assert.Equal(["Name"], Refused(create, Layer with { Name = new string('n', AreaLayer.NameMaxLength + 1) }));
        Assert.Equal(["ParentLayerId"], Refused(create, Layer with { ParentLayerId = Guid.Empty }));

        var update = new UpdateAreaLayerValidator();
        var change = new UpdateAreaLayerCommand(Guid.NewGuid(), "Beat", "Patrol beats", null, true, 3);
        Assert.Empty(Refused(update, change));
        Assert.Equal(["ExpectedVersion"], Refused(update, change with { ExpectedVersion = null }));
        Assert.Equal(["ParentLayerId"], Refused(update, change with { ParentLayerId = change.LayerId }));
    }

    [Fact]
    public void An_import_says_what_the_file_holds_from_when_and_where_its_codes_are()
    {
        Assert.Empty(Refused(GeoJson));
        Assert.Empty(Refused(Ranges));
        Assert.Equal(["EffectiveOn"], Refused(GeoJson with { EffectiveOn = null }));
        Assert.Equal(["EffectiveOn"], Refused(GeoJson with { EffectiveOn = new DateOnly(1026, 1, 1) }));
        Assert.Equal(["Format"], Refused(Ranges with { Format = "Shapefile" }));
        Assert.Equal(["CodeProperty"], Refused(GeoJson with { CodeProperty = " " }));
        Assert.Equal(["NameProperty"], Refused(GeoJson with { NameProperty = new string('n', 101) }));
        Assert.Equal(["FileName"], Refused(GeoJson with { FileName = "" }));
        Assert.Equal(["FileName"], Refused(GeoJson with { FileName = "beats\u202Enosjoeg.exe" }));
        Assert.Equal(["Content"], Refused(GeoJson with { Content = [] }));
        Assert.Equal(["Content"], Refused(GeoJson with { Content = null }));
        Assert.Equal(["Content"], Refused(GeoJson with { Content = new byte[AreaFileLimits.MaxBytes + 1] }));
    }

    [Fact]
    public void A_rederive_says_for_which_days_and_why()
    {
        var validator = new RederiveAreaStampsValidator();
        var request = new RederiveAreaStampsCommand(Guid.NewGuid(), new(2026, 1, 1), new(2026, 1, 1), "The July file had two beats the wrong way round.");
        Assert.Empty(Refused(validator, request));
        Assert.Equal(["LayerId"], Refused(validator, request with { LayerId = Guid.Empty }));
        Assert.Equal(["FromDate"], Refused(validator, request with { FromDate = null }));
        Assert.Equal(["ToDate"], Refused(validator, request with { ToDate = null }));
        Assert.Equal(["ToDate"], Refused(validator, request with { ToDate = new DateOnly(2025, 12, 31) }));
        Assert.Equal(["FromDate"], Refused(validator, request with { FromDate = new DateOnly(1826, 1, 1) }));
        Assert.Equal(["ToDate"], Refused(validator, request with { ToDate = new DateOnly(2201, 1, 1) }));
        Assert.Equal(["Reason"], Refused(validator, request with { Reason = " " }));
        Assert.Equal(["Reason"], Refused(validator, request with { Reason = null }));
        Assert.Equal(["Reason"], Refused(validator, request with { Reason = new string('r', AreaStampRun.ReasonMaxLength + 1) }));
    }

    [Fact]
    public void The_trail_keeps_which_file_it_was_and_nothing_it_held()
    {
        var criteria = AuditCriteria.Serialize(GeoJson, new NoAuditIdentifierTokenizer());

        Assert.Contains(Convert.ToHexStringLower(SHA256.HashData(GeoJson.Content!)), criteria, StringComparison.Ordinal);
        Assert.Contains("beats.geojson", criteria, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", criteria, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(GeoJson.Content!), criteria, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", GeoJson.ToString(), StringComparison.Ordinal);
    }

    /// <summary>D27: whoever reads locations reads the areas; changing them is the administrator's until an agency gives it to another role.</summary>
    [Fact]
    public void The_layers_are_read_with_location_read_and_changed_with_admin_geofile_which_only_an_administrator_holds()
    {
        Assert.All(
            new[] { typeof(GetAreaLayersQuery), typeof(GetAreaVersionsQuery), typeof(GetAreasQuery) },
            t => Assert.Equal(Permissions.LocationRead, NeededBy(t)));
        Assert.All(
            new[]
            {
                typeof(CreateAreaLayerCommand), typeof(UpdateAreaLayerCommand), typeof(ImportAreaVersionCommand), typeof(ActivateAreaVersionCommand),
                typeof(DeleteAreaVersionCommand), typeof(RederiveAreaStampsCommand)
            },
            t => Assert.Equal(Permissions.AdminGeofile, NeededBy(t)));

        Assert.Equal([RoleNames.Admin], RoleNames.All.Where(r => RolePermissions.For(r).Contains(Permissions.AdminGeofile)));
        Assert.Equal([Permissions.LocationRead], PermissionCatalog.Requires(Permissions.AdminGeofile));

        static string NeededBy(Type request) =>
            Assert.Single(request.GetCustomAttributes(typeof(RequiresPermissionAttribute), false).Cast<RequiresPermissionAttribute>()).Permission;
    }

    [Theory]
    [InlineData("Area layer not found.", "area layer")]
    [InlineData("Area version not found.", "area version")]
    public void What_another_agency_has_is_told_as_not_found(string message, string what)
    {
        Assert.True(RequestExceptionClassifier.IsNotFound(message));
        Assert.Equal(what, RequestExceptionClassifier.NotFoundRecordType(message));
    }
}
