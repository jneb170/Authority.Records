namespace Modules.Records.Domain.Common;

/// <summary>Whether a vehicle's VIN is recorded (roadmap 1.9, D2). Every vehicle has one, so there is no "None".</summary>
public static class VehicleVinStates
{
    /// <summary>The VIN is recorded.</summary>
    public const string Known = "Known";

    /// <summary>The vehicle has a VIN, but nobody has read it.</summary>
    public const string Unknown = "Unknown";

    public static readonly IReadOnlyList<string> All = [Known, Unknown];

    public static bool IsSupported(string? state) => state is Known or Unknown;
}

/// <summary>
/// What is unusual about a VIN (roadmap 1.9, D2). None of these refuses a save: each is a warning
/// the user overrides with a reason, because pre-1981, imported and non-road vehicles fail the
/// 17-character rules legitimately. The codes are stored with the vehicle so every screen can say so.
/// </summary>
public static class VinWarningCodes
{
    /// <summary>A 17-character VIN containing I, O or Q, which a conforming VIN never does.</summary>
    public const string LettersIoq = "LETTERS_IOQ";

    /// <summary>A 17-character VIN whose 9th character is not the check digit of the others.</summary>
    public const string CheckDigit = "CHECK_DIGIT";

    /// <summary>A VIN that is not 17 characters long.</summary>
    public const string Length = "LENGTH";

    public static readonly IReadOnlyList<string> All = [LettersIoq, CheckDigit, Length];

    /// <summary>What each warning means, for messages. Holds no part of the VIN.</summary>
    public static string Describe(string code) => code switch
    {
        LettersIoq => "A 17-character VIN never contains the letters I, O or Q; check for 1 and 0.",
        CheckDigit => "The 9th character is not the check digit of the others; a misread character is usual (S and 5, B and 8, Z and 2).",
        Length => "A VIN of a 1981 or newer vehicle has 17 characters.",
        _ => "The VIN is unusual."
    };
}

/// <summary>
/// VIN and plate forms (NCIC VIN and LIC: upper case, letters and digits only). Matching and search
/// compare only the normal forms.
/// </summary>
public static class VehicleNumbers
{
    /// <summary>The length of a VIN of a 1981 or newer vehicle.</summary>
    public const int ConformingVinLength = 17;

    /// <summary>The longest VIN kept. NCIC's own field length is checked at the NCIC interface (1G.1).</summary>
    public const int VinMaxLength = 20;

    /// <summary>The shortest VIN kept as Known: anything shorter identifies nothing (roadmap 1.9, D2).</summary>
    public const int VinMinLength = 5;

    /// <summary>NCIC LIC: up to ten characters, no spaces, hyphens or symbols.</summary>
    public const int PlateMaxLength = 10;

    /// <summary>Plates and owner-applied numbers shorter than this never match: too many false hits.</summary>
    public const int MinimumPlateMatchLength = 3;

    private static readonly int[] CheckDigitWeights = [8, 7, 6, 5, 4, 3, 2, 10, 0, 9, 8, 7, 6, 5, 4, 3, 2];

    /// <summary>
    /// Upper case letters and digits only, or null when nothing is left. An 18-character entry that
    /// starts with I loses the I when the 17 characters left pass the check digit: some VIN barcodes
    /// carry the I as a prefix (rms-interfaces), and a conforming VIN never starts with one.
    /// </summary>
    public static string? NormalizeVin(string? value)
    {
        var normalized = PropertyNumbers.Normalize(value);
        if (normalized is { Length: ConformingVinLength + 1 } && normalized[0] == 'I' && HasValidCheckDigit(normalized[1..]))
            normalized = normalized[1..];
        return normalized;
    }

    /// <summary>Upper case letters and digits only, or null when nothing is left.</summary>
    public static string? NormalizePlate(string? value) => PropertyNumbers.Normalize(value);

