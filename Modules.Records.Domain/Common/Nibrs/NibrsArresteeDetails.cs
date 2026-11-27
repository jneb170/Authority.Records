using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>
/// What an arrest or a citation reports about the person arrested or cited (NIBRS DE 43 and DE 45
/// to DE 52, roadmap 1.2). Stored on the arrest and on the citation, as they were at the arrest;
/// the sequence number, transaction number, date and multiple-arrestee indicator (DE 40 to 42 and
/// DE 44) are derived when the report is built.
/// </summary>
public sealed record NibrsArresteeDetails
{
    /// <summary>
    /// DE 43: O, S or T, or <see cref="NibrsArrestTypes.OtherAgency"/> for an arrest another agency
    /// reports (which this agency does not report at all). Citations are always S and leave it blank.
    /// </summary>
    public string? TypeOfArrest { get; init; }

    /// <summary>DE 45: the most serious offense, Group A or Group B, the person was arrested or cited for.</summary>
    public string? ArrestOffenseCode { get; init; }

    /// <summary>DE 46: up to two weapons; A after 11 to 15 for an automatic firearm.</summary>
    public IReadOnlyList<NibrsWeapon> ArmedWith { get; init; } = [];

    /// <summary>DE 47: an exact age, a range, 99 or 00; no infant codes.</summary>
    public string? Age { get; init; }

    public string? Sex { get; init; }
    public string? Race { get; init; }
    public string? Ethnicity { get; init; }
    public string? ResidentStatus { get; init; }

    /// <summary>DE 52: H or R, for an arrestee under 18.</summary>
    public string? JuvenileDisposition { get; init; }

    public NibrsAge? ParsedAge =>
        Age is { } text && NibrsAge.TryParse(text, allowInfantCodes: false, out var age, out _) ? age : null;

    /// <summary>
    /// Under 18, so DE 52 is required (errors 652, 752): an exact age under 18, or a range wholly
    /// under 18. A range that spans 18 with a juvenile average is only a warning (1640, 1740). False
    /// when the age is unknown (00) or blank.
    /// </summary>
    public bool IsJuvenile => ParsedAge is { IsUnknown: false, High: { } high } && high < NibrsCodes.JuvenileDispositionAgeLimit;

    /// <summary>
    /// 18 or older as the FBI stores the age, so DE 52 must be blank (errors 653, 753): an exact age,
    /// or the truncated average of a range ("1720" is 18). False when unknown.
    /// </summary>
    public bool IsAdult => ParsedAge is { IsUnknown: false, Years: { } years } && years >= NibrsCodes.JuvenileDispositionAgeLimit;

    /// <summary>A range that spans 18 whose truncated average is under 18 ("1619" is 17): warnings 1640, 1740.</summary>
    public bool IsPossibleJuvenile => ParsedAge is { IsRange: true, Low: { } low, High: { } high, Years: { } years }
        && low < NibrsCodes.JuvenileDispositionAgeLimit && high >= NibrsCodes.JuvenileDispositionAgeLimit
        && years < NibrsCodes.JuvenileDispositionAgeLimit;

