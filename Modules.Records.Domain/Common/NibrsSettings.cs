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
}
