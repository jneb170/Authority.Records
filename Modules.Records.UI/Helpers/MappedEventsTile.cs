using Modules.Records.Application.Common.Queries.GetMapMarkers;

namespace Modules.Records.UI.Helpers;

/// <summary>
/// Decides whether the classic home page's "Mapped events" tile is shown. Without a map key the page never loads
/// markers, so the tile would read "0, past 24 hours" and look like an empty system; it is also withheld until the
/// map state has loaded.
/// </summary>
public static class MappedEventsTile
{
    public static bool IsShown(string? mapsApiKey, IReadOnlyList<MapMarkerDto>? markers) =>
        !string.IsNullOrEmpty(mapsApiKey) && markers is not null;
}