    /// <summary>
    /// The details in canonical form: codes in capitals, blanks as null, refusing what the FBI could
    /// never accept whatever else the report says: a value not in its list (errors 604, 704; for sex
    /// 667, 758); a federal-only arrest offense (650, 750) or 09C Justifiable Homicide (670); DE 46
    /// duplicated (606, 706), 01 with another value (607, 707), more than two values, or automatic on a
    /// weapon that is not a firearm (654, 655, 754, 755); an age that is not a NIBRS arrestee age (608
    /// to 610, 622, 664 and their Group B equivalents). What is required but blank is the check's job.
    /// </summary>
    /// <param name="allowTypeOfArrest">False for a citation, which is always S.</param>
    public NibrsArresteeDetails Normalized(bool allowTypeOfArrest)
    {
        var type = allowTypeOfArrest ? NibrsCodeRules.Single(NibrsArrestTypes.All, TypeOfArrest) : null;

        string? offenseCode = null;
        if (Normalize(ArrestOffenseCode) is { } code)
        {
            var offense = NibrsOffenses.Find(code)
                ?? throw new DomainException("nibrs.arrestee.offense-unknown", $"DE 45: \"{code}\" is not a current NIBRS offense code.");
            if (offense.FederalOnly)
                throw new DomainException("nibrs.arrestee.offense-federal", $"DE 45: {offense.Code} {offense.Name} is reported by federal and tribal agencies only (errors 650, 750).");
            if (offense.Code == "09C")
                throw new DomainException("nibrs.arrestee.offense-justifiable", "DE 45: a justifiable homicide is not an arrest offense (error 670).");
            offenseCode = offense.Code;
        }

        var armed = (ArmedWith ?? []).Select(w => w with { Code = Normalize(w.Code) ?? string.Empty }).Where(w => w.Code.Length > 0).ToList();
        NibrsCodeRules.Many(NibrsCodes.ArresteeArmedWith, armed.Select(w => w.Code), 2);
        if (armed.FirstOrDefault(w => w.Automatic && !NibrsCodes.FirearmWeapons.Contains(w.Code)) is { } notFirearm)
        {
            throw new DomainException("nibrs.arrestee.automatic-not-firearm",
                $"DE 46: only a firearm can be marked automatic, not {NibrsCodes.ArresteeArmedWith.Describe(notFirearm.Code)} (errors 655, 755).");
        }

        string? age = null;
        if (Normalize(Age) is { } text)
        {
            if (!NibrsAge.TryParse(text, allowInfantCodes: false, out var parsed, out var error))
                throw new DomainException("nibrs.arrestee.age", $"DE 47: {error}");
            age = parsed!.Value;
        }

        return new NibrsArresteeDetails
        {
            TypeOfArrest = type,
            ArrestOffenseCode = offenseCode,
            ArmedWith = armed,
            Age = age,
            Sex = NibrsCodeRules.Single(NibrsCodes.Sex, Sex),
            Race = NibrsCodeRules.Single(NibrsCodes.Race, Race),
            Ethnicity = NibrsCodeRules.Single(NibrsCodes.Ethnicity, Ethnicity),
            ResidentStatus = NibrsCodeRules.Single(NibrsCodes.ArresteeResidentStatus, ResidentStatus),
            JuvenileDisposition = NibrsCodeRules.Single(NibrsCodes.JuvenileDisposition, JuvenileDisposition),
        };
    }

    /// <summary>DE 46 as stored: "12,13A".</summary>
    public string ArmedWithText => string.Join(',', ArmedWith.Select(w => w.ToString()));

    public static IReadOnlyList<NibrsWeapon> ParseArmedWith(string? stored) =>
        NibrsCodeRules.Split(stored).Select(NibrsWeapon.Parse).ToList();

    /// <summary>How <see cref="ChangedElements"/> names a change to any of the person's descriptors (DE 47 to DE 52).</summary>
    public const string DescriptorElements = "DE 47 to 52";

    /// <summary>
    /// The data elements that differ between two sets of details, for the audit trail ("DE 45, DE 47
    /// to 52"), without their values. The descriptors are named as one group.
    /// </summary>
    public static IReadOnlyList<string> ChangedElements(NibrsArresteeDetails before, NibrsArresteeDetails after)
    {
        var changed = new List<string>();
        void Compare(string element, string? a, string? b)
        {
            if (!string.Equals(a, b, StringComparison.Ordinal))
                changed.Add(element);
        }

        Compare("DE 43", before.TypeOfArrest, after.TypeOfArrest);
        Compare("DE 45", before.ArrestOffenseCode, after.ArrestOffenseCode);
        Compare("DE 46", before.ArmedWithText, after.ArmedWithText);

        // The person's descriptors are named together: "DE 52 changed" alone would say the arrestee
        // is under 18 (error 653 keeps it blank for an adult) to an audit reader who may not open the
        // arrest (Family Code sec. 58.008 keeps juvenile records apart).
        if (!string.Equals(before.Age, after.Age, StringComparison.Ordinal)
            || !string.Equals(before.Sex, after.Sex, StringComparison.Ordinal)
            || !string.Equals(before.Race, after.Race, StringComparison.Ordinal)
            || !string.Equals(before.Ethnicity, after.Ethnicity, StringComparison.Ordinal)
            || !string.Equals(before.ResidentStatus, after.ResidentStatus, StringComparison.Ordinal)
            || !string.Equals(before.JuvenileDisposition, after.JuvenileDisposition, StringComparison.Ordinal))
            changed.Add(DescriptorElements);
        return changed;
    }

    private static string? Normalize(string? value)
    {
        var text = value?.Trim().ToUpperInvariant();
        return string.IsNullOrEmpty(text) ? null : text;
    }
}

/// <summary>
/// DE 43's values as an arrest stores them: the FBI's O, S and T, and X for an arrest another
/// agency reports, which is not reported here at all (the incident may be cleared exceptionally
/// with C = In Custody of Other Jurisdiction instead). X never reaches a report.
/// </summary>
public static class NibrsArrestTypes
{
    public const string OtherAgency = "X";

    public static readonly NibrsCodeList All = new("DE 43", "Type of Arrest",
    [
        .. NibrsCodes.TypeOfArrest.Codes,
        new NibrsCode(OtherAgency, "Not reported here: another agency reports this arrest"),
    ]);
}
