using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Nibrs.Queries;

/// <summary>
/// What a screen needs to edit an incident's NIBRS segments without holding a NIBRS rule of its own (roadmap 1.2; the
/// React incident's NIBRS section, <c>Documents/specs/web-incidents.md</c>): the FBI code lists with their meanings,
/// which fields each Group A offense uses, how many values each multi-valued element takes and which values stand
/// alone, and, for an agency whose state has the Texas DPS addendum only, the Segment 9 sex offense codes and Segment 8's
/// drug seizure codes. Everything is
/// read from the domain's tables (<see cref="NibrsCodes"/>, <see cref="NibrsOffenseFields"/>,
/// <see cref="NibrsCodeRules"/>, <see cref="TexasNibrsCodes"/>), the ones the saves and <see cref="NibrsIncidentCheck"/>
/// apply, so the screen and the server cannot disagree. The incident's own findings stay the check's
/// (<see cref="GetIncidentNibrsQuery"/>).
/// </summary>
/// <remarks>
/// The FBI's code tables are national reference data, not criminal justice information, so the read is audited as a
/// reference read. It needs <see cref="Permissions.IncidentRead"/>, as the NIBRS view does.
/// </remarks>
[RequiresPermission(Permissions.IncidentRead)]
[Audited(AuditKind.Reference)]
public sealed record GetNibrsCodeListsQuery : IRequest<NibrsCodeListsDto>;

/// <summary>The NIBRS code lists and the rules an incident's segment editors follow.</summary>
/// <param name="Offenses">
/// DE 6: the Group A offenses an agency reports on an incident (none federal-only), in the FBI's order, each with the
/// fields it uses.
/// </param>
/// <param name="ClearedExceptionally">DE 4, without N = Not Applicable (no exceptional clearance); the four conditions are in <see cref="NibrsSegmentRulesDto.ExceptionalClearanceConditions"/>.</param>
/// <param name="AttemptedCompleted">DE 7.</param>
/// <param name="OffenderSuspectedOfUsing">DE 8.</param>
/// <param name="BiasMotivation">DE 8A.</param>
/// <param name="LocationType">DE 9. <see cref="NibrsSegmentRulesDto.CyberspaceLocationType"/> only where the offense allows it.</param>
/// <param name="MethodOfEntry">DE 11.</param>
/// <param name="CriminalActivity">DE 12: every value; an offense allows only its own (<see cref="NibrsOffenseFieldsDto.CriminalActivities"/>).</param>
/// <param name="WeaponForce">DE 13.</param>
/// <param name="VictimType">DE 25.</param>
/// <param name="OfficerActivity">DE 25A.</param>
/// <param name="OfficerAssignment">DE 25B.</param>
/// <param name="Sex">DE 27 and DE 38.</param>
/// <param name="Race">DE 28 and DE 39.</param>
/// <param name="Ethnicity">DE 29 and DE 39A.</param>
/// <param name="ResidentStatus">DE 30.</param>
/// <param name="Circumstances">DE 31: every value; a victim's offenses allow only theirs (<see cref="NibrsOffenseFieldsDto.Circumstances"/>).</param>
/// <param name="JustifiableHomicideCircumstance">DE 32.</param>
/// <param name="Injury">DE 33.</param>
/// <param name="Relationship">DE 35.</param>
/// <param name="Rules">The rules that are not a list's or an offense's.</param>
/// <param name="Texas">The Texas DPS addendum's codes, or null for an agency whose state has no addendum.</param>
public sealed record NibrsCodeListsDto(
    IReadOnlyList<NibrsOffenseFieldsDto> Offenses,
    NibrsCodeListDto ClearedExceptionally,
    NibrsCodeListDto AttemptedCompleted,
    NibrsCodeListDto OffenderSuspectedOfUsing,
    NibrsCodeListDto BiasMotivation,
    NibrsCodeListDto LocationType,
    NibrsCodeListDto MethodOfEntry,
    NibrsCodeListDto CriminalActivity,
    NibrsCodeListDto WeaponForce,
    NibrsCodeListDto VictimType,
    NibrsCodeListDto OfficerActivity,
    NibrsCodeListDto OfficerAssignment,
    NibrsCodeListDto Sex,
    NibrsCodeListDto Race,
    NibrsCodeListDto Ethnicity,
    NibrsCodeListDto ResidentStatus,
    NibrsCodeListDto Circumstances,
    NibrsCodeListDto JustifiableHomicideCircumstance,
    NibrsCodeListDto Injury,
    NibrsCodeListDto Relationship,
    NibrsSegmentRulesDto Rules,
    NibrsTexasCodeListsDto? Texas)
{
    /// <summary>The Property Segment's code lists and the rules of the offense answers and the drug choice (roadmap 1.10N).</summary>
    public NibrsPropertyCodeListsDto Property { get; init; } = null!;
}

