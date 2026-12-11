namespace Modules.Records.UI.Helpers;

/// <summary>
/// The place a user picked on the Google map (<c>googleMaps.js</c>, through <c>IGoogleMapsInterop.InitPickerAsync</c>), as
/// the classic location page and the location search dialog's create form receive it.
/// </summary>
public sealed class PlaceSelectedPayload
{
    public string? StreetNumber { get; set; }
    public string? Route { get; set; }
    public string? AptSuite { get; set; }
    public string? City { get; set; }
    public string? State { get; set; }
    public string? Country { get; set; }
    public string? Zip { get; set; }
    public double? Lat { get; set; }
    public double? Lng { get; set; }
    public string? FormattedAddress { get; set; }
}