    /// <summary>The normal form with commonly misread characters folded together, as for serials.</summary>
    public static string? LookAlikeKey(string? normalized) => PropertyNumbers.LookAlikeKey(normalized);

    /// <summary>The warnings a normalised VIN raises, in a fixed order; empty for a conforming VIN.</summary>
    public static IReadOnlyList<string> WarningsFor(string normalizedVin)
    {
        ArgumentException.ThrowIfNullOrEmpty(normalizedVin);
        if (normalizedVin.Length != ConformingVinLength)
            return [VinWarningCodes.Length];

        // I, O and Q have no check-digit value, so with one of them the check digit is undefined.
        if (normalizedVin.Any(c => c is 'I' or 'O' or 'Q'))
            return [VinWarningCodes.LettersIoq];
        return HasValidCheckDigit(normalizedVin) ? [] : [VinWarningCodes.CheckDigit];
    }

    /// <summary>
    /// Whether a 17-character VIN's 9th character is its check digit (North American rule, model year
    /// 1981 on): letters transliterate (I, O and Q have no value), each position is weighted, and the
    /// sum modulo 11 is the check digit, with 10 written as X.
    /// </summary>
    public static bool HasValidCheckDigit(string normalizedVin)
    {
        if (normalizedVin is null || normalizedVin.Length != ConformingVinLength)
            return false;

        var sum = 0;
        for (var i = 0; i < ConformingVinLength; i++)
        {
            var value = Transliterate(normalizedVin[i]);
            if (value < 0)
                return false;
            sum += value * CheckDigitWeights[i];
        }

        var remainder = sum % 11;
        var expected = remainder == 10 ? 'X' : (char)('0' + remainder);
        return normalizedVin[8] == expected;
    }

    /// <summary>Whether a VIN is a conforming 17-character VIN that passes its check digit.</summary>
    public static bool IsConforming(string? normalizedVin) =>
        normalizedVin is { Length: ConformingVinLength } && WarningsFor(normalizedVin).Count == 0;

    private static int Transliterate(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        'A' or 'J' => 1,
        'B' or 'K' or 'S' => 2,
        'C' or 'L' or 'T' => 3,
        'D' or 'M' or 'U' => 4,
        'E' or 'N' or 'V' => 5,
        'F' or 'W' => 6,
        'G' or 'P' or 'X' => 7,
        'H' or 'Y' => 8,
        'R' or 'Z' => 9,
        _ => -1 // I, O, Q
    };
}

/// <summary>
/// The kinds of vehicle a shared vehicle record can be (roadmap 1.9, D3). Fixed, because the record is
/// shared by agencies whose picklists are their own; each agency's <c>VehicleType</c> picklist item with
/// the same value gives the label it shows.
/// </summary>
public static class VehicleTypes
{
    public const string Automobile = "Automobile";
    public const string Truck = "Truck";
    public const string Motorcycle = "Motorcycle";
    public const string Trailer = "Trailer";
    public const string RecreationalVehicle = "RecreationalVehicle";
    public const string Bus = "Bus";
    public const string ConstructionEquipment = "ConstructionEquipment";
    public const string FarmEquipment = "FarmEquipment";
    public const string Aircraft = "Aircraft";
    public const string Boat = "Boat";
    public const string Other = "Other";

    public static readonly IReadOnlyList<string> All =
    [
        Automobile, Truck, Motorcycle, Trailer, RecreationalVehicle, Bus, ConstructionEquipment, FarmEquipment,
        Aircraft, Boat, Other
    ];

    /// <summary>The value as stored, matched without regard to case, or null when it is not a vehicle type.</summary>
    public static string? Find(string? value) =>
        All.FirstOrDefault(t => string.Equals(t, value?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The label when no agency picklist gives one.</summary>
    public static string Label(string value) => value switch
    {
        RecreationalVehicle => "Recreational Vehicle",
        ConstructionEquipment => "Construction Equipment",
        FarmEquipment => "Farm Equipment",
        _ => value
    };
}