/// <summary>
/// The Property Segment's code lists (roadmap 1.10N): DE 14, 15, 20 and 22, and the rules the two property edits follow,
/// an offense's answer (<c>PUT .../nibrs/offenses/{offenseId}/property-loss</c>) and the incident's drug choice
/// (<c>PUT .../nibrs/drug-priority</c>). Which offenses take an answer, and which answers their DE 7 allows, are each
/// offense's (<see cref="NibrsOffenseFieldsDto.UsesProperty"/>, <see cref="NibrsOffenseFieldsDto.PropertyLossAnswers"/>).
/// </summary>
/// <param name="LossType">DE 14. Items take 2 to 7 from their role; an offense's answer is 1 = None or 8 = Unknown.</param>
/// <param name="Description">DE 15.</param>
/// <param name="DrugType">DE 20.</param>
/// <param name="DrugMeasurement">DE 22.</param>
/// <param name="DrugsNotSeizedOffense">The offense whose None answer takes the drug types not seized: 35A.</param>
/// <param name="MaxDrugTypesNotSeized">How many drug types not seized an answer takes.</param>
/// <param name="DrugOverThreeType">DE 20 X = Over 3 Drug Types: among the drug types not seized, only with two others.</param>
/// <param name="DrugPriorityCodes">The DE 20 codes the incident's drug choice and the agency's order rank (X is reported by itself).</param>
/// <param name="MaxDrugPriorityChoice">How many drug types the incident's choice names.</param>
public sealed record NibrsPropertyCodeListsDto(
    NibrsCodeListDto LossType,
    NibrsCodeListDto Description,
    NibrsCodeListDto DrugType,
    NibrsCodeListDto DrugMeasurement,
    string DrugsNotSeizedOffense,
    int MaxDrugTypesNotSeized,
    string DrugOverThreeType,
    IReadOnlyList<string> DrugPriorityCodes,
    int MaxDrugPriorityChoice);

/// <summary>The property answers (DE 14) error 081 allows an offense when its DE 7 is this value.</summary>
/// <param name="AttemptedCompleted">DE 7: A, C or U. A blank DE 7 allows what A allows.</param>
/// <param name="Codes">1 = None, 8 = Unknown, both or neither.</param>
public sealed record NibrsPropertyLossAnswersDto(string AttemptedCompleted, IReadOnlyList<string> Codes);

