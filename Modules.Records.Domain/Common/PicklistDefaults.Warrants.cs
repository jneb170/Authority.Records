using Modules.Records.Domain.Warrants;

namespace Modules.Records.Domain.Common;

/// <summary>
/// Defaults for the warrant picklists (roadmap 1.16, D4, D11, D12, D16). Warrant types depend on the agency's state: a
/// Texas agency gets the Texas types, each citing the statute it comes from (every citation verified on 2026-11-27 in
/// <c>.claude/skills/texas-arrest-to-court/references/statutes-and-deadlines.md</c>, "Warrants and capiases"); every
/// other state gets the generic list with no statute. The eighteen NCIC caution codes are seeded everywhere.
/// </summary>
public static partial class PicklistDefaults
{
    private static IReadOnlyList<(string Value, string Label)> WarrantDefaults(string picklistType, StateProfile? state) =>
        picklistType switch
        {
            PicklistTypes.WarrantType => state?.IsTexas == true ? TexasWarrantTypeDefaults : GenericWarrantTypes,
            PicklistTypes.WarrantCaution => NcicCautionCodes.All,
            PicklistTypes.WarrantBondType =>
            [
                ("Cash",        "Cash bond"),
                ("Surety",      "Surety bond"),
                ("CashOrSurety", "Cash or surety bond"),
                ("Personal",    "Personal bond"),
                ("Other",       "Other"),
            ],
            PicklistTypes.WarrantAttemptResult =>
            [
                ("NoAnswer",        "No answer"),
                ("NotAtAddress",    "Not at the address"),
                ("Moved",           "Moved away"),
                ("AddressNotFound", "Address not found"),
                ("RefusedEntry",    "Refused entry"),
                ("Other",           "Other"),
            ],
            _ => FieldContactDefaults(picklistType)
        };

    private static readonly IReadOnlyList<(string Value, string Label)> GenericWarrantTypes =
    [
        ("ARREST",      "Arrest warrant"),
        ("BENCH",       "Bench warrant"),
        ("CAPIAS",      "Capias or body attachment"),
        ("FTA",         "Failure to appear warrant"),
        ("JUVENILE",    "Juvenile pick-up order"),
        ("PROBATION",   "Probation violation warrant"),
        ("PAROLE",      "Parole violation warrant"),
        ("OTHER",       "Other warrant"),
    ];

    private static readonly IReadOnlyList<(string Value, string Label)> TexasWarrantTypeDefaults =
    [
        (TexasWarrantTypes.ArrestWarrant,                 "Warrant of arrest (CCP art. 15.01)"),
        (TexasWarrantTypes.Capias,                        "Capias (CCP art. 23.01)"),
        (TexasWarrantTypes.CapiasProFine,                 "Capias pro fine (CCP art. 43.015, 45A.259)"),
        (TexasWarrantTypes.AliasCapias,                   "Alias capias"),
        (TexasWarrantTypes.JusticeOrMunicipalWarrant,     "Arrest warrant of a justice or municipal court (CCP art. 45A.104)"),
        (TexasWarrantTypes.DirectiveToApprehend,          "Directive to apprehend a child (Family Code 52.015)"),
        (TexasWarrantTypes.ParoleDivisionWarrant,         "Parole division warrant, \"blue warrant\" (Government Code 508.251)"),
        (TexasWarrantTypes.CommunitySupervisionViolation, "Community supervision violation warrant (CCP art. 42A.751)"),
        ("BENCH",                                         "Bench warrant"),
        ("FUGITIVE",                                      "Fugitive warrant of another state"),
        ("OTHER",                                         "Other warrant"),
    ];
}
