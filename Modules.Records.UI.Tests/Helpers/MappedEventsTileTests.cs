using Modules.Records.Application.Common.Queries.GetMapMarkers;
using Modules.Records.UI.Helpers;

namespace Modules.Records.UI.Tests.Helpers;

/// <summary>The classic home page must not show "Mapped events 0" when the map never loaded (audit item 8).</summary>
public sealed class MappedEventsTileTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Tile_is_hidden_without_a_map_key_even_when_markers_is_an_empty_list(string? key) =>
        Assert.False(MappedEventsTile.IsShown(key, Array.Empty<MapMarkerDto>()));

    [Fact]
    public void Tile_is_hidden_until_the_map_state_has_loaded() =>
        Assert.False(MappedEventsTile.IsShown("key", null));

    [Fact]
    public void Tile_is_shown_with_a_key_once_markers_loaded_even_when_there_are_none() =>
        Assert.True(MappedEventsTile.IsShown("key", Array.Empty<MapMarkerDto>()));
}
