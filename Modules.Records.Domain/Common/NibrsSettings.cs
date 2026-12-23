namespace Modules.Records.Domain.Common;

/// <summary>Reads and checks the agency settings NIBRS reporting uses (<see cref="ConfigurationKeys.AgencyOri"/>, <see cref="ConfigurationKeys.NibrsReportsCargoTheft"/>).</summary>
public static class NibrsSettings
{
    public const string Yes = "Yes";
    public const string No = "No";

    public static readonly IReadOnlyList<string> YesNo = [Yes, No];

    /// <summary>An ORI is nine characters (NIBRS DE 1), capital letters and digits.</summary>
    public const int OriLength = 9;

    /// <summary>
    /// The two letters a state's ORIs start with (error 059): its NCIC state code. NCIC's table
    /// matches the USPS codes <see cref="UsStates"/> stores except for Nebraska, which is NB in NCIC
    /// and NE for USPS (ncic-cjis skill, <c>references/ncic-code-tables.md</c>).
    /// </summary>
    public static string OriStatePrefix(string stateCode) => stateCode == "NE" ? "NB" : stateCode;

    /// <summary>The ORI in capitals with surrounding blanks removed, or null when blank.</summary>
    public static string? NormalizeOri(string? value)
    {
        var ori = value?.Trim().ToUpperInvariant();
        return string.IsNullOrEmpty(ori) ? null : ori;
    }

    /// <summary>True for nine capital letters and digits, after <see cref="NormalizeOri"/>.</summary>
    public static bool IsValidOri(string? value) =>
        NormalizeOri(value) is { Length: OriLength } ori && ori.All(char.IsAsciiLetterOrDigit);

    /// <summary>The stored ORI when it is valid, otherwise null (the NIBRS check then reports it missing).</summary>
    public static string? Ori(string? configured) => IsValidOri(configured) ? NormalizeOri(configured) : null;

    /// <summary>Whether the agency reports cargo theft: its setting, or <see cref="ConfigurationKeys.DefaultNibrsReportsCargoTheft"/> when unset or not Yes or No.</summary>
    public static bool ReportsCargoTheft(string? configured) =>
        (Canonical(configured) ?? ConfigurationKeys.DefaultNibrsReportsCargoTheft) == Yes;

