using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Common;

/// <summary>
/// What every vehicle record must carry, per agency (<see cref="ConfigurationKeys.VehicleRequiredFields"/>,
/// roadmap 1.9, D9). None by default: almost nothing is required to save a record. Whatever the setting,
/// a vehicle with nothing at all to describe it is refused (<see cref="EnsureDescribed"/>).
/// </summary>
public static class VehicleRequiredFields
{
    public const string Vin = "Vin";
    public const string Plate = "Plate";
    public const string ModelYear = "ModelYear";
    public const string Make = "Make";
    public const string Model = "Model";
    public const string Style = "Style";
    public const string PrimaryColor = "PrimaryColor";
    public const string VehicleType = "VehicleType";

    /// <summary>Nothing is required.</summary>
    public const string None = "None";

    public static readonly IReadOnlyList<string> All = [Vin, Plate, ModelYear, Make, Model, Style, PrimaryColor, VehicleType];

    public static readonly IReadOnlyList<string> Default = [];

    public static string DefaultValue => None;

    public static string Label(string code) => code switch
    {
        Vin => "a VIN",
        Plate => "a plate",
        ModelYear => "a model year",
        Make => "a make",
        Model => "a model",
        Style => "a style",
        PrimaryColor => "a colour",
        VehicleType => "a vehicle type",
        _ => code,
    };

    /// <summary>Parses a comma-separated list of codes, or <see cref="None"/>, matched without regard to case.</summary>
    public static bool TryParse(string? value, out IReadOnlyList<string> codes, out string? error)
    {
        codes = [];
        error = null;

        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            error = $"Give a comma-separated list of {string.Join(", ", All)}, or {None}.";
            return false;
        }

        if (string.Equals(trimmed, None, StringComparison.OrdinalIgnoreCase))
            return true;

        var parsed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in trimmed.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var code = All.FirstOrDefault(c => string.Equals(c, part, StringComparison.OrdinalIgnoreCase));
            if (code is null)
            {
                error = $"'{part}' is not a known field. Use {string.Join(", ", All)}, or {None}.";
                return false;
            }
            parsed.Add(code);
        }

        codes = All.Where(parsed.Contains).ToList();
        return true;
    }

    /// <summary>The agency's list, or <see cref="Default"/> when the value is unset or invalid.</summary>
    public static IReadOnlyList<string> FromSetting(string? value) =>
        value is not null && TryParse(value, out var codes, out _) ? codes : Default;

    /// <summary>Refuses a vehicle with nothing at all to describe it, whatever the agency requires (D9).</summary>
    public static void EnsureDescribed(Vehicle vehicle, bool hasPlate)
    {
        if (vehicle.VinState == VehicleVinStates.Known || hasPlate || vehicle.OwnerAppliedNumber is not null
            || vehicle.MakeCode is not null || vehicle.Model is not null || vehicle.ModelCode is not null
            || vehicle.VehicleTypeCode is not null
            || vehicle.PrimaryColorCode is not null || vehicle.Features is not null || vehicle.StyleCode is not null
            || vehicle.ModelYear is not null)
            return;

        throw new DomainException("vehicle.empty", "Describe the vehicle: give at least a VIN, a plate, a make, a type or a colour.");
    }

    /// <summary>Refuses a vehicle missing what the agency requires.</summary>
    public static void EnsureComplete(IReadOnlyList<string> required, Vehicle vehicle, bool hasPlate)
    {
        var missing = required.Where(code => !IsPresent(code, vehicle, hasPlate)).ToList();
        if (missing.Count == 0)
            return;

        var labels = missing.Select(Label).ToList();
        var joined = labels.Count == 1 ? labels[0] : string.Join(", ", labels.Take(labels.Count - 1)) + " and " + labels[^1];
        throw new DomainException("vehicle.incomplete", $"This agency requires every vehicle to have {joined}.");
    }

    /// <summary>The fields of <see cref="All"/> the vehicle has.</summary>
    public static IReadOnlyList<string> Present(Vehicle vehicle, bool hasPlate) =>
        All.Where(code => IsPresent(code, vehicle, hasPlate)).ToList();

    private static bool IsPresent(string code, Vehicle vehicle, bool hasPlate) => code switch
    {
        Vin => vehicle.VinState == VehicleVinStates.Known,
        Plate => hasPlate,
        ModelYear => vehicle.ModelYear is not null,
        Make => vehicle.MakeCode is not null,
        Model => vehicle.Model is not null || vehicle.ModelCode is not null,
        Style => vehicle.StyleCode is not null,
        PrimaryColor => vehicle.PrimaryColorCode is not null,
        VehicleType => vehicle.VehicleTypeCode is not null,
        _ => true,
    };
}