/// <summary>The allowed values of one NIBRS data element, in the FBI's order. The stored value is always the code.</summary>
/// <param name="DataElement">The element's number, such as "DE 13".</param>
/// <param name="Name">The element's name, such as "Type Weapon/Force Involved".</param>
/// <param name="Codes">Each value: the code and the FBI's meaning.</param>
/// <param name="MaxValues">How many values the element takes: 1 for a single-valued one.</param>
/// <param name="StandAlone">
/// Values entered only by themselves (edits 207, 407 and, for DE 31, 456): a list of slots ends at one of them, and
/// ticking one clears the rest.
/// </param>
/// <param name="Exclusions">Values that cannot be entered with certain others although each may stand with the rest (DE 12's N with J or G).</param>
/// <param name="Default">
/// The value a new entry starts with, or null when it starts blank (<see cref="NibrsCodeList.Default"/>: DE 7's C =
/// Completed only). A form's starting value, never written into a saved record the user did not save with it.
/// </param>
public sealed record NibrsCodeListDto(
    string DataElement,
    string Name,
    IReadOnlyList<NibrsCode> Codes,
    int MaxValues,
    IReadOnlyList<string> StandAlone,
    IReadOnlyList<NibrsCodeExclusionDto> Exclusions,
    string? Default)
{
    internal static NibrsCodeListDto From(NibrsCodeList list, int maxValues = 1) => new(
        list.DataElement,
        list.Name,
        list.Codes,
        maxValues,
        maxValues == 1 ? [] : list.Codes.Select(c => c.Code).Where(code => NibrsCodeRules.StandsAlone(list, code)).ToList(),
        ReferenceEquals(list, NibrsCodes.CriminalActivity)
            ? NibrsCodeRules.CriminalActivityExclusions.Select(e => new NibrsCodeExclusionDto(e.Key, e.Value.Order(StringComparer.Ordinal).ToList())).ToList()
            : [],
        list.Default);
}

/// <summary>A value that cannot be entered with the values in <paramref name="NotWith"/>.</summary>
public sealed record NibrsCodeExclusionDto(string Code, IReadOnlyList<string> NotWith);

