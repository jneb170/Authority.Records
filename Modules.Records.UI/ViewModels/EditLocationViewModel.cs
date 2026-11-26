using System.ComponentModel.DataAnnotations;

namespace Modules.Records.UI.ViewModels;

/// <summary>
/// Edit-mode model for the Location detail page. DataAnnotations mirror the
/// <c>UpdateLocationDetailsCommandValidator</c> guards (Street Name and City are
/// required; every text field is held to its column length) so the user gets
/// inline, field-level feedback before the save round-trip. Picklist FKs
/// (direction/type/state/country) are not bound here — they stay on the page as
/// their own components and carry no client-side rules.
/// </summary>
public sealed class EditLocationViewModel
{
    [Required(ErrorMessage = "Street Name is required.")]
    [MaxLength(200, ErrorMessage = "Street Name must not exceed 200 characters.")]
    public string StreetAddress { get; set; } = string.Empty;

    [Required(ErrorMessage = "City is required.")]
    [MaxLength(100, ErrorMessage = "City must not exceed 100 characters.")]
    public string City { get; set; } = string.Empty;

    [MaxLength(20, ErrorMessage = "Street number must not exceed 20 characters.")]
    public string? StreetNumber    { get; set; }

    [MaxLength(10, ErrorMessage = "Zip code must not exceed 10 characters.")]
    public string? Zip             { get; set; }

    [MaxLength(50, ErrorMessage = "Apt/Suite must not exceed 50 characters.")]
    public string? AptSuite        { get; set; }

    [MaxLength(250, ErrorMessage = "Common place name must not exceed 250 characters.")]
    public string? CommonPlaceName { get; set; }

    [MaxLength(100, ErrorMessage = "Coordinates must not exceed 100 characters.")]
    public string? Coordinates     { get; set; }

    [MaxLength(500, ErrorMessage = "Address must not exceed 500 characters.")]
    public string? Address         { get; set; }

    [MaxLength(500, ErrorMessage = "Comments must not exceed 500 characters.")]
    public string? Comments        { get; set; }
}
