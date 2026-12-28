using Modules.Records.Domain.Common;

namespace Modules.Records.Application.DTOs;

public sealed record ChargeDto(
    Guid Id,
    Guid JurisdictionId,
    Guid AgencyId,
    string OffenseName,
    string UcrCategory,
    string NibrsGroup,
    string CrimeAgainst,
    string UcrCode,
    string ChargeLevel,
    string? StateClass,
    bool IsCitationEligible,
    bool IsActive,
    OffenseLevel? OffenseLevel = null,
    string? StatuteCode = null,
    string? StatuteCitation = null,
    string? DpsOffenseCode = null,
    DateOnly? EffectiveFrom = null,
    DateOnly? EffectiveTo = null,
    int? DpsListVersion = null,
    NibrsMappingKind? NibrsMappingKind = null,
    string? NibrsCandidateCodes = null,
    string State = "")
{
    /// <summary>
    /// A name easier to read than the state's literal ("Burglary of a vehicle" for BURGLARY OF VEHICLES), where the state's
    /// list of shorthand gives one (post-MVP item 11). A picker shows it above the literal; <see cref="OffenseName"/> stays
    /// what the record, its prints, a filing and a state report say. Only a picker's search fills it.
    /// </summary>
    public string? ReadableName { get; init; }

    /// <summary>
    /// The value typed with the search ("theft 450"), on the row that grades that value by value alone. A suggestion: the
    /// statute grades some cases without regard to value, and nothing compares what the officer picks with it.
    /// </summary>
    public decimal? SuggestedForValue { get; init; }

    /// <summary>
    /// The value typed with the search, on a row of another grade where no charge the picker offers is for that value: "theft 450"
    /// on a citation, which takes Class C alone. The charge stays listed and says that it is not for the value.
    /// </summary>
    public decimal? NotForValue { get; init; }

    /// <summary>The row is one step of a ladder by value, so typing the value with the words shows its grade.</summary>
    public bool GradedByValue { get; init; }

    public bool IsAgencyDefined => DpsListVersion is null;

    /// <summary>"Felony, 2nd degree", "Class B misdemeanor", or the legacy level text.</summary>
    public string LevelLabel => ChargeLabels.Level(OffenseLevel, ChargeLevel, StateClass);

    /// <summary>"PC 30.02(c)(2)", "no statute" for a DPS generic Class C code, or null when the row has neither code nor section.</summary>
    public string? StatuteLabel => ChargeLabels.Statute(StatuteCode, StatuteCitation);

    /// <summary>
    /// False for a row that cites no statute: one with no section (a generic seed row such as "Burglary", or an agency
    /// row typed without one), or a DPS generic Class C code (statute "X CLASS C"). Pickers list such rows after the
    /// others and say "no statute" there and in <see cref="StatuteLabel"/>; a citation gives no statute from them
    /// (<c>CitationChargeStatutes</c>).
    /// </summary>
    public bool CitesStatute => Charges.ChargeStatutes.Cites(StatuteCode, StatuteCitation);

    /// <summary>
    /// "13B", "13A or 13B", "not reportable (999)", "not reportable" for an agency-defined row with no
    /// NIBRS code (traffic offenses), or null when a DPS row has not been mapped.
    /// </summary>
    public string? NibrsLabel => IsAgencyDefined && string.IsNullOrWhiteSpace(UcrCode)
        ? "not reportable"
        : ChargeLabels.Nibrs(UcrCode, NibrsMappingKind, NibrsCandidateCodes);
}

public static class ChargeLabels
{
    /// <summary>
    /// A charge as a report names it (roadmap 1.21, its charge rows and the builder's charge filter): the offense, with the
    /// statute citation in brackets where the row has one ("Theft (31.03)").
    /// </summary>
    public static string Named(string offenseName, string? statuteCitation) =>
        string.IsNullOrWhiteSpace(statuteCitation) ? offenseName : $"{offenseName} ({statuteCitation})";

    public static string Level(OffenseLevel? level, string chargeLevel, string? stateClass) =>
        level?.Label()
        ?? (string.IsNullOrWhiteSpace(stateClass) ? chargeLevel : $"{chargeLevel}, {stateClass}");

    public static string? Nibrs(string? ucrCode, NibrsMappingKind? kind, string? candidateCodes)
    {
        var codes = string.IsNullOrWhiteSpace(candidateCodes) ? [] : candidateCodes.Split(',');
        var list = codes.Length switch
        {
            0 => null,
            1 => codes[0],
            _ => $"{string.Join(", ", codes[..^1])} or {codes[^1]}",
        };

        return kind switch
        {
            null => string.IsNullOrWhiteSpace(ucrCode) ? null : ucrCode,
            Domain.Common.NibrsMappingKind.Reportable => list ?? ucrCode,
            Domain.Common.NibrsMappingKind.NotReportable => "not reportable (999)",
            Domain.Common.NibrsMappingKind.LocalAgencyDecision => "agency decision (LAD)",
            _ => list is null ? "conditional" : $"{list} (conditional)",
        };
    }

    /// <summary>What a screen or print says in place of a statute for a DPS generic Class C code ("X CLASS C").</summary>
    public const string NoStatute = "no statute";

    /// <summary>
    /// "PC 30.02(c)(2)", <see cref="NoStatute"/> for a DPS generic Class C code (its "X CLASS C" is a marker, not a
    /// statute: <see cref="Charges.ChargeStatutes"/>), or null when the row has neither code nor section. Stored data is
    /// unchanged; a state form that must show the DPS code as-is reads <c>DpsOffenseCode</c> or the stored columns.
    /// </summary>
    public static string? Statute(string? statuteCode, string? statuteCitation) =>
        statuteCode == Charges.ChargeStatutes.DpsGenericStatuteCode ? NoStatute : AsStored(statuteCode, statuteCitation);

    /// <summary>
    /// The code and section as stored ("X CLASS C" included): for what must keep the catalog's own text, such as the
    /// admin catalog and the statute a case filing records.
    /// </summary>
    public static string? AsStored(string? statuteCode, string? statuteCitation) =>
        string.IsNullOrWhiteSpace(statuteCitation) && string.IsNullOrWhiteSpace(statuteCode)
            ? null
            : $"{statuteCode} {statuteCitation}".Trim();
}