/// <summary>
/// One Group A offense (DE 6), the fields it uses and the values the FBI allows it in those fields
/// (<see cref="NibrsOffenseFields"/>, the tables the check reads), so a form shows and offers what the check expects. A
/// victim connected to several offenses takes injuries and the officer type when any of them does, the circumstances any
/// of them allows, and needs relationships when any of them does. The check's rules that compare values across fields or
/// segments (a victim's type against the crime it suffered, offenses that exclude each other), and a state program's own
/// edits (Texas DPS T-rules), are not here: they are findings, which the incident's NIBRS view carries and the screen shows.
/// </summary>
/// <param name="Code">DE 6, such as "13A".</param>
/// <param name="Name">The FBI's name of the offense.</param>
/// <param name="CrimeAgainst">Person, Property, Society or Not a Crime.</param>
/// <param name="MustBeCompleted">DE 7 must be C = Completed (edit 256).</param>
/// <param name="AllowsCyberspace">DE 9 may be <see cref="NibrsSegmentRulesDto.CyberspaceLocationType"/> (edit 205).</param>
/// <param name="UsesMethodOfEntry">DE 11 applies and is required (edits 253, 254).</param>
/// <param name="PremisesEnteredLocationTypes">The DE 9 values with which DE 10 Number of Premises Entered applies and is required (edits 252, 257); empty when it never does.</param>
/// <param name="UsesWeapons">DE 13 applies and is required (edits 221, 222).</param>
/// <param name="WeaponsNotAllowed">The DE 13 values the offense can't take (edits 267, 269): 99 = None for a homicide, a firearm for 13B.</param>
/// <param name="OnlyBiasMotivations">The only DE 8A values the offense takes (edit 270: 88 for 09C); empty when any may be entered.</param>
/// <param name="CriminalActivities">The DE 12 values the offense allows (edit 219); empty when DE 12 does not apply.</param>
/// <param name="RequiresCriminalActivity">DE 12 is required (edit 220).</param>
/// <param name="UsesInjury">DE 33 applies to a person victim connected to it (edit 419).</param>
/// <param name="Circumstances">The DE 31 values a victim connected to it may take; empty when DE 31 does not apply.</param>
/// <param name="AllowsOfficerVictim">DE 25 L = Law Enforcement Officer is allowed for a victim connected to it (edit 482).</param>
/// <param name="RequiresRelationships">DE 34 and 35 are required for a person victim connected to it.</param>
public sealed record NibrsOffenseFieldsDto(
    string Code,
    string Name,
    string CrimeAgainst,
    bool MustBeCompleted,
    bool AllowsCyberspace,
    bool UsesMethodOfEntry,
    IReadOnlyList<string> PremisesEnteredLocationTypes,
    bool UsesWeapons,
    IReadOnlyList<string> WeaponsNotAllowed,
    IReadOnlyList<string> OnlyBiasMotivations,
    IReadOnlyList<string> CriminalActivities,
    bool RequiresCriminalActivity,
    bool UsesInjury,
    IReadOnlyList<string> Circumstances,
    bool AllowsOfficerVictim,
    bool RequiresRelationships)
{
    /// <summary>
    /// The offense needs property (errors 074, 076, 077: crimes against property, 100, 35A, 35B, 39A to 39D) and takes the
    /// officer's property answer when no item covers it (roadmap 1.10N, D8).
    /// </summary>
    public bool UsesProperty { get; init; }

    /// <summary>The answers error 081 allows by DE 7 (A, C, U); empty for an offense that does not use property.</summary>
    public IReadOnlyList<NibrsPropertyLossAnswersDto> PropertyLossAnswers { get; init; } = [];

    internal static NibrsOffenseFieldsDto From(NibrsOffense offense)
    {
        var code = offense.Code;
        string[] codes = [code];
        var usesProperty = NibrsOffenseFields.UsesProperty(code);
        return new NibrsOffenseFieldsDto(
            code,
            offense.Name,
            offense.CrimeAgainst,
            NibrsOffenseFields.MustBeCompleted(code),
            NibrsOffenseFields.AllowsCyberspace(code),
            NibrsOffenseFields.UsesMethodOfEntry(code),
            NibrsCodes.LocationType.Codes.Select(c => c.Code).Where(NibrsOffenseFields.PremisesEnteredLocationTypes(code).Contains).ToList(),
            NibrsOffenseFields.UsesWeapons(code),
            NibrsCodes.WeaponForce.Codes.Select(c => c.Code).Where(NibrsOffenseFields.WeaponsNotAllowed(code).Contains).ToList(),
            NibrsCodes.BiasMotivation.Codes.Select(c => c.Code).Where(NibrsOffenseFields.OnlyBiasMotivations(code).Contains).ToList(),
            NibrsOffenseFields.CriminalActivities(code).Select(c => c.Code).ToList(),
            NibrsOffenseFields.RequiresCriminalActivity(code),
            NibrsOffenseFields.UsesInjury(codes),
            NibrsOffenseFields.Circumstances(codes).Select(c => c.Code).ToList(),
            NibrsOffenseFields.AllowsOfficerVictim(codes),
            NibrsOffenseFields.RequiresRelationships(codes))
        {
            UsesProperty = usesProperty,
            PropertyLossAnswers = usesProperty
                ? NibrsCodes.AttemptedCompleted.Codes
                    .Select(c => new NibrsPropertyLossAnswersDto(c.Code,
                        NibrsOffenseFields.PropertyLossAnswers(code, c.Code).Select(a => a.Code).ToList()))
                    .ToList()
                : [],
        };
    }
}