    /// <summary>"Yes" or "No" whatever the case, or null for anything else.</summary>
    public static string? Canonical(string? value) =>
        YesNo.FirstOrDefault(v => string.Equals(v, value?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a report with a check error is held out of a submission (roadmap 1.15, D5): its setting, or Yes.</summary>
    public static bool HoldsReportsWithErrors(string? configured) =>
        (Canonical(configured) ?? ConfigurationKeys.DefaultNibrsHoldReportsWithErrors) == Yes;

    /// <summary>
    /// The day of the following month by which the agency aims to have sent a month (roadmap 1.15): its setting when a whole
    /// number from 1 to 28, otherwise <see cref="ConfigurationKeys.DefaultNibrsSubmissionDueDay"/>.
    /// </summary>
    public static int SubmissionDueDay(string? configured) =>
        int.TryParse(configured?.Trim(), out var day)
        && day is >= ConfigurationKeys.MinNibrsSubmissionDueDay and <= ConfigurationKeys.MaxNibrsSubmissionDueDay
            ? day
            : ConfigurationKeys.DefaultNibrsSubmissionDueDay;

    /// <summary>The first month NIBRS reports were taken (the FBI's NIBRS began in 1991).</summary>
    public const int FirstStartYear = 1991;

    /// <summary>
    /// Reads a start month (roadmap 1.15, D21) written YYYY-MM, from January <see cref="FirstStartYear"/>; false for anything
    /// else. Whether it is after the agency's current month is the caller's to decide, since that needs the agency's clock.
    /// </summary>
    public static bool TryParseStartMonth(string? value, out DateOnly firstDay)
    {
        firstDay = default;
        var text = value?.Trim();
        if (text is not { Length: 7 } || text[4] != '-'
            || !int.TryParse(text.AsSpan(0, 4), System.Globalization.NumberStyles.None, null, out var year)
            || !int.TryParse(text.AsSpan(5, 2), System.Globalization.NumberStyles.None, null, out var month)
            || year < FirstStartYear || month is < 1 or > 12)
        {
            return false;
        }
        firstDay = new DateOnly(year, month, 1);
        return true;
    }

    /// <summary>The start month's stored form: YYYY-MM.</summary>
    public static string StartMonth(DateOnly firstDay) => firstDay.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// How an agency's arrest types report as NIBRS DE 43 Type of Arrest (setting
/// <see cref="ConfigurationKeys.NibrsArrestTypeMap"/>): each arrest type picklist value maps to O
/// = On-View, S = Summoned/Cited, T = Taken Into Custody, or X, an arrest another agency reports and
/// this agency does not report at all. A type with no entry leaves DE 43 for the officer to choose.
/// The map only fills a blank DE 43 on save (and refills one that still holds the previous type's
/// code); what the officer chose is kept.
/// </summary>
public sealed class NibrsArrestTypeMap
{
    /// <summary>
    /// On view and warrant are unambiguous, whoever holds the warrant; a person who turns themself in is taken into custody on a
    /// warrant or a report already made; a summons or citation is S; and another agency's arrest is not this agency's to report.
    /// Custodial and probable cause arrests, which an agency from before December 2026 may have, can be either O or T (T is "based on
    /// a warrant and/or previously submitted incident report"), so they have no default.
    /// </summary>
    public const string Default = "OnView=O; Warrant=T; WarrantOtherAgency=T; TurnedSelfIn=T; Summons=S; OtherAgency=X";

    private readonly IReadOnlyDictionary<string, string> _codes;

    private NibrsArrestTypeMap(IReadOnlyDictionary<string, string> codes) => _codes = codes;

    public static NibrsArrestTypeMap DefaultMap { get; } = Parse(Default);

    /// <summary>The DE 43 code for an arrest type's picklist value, or null when the map has none.</summary>
    public string? CodeFor(string? arrestTypeValue) =>
        arrestTypeValue is { } value && _codes.TryGetValue(value.Trim(), out var code) ? code : null;

    public IReadOnlyDictionary<string, string> Entries => _codes;

    /// <summary>
    /// Reads "OnView=O; Warrant=T" (semicolons or commas). Empty means no type maps to anything.
    /// Returns false with a message for a pair that is not Value=Code, a code other than O, S, T or
    /// X, or a type listed twice. Arrest type values are the picklist's, compared exactly.
    /// </summary>
    public static bool TryParse(string? value, out NibrsArrestTypeMap map, out string? error)
    {
        map = new NibrsArrestTypeMap(new Dictionary<string, string>());
        error = null;
        if (string.IsNullOrWhiteSpace(value))
            return true;

        var codes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in value.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pair = part.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pair.Length != 2 || pair[0].Length == 0)
            {
                error = $"\"{part}\" is not ArrestType=Code, for example OnView=O.";
                return false;
            }

            var code = pair[1].ToUpperInvariant();
            if (!Nibrs.NibrsArrestTypes.All.Contains(code))
            {
                error = $"{pair[0]}: the code must be O (on-view), S (summoned or cited), T (taken into custody) or X (another agency reports the arrest).";
                return false;
            }

            if (!codes.TryAdd(pair[0], code))
            {
                error = $"{pair[0]} is listed more than once.";
                return false;
            }
        }

        map = new NibrsArrestTypeMap(codes);
        return true;
    }

    /// <summary>The setting's map, or the default when it is unset or invalid.</summary>
    public static NibrsArrestTypeMap FromConfigValue(string? value) =>
        value is not null && TryParse(value, out var map, out _) ? map : DefaultMap;

    /// <summary>The stored form, "OnView=O; Warrant=T", or null when the value does not parse.</summary>
    public static string? Canonical(string? value) =>
        TryParse(value, out var map, out _) ? string.Join("; ", map._codes.Select(e => $"{e.Key}={e.Value}")) : null;

    private static NibrsArrestTypeMap Parse(string value) =>
        TryParse(value, out var map, out var error) ? map : throw new InvalidOperationException(error);
}