/// <summary>The segment rules that belong to no one list or offense.</summary>
/// <param name="CyberspaceLocationType">DE 9 58 = Cyberspace, offered only for an offense that allows it.</param>
/// <param name="AutomaticWeapons">The DE 13 values that may be marked automatic: the firearms (edit 255).</param>
/// <param name="PersonVictimTypes">
/// The DE 25 types that are people (I, L): only they carry age, sex, race, ethnicity, resident status, injuries and
/// relationships, and only they are linked to a person of the name index.
/// </param>
/// <param name="OrganizationVictimTypes">
/// The DE 25 types that are organizations (B, F, G, R, O): only they are linked to an organization of the name index, and
/// nothing is read from it into the segment (roadmap 1.13, D17). Society/Public and Unknown are linked to no name.
/// </param>
/// <param name="SuggestedVictimTypes">
/// The DE 25 type suggested for an organization of each type (<c>GET /names/organization-types</c>' codes), for a screen to
/// pre-select when an organization is linked to a victim whose type is not chosen yet (D17). A type left out (school, health
/// care, club, society or association, other) has no suggestion: whether it is public or private is the officer's to say.
/// No server rule picks DE 25.
/// </param>
/// <param name="OfficerVictimType">DE 25 L: the type that carries DE 25A, 25B and 25C.</param>
/// <param name="SocietyVictimType">DE 25 S: the type of a crime against society's victim (edit 465).</param>
/// <param name="JustifiableHomicideCircumstances">The DE 31 values with which DE 32 applies and is required (edits 455, 457).</param>
/// <param name="MaxOffenses">How many offenses an incident reports.</param>
/// <param name="MaxVictims">How many victims an incident reports.</param>
/// <param name="MaxOffenders">How many numbered offenders an incident reports.</param>
/// <param name="MaxOffensesPerVictim">How many offenses one victim is connected to (DE 24).</param>
/// <param name="MaxRelationships">How many offenders one victim is related to (DE 34).</param>
/// <param name="AgeCodes">
/// DE 26 and DE 37's coded values. Beside them an age is a number of years from 01 to 98, or a range of two ages, the
/// younger first, from 01 up to 99 ("2530"); the save reads the text (<c>NibrsAge</c>) and refuses anything else with the
/// reason.
/// </param>
/// <param name="VictimOnlyAgeCodes">The age codes a victim may take and an offender may not (NN, NB, BB).</param>
/// <param name="MaxPremisesEntered">DE 10 is a number from 1 to this (error 202).</param>
/// <param name="OriLength">An ORI, such as DE 25C's other agency, is this many capital letters and digits.</param>
/// <param name="ClearanceReasonMaxLength">The longest reason an exceptional clearance, its change or its removal takes.</param>
/// <param name="ExceptionalClearanceConditions">The four conditions the user confirms to clear an incident by exceptional means (<c>conditionsConfirmed</c>).</param>
public sealed record NibrsSegmentRulesDto(
    string CyberspaceLocationType,
    IReadOnlyList<string> AutomaticWeapons,
    IReadOnlyList<string> PersonVictimTypes,
    IReadOnlyList<string> OrganizationVictimTypes,
    IReadOnlyList<NibrsSuggestedVictimTypeDto> SuggestedVictimTypes,
    string OfficerVictimType,
    string SocietyVictimType,
    IReadOnlyList<string> JustifiableHomicideCircumstances,
    int MaxOffenses,
    int MaxVictims,
    int MaxOffenders,
    int MaxOffensesPerVictim,
    int MaxRelationships,
    NibrsCodeListDto AgeCodes,
    IReadOnlyList<string> VictimOnlyAgeCodes,
    int MaxPremisesEntered,
    int OriLength,
    int ClearanceReasonMaxLength,
    IReadOnlyList<string> ExceptionalClearanceConditions);

/// <summary>The DE 25 type suggested for an organization of one type (roadmap 1.13, D17).</summary>
/// <param name="OrganizationType">The organization's type code, as <c>GET /names/organization-types</c> lists it.</param>
/// <param name="VictimType">The DE 25 code suggested for it.</param>
public sealed record NibrsSuggestedVictimTypeDto(string OrganizationType, string VictimType);

/// <summary>The Texas DPS addendum's codes (Segments 8 and 9), for an agency whose state has it.</summary>
/// <param name="SexOffense">The Texas sex offense codes, with the Penal Code section DPS gives for each.</param>
/// <param name="ExtendedCodes">The codes whose line carries its own victim and offender data, the extended block (T-935).</param>
/// <param name="MaxExtendedWeapons">How many weapons the extended block takes.</param>
/// <param name="MaxExtendedInjuries">How many injuries the extended block takes.</param>
/// <param name="MaxExtendedSuspectedOfUsing">How many "offender suspected of using" values the extended block takes.</param>
/// <param name="MaxExtendedBias">How many bias motivations the extended block takes.</param>
/// <param name="MarijuanaFieldType">Segment 8's T4, the type of marijuana field or garden seized (roadmap 1.10N, D17).</param>
/// <param name="LabDrugType">Segment 8's T7, the drug types a lab count (T6) is entered for, in the order of the drug seizure's six lab fields.</param>
/// <param name="PrecursorMeasurement">Segment 8's T9, a precursor chemical's measurement.</param>
/// <param name="MaxSeizureCount">The largest number of fields or gardens (T5) and of labs of one drug type (T6).</param>
/// <param name="MaxPrecursors">How many precursor chemicals the drug seizure takes, one per measurement.</param>
/// <param name="MaxPrecursorQuantity">The largest precursor quantity (T8), a whole number.</param>
/// <param name="MaxVictimSequence">The largest victim sequence number a Segment 9 line can use (T-904); the smallest is 1.</param>
/// <param name="MaxOffenderSequence">The largest offender sequence number a Segment 9 line can use (T-905); 0 is the unknown offender.</param>
public sealed record NibrsTexasCodeListsDto(
    NibrsCodeListDto SexOffense,
    IReadOnlyList<string> ExtendedCodes,
    int MaxExtendedWeapons,
    int MaxExtendedInjuries,
    int MaxExtendedSuspectedOfUsing,
    int MaxExtendedBias,
    NibrsCodeListDto MarijuanaFieldType,
    NibrsCodeListDto LabDrugType,
    NibrsCodeListDto PrecursorMeasurement,
    int MaxSeizureCount,
    int MaxPrecursors,
    int MaxPrecursorQuantity,
    int MaxVictimSequence,
    int MaxOffenderSequence);

public sealed class GetNibrsCodeListsHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetNibrsCodeListsQuery, NibrsCodeListsDto>
{
    /// <summary>The lists every agency gets: national code tables, the same for every caller.</summary>
    private static readonly NibrsCodeListsDto National = Build();

    public async Task<NibrsCodeListsDto> Handle(GetNibrsCodeListsQuery request, CancellationToken cancellationToken)
    {
        var state = (await AgencyStateSettings.GetAsync(db, tenant.GetAgencyId(), cancellationToken)).State;
        return state.HasTexasNibrsAddendum ? National with { Texas = TexasLists } : National;
    }

    private static readonly NibrsTexasCodeListsDto TexasLists = new(
        NibrsCodeListDto.From(TexasNibrsCodes.SexOffense, TexasNibrsCodes.MaxSexOffenseCodes),
        TexasNibrsCodes.SexOffense.Codes.Select(c => c.Code).Where(TexasNibrsCodes.ExtendedCodes.Contains).ToList(),
        TexasNibrsCodes.MaxExtendedWeapons,
        TexasNibrsCodes.MaxExtendedInjuries,
        TexasNibrsCodes.MaxExtendedSuspectedOfUsing,
        TexasNibrsCodes.MaxExtendedBias,
        NibrsCodeListDto.From(TexasNibrsCodes.MarijuanaFieldType),
        NibrsCodeListDto.From(TexasNibrsCodes.LabDrugType),
        NibrsCodeListDto.From(TexasNibrsCodes.PrecursorMeasurement),
        TexasNibrsCodes.MaxSeizureCount,
        TexasNibrsCodes.MaxPrecursors,
        TexasNibrsCodes.MaxPrecursorQuantity,
        TexasNibrsCodes.MaxVictimSequence,
        TexasNibrsCodes.MaxOffenderSequence);

    private static NibrsCodeListsDto Build() => new(
        NibrsOffenseFields.IncidentOffenses.Select(NibrsOffenseFieldsDto.From).ToList(),
        NibrsCodeListDto.From(NibrsCodes.ClearedExceptionally),
        NibrsCodeListDto.From(NibrsCodes.AttemptedCompleted),
        NibrsCodeListDto.From(NibrsCodes.OffenderSuspectedOfUsing, NibrsCodeRules.MaxSuspectedOfUsing),
        NibrsCodeListDto.From(NibrsCodes.BiasMotivation, NibrsCodeRules.MaxBiasMotivations),
        NibrsCodeListDto.From(NibrsCodes.LocationType),
        NibrsCodeListDto.From(NibrsCodes.MethodOfEntry),
        NibrsCodeListDto.From(NibrsCodes.CriminalActivity, NibrsCodeRules.MaxCriminalActivities),
        NibrsCodeListDto.From(NibrsCodes.WeaponForce, NibrsCodeRules.MaxWeapons),
        NibrsCodeListDto.From(NibrsCodes.VictimType),
        NibrsCodeListDto.From(NibrsCodes.OfficerActivity),
        NibrsCodeListDto.From(NibrsCodes.OfficerAssignment),
        NibrsCodeListDto.From(NibrsCodes.Sex),
        NibrsCodeListDto.From(NibrsCodes.Race),
        NibrsCodeListDto.From(NibrsCodes.Ethnicity),
        NibrsCodeListDto.From(NibrsCodes.ResidentStatus),
        NibrsCodeListDto.From(NibrsCodes.Circumstances, NibrsCodeRules.MaxCircumstances),
        NibrsCodeListDto.From(NibrsCodes.JustifiableHomicideCircumstance),
        NibrsCodeListDto.From(NibrsCodes.Injury, NibrsCodeRules.MaxInjuries),
        NibrsCodeListDto.From(NibrsCodes.Relationship),
        new NibrsSegmentRulesDto(
            NibrsCodes.CyberspaceLocationType,
            NibrsCodes.WeaponForce.Codes.Select(c => c.Code).Where(NibrsCodes.FirearmWeapons.Contains).ToList(),
            NibrsCodes.VictimType.Codes.Select(c => c.Code).Where(NibrsCodes.PersonVictimTypes.Contains).ToList(),
            NibrsCodes.VictimType.Codes.Select(c => c.Code).Where(NibrsCodes.OrganizationVictimTypes.Contains).ToList(),
            OrganizationTypes.All
                .Where(NibrsCodes.SuggestedVictimTypes.ContainsKey)
                .Select(t => new NibrsSuggestedVictimTypeDto(t, NibrsCodes.SuggestedVictimTypes[t]))
                .ToList(),
            NibrsCodes.VictimLawEnforcement,
            NibrsCodes.VictimSociety,
            NibrsCodes.Circumstances.Codes.Select(c => c.Code).Where(NibrsCodes.JustifiableHomicideCircumstances.Contains).ToList(),
            IncidentOffense.MaxPerIncident,
            IncidentVictim.MaxPerIncident,
            IncidentOffender.MaxPerIncident,
            IncidentVictim.MaxOffenses,
            IncidentVictim.MaxRelationships,
            NibrsCodeListDto.From(NibrsAge.Codes),
            NibrsAge.Codes.Codes.Select(c => c.Code).Where(NibrsAge.VictimOnlyCodes.Contains).ToList(),
            IncidentOffense.MaxPremisesEntered,
            NibrsSettings.OriLength,
            Incident.ClearanceReasonMaxLength,
            NibrsCodes.ExceptionalClearanceConditions),
        Texas: null)
    {
        Property = new NibrsPropertyCodeListsDto(
            NibrsCodeListDto.From(NibrsCodes.PropertyLossType),
            NibrsCodeListDto.From(NibrsCodes.PropertyDescription),
            NibrsCodeListDto.From(NibrsCodes.DrugType),
            NibrsCodeListDto.From(NibrsCodes.DrugMeasurement),
            NibrsPropertySegments.DrugViolations,
            NibrsPropertyDrugs.MaxReported,
            NibrsCodes.DrugOverThreeTypes,
            NibrsDrugPriorities.ReportableCodes,
            NibrsDrugPriorities.MaxIncidentChoice),
    };
}
