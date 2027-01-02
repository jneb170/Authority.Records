using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Search;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Admin;
using Modules.Records.Application.Configurations.Queries.GetClientSettings;
using Modules.Records.Application.Configurations.Queries.GetMaintenanceNotice;
using Modules.Records.Application.Hotkeys;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.ProtectionOrders;
using Modules.Records.Application.ProtectionOrders;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Warrants;
using Modules.Records.Domain.Warrants;
using Modules.Records.Domain.Evidence;
using Modules.Records.Domain.FieldContacts;
using Modules.Records.Domain.Retention;

namespace Modules.Records.Application.Configurations.Settings;

/// <summary>
/// Every agency setting, declared once (roadmap 1.26, <c>Documents/specs/1.26-agency-configuration.md</c>).
/// <para>
/// To add a setting: add its key to <see cref="ConfigurationKeys"/> (the constant's value is its name), then add
/// one <see cref="SettingDefinition"/> here with its area, title, description, kind, default (from
/// <see cref="StateProfile"/> where states differ) and range or allowed values. <c>SettingsCatalogTests</c> fails
/// while a key is undeclared. The set command's validation, the settings view, the settings page and the API read
/// this list, and export, import and new-agency setup are to be built on it (roadmap 1.26, PRs 4 and 5).
/// </para>
/// <para>
/// Each definition's messages are the ones the settings validator gave before the catalog, and its
/// <see cref="SettingDefinition.ResolveWith"/> mirrors the reader that uses the key, so the settings page shows
/// what the application actually does.
/// </para>
/// </summary>
public static class SettingsCatalog
{
    public static readonly IReadOnlyList<SettingDefinition> All = Build();

    private static readonly Dictionary<string, SettingDefinition> ByKey =
        All.ToDictionary(d => d.Key, StringComparer.Ordinal);

    /// <summary>The definition of <paramref name="key"/>, or null when the catalog does not declare it.</summary>
    public static SettingDefinition? Find(string? key) =>
        key is not null && ByKey.TryGetValue(key, out var definition) ? definition : null;

    /// <summary>The definition of a key the catalog declares; throws for any other, which is a programming error.</summary>
    public static SettingDefinition Get(string key) =>
        Find(key) ?? throw new KeyNotFoundException($"\"{key}\" is not declared in {nameof(SettingsCatalog)}. Declare the setting there before reading it.");

    /// <summary>Keys that can be changed but never unset.</summary>
    public static IReadOnlySet<string> RequiredKeys { get; } =
        All.Where(d => d.Required).Select(d => d.Key).ToHashSet(StringComparer.Ordinal);

    private static string Trim(string value) => value.Trim();

    /// <summary>
    /// The first day of the latest month that is the current month anywhere (UTC+14), for a setting that may not name a later
    /// month: the catalog's checks have no agency clock, so no agency is refused its own current month.
    /// </summary>
    private static DateOnly LatestCurrentMonth()
    {
        var latest = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(14));
        return new DateOnly(latest.Year, latest.Month, 1);
    }

    /// <summary>
    /// The pseudonym notice's default (roadmap 1.19 PR 6, D26): the state's pseudonym law where one is on file
    /// (<see cref="StateProfile.VictimPseudonymLawName"/>), then a reminder not to put the victim's identity back. No
    /// state's law is named for an agency outside it.
    /// </summary>
    public static string DefaultPseudonymPrintNotice(StateProfile state) =>
        (state.VictimPseudonymLawName is { } law
            ? $"Pseudonyms chosen under {law}. "
            : "")
        + "Do not add a victim's name, address or telephone number to anything made from this copy.";

    /// <summary>
    /// The Texas default for <see cref="ConfigurationKeys.ReleaseRedactionNotice"/>: Gov't Code 552.130(c), 552.136(c) and
    /// 552.147(b) and 552.1175(f) let a body redact without a decision, 552.130(d), 552.136(d) and 552.1175(g) let the
    /// requester ask for one, and 552.130(e), 552.136(e) and 552.1175(h) require the Attorney General's form (read 2026-11-27).
    /// </summary>
    public const string TexasRedactionNotice =
        "Information withheld under Gov't Code 552.130, 552.136, 552.147 or 552.1175 was redacted without an Attorney General " +
        "decision, as 552.130(c), 552.136(c), 552.147(b) and 552.1175(f) allow. You may ask the Attorney General for a decision " +
        "about information redacted under 552.130, 552.136 or 552.1175 (552.130(d), 552.136(d), 552.1175(g)); the Attorney " +
        "General's form is enclosed.";

    /// <summary>A whole number in its plain form ("060" and "+60" as "60"), so the settings view compares it with the default.</summary>
    private static string WholeNumber(string value) => int.TryParse(value.Trim(), out var number) ? number.ToString() : value.Trim();

    private static bool IsWhole(string value, int min, int max, out int number) =>
        int.TryParse(value.Trim(), out number) && number >= min && number <= max;

    private static Func<string, string?> WholeNumberCheck(int min, int max, string message) =>
        v => IsWhole(v, min, max, out _) ? null : message;

    private static Func<string, string?> ChoiceCheck(string key, IReadOnlyList<string> all) =>
        v => all.Contains(v.Trim()) ? null : $"{key} must be one of: {string.Join(", ", all)}.";

    /// <summary>The code's roles by name, for a setting that names roles; an agency's are <see cref="SettingDefinition.AllowedValuesFor"/>'s.</summary>
    private static IReadOnlyList<SettingChoice> DefaultRoleChoices =>
        RoleNames.Agency.Select(r => new SettingChoice(r, RoleNames.DisplayName(r))).ToList();

    private static IReadOnlyList<SettingChoice> Choices(params (string Code, string Label)[] choices) =>
        choices.Select(c => new SettingChoice(c.Code, c.Label)).ToList();

    private static SettingDefinition ArrestLimitHours(
        string key, string title, string description, string unsetMeans, Func<StateProfile, int?> ofState, Func<StateProfile, string?> authority,
        Func<int, string> law) =>
        ArrestLimit(key, title, description, unsetMeans, "hours", ConfigurationKeys.MinArrestLimitHours, ConfigurationKeys.MaxArrestLimitHours, ofState, authority, law);

    /// <summary>
    /// One of the hours or days an arrest is held to (post-MVP item 5, D13): the state's where its law is on file, which an agency may
    /// shorten and not lengthen, and none elsewhere until the agency sets it.
    /// </summary>
    private static SettingDefinition ArrestLimit(
        string key, string title, string description, string unsetMeans, string unit, int minimum, int maximum, Func<StateProfile, int?> ofState,
        Func<StateProfile, string?> authority, Func<int, string> law) => new()
    {
        Key = key,
        Area = SettingAreas.Arrests,
        Title = title,
        Description = description,
        Kind = SettingKind.WholeNumber,
        StricterIs = Stricter.Lower,
        Minimum = minimum,
        Maximum = maximum,
        DefaultFor = s => ofState(s)?.ToString(),
        UnsetMeans = unsetMeans,
        ToCanonical = WholeNumber,
        Check = WholeNumberCheck(minimum, maximum, $"{key} must be a whole number of {unit} between {minimum} and {maximum}."),
        CheckForAgency = (v, ctx) => ofState(ctx.State) is { } most && int.TryParse(v.Trim(), out var chosen) && chosen > most
            ? $"{key} must be at most {most} for an agency in {ctx.State.Name}" + (authority(ctx.State) is { } cited ? $" ({cited})." : ".")
            : null,
        LegalBasisFor = s => ofState(s) is { } most && authority(s) is { } cited ? $"{law(most)} ({cited})." : null,
        // A longer limit stored before the agency was in a state that sets one is read as the state's.
        ResolveWith = (stored, s) =>
            stored is not null && IsWhole(stored, minimum, maximum, out var chosen)
                ? Math.Min(chosen, ofState(s) ?? chosen).ToString()
                : ofState(s)?.ToString(),
    };

    private static SettingDefinition ArrestWarningHours(string key, string title, string description, int defaultHours) =>
        ArrestWholeNumber(key, title, description, "hours", defaultHours, ConfigurationKeys.MinArrestWarningHours, ConfigurationKeys.MaxArrestWarningHours);

    /// <summary>A whole number of hours or days about an arrest that is the agency's own to choose, in any state.</summary>
    private static SettingDefinition ArrestWholeNumber(
        string key, string title, string description, string unit, int defaultValue, int minimum, int maximum) => new()
    {
        Key = key,
        Area = SettingAreas.Arrests,
        Title = title,
        Description = description,
        Kind = SettingKind.WholeNumber,
        Minimum = minimum,
        Maximum = maximum,
        DefaultFor = _ => defaultValue.ToString(),
        ToCanonical = WholeNumber,
        Check = WholeNumberCheck(minimum, maximum, $"{key} must be a whole number of {unit} between {minimum} and {maximum}."),
    };

    /// <summary>A whole-number interface setting (roadmap 1G.0, "Settings"), changed with <c>interface.configure</c>.</summary>
    private static SettingDefinition InterfaceWholeNumber(
        string key, string title, string description, int min, int max, int defaultValue, string? legalBasis = null,
        Stricter? stricterIs = null) => new()
    {
        Key = key,
        Area = SettingAreas.Interfaces,
        Title = title,
        Description = description,
        Kind = SettingKind.WholeNumber,
        Minimum = min,
        Maximum = max,
        DefaultFor = _ => defaultValue.ToString(),
        ToCanonical = WholeNumber,
        Check = WholeNumberCheck(min, max, $"{key} must be a whole number between {min} and {max}."),
        LegalBasisFor = legalBasis is null ? null : _ => legalBasis,
        StricterIs = stricterIs,
        Permission = Abstractions.Permissions.InterfaceConfigure,
    };

    /// <summary>A whole number of the state and national lookups (roadmap 1G.1), changed with their own permission.</summary>
    private static SettingDefinition LookupWholeNumber(
        string key, string title, string description, int min, int max, int defaultValue, Stricter? stricterIs = null) => new()
    {
        Key = key,
        Area = SettingAreas.Lookups,
        Title = title,
        Description = description,
        Kind = SettingKind.WholeNumber,
        Minimum = min,
        Maximum = max,
        DefaultFor = _ => defaultValue.ToString(),
        ToCanonical = WholeNumber,
        Check = WholeNumberCheck(min, max, $"{key} must be a whole number between {min} and {max}."),
        StricterIs = stricterIs,
        Permission = Abstractions.Permissions.LookupConfigure,
    };

    /// <summary>
    /// A keyboard shortcut (roadmap 3.11, D12). Its reader takes a stored value as it is: the shortcuts were saved without a
    /// rule before they were settings, and one the rules would refuse today is still the shortcut its officers use.
    /// </summary>
    private static SettingDefinition Shortcut(string key, string action, string does, string defaultValue) => new()
    {
        Key = key,
        Area = SettingAreas.KeyboardShortcuts,
        Title = $"Shortcut: {action}",
        Description = $"The keys that {does}. A person may choose their own over them, unless the agency or its region has locked them.",
        Kind = SettingKind.KeyCombination,
        Purpose = SettingPurpose.Experience,
        Layers = SettingLayers.Region | SettingLayers.Agency | SettingLayers.User,
        DefaultFor = _ => defaultValue,
        ToCanonical = v => HotkeyRules.Normalize(v) ?? v.Trim(),
        Check = HotkeyRules.Problem,
        ResolveWith = (stored, _) => stored ?? defaultValue,
    };

    /// <summary>What every home page setting says of itself: it arranges the page and decides nothing about access.</summary>
    private const string HomeNote =
        "It only arranges the page: a card is shown to somebody who may open its queue and never to anybody else, and work a person may do " +
        "that their page leaves out is one press away at the foot of the page.";

    /// <summary>
    /// Whether the home page shows one kind of work (Documents/specs/web-home.md, "The page by the person's job"): by the person's
    /// roles, always, or never. An agency sets it for everyone or for a role, and a person may choose their own.
    /// </summary>
    private static SettingDefinition HomeWorkSetting(string key, string title, string what) => new()
    {
        Key = key,
        Area = SettingAreas.Display,
        Title = title,
        Description = $"Whether the home page shows {what}. Automatic goes by the person's roles: a standard role's page shows the work of " +
                      "that job, and a role the agency made shows the work it may act on. " + HomeNote,
        Kind = SettingKind.Choice,
        Purpose = SettingPurpose.Experience,
        Layers = SettingLayers.Agency | SettingLayers.Role | SettingLayers.User,
        AllowedValues = Choices((HomeWork.Automatic, "Automatic"), (HomeWork.Shown, "Shown"), (HomeWork.Hidden, "Not shown")),
        DefaultFor = _ => HomeWork.Default,
        ToCanonical = Trim,
        Check = ChoiceCheck(key, HomeWork.All),
    };

    /// <summary>
    /// The permissions that each open one of the menu's record lists (<c>web/src/layout/navigation.tsx</c>). Not <c>case.read</c>,
    /// which opens none alone: the list of cases asks for <c>incident.read</c> too.
    /// </summary>
    private static IReadOnlyList<string> RecordListReads =>
    [
        Abstractions.Permissions.IncidentRead, Abstractions.Permissions.CallRead,
        Abstractions.Permissions.ArrestRead, Abstractions.Permissions.CitationRead, Abstractions.Permissions.NameRead,
        Abstractions.Permissions.LocationRead, Abstractions.Permissions.PropertyRead, Abstractions.Permissions.EvidenceRead,
        Abstractions.Permissions.VehicleRead, Abstractions.Permissions.ProtectionOrderRead, Abstractions.Permissions.WarrantRead,
        Abstractions.Permissions.FieldContactRead,
    ];

    private static Func<string, string?> FormatCheck(string key) =>
        v => IncidentNumFormatter.Problem(v) is { } problem ? $"{key}: {problem}" : null;

    private static string JoinOrNone(IEnumerable<string> codes, string none)
    {
        var list = codes.ToList();
        return list.Count == 0 ? none : string.Join(",", list);
    }

    /// <summary>The kinds of field contact (roadmap 1.17, D2), as a person reads them.</summary>
    private static IReadOnlyList<SettingChoice> FieldContactKindChoices =>
        Choices([.. Enum.GetValues<FieldContactKind>().Select(k => (k.ToString(), FieldContactKinds.Label(k)))]);

    /// <summary>A list with a legal floor in its stored form: the codes in order with the floor added, or the text as typed when it cannot be read.</summary>
    private static string FloorListCanonical<TValue>(FieldContactValueList<TValue> list, string value) where TValue : struct, Enum =>
        list.TryParse(value, out var values, out _) ? FieldContactValueList<TValue>.Write(values) : value;

    private static Func<string, string?> FloorListCheck<TValue>(string key, FieldContactValueList<TValue> list) where TValue : struct, Enum =>
        v => list.TryParse(v, out _, out var error) ? null : $"{key}: {error}";

    private static List<SettingDefinition> Build() =>
    [
        // ---- Agency and state ----
        new()
        {
            Key = ConfigurationKeys.AgencyState,
            Area = SettingAreas.AgencyAndState,
            Title = "State",
            Description = "Two-letter code of the state whose law the agency works under. It turns on that state's forms and code lists, " +
                          "such as the Texas citation and the DPS offense code list, and supplies the defaults of the state-dependent settings.",
            Kind = SettingKind.StateCode,
            Required = true,
            DefaultFor = _ => ConfigurationKeys.DefaultAgencyState,
            ToCanonical = v => UsStates.Normalize(v) ?? v,
            Check = v => UsStates.Normalize(v) is not null ? null : "AgencyState must be a two-letter US state or territory code, for example TX.",
            ResolveWith = (stored, _state) => StateProfile.FromConfigValue(stored).Code,
        },
        new()
        {
            Key = ConfigurationKeys.AgencyOri,
            IdentifiesAgency = true,
            Area = SettingAreas.AgencyAndState,
            Title = "ORI",
            Description = "The agency's Originating Agency Identifier, NIBRS data element 1: nine letters and digits, for example TX0000000. " +
                          "Every NIBRS report carries it. The NIBRS check reports error 101 while it is not set, and 059 when it does not " +
                          "start with the state's NCIC code.",
            Kind = SettingKind.Text,
            UnsetMeans = "Not set: the NIBRS check reports error 101 on every incident.",
            DefaultFor = _ => null,
            ToCanonical = v => NibrsSettings.NormalizeOri(v) ?? v.Trim(),
            Check = v => NibrsSettings.IsValidOri(v) ? null
                : "AgencyOri is the agency's nine-character ORI (NIBRS data element 1): letters and digits only, for example TX0000000.",
        },
        new()
        {
            Key = ConfigurationKeys.NibrsReportsCargoTheft,
            Area = SettingAreas.Incidents,
            Title = "Report cargo theft (NIBRS)",
            Description = "Whether the agency reports NIBRS data element 2A, cargo theft. When Yes, the incident asks it for the offenses it " +
                          "applies to (FBI errors 119 and 122). Switching it off changes the segment length the state program expects: " +
                          "agree a change with the state program first.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((NibrsSettings.Yes, "Yes"), (NibrsSettings.No, "No")),
            DefaultFor = _ => ConfigurationKeys.DefaultNibrsReportsCargoTheft,
            ToCanonical = v => NibrsSettings.Canonical(v) ?? v.Trim(),
            Check = ChoiceCheck(ConfigurationKeys.NibrsReportsCargoTheft, NibrsSettings.YesNo),
            // Roadmap 1.15, D8: once an agency sent a file whose Administrative Segment carries DE 2A (0088), every later one
            // must (errors 178, 284 and 584), and 0088 needs DE 2A on the cargo theft offenses (122).
            CheckForAgency = (v, ctx) => v == NibrsSettings.No && ctx.NibrsCargoTheftLocked
                ? "NibrsReportsCargoTheft can't be set to No: this agency sent, or has ready to send, NIBRS submissions that report " +
                  "cargo theft, and once an agency does, every later Administrative Segment must too (FBI error 178). A prepared " +
                  "submission not yet sent can be discarded first."
                : null,
        },
        new()
        {
            Key = ConfigurationKeys.NibrsArrestTypeMap,
            Area = SettingAreas.Incidents,
            Title = "Arrest types in NIBRS",
            Description = "How the agency's arrest types report as NIBRS data element 43, Type of Arrest: pairs of an arrest type and O " +
                          "(on-view), S (summoned or cited), T (taken into custody) or X (another agency reports the arrest, so this agency " +
                          "does not), separated by semicolons. A type left out is chosen by the officer on each arrest.",
            Kind = SettingKind.Structured,
            DefaultFor = _ => NibrsArrestTypeMap.Default,
            ToCanonical = v => NibrsArrestTypeMap.Canonical(v) ?? v.Trim(),
            Check = v => NibrsArrestTypeMap.TryParse(v, out _, out var error) ? null : $"NibrsArrestTypeMap: {error}",
        },
        new()
        {
            Key = ConfigurationKeys.NibrsDrugPriority,
            Area = SettingAreas.Incidents,
            Title = "Drug types reported first (NIBRS)",
            Description = "The order in which the agency ranks the drug types it seizes, for NIBRS data element 20: the codes A to P and U, " +
                          "each once, separated by commas. NIBRS reports up to three drug entries; past three it reports the two most " +
                          "important, \"as determined by the reporting agency based on the quantity, value, and deadliness\", then X = Over 3 " +
                          "Drug Types. Which two are reported follows this order, after any drug type the records clerk chooses for the " +
                          "incident (up to two). A change re-checks the agency's reports the state accepted, in the background, and marks " +
                          "for resubmission any whose drugs reported first change.",
            Kind = SettingKind.Structured,
            // The page's hint lists the codes with short names; the full DE 20 meanings are in the code lists.
            AllowedValues = Choices(("A", "crack cocaine"), ("B", "cocaine"), ("C", "hashish"), ("D", "heroin"), ("E", "marijuana"),
                ("F", "morphine"), ("G", "opium"), ("H", "other narcotics"), ("I", "LSD"), ("J", "PCP"), ("K", "other hallucinogens"),
                ("L", "amphetamines"), ("M", "other stimulants"), ("N", "barbiturates"), ("O", "other depressants"),
                ("P", "other drugs"), ("U", "unknown")),
            DefaultFor = s => NibrsDrugPriorities.Join(s.DefaultNibrsDrugPriority),
            ToCanonical = v => NibrsDrugPriorities.Canonical(v) ?? v.Trim(),
            Check = v => NibrsDrugPriorities.TryParse(v, out _, out var error) ? null : $"NibrsDrugPriority: {error}",
            // AgencyNibrsSettings: the stored order when it parses, otherwise the state's default.
            ResolveWith = (stored, s) => NibrsDrugPriorities.Join(NibrsDrugPriorities.FromConfigValue(stored, s)),
        },
        new()
        {
            Key = ConfigurationKeys.AdultCriminalAge,
            Area = SettingAreas.AgencyAndState,
            Title = "Adult criminal age",
            Description = "Age from which a person is prosecuted as an adult: anyone younger on the offense date is a juvenile, and documents " +
                          "carrying their information say so. Set it only when the state's law differs or changes. It may be higher than " +
                          "the state's age, which treats more people as juveniles, but never lower.",
            Kind = SettingKind.WholeNumber,
            StricterIs = Stricter.Higher,
            Minimum = ConfigurationKeys.MinAdultCriminalAge,
            Maximum = ConfigurationKeys.MaxAdultCriminalAge,
            StateMinimum = s => s.LegalAdultCriminalAge,
            DefaultFor = s => s.DefaultAdultCriminalAge.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(ConfigurationKeys.MinAdultCriminalAge, ConfigurationKeys.MaxAdultCriminalAge,
                $"AdultCriminalAge must be a whole number of years between {ConfigurationKeys.MinAdultCriminalAge} and {ConfigurationKeys.MaxAdultCriminalAge}."),
            CheckForAgency = (v, ctx) =>
                ctx.State.LegalAdultCriminalAge is { } floor && int.TryParse(v, out var age) && age < floor
                    ? $"AdultCriminalAge must be at least {floor} for an agency in {ctx.State.Name}, where a person under {floor} is a juvenile" +
                      (ctx.State.LegalAdultCriminalAgeAuthority is { } law ? $" ({law})." : ".")
                    : null,
            LegalBasisFor = s => s.LegalAdultCriminalAge is { } age && s.LegalAdultCriminalAgeAuthority is { } law
                ? $"In {s.Name} a person under {age} is a child ({law}), so the age cannot be set below {age}."
                : null,
            // StateProfile.AdultCriminalAge: any whole number in range, raised to the state's floor (a value stored before the floor existed is not used below it).
            ResolveWith = (stored, s) => s.AdultCriminalAge(stored).ToString(),
        },
        new()
        {
            Key = ConfigurationKeys.JuvenileRestrictionRoles,
            Area = SettingAreas.AgencyAndState,
            Title = "Roles that make a report a juvenile record",
            Description = "Person roles on a report (values of the person-role picklist, separated by commas) whose subject, under the " +
                          "adult criminal age on the date of the conduct, makes the report a juvenile record: only users who hold the " +
                          "juvenile records permission, or who took part in the report, see it. Suspect and Arrestee are always included. " +
                          "Remove Runaway for patrol to see runaway reports.",
            Kind = SettingKind.Structured,
            DefaultFor = _ => ConfigurationKeys.DefaultJuvenileRestrictionRoles,
            ToCanonical = v => string.Join(",", ConfigurationKeys.JuvenileRestrictionRolesFrom(v).Order(StringComparer.Ordinal)),
            Check = v => v.Split(',', StringSplitOptions.TrimEntries).Any(r => r.Length == 0 || r.Length > 50 || r.Any(char.IsWhiteSpace))
                ? "JuvenileRestrictionRoles must be person-role values separated by commas, such as Arrestee,Runaway,Suspect."
                : null,
            LegalBasisFor = s => s.IsTexas
                ? "A child's records are confidential (Texas Family Code 58.008), so a suspect or arrestee always restricts the report."
                : "A suspect or arrestee under the adult criminal age always restricts the report.",
            ResolveWith = (stored, _) => string.Join(",", ConfigurationKeys.JuvenileRestrictionRolesFrom(stored).Order(StringComparer.Ordinal)),
        },

        // ---- Time ----
        new()
        {
            Key = ConfigurationKeys.TimeZoneId,
            Area = SettingAreas.Time,
            Title = "Time zone",
            Description = "IANA time zone new records' times are entered in, for example America/Chicago. A change applies to new records " +
                          "only: each existing record keeps the zone it was entered in. A Windows id such as Central Standard Time is converted when saved.",
            Kind = SettingKind.TimeZone,
            Required = true,
            DefaultFor = _ => ConfigurationKeys.DefaultTimeZoneId,
            ToCanonical = v => AgencyTimeZone.TryGetIanaId(v, out var iana) ? iana : v,
            Check = v => AgencyTimeZone.TryGetIanaId(v, out _) ? null
                : "TimeZoneId must be an IANA time zone, for example America/Chicago. A Windows id such as Central Standard Time is converted to IANA when saved.",
            // AgencyTimeZone.FromConfigValue: a zone the host resolves (a Windows id saved before #196 included), otherwise the default.
            ResolveWith = (stored, _state) => !string.IsNullOrWhiteSpace(stored) && AgencyTimeZone.TryFind(stored.Trim(), out var zone)
                ? AgencyTimeZone.IanaId(zone)
                : ConfigurationKeys.DefaultTimeZoneId,
        },
        new()
        {
            Key = ConfigurationKeys.AmbiguousLocalTime,
            Area = SettingAreas.Time,
            Title = "Times repeated when daylight saving ends",
            Description = "What to do with a time entered in the hour repeated when daylight saving time ends. Ask makes the user choose " +
                          "the first (daylight) or second (standard) occurrence, the only choice that cannot record the wrong hour.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices(
                (AmbiguousLocalTimeModes.Ask, "Ask which was meant"),
                (AmbiguousLocalTimeModes.AssumeDaylight, "Assume the first (daylight) time"),
                (AmbiguousLocalTimeModes.AssumeStandard, "Assume the second (standard) time")),
            DefaultFor = _ => AmbiguousLocalTimeModes.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.AmbiguousLocalTime, AmbiguousLocalTimeModes.All),
        },
        new()
        {
            Key = ConfigurationKeys.NonexistentLocalTime,
            Area = SettingAreas.Time,
            Title = "Times skipped when daylight saving starts",
            Description = "What to do with a time in the hour skipped when daylight saving time starts. Reject refuses it and suggests " +
                          "the time after the gap; ShiftForward moves it forward by the length of the gap without asking.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices(
                (NonexistentLocalTimeModes.Reject, "Refuse it and suggest the time after the gap"),
                (NonexistentLocalTimeModes.ShiftForward, "Move it forward without asking")),
            DefaultFor = _ => NonexistentLocalTimeModes.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.NonexistentLocalTime, NonexistentLocalTimeModes.All),
        },
        new()
        {
            Key = ConfigurationKeys.TimeDisplayFormat,
            Area = SettingAreas.Time,
            Title = "Clock",
            Description = "Show times on a 24-hour or 12-hour clock, on screens, prints and the filing packet. The Texas citation keeps " +
                          "its AM and PM boxes, and the date-and-time entry boxes follow the browser's language settings.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((TimeDisplayFormats.Hour24, "24-hour (14:05)"), (TimeDisplayFormats.Hour12, "12-hour (2:05 PM)")),
            DefaultFor = _ => TimeDisplayFormats.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.TimeDisplayFormat, TimeDisplayFormats.All),
        },

        // ---- Numbering ----
        NumberFormat(ConfigurationKeys.IncidentFormat, "Incident number format", ConfigurationKeys.DefaultIncidentFormat),
        NumberFormat(ConfigurationKeys.ArrestFormat, "Arrest number format", ConfigurationKeys.DefaultArrestFormat),
        NumberFormat(ConfigurationKeys.CitationFormat, "Citation number format", ConfigurationKeys.DefaultCitationFormat),

        // ---- Record locks ----
        new()
        {
            Key = ConfigurationKeys.ProtectionOrderExpiringSoonDays,
            Area = SettingAreas.ProtectionOrders,
            Title = "Protection orders expiring soon (days)",
            Description = "How many days before its stated expiry date an order in effect is flagged as expiring soon on the lists and on " +
                          "name records, so the records unit can confirm an extension with the court. 0 switches the flag off.",
            Kind = SettingKind.WholeNumber,
            Minimum = 0,
            Maximum = ProtectionOrderStatusRules.MaxExpiringSoonDays,
            DefaultFor = _ => ConfigurationKeys.DefaultProtectionOrderExpiringSoonDays.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(0, ProtectionOrderStatusRules.MaxExpiringSoonDays,
                $"ProtectionOrderExpiringSoonDays must be a whole number of days between 0 and {ProtectionOrderStatusRules.MaxExpiringSoonDays}."),
            // ProtectionOrderSettings.ExpiringSoonDays: a valid whole number, otherwise the default.
            ResolveWith = (stored, _state) => ProtectionOrderSettings.ExpiringSoonDays(stored).ToString(),
        },
        new()
        {
            Key = ConfigurationKeys.WarrantFirstValidationDays,
            Area = SettingAreas.Warrants,
            Title = "First warrant validation (days)",
            Description = "How many days after a warrant is entered in the state file (or, when no entry is recorded, after it was received) " +
                          "its first validation falls due. NCIC validates wanted person records 60 to 90 days after entry; the agency's " +
                          "CJIS Systems Agency's manual governs.",
            Kind = SettingKind.WholeNumber,
            // NCIC validates on a schedule the agency may shorten and never lengthen (the CSA manual governs): sooner is stricter.
            StricterIs = Stricter.Lower,
            Minimum = WarrantValidationLimits.MinFirstDays,
            Maximum = WarrantValidationLimits.MaxFirstDays,
            DefaultFor = _ => ConfigurationKeys.DefaultWarrantFirstValidationDays.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(WarrantValidationLimits.MinFirstDays, WarrantValidationLimits.MaxFirstDays,
                $"WarrantFirstValidationDays must be a whole number of days between {WarrantValidationLimits.MinFirstDays} and {WarrantValidationLimits.MaxFirstDays}."),
            ResolveWith = (stored, _state) => WarrantSettings.FirstValidationDays(stored).ToString(),
        },
        new()
        {
            Key = ConfigurationKeys.WarrantValidationMonths,
            Area = SettingAreas.Warrants,
            Title = "Warrant validation after the first (months)",
            Description = "How many months after its last validation an active warrant falls due again. NCIC validates wanted person " +
                          "records every year; an agency may validate more often.",
            Kind = SettingKind.WholeNumber,
            // NCIC validates on a schedule the agency may shorten and never lengthen (the CSA manual governs): sooner is stricter.
            StricterIs = Stricter.Lower,
            Minimum = WarrantValidationLimits.MinMonths,
            Maximum = WarrantValidationLimits.MaxMonths,
            DefaultFor = _ => ConfigurationKeys.DefaultWarrantValidationMonths.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(WarrantValidationLimits.MinMonths, WarrantValidationLimits.MaxMonths,
                $"WarrantValidationMonths must be a whole number of months between {WarrantValidationLimits.MinMonths} and {WarrantValidationLimits.MaxMonths}."),
            ResolveWith = (stored, _state) => WarrantSettings.ValidationMonths(stored).ToString(),
        },
        new()
        {
            Key = ConfigurationKeys.SealedWarrantNotice,
            Area = SettingAreas.Warrants,
            Title = "Sealed warrants: what other readers see",
            Description = "A sealed warrant's details are seen only by users who may read sealed warrants. Restricted notice (recommended): " +
                          "anyone who may read warrants sees that a restricted warrant is on file for the person, with no offense, court " +
                          "or case details, and is told not to release them and to contact the warrants unit. Hidden: everyone else sees " +
                          "nothing of it, so an officer can release a wanted person because the file showed no warrant.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices(
                (SealedWarrantNoticeModes.RestrictedNotice, "Restricted notice"),
                (SealedWarrantNoticeModes.Hidden, "Hidden")),
            DefaultFor = _ => SealedWarrantNoticeModes.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.SealedWarrantNotice, SealedWarrantNoticeModes.All),
            // Switching to the notice would show an administrator who may not read sealed warrants which people have
            // one, and switching to Hidden removes an officer-safety notice: only a holder of the sealed-warrant
            // permission (with admin.config, the command's own) may change it (D21, D37).
            Permission = Modules.Records.Application.Abstractions.Permissions.WarrantConfidential,
        },
        new()
        {
            Key = ConfigurationKeys.LockTimeoutSeconds,
            Area = SettingAreas.RecordLocks,
            Title = "Record lock timeout (seconds)",
            Description = "How long a record stays locked in modify mode before the lock expires and someone else may edit it.",
            Kind = SettingKind.WholeNumber,
            Minimum = 60,
            Maximum = 86_400,
            DefaultFor = _ => ConfigurationKeys.DefaultLockTimeoutSeconds.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(60, 86_400, "Lock timeouts must be a whole number of seconds between 60 and 86400."),
            // LockTimeout.FromConfigValue: any positive whole number is used.
            ResolveWith = (stored, _state) => ((int)LockTimeout.FromConfigValue(stored).TotalSeconds).ToString(),
        },
        new()
        {
            Key = ConfigurationKeys.NarrativeLockTimeoutSeconds,
            Area = SettingAreas.RecordLocks,
            Title = "Narrative lock timeout (seconds)",
            Description = "How long a narrative stays locked for writing. Much longer than the record lock, so a long narrative is not timed out mid-write.",
            Kind = SettingKind.WholeNumber,
            Minimum = 60,
            Maximum = 86_400,
            DefaultFor = _ => ConfigurationKeys.DefaultNarrativeLockTimeoutSeconds.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(60, 86_400, "Lock timeouts must be a whole number of seconds between 60 and 86400."),
            // What LockTimeoutResolver gives the narrative locks: any positive whole number is used.
            ResolveWith = (stored, _state) => int.TryParse(stored, out var seconds) && seconds > 0
                ? seconds.ToString()
                : ConfigurationKeys.DefaultNarrativeLockTimeoutSeconds.ToString(),
        },
        new()
        {
            Key = ConfigurationKeys.LockTakeoverRoles,
            Area = SettingAreas.RecordLocks,
            Title = "Roles that may take over a record lock",
            Description = "Roles that may take over a record another user has locked, with a reason, for example when an officer has gone " +
                          "off shift with a report still in modify mode. Each takeover is audited. Only roles that edit records in this agency " +
                          "can be named; None turns takeover off.",
            Kind = SettingKind.ChoiceList,
            NamesRoles = true,
            AllowedValues = DefaultRoleChoices,
            DefaultFor = _ => LockTakeoverRoles.DefaultValue,
            ToCanonical = v => LockTakeoverRoles.TryParse(v, out var roles, out _) ? JoinOrNone(roles, LockTakeoverRoles.None) : v,
            Check = v => LockTakeoverRoles.TryParse(v, out _, out var error) ? null : $"LockTakeoverRoles: {error}",
            CheckForAgency = (v, ctx) =>
            {
                if (!LockTakeoverRoles.TryParse(v, out var roles, out _))
                    return null;
                if (NamedRoles.Refusal(roles, ctx.Roles, ctx.AgencyId) is { } notNamed)
                    return $"LockTakeoverRoles: {notNamed}";
                var readOnly = LockTakeoverRoles.NotEditingRecords(roles, ctx.Roles, ctx.AgencyId);
                return readOnly.Count == 0 ? null
                    : $"LockTakeoverRoles: {string.Join(", ", readOnly.Select(r => NamedRoles.InAList(ctx.Roles.NameOf(ctx.AgencyId, r))))} cannot edit records or see who holds a lock in this agency, so cannot take over a record. " +
                      "Give the role records.write and records.read on the Roles page first, or leave it out.";
            },
            // What a takeover is checked against: any parsable list, the records.write rule not applied.
            ResolveWith = (stored, _state) => stored is not null && LockTakeoverRoles.TryParse(stored, out var roles, out _)
                ? JoinOrNone(roles, LockTakeoverRoles.None)
                : LockTakeoverRoles.DefaultValue,
        },

        // ---- Incidents ----
        new()
        {
            Key = ConfigurationKeys.IncidentRequiredFields,
            Area = SettingAreas.Incidents,
            Title = "Required to open and close a report",
            Description = "What an incident report must contain before it can be opened (leave Draft) and again before it can be closed.",
            Kind = SettingKind.ChoiceList,
            AllowedValues = IncidentReportRequirements.All.Select(c => new SettingChoice(c, IncidentReportRequirements.Label(c))).ToList(),
            DefaultFor = s => string.Join(",", IncidentReportRequirements.DefaultFor(s)),
            ToCanonical = v => IncidentReportRequirements.TryParse(v, out var codes, out _) ? JoinOrNone(codes, IncidentReportRequirements.None) : v,
            Check = v => IncidentReportRequirements.TryParse(v, out _, out var error) ? null : $"IncidentRequiredFields: {error}",
            ResolveWith = (stored, state) => JoinOrNone(IncidentReportRequirements.FromSetting(stored, state), IncidentReportRequirements.None),
        },
        new()
        {
            Key = ConfigurationKeys.IncidentDuplicateWindowMinutes,
            Area = SettingAreas.Incidents,
            Title = "Possible-duplicate window (minutes)",
            Description = "How many minutes either side of an incident's time an existing incident at the same location counts as a possible " +
                          "duplicate report of the same call. 0 checks only the CFS number. It only warns; the report can still be created.",
            Kind = SettingKind.WholeNumber,
            Minimum = 0,
            Maximum = ConfigurationKeys.MaxIncidentDuplicateWindowMinutes,
            DefaultFor = _ => ConfigurationKeys.DefaultIncidentDuplicateWindowMinutes.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(0, ConfigurationKeys.MaxIncidentDuplicateWindowMinutes,
                $"IncidentDuplicateWindowMinutes must be a whole number of minutes between 0 (CFS number only) and {ConfigurationKeys.MaxIncidentDuplicateWindowMinutes}."),
        },

        // Report review and approval (roadmap 1.1, Documents/specs/1.1-report-approval.md).
        new()
        {
            Key = ConfigurationKeys.ReportApprovalRequired,
            Area = SettingAreas.Incidents,
            Title = "Reports that need approval",
            Description = "Which reports a reviewer must approve before they become part of the record. Where incident reports need " +
                          "approval, a report leaves Draft only when a reviewer approves it, and a reopened report is approved again " +
                          "before it closes. Where supplements need approval, a supplement is submitted on the incident or the case and can't change while it " +
                          "waits or once approved, and the report doesn't close while one waits. Where arrest reports need approval (off by default), a " +
                          "draft arrest is opened only by a reviewer's approval and an open one is closed or finalized only once approved; booking, " +
                          "criminal-history reporting and taking the person before a magistrate never wait for it. None turns review off.",
            Kind = SettingKind.ChoiceList,
            AllowedValues = Choices((ReportApprovalTypes.Incident, "Incident reports"),
                                    (ReportApprovalTypes.Supplement, "Supplements"),
                                    (ReportApprovalTypes.Arrest, "Arrest reports")),
            DefaultFor = _ => ReportApprovalTypes.Default,
            ToCanonical = v => string.Equals(v.Trim(), ReportApprovalTypes.None, StringComparison.OrdinalIgnoreCase)
                ? ReportApprovalTypes.None
                : ReportApprovalTypes.Parse(v) is { } types ? JoinOrNone(ReportApprovalTypes.All.Where(types.Contains), ReportApprovalTypes.None) : v,
            Check = v => v == ReportApprovalTypes.None || ReportApprovalTypes.Parse(v) is not null
                ? null
                : $"ReportApprovalRequired must be \"{ReportApprovalTypes.None}\" or a comma-separated list of: {string.Join(", ", ReportApprovalTypes.All)}.",
            // ReportApprovalTypes.FromConfigValue: the parsed list, None, or the default when unset or invalid.
            ResolveWith = (stored, _state) =>
                JoinOrNone(ReportApprovalTypes.All.Where(ReportApprovalTypes.FromConfigValue(stored).Contains), ReportApprovalTypes.None),
        },
        new()
        {
            Key = ConfigurationKeys.ReportApprovalMode,
            Area = SettingAreas.Incidents,
            Title = "Who approves a report",
            Description = "Supervisor: someone who did not write or change the report approves or returns it. SelfApproval: a reviewer " +
                          "may approve a report they wrote, recorded as a self-approval, for an agency with nobody else to approve. " +
                          "Who may review at all is the incident.approve permission (arrest.approve for arrest reports), set per role on the Roles page.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((ReportApprovalModes.Supervisor, "Someone who did not write the report"),
                                    (ReportApprovalModes.SelfApproval, "The author may approve their own report")),
            DefaultFor = _ => ReportApprovalModes.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.ReportApprovalMode, ReportApprovalModes.All),
        },
        new()
        {
            Key = ConfigurationKeys.ReportApprovalNibrsErrors,
            Area = SettingAreas.Incidents,
            Title = "NIBRS errors at approval",
            Description = "Warn: the reviewer sees the NIBRS errors the incident check finds and they are recorded with the approval. " +
                          "Block: the report can't be approved until they are fixed. They never stop a submission.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((ReportApprovalNibrsModes.Warn, "Show them to the reviewer"),
                                    (ReportApprovalNibrsModes.Block, "Refuse the approval")),
            DefaultFor = _ => ReportApprovalNibrsModes.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.ReportApprovalNibrsErrors, ReportApprovalNibrsModes.All),
        },
        new()
        {
            Key = ConfigurationKeys.ReportAmendmentMode,
            Area = SettingAreas.Incidents,
            Title = "Changes after approval",
            Description = "Changing an approved report always asks why and records who changed it, when and why, with every change " +
                          "in the audit trail. Audited: the report stays approved. Require re-approval: the first change sends it " +
                          "back for approval before it can close. The same goes for an approved arrest report, where Require re-approval sends " +
                          "an open arrest back for approval before it is closed or finalized.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((ReportAmendmentModes.Audited, "Keep it approved; the audit trail records the change"),
                                    (ReportAmendmentModes.RequiresReapproval, "Send it back for approval")),
            DefaultFor = _ => ReportAmendmentModes.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.ReportAmendmentMode, ReportAmendmentModes.All),
        },
        // Records' own check after approval (post-MVP item 14, Documents/specs/records-review.md).
        new()
        {
            Key = ConfigurationKeys.RecordsReviewFrom,
            Area = SettingAreas.Incidents,
            Title = "Records checks approved reports",
            Description = "Off, or the day Records starts checking incident reports after a supervisor approves them, written " +
                          "yyyy-MM-dd (type On to start today). Reports approved from that day are listed for Records, who mark " +
                          "each as checked or send it back to the officer with a note; the report stays approved, and state " +
                          "reporting, public copies, filing, closing and archiving never wait for the check. Reports approved " +
                          "before that day are never listed, so the day is today or later. It lists nothing unless incident " +
                          "reports need approval (\"Reports that need approval\"), since nothing is approved without it. Who may " +
                          "check is the incident.records-check permission, set per role on the Roles page.",
            Kind = SettingKind.Structured,
            DefaultFor = _ => ConfigurationKeys.DefaultRecordsReviewFrom,
            ToCanonical = Incidents.RecordsChecks.RecordsReviewSetting.Canonical,
            Check = Incidents.RecordsChecks.RecordsReviewSetting.Check,
            ResolveWith = (stored, _state) => Incidents.RecordsChecks.RecordsReviewSetting.Resolve(stored),
            // The day this agency began: another agency's file never switches the check on here, or moves its day.
            IdentifiesAgency = true,
        },
        // Supplements from the incident screen (post-MVP item 3, Documents/specs/supplements-from-the-incident.md).
        new()
        {
            Key = ConfigurationKeys.SupplementWriting,
            Area = SettingAreas.Incidents,
            Title = "Who may write a supplement",
            Description = "A supplement adds to a report once it is opened, on the incident or the case, and is the only way to add " +
                          "to a closed report. Case: only the case's primary investigator or a case supervisor, while the case is open. " +
                          "Involved: also anyone who may edit the report, and the officers named on it, " +
                          "such as the backup officer. Report writers: also anyone who writes reports and can see this one. Nobody " +
                          "writes on a report they can't see, and a writer changes only their own supplements.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((SupplementWriters.Case, "Those working the report's case"),
                                    (SupplementWriters.Involved, "Also those who may edit it and the officers on it"),
                                    (SupplementWriters.ReportWriters, "Also anyone who writes reports and can see it")),
            DefaultFor = _ => SupplementWriters.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.SupplementWriting, SupplementWriters.All),
        },
        new()
        {
            Key = ConfigurationKeys.OwnNarrativeTemplates,
            Area = SettingAreas.Incidents,
            Title = "People's own narrative templates",
            Description = "Whether people who write reports may keep templates of their own, which only they are offered, beside the ones the " +
                          "agency, its region and their role give them. Off: those they already have are kept for them, and nobody is offered them.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((AttachmentSettingValues.On, "On: people may keep their own"), (AttachmentSettingValues.Off, "Off: only the templates they are given")),
            DefaultFor = _ => ConfigurationKeys.DefaultOwnNarrativeTemplates,
            ToCanonical = v => AttachmentSettingValues.ParseOnOff(v) ?? v.Trim(),
            Check = ChoiceCheck(ConfigurationKeys.OwnNarrativeTemplates, [AttachmentSettingValues.On, AttachmentSettingValues.Off]),
        },

        new()
        {
            Key = ConfigurationKeys.FamilyViolenceLethality,
            Area = SettingAreas.Incidents,
            Title = "Lethality assessment in the family violence section",
            Description = "On: the family violence section asks for the result of a lethality assessment of each victim, and points out one that " +
                          "is not recorded. Off: it is not asked, and those already recorded are kept. It is never required to submit a report.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((AttachmentSettingValues.On, "On: ask for each victim"), (AttachmentSettingValues.Off, "Off: not asked for")),
            DefaultFor = _ => ConfigurationKeys.DefaultFamilyViolenceLethality,
            ToCanonical = v => AttachmentSettingValues.ParseOnOff(v) ?? v.Trim(),
            Check = ChoiceCheck(ConfigurationKeys.FamilyViolenceLethality, [AttachmentSettingValues.On, AttachmentSettingValues.Off]),
        },

        new()
        {
            Key = ConfigurationKeys.MustCloseAllArrests,
            Area = SettingAreas.Incidents,
            Title = "Arrests closed before the incident",
            Description = "On: an arrest closes only when it is marked final, and an incident closes only when every arrest linked to it is " +
                          "closed. Off: neither is asked for. A forced close goes past it either way.",
            Kind = SettingKind.Choice,
            Layers = SettingLayers.Region | SettingLayers.Agency,
            AllowedValues = Choices((AttachmentSettingValues.On, "On: close the arrests first"), (AttachmentSettingValues.Off, "Off: not asked for")),
            DefaultFor = _ => ConfigurationKeys.DefaultMustCloseAllArrests,
            ToCanonical = v => AttachmentSettingValues.ParseOnOff(v) ?? v.Trim(),
            Check = ChoiceCheck(ConfigurationKeys.MustCloseAllArrests, [AttachmentSettingValues.On, AttachmentSettingValues.Off]),
        },

        // ---- Arrests (post-MVP item 5, Documents/specs/arrest-to-court.md) ----
        // The probable cause affidavit's closing words (post-MVP item 12, PR 2, Documents/specs/narrative-kinds.md).
        new()
        {
            Key = ConfigurationKeys.AffidavitForm,
            Area = SettingAreas.Arrests,
            Title = "How a probable cause affidavit ends",
            Description = "Oath: the affidavit prints a line for the person who gives the oath (\"Sworn to and subscribed before me\"). " +
                          "Declaration: it prints the officer's declaration under penalty of perjury instead, with no oath line, and the " +
                          "officer may still choose the oath for one document. Ask your magistrates and your prosecutor before choosing the " +
                          "declaration: no Texas ruling was found on an unsworn declaration as an officer's probable cause affidavit, and the justice courts' training center says " +
                          "the affidavit must be sworn. The wording is the one for an employee of a state agency, a city or a county.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((AffidavitForms.Oath, "Oath: sworn before somebody who may give one"),
                                    (AffidavitForms.Declaration, "Declaration under penalty of perjury")),
            // Where the state has no declaration there is nothing to choose: every affidavit ends with the oath.
            DefaultFor = s => s.Affidavit.HasDeclarationForm ? AffidavitForms.Oath : null,
            AppliesIn = s => s.Affidavit.HasDeclarationForm,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.AffidavitForm, AffidavitForms.All),
            LegalBasisFor = s => s.Affidavit.DeclarationLaw is { } law
                ? $"An unsworn declaration under penalty of perjury may be used in place of an affidavit ({law}), except for an oath that must be taken before a specified official other than a notary."
                : null,
        },
        new()
        {
            Key = ConfigurationKeys.AffidavitAddedLine,
            Area = SettingAreas.Arrests,
            Title = "A line your agency adds to its probable cause affidavits",
            Description = "Printed after the statement and above the officer's signature, so the officer swears to it with the rest. It adds " +
                          "to the wording and takes nothing out. A print made before a change must be made again before it can be marked as sworn. " +
                          $"Have your agency's attorney read the wording. At most {ConfigurationKeys.MaxAffidavitAddedLineLength} characters.",
            Kind = SettingKind.Text,
            MaxLength = ConfigurationKeys.MaxAffidavitAddedLineLength,
            UnsetMeans = "Nothing is added",
            DefaultFor = _ => null,
            ToCanonical = Trim,
            Check = v => !string.IsNullOrWhiteSpace(v) && v.Trim().Length <= ConfigurationKeys.MaxAffidavitAddedLineLength ? null
                : $"AffidavitAddedLine is the agency's own line on a probable cause affidavit, from 1 to {ConfigurationKeys.MaxAffidavitAddedLineLength} characters. Reset the setting to add nothing.",
            FixedWordsFor = s => [.. s.Affidavit.Wording.Select(w => new SettingWords(w.Where, w.Text, w.Law))],
        },
        new()
        {
            Key = ConfigurationKeys.ArrestReportDays,
            Area = SettingAreas.Arrests,
            Title = "Days to report an arrest to the state",
            Description = "How many days after an arrest its report is due at the state's criminal history file. The arrests list and the " +
                          "arrest's page then show which arrests still lack the state's tracking number, and when it is due. It is asked of an " +
                          "arrest for a felony or a misdemeanor, but of a Class C misdemeanor only when it involves family violence. Not set: " +
                          "no arrest is shown as lacking one.",
            Kind = SettingKind.WholeNumber,
            // Reported sooner than the law asks is stricter; later is not offered.
            StricterIs = Stricter.Lower,
            Minimum = ConfigurationKeys.MinArrestReportDays,
            Maximum = ConfigurationKeys.MaxArrestReportDays,
            DefaultFor = s => s.ArrestReportDays?.ToString(),
            UnsetMeans = "Not set: no arrest is shown as lacking a state tracking number.",
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(ConfigurationKeys.MinArrestReportDays, ConfigurationKeys.MaxArrestReportDays,
                $"ArrestReportDays must be a whole number of days between {ConfigurationKeys.MinArrestReportDays} and {ConfigurationKeys.MaxArrestReportDays}."),
            CheckForAgency = (v, ctx) => ctx.State.ArrestReportDays is { } most && int.TryParse(v.Trim(), out var days) && days > most
                ? $"ArrestReportDays must be at most {most} for an agency in {ctx.State.Name}" +
                  (ctx.State.ArrestReportAuthority is { } law ? $" ({law})." : ".")
                : null,
            LegalBasisFor = s => s.ArrestReportAuthority is { } law
                ? $"The arresting agency reports the arrest within {s.ArrestReportDays} days after it ({law})."
                : null,
            // A longer time stored before the agency was in a state that sets one is read as the state's.
            ResolveWith = (stored, s) =>
                stored is not null && IsWhole(stored, ConfigurationKeys.MinArrestReportDays, ConfigurationKeys.MaxArrestReportDays, out var days)
                    ? Math.Min(days, s.ArrestReportDays ?? days).ToString()
                    : s.ArrestReportDays?.ToString(),
        },
        ArrestLimitHours(
            ConfigurationKeys.ArrestMagistrateHours, "Hours to see a magistrate",
            "How many hours after an arrest a magistrate must have seen the person. The arrest's page shows the time left, and the arrests " +
            "list finds those due and those past it.",
            "Not set: the arrest's page shows only the hours since the arrest.",
            s => s.ArrestMagistrateHours, s => s.ArrestMagistrateAuthority,
            hours => $"A person arrested is taken before a magistrate within {hours} hours after the arrest"),
        ArrestLimitHours(
            ConfigurationKeys.ArrestMisdemeanorReleaseHours, "Hours to release without probable cause: misdemeanor",
            "How many hours after an arrest without a warrant a person held for a misdemeanor must be released when no magistrate has found " +
            "probable cause. An arrest with no charge recorded yet counts as one.",
            "Not set: no release limit is shown for a misdemeanor.",
            s => s.ArrestMisdemeanorReleaseHours, s => s.ArrestMisdemeanorReleaseAuthority,
            hours => $"A person arrested for a misdemeanor without a warrant is released on bond by the {hours}th hour when no magistrate has found probable cause"),
        ArrestLimitHours(
            ConfigurationKeys.ArrestFelonyReleaseHours, "Hours to release without probable cause: felony",
            "How many hours after an arrest without a warrant a person held for a felony must be released when no magistrate has found " +
            "probable cause. An arrest with no charge recorded yet is held to the misdemeanor's limit instead.",
            "Not set: no release limit is shown for a felony.",
            s => s.ArrestFelonyReleaseHours, s => s.ArrestFelonyReleaseAuthority,
            hours => $"A person arrested for a felony without a warrant is released on bond by the {hours}th hour when no magistrate has found probable cause"),
        ArrestWarningHours(
            ConfigurationKeys.ArrestMagistrateWarningHours, "Warn before the magistrate limit (hours)",
            "How many hours before the limit for seeing a magistrate an arrest is shown as due. 0 shows none as due before it is past the limit.",
            ConfigurationKeys.DefaultArrestMagistrateWarningHours),
        ArrestWarningHours(
            ConfigurationKeys.ArrestReleaseWarningHours, "Warn before a release limit (hours)",
            "How many hours before a release limit an arrest is shown as due. 0 shows none as due before it is past the limit.",
            ConfigurationKeys.DefaultArrestReleaseWarningHours),
        new()
        {
            Key = ConfigurationKeys.ArrestWarrantTypes,
            Area = SettingAreas.Arrests,
            Title = "Arrest types made on a warrant",
            Description = "The values of the agency's arrest types that are made on a warrant, separated by semicolons. The limits on " +
                          "holding a person without a finding of probable cause are for the other types.",
            Kind = SettingKind.Structured,
            DefaultFor = _ => ArrestWarrantTypes.Default,
            ToCanonical = ArrestWarrantTypes.Canonical,
            Check = v => ArrestWarrantTypes.Problem(v) is { } problem ? $"ArrestWarrantTypes: {problem}" : null,
        },
        // A juvenile's custody (post-MVP item 6, Documents/specs/juvenile-custody.md).
        ArrestLimitHours(
            ConfigurationKeys.JuvenileProcessingHours, "Juveniles: hours in the processing office",
            "The most hours a juvenile may be in a juvenile processing office. The arrest's page shows the time left, and the arrests list " +
            "finds those near the limit and those past it.",
            "Not set: the arrest's page shows only the hours since the juvenile was brought there.",
            s => s.JuvenileProcessingHours, s => s.JuvenileProcessingAuthority,
            hours => $"A child may not be detained in a juvenile processing office for longer than {hours} hours"),
        ArrestWarningHours(
            ConfigurationKeys.JuvenileProcessingWarningHours, "Juveniles: warn before the processing office limit (hours)",
            "How many hours before the limit for the processing office a juvenile is shown as due out. 0 shows none as due before they are " +
            "past the limit.",
            ConfigurationKeys.DefaultJuvenileProcessingWarningHours),
        ArrestWholeNumber(
            ConfigurationKeys.JuvenileParentNoticeHours, "Juveniles: hours to tell a parent",
            "How many hours after a juvenile is taken into custody a parent, a guardian or the adult they live with should have been told. " +
            "After it, the arrest is shown as needing someone. This is the agency's own time: the law of a state may say only that they are " +
            "told promptly.",
            "hours", ConfigurationKeys.DefaultJuvenileParentNoticeHours, ConfigurationKeys.MinJuvenileParentNoticeHours, ConfigurationKeys.MaxJuvenileParentNoticeHours),
        ArrestLimit(
            ConfigurationKeys.JuvenileReferralDays, "Juveniles: days to refer the case",
            "How many days after a juvenile is taken into custody their case must be referred to juvenile court, or handled in another way " +
            "the law allows. The arrest's page and the arrests list show the cases that wait. Nothing is deleted when the day passes.",
            "Not set: no referral day is shown.",
            "days", ConfigurationKeys.MinJuvenileReferralDays, ConfigurationKeys.MaxJuvenileReferralDays,
            s => s.JuvenileReferralDays, s => s.JuvenileReferralAuthority,
            days => $"What the agency holds about a child's custody is destroyed unless they are referred to juvenile court by the {days}th day after it, " +
                    "or the agency handled the case itself or through a first offender program"),
        ArrestWholeNumber(
            ConfigurationKeys.JuvenileReferralWarningDays, "Juveniles: warn before the referral day (days)",
            "How many days before the last day to refer a juvenile's case it is shown as due. 0 shows it on the last day only.",
            "days", ConfigurationKeys.DefaultJuvenileReferralWarningDays, ConfigurationKeys.MinJuvenileReferralWarningDays, ConfigurationKeys.MaxJuvenileReferralWarningDays),
        // ---- Names ----
        new()
        {
            Key = ConfigurationKeys.NameDuplicateIdentifierMatch,
            Area = SettingAreas.Names,
            Title = "New person with a matching identifier",
            Description = "What creating a person does when an existing person holds the same FBI number, SID, or driver license number " +
                          "and state, and the name matches too. Block refuses and offers the existing record; RequireReason lets the user " +
                          "create anyway with a reason, which is audited.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((NameDuplicateIdentifierModes.Block, "Refuse and offer the existing record"),
                                    (NameDuplicateIdentifierModes.RequireReason, "Allow with an audited reason")),
            DefaultFor = _ => NameDuplicateIdentifierModes.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.NameDuplicateIdentifierMatch, NameDuplicateIdentifierModes.All),
        },
        new()
        {
            Key = ConfigurationKeys.NameDuplicateStrongMatch,
            Area = SettingAreas.Names,
            Title = "New name that strongly matches an existing one",
            Description = "What creating or changing a name does when an existing name is a strong match no identifier settles, such as the " +
                          "same names and date of birth, or an organization's name at the same premises. Confirm saves once the user confirms " +
                          "a different person or organization; RequireReason also asks why. The confirmation is audited either way.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((NameDuplicateStrongMatchModes.Confirm, "Confirm it is a different person or organization"),
                                    (NameDuplicateStrongMatchModes.RequireReason, "Confirm and give a reason")),
            DefaultFor = _ => NameDuplicateStrongMatchModes.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.NameDuplicateStrongMatch, NameDuplicateStrongMatchModes.All),
        },
        new()
        {
            Key = ConfigurationKeys.OrganizationRequiredFields,
            Area = SettingAreas.Names,
            Title = "Required for a new organization",
            Description = "What a new organization must carry when it is created from the organization screens or an API client that asks " +
                          "for the check: its type, its premises (the address where it operates) or a phone number. A later save is " +
                          "refused only for clearing a required type, never for a field it did not touch.",
            Kind = SettingKind.ChoiceList,
            AllowedValues = OrganizationRequiredFields.All.Select(c => new SettingChoice(c, OrganizationRequiredFields.Label(c))).ToList(),
            DefaultFor = _ => OrganizationRequiredFields.DefaultValue,
            ToCanonical = v => OrganizationRequiredFields.TryParse(v, out var codes, out _) ? JoinOrNone(codes, OrganizationRequiredFields.None) : v,
            Check = v => OrganizationRequiredFields.TryParse(v, out _, out var error) ? null : $"OrganizationRequiredFields: {error}",
            ResolveWith = (stored, _state) => JoinOrNone(OrganizationRequiredFields.FromSetting(stored), OrganizationRequiredFields.None),
        },
        new()
        {
            Key = ConfigurationKeys.OrganizationContactReviewMonths,
            Area = SettingAreas.Names,
            Title = "Organization contacts due for review (months)",
            Description = "How many months after it was last confirmed (or recorded, when never confirmed) an organization's key holder, " +
                          "emergency contact or other contact is marked due for review on the organization and on its location. A due " +
                          "contact is still shown: a stale key holder is still the best lead. 0 marks none.",
            Kind = SettingKind.WholeNumber,
            Minimum = 0,
            Maximum = ConfigurationKeys.MaxOrganizationContactReviewMonths,
            DefaultFor = _ => ConfigurationKeys.DefaultOrganizationContactReviewMonths.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(0, ConfigurationKeys.MaxOrganizationContactReviewMonths,
                $"OrganizationContactReviewMonths must be a whole number of months between 0 and {ConfigurationKeys.MaxOrganizationContactReviewMonths}."),
        },

        new()
        {
            Key = ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier,
            Area = SettingAreas.Names,
            Title = "Link a new person with a matching FBI number",
            Description = "On: a new person whose FBI number exactly matches one existing person is linked to that person instead of being " +
                          "created again, unless the surname, date of birth or sex differs. Off: a person decides each link. The agencies " +
                          "of a region share one name index, so the region decides for all of them.",
            Kind = SettingKind.Choice,
            Layers = SettingLayers.Region,
            AllowedValues = Choices((AttachmentSettingValues.On, "On: link it to the existing person"), (AttachmentSettingValues.Off, "Off: a person decides")),
            DefaultFor = _ => ConfigurationKeys.DefaultAutoLinkNamesOnDefinitiveIdentifier,
            ToCanonical = v => AttachmentSettingValues.ParseOnOff(v) ?? v.Trim(),
            Check = ChoiceCheck(ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, [AttachmentSettingValues.On, AttachmentSettingValues.Off]),
        },

        // ---- Locations (1.12) ----
        new()
        {
            Key = ConfigurationKeys.LocationRequiredFields,
            Area = SettingAreas.Locations,
            Title = "Required for a location",
            Description = "What a location must carry beyond what its kind needs: a ZIP code, a county or coordinates. It is asked of a new " +
                          "location whose kind is given, and of a save that changes the kind or where the location is, except a location " +
                          "that is a point on the map and nothing else. A save that only adds a name or a comment is never refused, nor is a " +
                          "scanned licence's address or a form that cannot show the fields. Until the location form shows them, only an API " +
                          "client is asked.",
            Kind = SettingKind.ChoiceList,
            // The agencies of a region share one location index, so the region may say what it needs.
            Layers = SettingLayers.Region | SettingLayers.Agency,
            AllowedValues = LocationRequiredFields.All.Select(c => new SettingChoice(c, LocationRequiredFields.Label(c))).ToList(),
            DefaultFor = _ => LocationRequiredFields.DefaultValue,
            ToCanonical = v => LocationRequiredFields.TryParse(v, out var codes, out _) ? JoinOrNone(codes, LocationRequiredFields.None) : v,
            Check = v => LocationRequiredFields.TryParse(v, out _, out var error) ? null : $"LocationRequiredFields: {error}",
            ResolveWith = (stored, _state) => JoinOrNone(LocationRequiredFields.FromSetting(stored), LocationRequiredFields.None),
        },
        new()
        {
            Key = ConfigurationKeys.LocationDuplicateOnCreate,
            Area = SettingAreas.Locations,
            Title = "New location matching an existing one",
            Description = "What saving a new location does when the index already has one with the same address and unit, the same two streets, " +
                          "or, for a named place, the same name in the same city. Confirm saves once the user has said that it is a different " +
                          "place; Advise saves, and the matches are only shown. It is asked of a changed address too. Two units of one " +
                          "building are never the same place, and a scanned license's address uses the location that is there. Until the " +
                          "location form can ask, only an API client that says it can is stopped.",
            Kind = SettingKind.Choice,
            // The agencies of a region share one location index, so the region may say it for them.
            Layers = SettingLayers.Region | SettingLayers.Agency,
            AllowedValues = Choices((LocationDuplicateOnCreateModes.Advise, "Save and only show the matches"),
                                    (LocationDuplicateOnCreateModes.Confirm, "Save once each match is confirmed as a different place")),
            DefaultFor = _ => LocationDuplicateOnCreateModes.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.LocationDuplicateOnCreate, LocationDuplicateOnCreateModes.All),
        },
        // The hazard notes on a place are the writing agency's own, so each says for itself how long one holds and who sees it.
        new()
        {
            Key = ConfigurationKeys.PremiseNoteReviewMonths,
            Area = SettingAreas.Locations,
            Title = "Hazard notes due for review (months)",
            Description = "How many months after a hazard note on a place (a dog, a gate code) is written, or last reviewed, somebody has to say " +
                          "that it still holds. A change counts from the next review on: the notes there are keep the day they have.",
            Kind = SettingKind.WholeNumber,
            Minimum = 1,
            Maximum = ConfigurationKeys.MaxPremiseNoteReviewMonths,
            DefaultFor = _ => ConfigurationKeys.DefaultPremiseNoteReviewMonths.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(1, ConfigurationKeys.MaxPremiseNoteReviewMonths,
                $"PremiseNoteReviewMonths must be a whole number of months between 1 and {ConfigurationKeys.MaxPremiseNoteReviewMonths}."),
        },
        new()
        {
            Key = ConfigurationKeys.PremiseNoteLapseDays,
            Area = SettingAreas.Locations,
            Title = "Hazard notes shown after their review day (days)",
            Description = "How many days after its review day a hazard note that nobody reviewed is still shown, marked as due for review. Then it goes " +
                          "out of view, so officers do not rely on what may no longer hold. It is kept, and is shown again once it is " +
                          "reviewed. 0 takes it out of view on the review day.",
            Kind = SettingKind.WholeNumber,
            Minimum = 0,
            Maximum = ConfigurationKeys.MaxPremiseNoteLapseDays,
            DefaultFor = _ => ConfigurationKeys.DefaultPremiseNoteLapseDays.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(0, ConfigurationKeys.MaxPremiseNoteLapseDays,
                $"PremiseNoteLapseDays must be a whole number of days between 0 and {ConfigurationKeys.MaxPremiseNoteLapseDays}."),
        },
        new()
        {
            Key = ConfigurationKeys.PremiseNotesSharedInJurisdiction,
            Area = SettingAreas.Locations,
            Title = "Hazard notes other agencies see",
            Description = "Whether the other agencies in the jurisdiction see this agency's hazard notes on the places they share: the kind of hazard, " +
                          "the remarks, the review day and this agency's name, and never who wrote the note or the report it was learned from. One learned from " +
                          "a report that a court sealed or removed is kept back. Off by default: a note can hold a gate code, or what one " +
                          "agency thinks of a household.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((AttachmentSettingValues.On, "On: the other agencies see them"), (AttachmentSettingValues.Off, "Off: this agency alone")),
            DefaultFor = _ => AttachmentSettingValues.Off,
            ToCanonical = v => AttachmentSettingValues.ParseOnOff(v) ?? v.Trim(),
            Check = ChoiceCheck(ConfigurationKeys.PremiseNotesSharedInJurisdiction, [AttachmentSettingValues.On, AttachmentSettingValues.Off]),
        },

        // ---- Property (1.10) ----
        new()
        {
            Key = ConfigurationKeys.PropertyDuplicateMatch,
            Area = SettingAreas.Property,
            Title = "New property item matching an existing one",
            Description = "What creating a property item does when an existing item in the jurisdiction is a strong match on serial number or " +
                          "owner-applied number. Advise creates it and lists the matches; Confirm creates once the user has reviewed them; " +
                          "RequireReason also asks why. Creating past a match is audited.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((PropertyDuplicateMatchModes.Advise, "Create and list the matches"),
                                    (PropertyDuplicateMatchModes.Confirm, "Create once the matches are reviewed"),
                                    (PropertyDuplicateMatchModes.RequireReason, "Review the matches and give a reason")),
            DefaultFor = _ => PropertyDuplicateMatchModes.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.PropertyDuplicateMatch, PropertyDuplicateMatchModes.All),
        },
        new()
        {
            Key = ConfigurationKeys.PropertyStolenNotice,
            Area = SettingAreas.Property,
            Title = "Tell other agencies about this agency's thefts",
            Description = "Whether other agencies in the jurisdiction, viewing a shared property item or a match to it, see that this agency " +
                          "reported it stolen. AgencyName shows this agency's name until it records the recovery; never the report, its " +
                          "number, date, owner, value or remarks. None tells them nothing.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((PropertyStolenNoticeModes.None, "Tell them nothing"),
                                    (PropertyStolenNoticeModes.AgencyName, "Show this agency's name on the item")),
            DefaultFor = _ => PropertyStolenNoticeModes.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.PropertyStolenNotice, PropertyStolenNoticeModes.All),
        },

        // ---- Property and evidence (1.11, D27) ----
        new()
        {
            Key = ConfigurationKeys.EvidenceTagSource,
            Area = SettingAreas.Evidence,
            Title = "Evidence tag numbers",
            Description = "Where an evidence item's tag number comes from. Generated numbers each item from the tag format below; " +
                          "PrePrinted takes the number printed on the agency's pre-numbered tamper-evident bag, typed or scanned (4 to 30 " +
                          "letters, digits and dashes). Either way a tag is never reused or changed.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((EvidenceTagSources.Generated, "Generated from the tag format"),
                                    (EvidenceTagSources.PrePrinted, "The number on a pre-numbered bag")),
            DefaultFor = _ => EvidenceTagSources.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.EvidenceTagSource, EvidenceTagSources.All),
        },
        new()
        {
            Key = ConfigurationKeys.EvidenceTagFormat,
            Area = SettingAreas.Evidence,
            Title = "Evidence tag format",
            Description = "How a generated tag number is written: yyyy or yy is the year, mm the month, dd the day, and one run of x the " +
                          "sequence, zero-padded to its length; the sequence restarts every year. Otherwise only capital letters, digits " +
                          "and dashes, 4 to 30 characters, so a tag prints on a label and travels in a link. Existing tags never change.",
            Kind = SettingKind.NumberFormat,
            DefaultFor = _ => ConfigurationKeys.DefaultEvidenceTagFormat,
            ToCanonical = Trim,
            Check = v => EvidenceTags.FormatProblem(v) is { } problem ? $"{ConfigurationKeys.EvidenceTagFormat}: {problem}" : null,
            // The tag generator uses a stored format that passes the check, and the default otherwise (EvidenceTags.FormatFromSetting).
            ResolveWith = (stored, _state) => EvidenceTags.FormatFromSetting(stored),
        },
        new()
        {
            Key = ConfigurationKeys.EvidenceBarcodeSymbology,
            Area = SettingAreas.Evidence,
            Title = "Evidence label barcode",
            Description = "The barcode on evidence and storage location labels. Code 128 is read by every barcode scanner; a QR code is " +
                          "smaller and needs a scanner that reads two-dimensional codes. Either way it says only the tag, or LOC: and the " +
                          "location's code. Labels already printed keep the barcode they have.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((EvidenceBarcodeSymbologies.Code128, "Code 128 bars"),
                                    (EvidenceBarcodeSymbologies.QrCode, "QR code")),
            DefaultFor = _ => EvidenceBarcodeSymbologies.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.EvidenceBarcodeSymbology, EvidenceBarcodeSymbologies.All),
        },
        new()
        {
            Key = ConfigurationKeys.EvidenceLabelSize,
            Area = SettingAreas.Evidence,
            Title = "Evidence label size",
            Description = "The label stock evidence and storage location labels print on: one label a page for a label printer, or a letter " +
                          "sheet of 30 for an office printer. On a small label or a sheet, Code 128 bars for more than 20 characters are too " +
                          "fine for many label printers: use a larger label or a QR code for long tags.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((EvidenceLabelSizes.Small, "Small, 2.25 by 1.25 inches"),
                                    (EvidenceLabelSizes.Medium, "Medium, 4 by 2 inches"),
                                    (EvidenceLabelSizes.Large, "Large, 4 by 6 inches"),
                                    (EvidenceLabelSizes.Sheet, "Letter sheet of 30, 2.625 by 1 inches")),
            DefaultFor = _ => EvidenceLabelSizes.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.EvidenceLabelSize, EvidenceLabelSizes.All),
        },
        new()
        {
            Key = ConfigurationKeys.EvidenceIntakeWitness,
            Area = SettingAreas.Evidence,
            Title = "Witnessed intake",
            Description = "The retention classes whose submission into evidence names a second person present, who confirms it in " +
                          "their own session before a custodian accepts the item. Two-person counts of currency and drugs are common " +
                          "policy. A class added is witnessed at once; one taken out is witnessed for 30 more days. Needs " +
                          "evidence.manage as well.",
            Kind = SettingKind.ChoiceList,
            AllowedValues = EvidenceRetentionClasses.All.Select(c => new SettingChoice(c, EvidenceRetentionClasses.Label(c))).ToList(),
            DefaultFor = _ => EvidenceIntakeWitness.DefaultValue,
            ToCanonical = v => EvidenceRetentionClasses.TryParseList(v, out var codes, out _) ? JoinOrNone(codes, EvidenceRetentionClasses.None) : v,
            Check = v => EvidenceRetentionClasses.TryParseList(v, out _, out var error) ? null : $"{ConfigurationKeys.EvidenceIntakeWitness}: {error}",
            ResolveWith = (stored, _state) => JoinOrNone(EvidenceIntakeWitness.FromSetting(stored), EvidenceRetentionClasses.None),
            Loosening = new(ConfigurationKeys.EvidenceIntakeWitnessPending, (from, to, _settings) => JoinOrNone(
                EvidenceIntakeWitness.WhileLooseningWaits(EvidenceIntakeWitness.FromSetting(from), EvidenceIntakeWitness.FromSetting(to)),
                EvidenceRetentionClasses.None)),
            Permission = Abstractions.Permissions.EvidenceManage,
        },
        new()
        {
            Key = ConfigurationKeys.EvidenceCategoryClasses,
            Area = SettingAreas.Evidence,
            Title = "Retention class of each evidence category",
            Description = "The retention class of each value of the EvidenceCategory picklist, as Category=Class pairs separated by " +
                          "commas; a category not listed is General. The class decides an item's intake witness, retention and legal " +
                          "floors; an item's own facts (a firearm, drugs) can raise it whatever its category says. A category that " +
                          "leaves a class, or joins one that could free its items sooner or take some in without the second person, does " +
                          "so 30 days after the change; any other change applies at once. Where the state's law keeps a class, the starter " +
                          "categories in it stay there. Needs evidence.manage as well.",
            Kind = SettingKind.Structured,
            AllowedValues = EvidenceRetentionClasses.All.Select(c => new SettingChoice(c, EvidenceRetentionClasses.Label(c))).ToList(),
            DefaultFor = _ => EvidenceCategoryClasses.DefaultValue,
            ToCanonical = v => EvidenceCategoryClasses.TryParse(v, out var mapping, out _) ? EvidenceCategoryClasses.Write(mapping) : v,
            Check = v => EvidenceCategoryClasses.TryParse(v, out _, out var error) ? null : $"{ConfigurationKeys.EvidenceCategoryClasses}: {error}",
            CheckForAgency = (v, context) =>
                EvidenceCategoryClasses.UnderAFloor(EvidenceCategoryClasses.FromSetting(v), context.State.EvidenceRetentionFloors) is { Count: > 0 } under
                    ? $"{ConfigurationKeys.EvidenceCategoryClasses}: in {context.State.Name}, "
                      + string.Join("; ", under.GroupBy(u => u.Floor).Select(g => $"{string.Join(" and ", g.Select(u => u.Category))} stay{(g.Count() == 1 ? "s" : "")} in the class {g.Key.RetentionClass}: {g.Key.Text}"))
                      + "."
                    : null,
            LegalBasisFor = state => state.EvidenceRetentionFloors.Count == 0
                ? null
                : $"In {state.Name}, {string.Join("; ", state.EvidenceRetentionFloors.Select(f => f.Text))}.",
            // As for the rules below; a former state's floors are added to both while they last (AgencySettings.EvidenceFloors).
            ResolveWith = (stored, state) => EvidenceCategoryClasses.Write(
                EvidenceCategoryClasses.AtLeast(EvidenceCategoryClasses.FromSetting(stored), state.EvidenceRetentionFloors)),
            Loosening = new(ConfigurationKeys.EvidenceCategoryClassesPending, (from, to, settings) => EvidenceCategoryClasses.Write(
                EvidenceCategoryClasses.WhileLooseningWaits(
                    EvidenceCategoryClasses.FromSetting(from), EvidenceCategoryClasses.FromSetting(to),
                    SettingWaits.NowAndLater(settings, ConfigurationKeys.EvidenceRetentionRules).Select(EvidenceRetentionRules.FromSetting).ToList(),
                    SettingWaits.NowAndLater(settings, ConfigurationKeys.EvidenceIntakeWitness).Select(EvidenceIntakeWitness.FromSetting).ToList()))),
            Permission = Abstractions.Permissions.EvidenceManage,
        },
        new()
        {
            Key = ConfigurationKeys.EvidenceRetentionRules,
            Area = SettingAreas.Evidence,
            Title = "How long evidence is kept",
            Description = "When an item may be looked at for disposal, as Name=Rule pairs separated by commas: one for each retention class, " +
                          "for items held as evidence, and one each for FoundProperty, Safekeeping and ForDestruction, for items held for " +
                          "those reasons. Intake:n counts n days from the day the item was taken in; ReportClosed:n from the day the last of " +
                          "its reports, their cases and their prosecutions ended; OnSignOff waits for the prosecutor. A name left out has its " +
                          "default. An item on hold is never eligible, and nothing is disposed of by the passing of time alone. A stricter " +
                          "rule applies at once; a looser one, or one that counts from something else, 30 days after the change. Needs " +
                          "evidence.manage as well.",
            Kind = SettingKind.Structured,
            AllowedValues = EvidenceRetentionRules.Names.Select(n => new SettingChoice(n, EvidenceRetentionRules.Label(n))).ToList(),
            DefaultFor = _ => EvidenceRetentionRules.DefaultValue,
            ToCanonical = v => EvidenceRetentionRules.TryParse(v, out var rules, out _) ? EvidenceRetentionRules.Write(rules) : v,
            Check = v => EvidenceRetentionRules.TryParse(v, out _, out var error) ? null : $"{ConfigurationKeys.EvidenceRetentionRules}: {error}",
            CheckForAgency = (v, context) =>
                EvidenceRetentionRules.FromSetting(v) is var rules
                && context.State.EvidenceRetentionFloors.Where(f => !f.Allows(rules[f.RetentionClass])).Select(f => f.Text).ToList() is { Count: > 0 } under
                    ? $"{ConfigurationKeys.EvidenceRetentionRules}: in {context.State.Name}, {string.Join("; ", under)}."
                    : null,
            LegalBasisFor = state => state.EvidenceRetentionFloors.Count == 0
                ? null
                : $"In {state.Name}, {string.Join("; ", state.EvidenceRetentionFloors.Select(f => f.Text))}.",
            // A value stored in another state never goes under this one's floors.
            ResolveWith = (stored, state) => EvidenceRetentionRules.Write(
                EvidenceRetentionRules.AtLeast(EvidenceRetentionRules.FromSetting(stored), state.EvidenceRetentionFloors)),
            Loosening = new(ConfigurationKeys.EvidenceRetentionRulesPending, (from, to, _settings) => EvidenceRetentionRules.Write(
                EvidenceRetentionRules.WhileLooseningWaits(EvidenceRetentionRules.FromSetting(from), EvidenceRetentionRules.FromSetting(to)))),
            Permission = Abstractions.Permissions.EvidenceManage,
        },
        new()
        {
            Key = ConfigurationKeys.EvidenceDispositionSignOffs,
            Area = SettingAreas.Evidence,
            Title = "Sign-offs before evidence is disposed of",
            Description = "Who signs off each item that is or ever was held as evidence before its disposal can be approved: the case officer, " +
                          "in their own session, and the prosecutor, by the document they sent. Someone who had no part in the item always " +
                          "approves it as well. The prosecutor is still asked where the item is held for an open report or a prosecution, where " +
                          "its retention rule waits for them, and for drugs to be returned, and both are where a rule counts from the close of a " +
                          "report that was closed before the day of its close was kept. A sign-off added is asked for at once; one taken " +
                          "out is asked for 30 more days. Needs evidence.manage as well.",
            Kind = SettingKind.ChoiceList,
            AllowedValues = Choices((nameof(EvidenceSignOffKind.CaseOfficer), "Case officer"),
                                    (nameof(EvidenceSignOffKind.Prosecutor), "Prosecutor")),
            DefaultFor = _ => EvidenceDispositionSignOffs.DefaultValue,
            ToCanonical = v => EvidenceDispositionSignOffs.TryParse(v, out var kinds, out _) ? EvidenceDispositionSignOffs.Write(kinds) : v,
            Check = v => EvidenceDispositionSignOffs.TryParse(v, out _, out var error) ? null : $"{ConfigurationKeys.EvidenceDispositionSignOffs}: {error}",
            ResolveWith = (stored, _state) => EvidenceDispositionSignOffs.Write(EvidenceDispositionSignOffs.FromSetting(stored)),
            Loosening = new(ConfigurationKeys.EvidenceDispositionSignOffsPending, (from, to, _settings) => EvidenceDispositionSignOffs.Write(
                EvidenceDispositionSignOffs.WhileLooseningWaits(EvidenceDispositionSignOffs.FromSetting(from), EvidenceDispositionSignOffs.FromSetting(to)))),
            Permission = Abstractions.Permissions.EvidenceManage,
        },
        new()
        {
            Key = ConfigurationKeys.EvidenceDestructionWitness,
            Area = SettingAreas.Evidence,
            Title = "Witness of a destruction",
            Description = "Whether a second person watches each destruction of evidence and confirms it in their own session: neither the person " +
                          "who destroys it nor the one who approved it. Asked for at once when switched on; for 30 more days when switched off. " +
                          "Needs evidence.manage as well.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((EvidenceDestructionWitness.Required, "A witness confirms each destruction"),
                                    (EvidenceDestructionWitness.NotRequired, "No witness")),
            DefaultFor = _ => EvidenceDestructionWitness.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.EvidenceDestructionWitness, EvidenceDestructionWitness.All),
            Loosening = new(ConfigurationKeys.EvidenceDestructionWitnessPending, (from, to, _settings) =>
                EvidenceDestructionWitness.IsRequired(from) || EvidenceDestructionWitness.IsRequired(to)
                    ? EvidenceDestructionWitness.Required
                    : EvidenceDestructionWitness.NotRequired),
            Permission = Abstractions.Permissions.EvidenceManage,
        },
        new()
        {
            Key = ConfigurationKeys.DigitalEvidenceLinkTemplates,
            Area = SettingAreas.Evidence,
            Title = "Links to digital evidence",
            Description = "Where each system of the DigitalEvidenceSystem picklist shows a recording, as System=Address pairs separated by " +
                          "|. The system is the picklist value's code (InCarVideo), not its label; one no value has links nothing. " +
                          $"For example BodyWornCamera=https://video.example.gov/evidence/{DigitalEvidenceLinks.Placeholder}. The address starts with " +
                          $"https:// and holds {DigitalEvidenceLinks.Placeholder} once, after the host, where the recording's id goes. A system not listed " +
                          "shows its ids without a link. A change moves every link at once, those of earlier reports included. The other " +
                          "system still asks for its own sign-in.",
            Kind = SettingKind.Structured,
            DefaultFor = _ => DigitalEvidenceLinks.None,
            ToCanonical = v => DigitalEvidenceLinks.TryParse(v, out var templates, out _) ? DigitalEvidenceLinks.Write(templates) : v,
            Check = v => DigitalEvidenceLinks.TryParse(v, out _, out var error) ? null : $"{ConfigurationKeys.DigitalEvidenceLinkTemplates}: {error}",
            ResolveWith = (stored, _state) => DigitalEvidenceLinks.Write(DigitalEvidenceLinks.FromSetting(stored)),
            IdentifiesAgency = true, // its own evidence systems: another agency's file never points its officers at someone else's
        },

        // ---- Field contacts (1.17, Settings) ----
        new()
        {
            Key = ConfigurationKeys.FieldContactBasisRequiredKinds,
            Area = SettingAreas.FieldContacts,
            Title = "Field contacts that need a legal basis",
            Description = "The kinds of field contact that cannot be submitted without saying what justified them. A detention and a " +
                          "motor vehicle stop always need it. The change applies to contacts submitted from then on.",
            Kind = SettingKind.ChoiceList,
            AllowedValues = FieldContactKindChoices,
            DefaultFor = _ => FieldContactValueList<FieldContactKind>.Write(FieldContactSettings.BasisRequiredKinds.Default),
            ToCanonical = v => FloorListCanonical(FieldContactSettings.BasisRequiredKinds, v),
            Check = FloorListCheck(ConfigurationKeys.FieldContactBasisRequiredKinds, FieldContactSettings.BasisRequiredKinds),
            LegalBasisFor = _ => "A detention or a stop is a seizure under the Fourth Amendment and needs reasonable suspicion or probable cause, " +
                                 "so its basis is always asked for.",
            ResolveWith = (stored, _state) => FieldContactValueList<FieldContactKind>.Write(FieldContactSettings.BasisRequiredKinds.FromSetting(stored)),
        },
        new()
        {
            Key = ConfigurationKeys.FieldContactJuvenileRestrictionRoles,
            Area = SettingAreas.FieldContacts,
            Title = "Roles that make a field contact a juvenile record",
            Description = "What a person under the adult criminal age was to the contact for it to become a juvenile record, which only " +
                          "users who hold the juvenile records permission, or who took part in the contact, can see. The person " +
                          "contacted and a driver are always included. Leave out Passenger to keep a stop with a child passenger open " +
                          "to patrol.",
            Kind = SettingKind.ChoiceList,
            AllowedValues = PicklistDefaults.For(PicklistTypes.FieldContactPersonRole).Select(r => new SettingChoice(r.Value, r.Label)).ToList(),
            DefaultFor = _ => FieldContactValueList<FieldContactPersonRole>.Write(FieldContactSettings.JuvenileRestrictionRoles.Default),
            ToCanonical = v => FloorListCanonical(FieldContactSettings.JuvenileRestrictionRoles, v),
            Check = FloorListCheck(ConfigurationKeys.FieldContactJuvenileRestrictionRoles, FieldContactSettings.JuvenileRestrictionRoles),
            LegalBasisFor = s => s.IsTexas
                ? "A child's records are confidential (Texas Family Code 58.008), so a contact about a child, or with a child driving, is always a juvenile record."
                : "A contact about a person under the adult criminal age, or with one driving, is always a juvenile record.",
            ResolveWith = (stored, _state) =>
                FieldContactValueList<FieldContactPersonRole>.Write(FieldContactSettings.JuvenileRestrictionRoles.FromSetting(stored)),
        },
        new()
        {
            Key = ConfigurationKeys.FieldContactReview,
            Area = SettingAreas.FieldContacts,
            Title = "Field contacts a supervisor reviews",
            Description = "Which submitted field contacts go to the review queue. A contact waiting for review is complete and can be " +
                          "seen and counted like any other: a review is a check, not an approval. A stop's search, force or arrest is " +
                          "read from its stop data, so where the state has none recorded, choose every motor vehicle stop to have stops reviewed.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((FieldContactReviewModes.None, "None"),
                                    (FieldContactReviewModes.DetentionsAndNotableStops, "Detentions, and stops with a search, force or an arrest"),
                                    (FieldContactReviewModes.DetentionsAndStops, "Detentions and every motor vehicle stop"),
                                    (FieldContactReviewModes.AllContacts, "Every contact")),
            DefaultFor = _ => FieldContactReviewModes.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.FieldContactReview, FieldContactReviewModes.Modes),
            ResolveWith = (stored, _state) => FieldContactSettings.Review(stored),
        },
        new()
        {
            Key = ConfigurationKeys.FieldContactRetentionMonths,
            Area = SettingAreas.FieldContacts,
            Title = "How long a field contact is kept (months)",
            Description = "Months from the date of a field contact until it expires, unless it is on hold or tied to a report that is not " +
                          "deleted. An expired contact leaves every list and search at once and only the retention queue shows it, where it can be " +
                          "put on hold; nothing is removed by itself. A juvenile's contact expires after the shorter of this period and the " +
                          "juvenile one. A change acts on every contact at once, those already entered included. Needs fieldcontact.manage as well.",
            Kind = SettingKind.WholeNumber,
            Minimum = FieldContactSettings.MinRetentionMonths,
            Maximum = FieldContactSettings.MaxRetentionMonths,
            DefaultFor = _ => ConfigurationKeys.DefaultFieldContactRetentionMonths.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(FieldContactSettings.MinRetentionMonths, FieldContactSettings.MaxRetentionMonths,
                $"FieldContactRetentionMonths must be a whole number of months between {FieldContactSettings.MinRetentionMonths} and {FieldContactSettings.MaxRetentionMonths}."),
            ResolveWith = (stored, _state) => FieldContactSettings.RetentionMonths(stored).ToString(),
            // A shorter period makes contacts ready for a removal that cannot be undone, so the people who answer for the
            // contacts' retention change it, not the administrator of the settings alone (as the evidence policy settings).
            Permission = Abstractions.Permissions.FieldContactManage,
        },
        new()
        {
            Key = ConfigurationKeys.FieldContactJuvenileRetentionMonths,
            Area = SettingAreas.FieldContacts,
            Title = "How long a juvenile's field contact is kept (months)",
            Description = "Months from the date of a juvenile's field contact until it expires. The shorter of this period and the one " +
                          "for every field contact applies, so a longer one here changes nothing. Needs fieldcontact.manage as well.",
            Kind = SettingKind.WholeNumber,
            Minimum = FieldContactSettings.MinJuvenileRetentionMonths,
            Maximum = FieldContactSettings.MaxJuvenileRetentionMonths,
            DefaultFor = _ => ConfigurationKeys.DefaultFieldContactJuvenileRetentionMonths.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(FieldContactSettings.MinJuvenileRetentionMonths, FieldContactSettings.MaxJuvenileRetentionMonths,
                $"FieldContactJuvenileRetentionMonths must be a whole number of months between {FieldContactSettings.MinJuvenileRetentionMonths} and {FieldContactSettings.MaxJuvenileRetentionMonths}."),
            ResolveWith = (stored, _state) => FieldContactSettings.JuvenileRetentionMonths(stored).ToString(),
            Permission = Abstractions.Permissions.FieldContactManage,
        },
        new()
        {
            Key = ConfigurationKeys.FieldContactDisposalConfirmation,
            Area = SettingAreas.FieldContacts,
            Title = "Who may confirm a disposal of field contacts",
            Description = "AnotherUser: the disposal of expired field contacts is confirmed by someone other than the person who proposed " +
                          "it, because it cannot be undone. SameUserMayConfirm: for a records unit of one; a disposal proposed while " +
                          "someone else was asked for still needs them. A disposal removes what the contacts say of anybody, from the audit " +
                          "log too. It does not reach backups made before it, exported files or prints. Needs fieldcontact.manage as well.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((FieldContactDisposalConfirmations.AnotherUser, "Someone other than the person who proposed it"),
                                    (FieldContactDisposalConfirmations.SameUserMayConfirm, "The person who proposed it may confirm it")),
            DefaultFor = _ => FieldContactDisposalConfirmations.AnotherUser,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.FieldContactDisposalConfirmation, FieldContactDisposalConfirmations.All),
            ResolveWith = (stored, _state) => FieldContactSettings.DisposalConfirmation(stored),
            // As CourtOrderConfirmation: it switches a two-person rule off, so admin.config alone does not change it.
            Permission = Abstractions.Permissions.FieldContactManage,
        },
        new()
        {
            Key = ConfigurationKeys.FieldContactSearchPurpose,
            Area = SettingAreas.FieldContacts,
            Title = "Purpose of a field contact search",
            Description = "Required: a search of the field contacts asks why it is made, and the answer is kept with the search in the " +
                          "audit log. Off: it does not ask.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((FieldContactSearchPurposes.Off, "Not asked"), (FieldContactSearchPurposes.Required, "Required")),
            DefaultFor = _ => FieldContactSearchPurposes.Off,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.FieldContactSearchPurpose, FieldContactSearchPurposes.All),
            ResolveWith = (stored, _state) => FieldContactSettings.SearchPurpose(stored),
        },

        // ---- Vehicles (1.9) ----
        new()
        {
            Key = ConfigurationKeys.VehicleRequiredFields,
            Area = SettingAreas.Vehicles,
            Title = "Required on every vehicle",
            Description = "What a vehicle record must carry before it can be saved. None by default; a vehicle with nothing at all to " +
                          "describe it is always refused.",
            Kind = SettingKind.ChoiceList,
            AllowedValues = VehicleRequiredFields.All.Select(c => new SettingChoice(c, VehicleRequiredFields.Label(c))).ToList(),
            DefaultFor = _ => VehicleRequiredFields.DefaultValue,
            ToCanonical = v => VehicleRequiredFields.TryParse(v, out var codes, out _) ? JoinOrNone(codes, VehicleRequiredFields.None) : v,
            Check = v => VehicleRequiredFields.TryParse(v, out _, out var error) ? null : $"VehicleRequiredFields: {error}",
            ResolveWith = (stored, _state) => JoinOrNone(VehicleRequiredFields.FromSetting(stored), VehicleRequiredFields.None),
        },
        new()
        {
            Key = ConfigurationKeys.VehicleDuplicateMatch,
            Area = SettingAreas.Vehicles,
            Title = "New vehicle matching an existing one",
            Description = "What creating a vehicle, or saving a new VIN on one, does when an existing vehicle in the jurisdiction is a strong " +
                          "match on VIN, plate or owner-applied number. Advise saves it and lists the matches; Confirm saves once the user " +
                          "has reviewed them; RequireReason also asks why. Saving past a match is audited.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((VehicleDuplicateMatchModes.Advise, "Save and list the matches"),
                                    (VehicleDuplicateMatchModes.Confirm, "Save once the matches are reviewed"),
                                    (VehicleDuplicateMatchModes.RequireReason, "Review the matches and give a reason")),
            DefaultFor = _ => VehicleDuplicateMatchModes.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.VehicleDuplicateMatch, VehicleDuplicateMatchModes.All),
        },
        new()
        {
            Key = ConfigurationKeys.VehicleDuplicateVinMatch,
            Area = SettingAreas.Vehicles,
            Title = "New vehicle with a VIN already indexed",
            Description = "What creating a vehicle, or saving a new VIN on one, does when the VIN passes the check digit and another vehicle " +
                          "in the jurisdiction already has it. Block refuses and offers the existing vehicle, unless its make or model year " +
                          "contradicts the match (a cloned VIN, a keying error), which needs a reason; RequireReason always allows it with " +
                          "a reason. The reason is audited. The same rule applies when a save of the make or model year makes such a " +
                          "vehicle agree with the other, and Block also refuses to restore a deleted vehicle whose VIN another has since.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((VehicleDuplicateVinMatchModes.Block, "Refuse and offer the existing vehicle"),
                                    (VehicleDuplicateVinMatchModes.RequireReason, "Allow it with a reason")),
            DefaultFor = _ => VehicleDuplicateVinMatchModes.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.VehicleDuplicateVinMatch, VehicleDuplicateVinMatchModes.All),
        },
        new()
        {
            Key = ConfigurationKeys.VehicleStatusSupervised,
            Area = SettingAreas.Vehicles,
            Title = "Vehicle statuses a supervisor records",
            Description = "Which statuses on a vehicle's status history only a user with vehicle.supervise may record. Released by default, " +
                          "because a release ends an impound or an evidence hold and hands the vehicle back. Removing any status entry made " +
                          "in error always needs vehicle.supervise. A status this agency's list does not have is ignored.",
            Kind = SettingKind.ChoiceList,
            AllowedValues = VehicleStatusValues.All.Select(v => new SettingChoice(v, v)).ToList(),
            DefaultFor = _ => VehicleStatusValues.Join(VehicleStatusValues.SupervisedDefault),
            ToCanonical = v => VehicleStatusValues.TryParse(v, out var values, out _) ? VehicleStatusValues.Join(values) : v,
            Check = v => VehicleStatusValues.TryParse(v, out _, out var error) ? null : $"VehicleStatusSupervised: {error}",
            ResolveWith = (stored, _state) =>
                VehicleStatusValues.Join(VehicleStatusValues.FromSetting(stored, VehicleStatusValues.SupervisedDefault)),
        },
        new()
        {
            Key = ConfigurationKeys.VehicleStatusNotice,
            Area = SettingAreas.Vehicles,
            Title = "Vehicle statuses other agencies are told of",
            Description = "Which of this agency's vehicle statuses the other agencies in the jurisdiction see on a vehicle: the status and " +
                          "this agency's name, while this agency's latest entry on the vehicle has a listed status, and never its date, report " +
                          "or remarks. None by default. Listing Evidence or Impounded would tell them of an open investigation. The stolen " +
                          "vehicle check of record stays the NCIC and state files.",
            Kind = SettingKind.ChoiceList,
            AllowedValues = VehicleStatusValues.All.Select(v => new SettingChoice(v, v)).ToList(),
            DefaultFor = _ => VehicleStatusValues.Join(VehicleStatusValues.NoticeDefault),
            ToCanonical = v => VehicleStatusValues.TryParse(v, out var values, out _) ? VehicleStatusValues.Join(values) : v,
            Check = v => VehicleStatusValues.TryParse(v, out _, out var error) ? null : $"VehicleStatusNotice: {error}",
            ResolveWith = (stored, _state) =>
                VehicleStatusValues.Join(VehicleStatusValues.FromSetting(stored, VehicleStatusValues.NoticeDefault)),
        },
        new()
        {
            Key = ConfigurationKeys.VehicleIndexFromCitations,
            Area = SettingAreas.Vehicles,
            Title = "Vehicle records from citations",
            Description = "Whether the citation vehicle indexer links each issued citation's vehicle to a vehicle record, by its plate and " +
                          "state, and makes one when no vehicle carries the plate. On by default. Off makes nothing and marks the citations it " +
                          "reaches Off; switching back to On indexes them. Nothing printed on a citation changes either way, and a user with " +
                          "citation.write and vehicle.read can still link a citation by hand.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((VehicleIndexFromCitationsModes.On, "Link and make vehicle records from issued citations"),
                                    (VehicleIndexFromCitationsModes.Off, "Do not index citations")),
            DefaultFor = _ => VehicleIndexFromCitationsModes.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.VehicleIndexFromCitations, VehicleIndexFromCitationsModes.All),
        },

        // ---- Attachments (roadmap 1.8, Documents/specs/1.8-attachments.md, "Settings"): no legal floor, no state default ----
        new()
        {
            Key = ConfigurationKeys.AttachmentFileKinds,
            Area = SettingAreas.Attachments,
            Title = "Kinds of file that can be attached",
            Description = "Which kinds of file users may attach to a record. Every file is checked by its contents, never its name: an image " +
                          "must be one, a PDF must hold no script, launch action or embedded file and must not be encrypted, and a Word or " +
                          "Excel document must hold no macro or embedded file and take nothing from outside itself. Presentations, archives " +
                          "and video are never taken. Taking a kind away refuses new files of that kind only; files already attached stay.",
            Kind = SettingKind.ChoiceList,
            AllowedValues = RecordFileKinds.All.Select(k => new SettingChoice(k, AttachmentSettingValues.FileKindLabel(k))).ToList(),
            DefaultFor = _ => AttachmentSettingValues.DefaultFileKindsValue,
            ToCanonical = v => AttachmentSettingValues.TryParseFileKinds(v, out var kinds, out _) ? string.Join(",", kinds) : v,
            Check = v => AttachmentSettingValues.TryParseFileKinds(v, out _, out var error) ? null : $"{ConfigurationKeys.AttachmentFileKinds}: {error}",
            ResolveWith = (stored, _state) => string.Join(",", AttachmentSettingValues.FileKindsFromSetting(stored)),
        },
        new()
        {
            Key = ConfigurationKeys.AttachmentMaxFileMegabytes,
            Area = SettingAreas.Attachments,
            Title = "Largest file accepted (MB)",
            Description = "The largest file, in megabytes, that can be attached to a record. Lowering it refuses larger new files only; files " +
                          "already attached stay.",
            Kind = SettingKind.WholeNumber,
            Minimum = ConfigurationKeys.MinAttachmentMaxFileMegabytes,
            Maximum = ConfigurationKeys.MaxAttachmentMaxFileMegabytes,
            DefaultFor = _ => ConfigurationKeys.DefaultAttachmentMaxFileMegabytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(ConfigurationKeys.MinAttachmentMaxFileMegabytes, ConfigurationKeys.MaxAttachmentMaxFileMegabytes,
                $"AttachmentMaxFileMegabytes must be a whole number of megabytes between {ConfigurationKeys.MinAttachmentMaxFileMegabytes} and {ConfigurationKeys.MaxAttachmentMaxFileMegabytes}."),
        },
        new()
        {
            Key = ConfigurationKeys.AttachmentMaxPerRecord,
            Area = SettingAreas.Attachments,
            Title = "Most attachments on one record",
            Description = "How many attachments one record may hold. Removed attachments are not counted. Lowering it refuses new files on a " +
                          "record already past it; nothing attached is taken away.",
            Kind = SettingKind.WholeNumber,
            Minimum = ConfigurationKeys.MinAttachmentMaxPerRecord,
            Maximum = ConfigurationKeys.MaxAttachmentMaxPerRecord,
            DefaultFor = _ => ConfigurationKeys.DefaultAttachmentMaxPerRecord.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(ConfigurationKeys.MinAttachmentMaxPerRecord, ConfigurationKeys.MaxAttachmentMaxPerRecord,
                $"AttachmentMaxPerRecord must be a whole number between {ConfigurationKeys.MinAttachmentMaxPerRecord} and {ConfigurationKeys.MaxAttachmentMaxPerRecord}."),
        },
        new()
        {
            Key = ConfigurationKeys.AttachmentTypeRequired,
            Area = SettingAreas.Attachments,
            Title = "Attachment type required",
            Description = "On: every attachment needs a type from the AttachmentType list (photograph, scanned document, signed statement and " +
                          "so on), so a print or a filing can say what each file is. Off: the type may be left blank.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((AttachmentSettingValues.On, "On: a type is required"), (AttachmentSettingValues.Off, "Off: the type is optional")),
            DefaultFor = _ => ConfigurationKeys.DefaultAttachmentTypeRequired,
            ToCanonical = v => AttachmentSettingValues.ParseOnOff(v) ?? v.Trim(),
            Check = ChoiceCheck(ConfigurationKeys.AttachmentTypeRequired, [AttachmentSettingValues.On, AttachmentSettingValues.Off]),
        },

        // ---- Cases ----
        new()
        {
            Key = ConfigurationKeys.CaseIntakeMode,
            Area = SettingAreas.Cases,
            Title = "When a report is opened",
            Description = "Queue opens an unassigned case for a supervisor to screen and assign; ReportingOfficer opens it assigned to the " +
                          "officer who wrote the report, as a small agency works; Manual opens no case until a supervisor does.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((CaseIntakeModes.Queue, "Unassigned, for screening"),
                                    (CaseIntakeModes.ReportingOfficer, "Assigned to the reporting officer"),
                                    (CaseIntakeModes.Manual, "No case until a supervisor opens one")),
            DefaultFor = _ => CaseIntakeModes.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.CaseIntakeMode, CaseIntakeModes.All),
        },
        new()
        {
            Key = ConfigurationKeys.CaseStalledAfterDays,
            Area = SettingAreas.Cases,
            Title = "No recent activity after (days)",
            Description = "Days without logged activity or a new supplement after which an assigned, open case shows in the \"No recent activity\" queue.",
            Kind = SettingKind.WholeNumber,
            Minimum = 1,
            Maximum = 365,
            DefaultFor = _ => ConfigurationKeys.DefaultCaseStalledAfterDays.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(1, 365, "CaseStalledAfterDays must be a whole number of days between 1 and 365."),
        },
        new()
        {
            Key = ConfigurationKeys.CaseSupplementIntervalDays,
            Area = SettingAreas.Cases,
            Title = "Progress supplement every (days)",
            Description = "Days an active case may go without a new supplement before its progress supplement is overdue. Pending " +
                          "statuses (lab, warrant, prosecution) stop the clock. 0 turns the requirement off.",
            Kind = SettingKind.WholeNumber,
            Minimum = 0,
            Maximum = 365,
            DefaultFor = _ => ConfigurationKeys.DefaultCaseSupplementIntervalDays.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(0, 365, "CaseSupplementIntervalDays must be a whole number of days between 0 (off) and 365."),
        },
        new()
        {
            Key = ConfigurationKeys.CaseSolvabilityWeights,
            Area = SettingAreas.Cases,
            Title = "Solvability weights",
            Description = "Optional weights for the solvability score that sorts the screening queue, as FactorCode=weight pairs separated " +
                          "by commas. Unset, every factor present counts one.",
            Kind = SettingKind.Structured,
            UnsetMeans = "Every factor present counts one",
            AllowedValues = SolvabilityFactors.All.Select(f => new SettingChoice(f.Code, f.Label)).ToList(),
            DefaultFor = _ => null,
            ToCanonical = Trim,
            Check = v => SolvabilityWeights.TryParse(v, out _, out var error) ? null : $"CaseSolvabilityWeights: {error}",
        },
        new()
        {
            Key = ConfigurationKeys.CaseSolvabilityThreshold,
            Area = SettingAreas.Cases,
            Title = "Solvability threshold",
            Description = "Score under which the screening queue marks a case as below the agency's threshold. Advice for the screener; it " +
                          "never closes a case. 0 turns it off.",
            Kind = SettingKind.WholeNumber,
            Minimum = 0,
            Maximum = 1000,
            DefaultFor = _ => ConfigurationKeys.DefaultCaseSolvabilityThreshold.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(0, 1000, "CaseSolvabilityThreshold must be a whole number between 0 (off) and 1000."),
        },
        new()
        {
            Key = ConfigurationKeys.OrganizationScope,
            Area = SettingAreas.AgencyAndState,
            Title = "What unit and division scope cover",
            Description = "AgencyWide: a permission given at unit or division scope covers the whole agency, for an agency with no " +
                          "structure yet. Units: it covers the records owned by the user's units (or division), once people are " +
                          "assigned to units (roadmap 1.3).",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((OrganizationScopes.AgencyWide, "The whole agency"),
                                    (OrganizationScopes.Units, "The user's units")),
            DefaultFor = _ => OrganizationScopes.AgencyWide,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.OrganizationScope, OrganizationScopes.All),
            // Back to AgencyWide widens every unit and division grant at once (D8), so it is a grant as a role editor's is.
            AlsoNeedsToChange = (from, to) => from == OrganizationScopes.Units && to != OrganizationScopes.Units ? Abstractions.Permissions.AdminRoles : null,
        },
        new()
        {
            Key = ConfigurationKeys.UserAdminRestrictedMode,
            Area = SettingAreas.AgencyAndState,
            Title = "User administration and restricted access",
            Description = "Separation of duties (D27): whether one person may administer users or roles (admin.users, admin.roles) and " +
                          "also hold restricted access (juvenile, sensitive and internal records and the other restricted-access " +
                          "permissions). Warn: such roles and users are listed, and giving someone restricted access you don't hold " +
                          "yourself (a role, a reactivation, or a reset of their password, authenticator app or email) is recorded " +
                          "first as a warning. Enforce: a role or user save that adds to such a conflict is refused, and so is each " +
                          "of those, so only an administrator who holds a user's restricted access can give it, reactivate the user " +
                          "or reset their sign-in. Off: neither.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((SeparationModes.Off, "No check"),
                                    (SeparationModes.Warn, "List conflicts and record grants of restricted access"),
                                    (SeparationModes.Enforce, "Refuse conflicts and grants of restricted access")),
            DefaultFor = _ => SeparationModes.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.UserAdminRestrictedMode, SeparationModes.All),
            // It decides who may give whom which access, as a role editor does (roadmap 1.3 PR 7c).
            Permission = Abstractions.Permissions.AdminRoles,
        },
        new()
        {
            Key = ConfigurationKeys.CaseClosureApproval,
            Area = SettingAreas.Cases,
            Title = "Who approves suspending or closing a case",
            Description = "Supervisor: the investigator asks and a supervisor who is not working the case approves or returns the request. " +
                          "SelfApproval: the investigator suspends or closes their own case, for an agency with nobody else to approve.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((CaseClosureApprovalModes.Supervisor, "A supervisor approves"),
                                    (CaseClosureApprovalModes.SelfApproval, "The investigator decides")),
            DefaultFor = _ => CaseClosureApprovalModes.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.CaseClosureApproval, CaseClosureApprovalModes.All),
        },
        new()
        {
            Key = ConfigurationKeys.CaseFilingChecklistMode,
            Area = SettingAreas.Cases,
            Title = "Unanswered filing checklist items",
            Description = "When a case is filed with the prosecutor, Warn files anyway and lists an unanswered checklist item as not " +
                          "answered; Block refuses until every item is included, pending or not applicable.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((CaseFilingChecklistModes.Warn, "File and list it as not answered"),
                                    (CaseFilingChecklistModes.Block, "Refuse until answered")),
            DefaultFor = _ => CaseFilingChecklistModes.Warn,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.CaseFilingChecklistMode, CaseFilingChecklistModes.All),
        },
        new()
        {
            Key = ConfigurationKeys.CaseFilingInCustodyDays,
            Area = SettingAreas.Cases,
            Title = "In-custody filing deadline (days)",
            Description = "The prosecutor's intake deadline for a defendant in custody, in days from the arrest: a case still not filed " +
                          "after this many days is flagged. The receiving office's own rule, not the statutory release periods. 0 flags none.",
            Kind = SettingKind.WholeNumber,
            Minimum = 0,
            Maximum = 30,
            DefaultFor = _ => ConfigurationKeys.DefaultCaseFilingInCustodyDays.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(0, 30, "CaseFilingInCustodyDays must be a whole number of days between 0 (off) and 30."),
        },
        new()
        {
            Key = ConfigurationKeys.CaseFilingDisclosureLaw,
            Area = SettingAreas.Cases,
            Title = "Disclosure law cited when filing",
            Description = "The law the prosecutor-filing statement cites as the agency's disclosure duty, worded to follow \"required to " +
                          "be disclosed to the defendant under\". Unset, the state's law where one is known; otherwise none.",
            Kind = SettingKind.Text,
            MaxLength = 200,
            DefaultFor = s => s.DefaultDisclosureLaw,
            ToCanonical = Trim,
            Check = v => !string.IsNullOrWhiteSpace(v) && v.Trim().Length <= 200 ? null
                : "CaseFilingDisclosureLaw must name the law, in at most 200 characters, for example \"Article 39.14, Code of Criminal Procedure\".",
            // StateProfile.DisclosureLaw: any non-blank value, trimmed.
            ResolveWith = (stored, s) => s.DisclosureLaw(stored),
        },

        // ---- Citations ----
        new()
        {
            Key = ConfigurationKeys.CitationIssueRequiredFields,
            Area = SettingAreas.Citations,
            Title = "Required to issue a citation",
            Description = "What a citation must carry before it can be issued, beyond the legal minimum (defendant name and address, " +
                          "offense with its date, time and place, officer, court and court address, and the appearance date and time), " +
                          "which is always required and is not part of this setting. The motor vehicle stop is asked for only where the " +
                          "state has stop data recorded and field contacts are switched on. None requires nothing more.",
            Kind = SettingKind.ChoiceList,
            AllowedValues = CitationIssueRequirements.Optional.Select(o => new SettingChoice(o.Code, o.Label)).ToList(),
            DefaultFor = _ => string.Join(",", CitationIssueRequirements.RecommendedOptional),
            ToCanonical = v => !string.IsNullOrWhiteSpace(v) && CitationIssueRequirements.TryParseOptional(v, out var codes, out _)
                ? JoinOrNone(CitationIssueRequirements.Optional.Select(o => o.Code).Where(codes.Contains), CitationIssueRequirements.None)
                : v,
            Check = v => string.IsNullOrWhiteSpace(v)
                ? $"CitationIssueRequiredFields must list citation elements, or {CitationIssueRequirements.None}."
                : CitationIssueRequirements.TryParseOptional(v, out _, out var error) ? null : $"CitationIssueRequiredFields: {error}",
            // What a citation is checked against at issue: the parsed set, or the recommended set when unset or unparsable.
            ResolveWith = (stored, _state) =>
            {
                CitationIssueRequirements.TryParseOptional(stored?.Trim(), out var codes, out _);
                return JoinOrNone(CitationIssueRequirements.Optional.Select(o => o.Code).Where(codes.Contains), CitationIssueRequirements.None);
            },
        },
        new()
        {
            Key = ConfigurationKeys.CitationMinimumDaysToAppearance,
            Area = SettingAreas.Citations,
            Title = "Minimum days to the court appearance",
            Description = "The fewest days between a citation's issue date and the court appearance it sets. An agency may set a longer " +
                          "minimum than its state's, never a shorter one.",
            Kind = SettingKind.WholeNumber,
            StricterIs = Stricter.Higher,
            Minimum = 0,
            Maximum = 60,
            StateMinimum = s => s.MinimumCitationDaysToAppearance > 0 ? s.MinimumCitationDaysToAppearance : null,
            DefaultFor = s => Math.Max(ConfigurationKeys.DefaultCitationMinimumDaysToAppearance, s.MinimumCitationDaysToAppearance).ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(0, 60, "CitationMinimumDaysToAppearance must be a whole number of days between 0 and 60."),
            CheckForAgency = (v, ctx) =>
            {
                var floor = ctx.State.MinimumCitationDaysToAppearance;
                return int.TryParse(v.Trim(), out var days) && days < floor
                    ? $"CitationMinimumDaysToAppearance must be at least {floor} days for an agency in {ctx.State.Name}. " +
                      (ctx.State.MinimumCitationDaysToAppearanceAuthority is { } law
                          ? $"{ctx.State.Name} sets {floor} days as the minimum for a traffic notice to appear ({law})."
                          : $"{ctx.State.Name} law sets that minimum.")
                    : null;
            },
            LegalBasisFor = s => s.MinimumCitationDaysToAppearanceAuthority is { } law
                ? $"{s.Name} sets {s.MinimumCitationDaysToAppearance} days for a traffic notice to appear ({law}). The product applies the floor to every " +
                  "citation, which is stricter than the law for non-traffic ones."
                : null,
            // The floor is applied here, for every reader: never below the state's floor, even for a value stored before the floor existed.
            ResolveWith = (stored, s) =>
            {
                var floor = s.MinimumCitationDaysToAppearance;
                return (int.TryParse(stored?.Trim(), out var d) && d is >= 0 and <= 60
                    ? Math.Max(d, floor)
                    : Math.Max(ConfigurationKeys.DefaultCitationMinimumDaysToAppearance, floor)).ToString();
            },
        },
        new()
        {
            Key = ConfigurationKeys.CitationFineAlternativesNotice,
            Area = SettingAreas.Citations,
            // Printed only on the citation of a state whose law requires the notice (Texas today).
            AppliesIn = st => st.DefaultCitationFineAlternativesNotice is not null,
            Title = "Notice of alternatives to paying the fine",
            Description = "The agency's wording of the notice the state's citation carries about alternatives to paying the full fine and " +
                          "costs for a person unable to pay. Unset, the state's wording. The state requires the notice, so a set value cannot be blank.",
            Kind = SettingKind.Text,
            MaxLength = ConfigurationKeys.MaxCitationFineAlternativesNoticeLength,
            DefaultFor = s => s.DefaultCitationFineAlternativesNotice,
            ToCanonical = Trim,
            Check = v => !string.IsNullOrWhiteSpace(v) && v.Trim().Length <= ConfigurationKeys.MaxCitationFineAlternativesNoticeLength ? null
                : "CitationFineAlternativesNotice is the notice printed on a citation about alternatives to paying the full fine and costs. " +
                  $"It is required by law, so it cannot be blank; reset the setting to use the default. At most {ConfigurationKeys.MaxCitationFineAlternativesNoticeLength} characters.",
            LegalBasisFor = s => s.CitationFineAlternativesNoticeAuthority is { } law ? $"A citation in {s.Name} must carry this notice ({law})." : null,
            // StateProfile.CitationFineAlternativesNotice: printed only where the state has the notice.
            ResolveWith = (stored, s) => s.CitationFineAlternativesNotice(stored),
        },
        ComplaintContactSetting(
            ConfigurationKeys.CitationComplaintPhone,
            "Compliment and complaint telephone number",
            "The telephone number a person calls to make a compliment or complaint about a ticket, citation or warning an " +
            "officer issued, for example \"972-555-0100\" or \"311\". The state's citation prints it, with the mailing address " +
            "and e-mail address below that are set, on a line headed \"Compliments or complaints\". Unset, none is printed.",
            ConfigurationKeys.MaxCitationComplaintPhoneLength,
            CitationComplaintContact.IsPhone,
            "CitationComplaintPhone is the telephone number printed on a citation for compliments and complaints: three to " +
            "fifteen digits, with spaces, dashes, dots or brackets between them, an optional leading +, and an extension written " +
            $"as \"ext. 12\" or \"x12\". At most {ConfigurationKeys.MaxCitationComplaintPhoneLength} characters. Reset the setting to print none."),
        ComplaintContactSetting(
            ConfigurationKeys.CitationComplaintMailingAddress,
            "Compliment and complaint mailing address",
            "The mailing address to send a compliment or complaint about a ticket, citation or warning an officer issued, on " +
            "one line, for example \"Office of Professional Standards, PO Box 100, Example, TX 75000\". The state's citation " +
            "prints it on the \"Compliments or complaints\" line. Unset, none is printed.",
            ConfigurationKeys.MaxCitationComplaintMailingAddressLength,
            CitationComplaintContact.IsMailingAddress,
            "CitationComplaintMailingAddress is the mailing address printed on a citation for compliments and complaints, on " +
            $"one line: from 1 to {ConfigurationKeys.MaxCitationComplaintMailingAddressLength} characters with no line breaks. " +
            "Reset the setting to print none."),
        ComplaintContactSetting(
            ConfigurationKeys.CitationComplaintEmail,
            "Compliment and complaint e-mail address",
            "The e-mail address to send a compliment or complaint about a ticket, citation or warning an officer issued, for " +
            "example \"complaints@example.org\". The state's citation prints it on the \"Compliments or complaints\" line. " +
            "Unset, none is printed.",
            ConfigurationKeys.MaxCitationComplaintEmailLength,
            CitationComplaintContact.IsEmail,
            "CitationComplaintEmail is the e-mail address printed on a citation for compliments and complaints: one address " +
            $"such as complaints@example.org, at most {ConfigurationKeys.MaxCitationComplaintEmailLength} characters. Reset the setting to print none."),
        new()
        {
            Key = ConfigurationKeys.CitationCorrectionReason,
            Area = SettingAreas.Citations,
            Title = "Reason for correcting an issued citation",
            Description = "An issued citation is the charging document the defendant holds, and a change to it does not change their " +
                          "copy. Each save that changes it after issue is a correction, kept in its history with who and when, and " +
                          "in the audit trail. Its NIBRS arrestee data, and whether it came from a motor vehicle stop, are reporting data, " +
                          "not the printed citation: a change to them is in the audit trail but is no correction. Required (recommended): a correction is refused without a " +
                          "reason. Optional: the reason is asked for but may be left blank.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((CitationCorrectionReasonModes.Required, "Required"),
                                    (CitationCorrectionReasonModes.Optional, "Optional")),
            DefaultFor = _ => CitationCorrectionReasonModes.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.CitationCorrectionReason, CitationCorrectionReasonModes.All),
            // CitationCorrectionReasonModes.FromConfigValue, as the correction's validator reads it. admin.config alone
            // changes it: unlike the sealed-warrant notice it shows the administrator nothing they may not read, and
            // unlike the court order confirmation it lifts no two-person rule. Switched off, a correction is still kept
            // in the history and the audit trail with who and when, and the switch itself is a change row.
            ResolveWith = (stored, _state) => CitationCorrectionReasonModes.FromConfigValue(stored),
        },

        new()
        {
            // Nothing can switch this on (SettingLayerRules.NotOpenYet), and the text below says what its close policy does today.
            // What it is to ask for is settled, but waits until citations can be closed: Documents/specs/3.11-customization-layers.md,
            // "The citation close rule waits for closing citations".
            Key = ConfigurationKeys.MustCloseAllCitations,
            Area = SettingAreas.Citations,
            Title = "Citation close rule",
            Description = "On: closing a citation is refused, whatever it holds. Off: a citation closes as usual.",
            Kind = SettingKind.Choice,
            Layers = SettingLayers.Region | SettingLayers.Agency,
            AllowedValues = Choices((AttachmentSettingValues.On, "On: refuse the close"), (AttachmentSettingValues.Off, "Off: close as usual")),
            DefaultFor = _ => ConfigurationKeys.DefaultMustCloseAllCitations,
            ToCanonical = v => AttachmentSettingValues.ParseOnOff(v) ?? v.Trim(),
            Check = ChoiceCheck(ConfigurationKeys.MustCloseAllCitations, [AttachmentSettingValues.On, AttachmentSettingValues.Off]),
        },

        // ---- Prints and exports (1.7) ----
        new()
        {
            Key = ConfigurationKeys.PrintHeaderText,
            IdentifiesAgency = true,
            Area = SettingAreas.PrintsAndExports,
            Title = "Report heading",
            Description = $"The heading at the top of every printed report, for example \"City of Example Police Department\". Unset, the agency's name. At most {ConfigurationKeys.MaxPrintHeaderTextLength} characters.",
            Kind = SettingKind.Text,
            MaxLength = ConfigurationKeys.MaxPrintHeaderTextLength,
            UnsetMeans = "The agency's name",
            DefaultFor = _ => null,
            ToCanonical = Trim,
            Check = v => !string.IsNullOrWhiteSpace(v) && v.Trim().Length <= ConfigurationKeys.MaxPrintHeaderTextLength ? null
                : $"PrintHeaderText is the heading printed on every report, from 1 to {ConfigurationKeys.MaxPrintHeaderTextLength} characters. Reset the setting to print the agency's name.",
            // The trimmed value when it fits, otherwise null, for which PrintSettings prints the agency's name.
            ResolveWith = (stored, _state) => stored?.Trim() is { Length: > 0 } header && header.Length <= ConfigurationKeys.MaxPrintHeaderTextLength ? header : null,
        },
        new()
        {
            Key = ConfigurationKeys.PrintMarking,
            Area = SettingAreas.PrintsAndExports,
            Title = "Handling marking",
            Description = $"The agency's handling line on every printed report, printed after \"{ConfigurationKeys.PrintInternalCopyLine}\", which cannot be removed. " +
                          $"At most {ConfigurationKeys.MaxPrintMarkingLength} characters; set it blank to print only that line. Not printed on a citation form, which is handed to the defendant.",
            Kind = SettingKind.Text,
            MaxLength = ConfigurationKeys.MaxPrintMarkingLength,
            DefaultFor = _ => ConfigurationKeys.DefaultPrintMarking,
            ToCanonical = Trim,
            Check = v => v.Trim().Length <= ConfigurationKeys.MaxPrintMarkingLength ? null
                : $"PrintMarking is printed after \"{ConfigurationKeys.PrintInternalCopyLine}\" on every report, at most {ConfigurationKeys.MaxPrintMarkingLength} characters. Leave it blank to print only that line.",
            // PrintSettings.MarkingFrom: the agency's own part of the line, trimmed; too long falls back to the default.
            ResolveWith = (stored, _state) => stored is null || stored.Trim().Length > ConfigurationKeys.MaxPrintMarkingLength
                ? ConfigurationKeys.DefaultPrintMarking
                : stored.Trim(),
        },
        new()
        {
            Key = ConfigurationKeys.PseudonymPrintNotice,
            Area = SettingAreas.PrintsAndExports,
            Title = "Victim pseudonym notice",
            Description = $"Printed on an incident, arrest or case report that shows a victim's pseudonym in place of their name, after \"{ConfigurationKeys.PseudonymPrintLine}\", " +
                          $"which cannot be removed. At most {ConfigurationKeys.MaxPseudonymPrintNoticeLength} characters; set it blank to print only that line.",
            Kind = SettingKind.Text,
            MaxLength = ConfigurationKeys.MaxPseudonymPrintNoticeLength,
            DefaultFor = DefaultPseudonymPrintNotice,
            ToCanonical = Trim,
            Check = v => v.Trim().Length <= ConfigurationKeys.MaxPseudonymPrintNoticeLength ? null
                : $"PseudonymPrintNotice is at most {ConfigurationKeys.MaxPseudonymPrintNoticeLength} characters. Leave it blank to print only the fixed line.",
        },
        new()
        {
            Key = ConfigurationKeys.PseudonymOnScreens,
            Area = SettingAreas.Names,
            Title = "Victim pseudonyms on internal screens",
            Description = "On: wherever a victim has a pseudonym in force, the screens show the pseudonym in place of the name and withhold " +
                          "the victim's date of birth, address and phone, and free text has the name replaced, as the prints and exports " +
                          "already do. Users holding \"Record or withdraw a victim's pseudonym\" (records.pseudonym) still see the true name, " +
                          "and each time they do it is recorded in the audit log. Off: the screens show the true name to anyone who can read " +
                          "the record. The citation form and the prosecutor's filing packet keep the true name either way.",
            Kind = SettingKind.Choice,
            AllowedValues =
            [
                new(PseudonymScreens.On, "On: show the pseudonym"),
                new(PseudonymScreens.Off, "Off: show the true name"),
            ],
            DefaultFor = s => s.RequiresPseudonymOnInternalRecords ? PseudonymScreens.On : PseudonymScreens.Off,
            ToCanonical = v => PseudonymScreens.Parse(v) ?? v.Trim(),
            Check = v => PseudonymScreens.Parse(v) is null ? $"PseudonymOnScreens must be {PseudonymScreens.On} or {PseudonymScreens.Off}." : null,
            CheckForAgency = (v, ctx) => ctx.State.RequiresPseudonymOnInternalRecords && PseudonymScreens.Parse(v) == PseudonymScreens.Off
                ? $"PseudonymOnScreens cannot be {PseudonymScreens.Off} for an agency in {ctx.State.Name}: the law has the agency substitute the pseudonym on all its own records ({ctx.State.PseudonymOnInternalRecordsCitation})."
                : null,
            // PseudonymScreens.IsOnAsync: an unreadable value, or Off where the law requires the pseudonym, reads as the default.
            ResolveWith = (stored, state) => PseudonymScreens.Resolve(stored, state),
            LegalBasisFor = s => s.PseudonymOnInternalRecordsCitation is { } law
                ? $"The agency substitutes the pseudonym for the victim's name on all its reports, files and records ({law}), so this cannot be turned off."
                : null,
        },
        PrintSectionsSetting(ConfigurationKeys.IncidentPrintSectionsOff, "Incident report sections", PrintSections.Incident),
        PrintSectionsSetting(ConfigurationKeys.ArrestPrintSectionsOff, "Arrest report sections", PrintSections.Arrest),
        PrintSectionsSetting(ConfigurationKeys.CasePrintSectionsOff, "Case report sections", PrintSections.CaseReport),
        new()
        {
            Key = ConfigurationKeys.ExportMaxRows,
            Area = SettingAreas.PrintsAndExports,
            Title = "Most rows in one export",
            Description = "The most rows one CSV export may hold. A filter that matches more is refused and the refusal logged; the file is never cut short.",
            Kind = SettingKind.WholeNumber,
            ToCanonical = WholeNumber,
            Minimum = ConfigurationKeys.MinExportMaxRows,
            Maximum = ConfigurationKeys.MaxExportMaxRows,
            DefaultFor = _ => ConfigurationKeys.DefaultExportMaxRows.ToString(),
            Check = WholeNumberCheck(ConfigurationKeys.MinExportMaxRows, ConfigurationKeys.MaxExportMaxRows,
                $"ExportMaxRows must be a whole number of rows between {ConfigurationKeys.MinExportMaxRows:N0} and {ConfigurationKeys.MaxExportMaxRows:N0}."),
        },

        // ---- Records release (roadmap 1.19, Documents/specs/1.19-records-release.md) ----
        new()
        {
            Key = ConfigurationKeys.ReleaseResponseDays,
            Area = SettingAreas.RecordsRelease,
            Title = "Days to answer a records request",
            Description = "The agency's own target for answering a public information request, counted after the day it is received. " +
                          "Where the state's law sets a date (Texas: the 10th business day, by which a body that wishes to withhold asks " +
                          "the Attorney General for a decision), the request is due on the earlier of the two. 0: no target of the " +
                          "agency's own; outside a state with a law on file the clerk then enters each request's due date.",
            Kind = SettingKind.WholeNumber,
            StricterIs = Stricter.Lower,
            NoLimit = 0,
            Minimum = 0,
            Maximum = 60,
            DefaultFor = s => (s.PublicRecordsDecisionBusinessDays ?? 0).ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(0, 60, "ReleaseResponseDays must be a whole number of days between 0 (no target) and 60."),
            CheckForAgency = (v, ctx) =>
                ctx.State.PublicRecordsDecisionBusinessDays is { } legal && int.TryParse(v, out var days) && days > legal
                    ? $"ReleaseResponseDays can be at most {legal} for an agency in {ctx.State.Name}: the law's date is the {legal}th business day ({ctx.State.PublicRecordsDecisionCitation})."
                    : null,
            LegalBasisFor = s => s.PublicRecordsDecisionBusinessDays is { } legal
                ? $"{s.PublicRecordsLawName}: a body that wishes to withhold must ask for a decision by the {legal}th business day after receipt ({s.PublicRecordsDecisionCitation}), so the target cannot be later."
                : null,
        },
        new()
        {
            Key = ConfigurationKeys.ReleaseResponseDayKind,
            Area = SettingAreas.RecordsRelease,
            Title = "How the days to answer are counted",
            Description = "BusinessDays: weekends, holidays and the agency's nonbusiness days are skipped. CalendarDays: every day counts, " +
                          "which is never later than the same number of business days.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((ReleaseRequests.BusinessDays, "Business days"), (ReleaseRequests.CalendarDays, "Calendar days")),
            DefaultFor = _ => ReleaseRequests.BusinessDays,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.ReleaseResponseDayKind, ReleaseRequests.DayKinds),
        },
        new()
        {
            Key = ConfigurationKeys.ReleaseDueSoonBusinessDays,
            Area = SettingAreas.RecordsRelease,
            Title = "Warn before a request is due",
            Description = "How many business days before its due date a request is marked \"due soon\" in the request log. 0 switches the mark off; overdue requests are always marked.",
            Kind = SettingKind.WholeNumber,
            Minimum = 0,
            Maximum = 10,
            DefaultFor = _ => ConfigurationKeys.DefaultReleaseDueSoonBusinessDays.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(0, 10, "ReleaseDueSoonBusinessDays must be a whole number of business days between 0 (off) and 10."),
        },
        new()
        {
            Key = ConfigurationKeys.ReleaseObservedOptionalHolidays,
            Area = SettingAreas.RecordsRelease,
            Title = "Optional holidays observed",
            Description = "Optional holidays the officer for public information observes. Each one observed is not a business day for " +
                          "records request deadlines.",
            Kind = SettingKind.ChoiceList,
            AllowedValues = OptionalHolidays.All.Select(c => new SettingChoice(c, OptionalHolidays.Label(c))).ToList(),
            DefaultFor = s => s.HasOptionalPublicRecordsHolidays ? Release.ReleaseSettingValues.None : null,
            ToCanonical = Release.ReleaseSettingValues.CanonicalOptionalHolidays,
            Check = v => Release.ReleaseSettingValues.TryParseOptionalHolidays(v) is null
                ? $"ReleaseObservedOptionalHolidays must be \"{Release.ReleaseSettingValues.None}\" or a comma-separated list of: {string.Join(", ", OptionalHolidays.All)}."
                : null,
            AppliesIn = s => s.HasOptionalPublicRecordsHolidays,
            LegalBasisFor = s => s.OptionalHolidayCitation is { } law
                ? $"An optional holiday is not a business day only if the officer for public information observes it ({law})."
                : null,
        },
        new()
        {
            Key = ConfigurationKeys.ReleaseObservedHolidayDays,
            Area = SettingAreas.RecordsRelease,
            Title = "Weekend holidays observed on a weekday",
            Description = "The days on which the agency observes a holiday that falls on a Saturday or Sunday, as yyyy-MM-dd dates " +
                          "separated by commas. Each must be the Friday before or the Monday after such a holiday; that day is then not " +
                          "a business day. Unset: a weekend holiday moves no deadline.",
            Kind = SettingKind.Structured,
            UnsetMeans = "None",
            DefaultFor = _ => null,
            ToCanonical = Release.ReleaseSettingValues.CanonicalDates,
            Check = v => Release.ReleaseSettingValues.TryParseDates(v) is null
                ? "ReleaseObservedHolidayDays must be dates written yyyy-MM-dd, separated by commas, from 2000 to 2100."
                : v.Length > 500 ? "ReleaseObservedHolidayDays holds at most 500 characters; remove past years." : null,
            CheckForAgency = (v, ctx) =>
                Release.ReleaseSettingValues.TryParseDates(v) is { } dates
                && dates.Where(d => PublicRecordsCalendar.WeekendHolidayObservedOn(ctx.State, d) is null).ToList() is { Count: > 0 } wrong
                    ? $"ReleaseObservedHolidayDays: {string.Join(", ", wrong.Select(d => d.ToString(Release.ReleaseSettingValues.DateFormat, System.Globalization.CultureInfo.InvariantCulture)))} " +
                      $"is not the Friday before or the Monday after a holiday that falls on a weekend in {ctx.State.Name}."
                    : null,
            AppliesIn = s => s.StatutoryPublicRecordsHolidays.Count > 0,
            LegalBasisFor = s => s.WeekendHolidayObservanceCitation is { } law
                ? $"The Friday before or Monday after a weekend holiday is not a business day only if the body observes the holiday that day ({law})."
                : null,
        },
        new()
        {
            Key = ConfigurationKeys.ReleaseNonBusinessDays,
            Area = SettingAreas.RecordsRelease,
            Title = "Nonbusiness days",
            Description = "Days the agency's administrative offices are closed or at minimum staffing, designated as nonbusiness days, " +
                          "as yyyy-MM-dd dates separated by commas. Where the state's law lists the holidays, they are counted already " +
                          "and need not be entered; elsewhere enter the agency's holidays here. A deadline already worked out does not move.",
            Kind = SettingKind.Structured,
            UnsetMeans = "None",
            DefaultFor = _ => null,
            ToCanonical = Release.ReleaseSettingValues.CanonicalDates,
            Check = v => Release.ReleaseSettingValues.TryParseDates(v) is null
                ? "ReleaseNonBusinessDays must be dates written yyyy-MM-dd, separated by commas, from 2000 to 2100."
                : v.Length > 500 ? "ReleaseNonBusinessDays holds at most 500 characters; remove past years." : null,
            CheckForAgency = (v, ctx) =>
                ctx.State.MaxDesignatedNonBusinessDaysPerYear is { } max
                && Release.ReleaseSettingValues.TryParseDates(v) is { } dates
                && Release.ReleaseSettingValues.YearsOver(dates, max) is { Count: > 0 } years
                    ? $"An agency in {ctx.State.Name} may designate at most {max} nonbusiness days a calendar year ({ctx.State.DesignatedNonBusinessDaysCitation}); {string.Join(", ", years)} has more."
                    : null,
            LegalBasisFor = s => s.MaxDesignatedNonBusinessDaysPerYear is { } max
                ? $"At most {max} designated nonbusiness days a calendar year ({s.DesignatedNonBusinessDaysCitation}); the statutory holidays are counted already."
                : null,
        },
        new()
        {
            Key = ConfigurationKeys.ReleaseIssueSeparation,
            Area = SettingAreas.RecordsRelease,
            Title = "Who may issue a release copy",
            Description = "AnotherUser: nobody who decided what a release copy includes or withholds may issue it, so a second person " +
                          "reads every copy before it leaves. PreparerMayIssue: for a records unit of one.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((ReleaseRequests.AnotherUser, "Someone who did not prepare it"),
                                    (ReleaseRequests.PreparerMayIssue, "The person who prepared it may issue it")),
            DefaultFor = _ => ReleaseRequests.AnotherUser,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.ReleaseIssueSeparation, ReleaseRequests.Separations),
        },
        new()
        {
            Key = ConfigurationKeys.ReleaseCopyMarking,
            Area = SettingAreas.RecordsRelease,
            Title = "Release copy marking",
            Description = $"The agency's line on every page of a release copy, printed after \"{Release.ReleaseSettings.PublicCopyLine}\" and " +
                          "the request number, which cannot be removed. At most 200 characters; blank prints only those.",
            Kind = SettingKind.Text,
            MaxLength = 200,
            DefaultFor = s => s.PublicRecordsLawName is { } law ? $"Released under the {law}." : "",
            ToCanonical = Trim,
            Check = v => v.Trim().Length <= 200 ? null : "ReleaseCopyMarking is at most 200 characters.",
        },
        new()
        {
            Key = ConfigurationKeys.ReleaseRedactionNotice,
            Area = SettingAreas.RecordsRelease,
            Title = "Notice after the withheld items",
            Description = "Printed on a release copy after the list of what it withholds: for example how the requester can ask for a " +
                          "ruling on a redaction, and what is enclosed. At most 500 characters.",
            Kind = SettingKind.Text,
            MaxLength = 500,
            DefaultFor = s => s.HasPublicInformationAct ? TexasRedactionNotice : "",
            ToCanonical = Trim,
            Check = v => v.Trim().Length <= 500 ? null : "ReleaseRedactionNotice is at most 500 characters.",
        },
        new()
        {
            Key = ConfigurationKeys.ReleaseOfficerTitle,
            Area = SettingAreas.RecordsRelease,
            Title = "Title under the signature of a letter to a requester",
            Description = "Printed under the name of whoever signs a letter about a records request, so it must be true of each of them. At most 100 characters.",
            Kind = SettingKind.Text,
            MaxLength = 100,
            // Texas: the officer for public information is the agency's chief administrative officer (Gov't Code 552.201), who answers
            // for others' acts through an agent; a clerk who signs does so for them.
            DefaultFor = s => s.HasPublicInformationAct ? "For the Officer for Public Information" : "Records custodian",
            ToCanonical = Trim,
            Check = v => v.Trim().Length <= 100 ? null : "ReleaseOfficerTitle is at most 100 characters.",
        },
        new()
        {
            Key = ConfigurationKeys.ReleaseLetterAddressLine,
            Area = SettingAreas.RecordsRelease,
            Title = "Agency address on a letter to a requester",
            Description = "One line under the agency's heading on a letter about a records request: the address, and a telephone number or " +
                          "e-mail address the requester can answer to. At most 200 characters; blank prints only the heading.",
            Kind = SettingKind.Text,
            MaxLength = 200,
            DefaultFor = _ => "",
            ToCanonical = Trim,
            Check = v => v.Trim().Length <= 200 ? null : "ReleaseLetterAddressLine is at most 200 characters.",
        },
        new()
        {
            Key = ConfigurationKeys.ReleaseFeeRates,
            Area = SettingAreas.RecordsRelease,
            Title = "Charges for copies of public information",
            Description = "What the agency charges for copies made for a records request. Where the state sets the amounts, each may be " +
                          "lower, or higher by no more than the state allows a local body. An agency that charges nothing saves zeros. " +
                          "Until they are saved, no estimate can be made.",
            Kind = SettingKind.Structured,
            UnsetMeans = "Not confirmed: no cost estimate is made",
            DefaultFor = _ => null,
            ToCanonical = v => ReleaseFeeRates.TryParse(v)?.ToString() ?? v.Trim(),
            Check = v => ReleaseFeeRates.TryParse(v) is null
                ? $"ReleaseFeeRates must give every rate once as Code=cents, separated by commas, each a whole number from 0: {string.Join(", ", ReleaseFees.Rated.Select(r => r.Code))}."
                : null,
            CheckForAgency = (v, ctx) =>
                ReleaseFeeRates.TryParse(v)?.Over(ctx.State.ReleaseFeeRules) is { Count: > 0 } over ? $"ReleaseFeeRates: {over[0]}" : null,
            LegalBasisFor = s => s.ReleaseFeeRules is { } rules
                ? $"The Attorney General sets the amounts ({rules.RatesCitation}); a local body may charge up to {rules.LocalCeilingPercent} percent more ({rules.LocalCeilingCitation})."
                : null,
        },
        new()
        {
            Key = ConfigurationKeys.ReleaseLargeStaff,
            Area = SettingAreas.RecordsRelease,
            Title = "More than 15 full-time employees",
            Description = "Whether the governmental body has more than 15 full-time employees. It sets the estimate above which a deposit " +
                          "may be asked for on a records request. Unset: asked the first time a deposit is.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((NibrsSettings.Yes, "Yes"), (NibrsSettings.No, "No")),
            UnsetMeans = "Not answered",
            DefaultFor = _ => null,
            ToCanonical = v => NibrsSettings.Canonical(v) ?? v.Trim(),
            Check = ChoiceCheck(ConfigurationKeys.ReleaseLargeStaff, NibrsSettings.YesNo),
            AppliesIn = s => s.ReleaseFeeRules is not null,
            LegalBasisFor = s => s.ReleaseFeeRules is { } rules
                ? $"A deposit may be required when the estimate exceeds {ReleaseFees.Money(rules.DepositOverCents)}, or {ReleaseFees.Money(rules.SmallBodyDepositOverCents)} for a body with fewer than 16 full-time employees ({rules.DepositCitation}(2))."
                : null,
        },

        // ---- Court orders (roadmap 1.20 and 3.3) ----
        new()
        {
            Key = ConfigurationKeys.CourtOrderConfirmation,
            Area = SettingAreas.CourtOrders,
            Title = "Who may confirm a court order's scope",
            Description = "AnotherUser: the list of records a court order covers is confirmed by someone other than the person who " +
                          "declared it complete, so two people check it against the order before anything is sealed or destroyed. " +
                          "SameUserMayConfirm: for a records unit of one.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((CourtOrders.AnotherUser, "Someone other than the person who prepared it"),
                                    (CourtOrders.SameUserMayConfirm, "The person who prepared it may confirm it")),
            DefaultFor = _ => CourtOrders.AnotherUser,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.CourtOrderConfirmation, CourtOrders.Confirmations),
            // This switches the register's two-person rule off. The administrator is kept out of the register, so
            // admin.config alone does not change it: it also takes the permission of the second person the rule
            // names, as the sealed-warrant notice takes warrant.confidential (D32, D37). Neither does the register's
            // permission alone, since the command itself needs admin.config: the people the rule binds cannot lift it.
            Permission = Modules.Records.Application.Abstractions.Permissions.CourtOrderConfirm,
        },
        new()
        {
            Key = ConfigurationKeys.CourtOrderTargetDays,
            Area = SettingAreas.CourtOrders,
            Title = "Target days to carry out a court order",
            Description = "The agency's own target, in calendar days after an order is received, for a kind of order whose law gives no " +
                          "count (an order to destroy records usually says \"on receipt\"). Shown as an agency target, never as a legal " +
                          "deadline. Where the law sets the date (a number of days to seal, for example) that date applies and this " +
                          "setting does not move it.",
            Kind = SettingKind.WholeNumber,
            Minimum = 1,
            Maximum = 365,
            DefaultFor = _ => ConfigurationKeys.DefaultCourtOrderTargetDays.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(1, 365, "CourtOrderTargetDays must be a whole number of days between 1 and 365."),
        },
        new()
        {
            Key = ConfigurationKeys.NondisclosureAccess,
            Area = SettingAreas.CourtOrders,
            Title = "Who may see a record restricted from the public",
            Description = "AllReaders: a record under an order of nondisclosure stays open to everyone in the agency who could read it, " +
                          "because the agency is a criminal justice agency. PermissionOnly: only holders of restricted.nondisclosure see " +
                          "it, not even its writer. Either way it is kept out of release copies, the media blotter and every other " +
                          "output for the public. Going back to AllReaders also needs restricted.nondisclosure.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((NondisclosureAccesses.AllReaders, "Everyone who could read it"),
                                    (NondisclosureAccesses.PermissionOnly, "Only holders of the nondisclosure permission")),
            DefaultFor = _ => NondisclosureAccesses.AllReaders,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.NondisclosureAccess, NondisclosureAccesses.All),
            ResolveWith = (stored, _state) => NondisclosureAccesses.FromConfigValue(stored),
            // Back to AllReaders opens every such record at once, to the person changing it too: nobody opens a record they may
            // not see themselves (1.3, D37), so admin.config alone does not.
            AlsoNeedsToChange = (from, to) => from != NondisclosureAccesses.AllReaders && to == NondisclosureAccesses.AllReaders
                ? Abstractions.Permissions.RestrictedNondisclosure : null,
        },
        new()
        {
            Key = ConfigurationKeys.NondisclosureReleaseCitation,
            Area = SettingAreas.CourtOrders,
            Title = "How a release copy cites an order of nondisclosure",
            Description = "Shared: what a release copy withholds about a person under an order of nondisclosure is listed in the one " +
                          "line that covers everything confidential by law, so the copy does not show that there is an order. Specific: " +
                          "it is listed under the nondisclosure law, as your legal adviser may ask; a requester can then tell.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((NondisclosureReleaseCitations.Shared, "With everything confidential by law"),
                                    (NondisclosureReleaseCitations.Specific, "Under the nondisclosure law")),
            DefaultFor = _ => NondisclosureReleaseCitations.Shared,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.NondisclosureReleaseCitation, NondisclosureReleaseCitations.All),
            ResolveWith = (stored, _state) => NondisclosureReleaseCitations.FromConfigValue(stored),
        },
        new()
        {
            Key = ConfigurationKeys.CourtOrderKeepsCourtReference,
            Area = SettingAreas.CourtOrders,
            Title = "Keep the court and cause number of an order that ended",
            Description = "Once an order to destroy records, or to take a wrongly named person out of them, is verified, the register forgets " +
                          "whom it was about. Off: the court and the cause number go as well. On: those two stay, so the order can still be " +
                          "found by them; a cause number can lead back to the person, so ask your legal adviser first. An order that has " +
                          "already ended is not changed.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((AttachmentSettingValues.On, "On: the court and the cause number stay"),
                                    (AttachmentSettingValues.Off, "Off: they go with the rest")),
            DefaultFor = _ => ConfigurationKeys.DefaultCourtOrderKeepsCourtReference,
            ToCanonical = v => AttachmentSettingValues.ParseOnOff(v) ?? v.Trim(),
            Check = ChoiceCheck(ConfigurationKeys.CourtOrderKeepsCourtReference, [AttachmentSettingValues.On, AttachmentSettingValues.Off]),
        },
        CourtOrderLetterSetting(CourtOrders.SealingVerifiedLetter, "Letter: the records are sealed",
            "What the letter to the court says once an order to seal records is carried out."),
        CourtOrderLetterSetting(CourtOrders.NoRecordsLetter, "Letter: no records found",
            "What the letter to the court says when the agency holds no record that an order covers."),
        CourtOrderLetterSetting(CourtOrders.CannotIdentifyLetter, "Letter: the records cannot be identified",
            "What the letter to the court says when an order does not say enough to find the records it covers."),
        CourtOrderLetterSetting(CourtOrders.ObliterationLetter, "Letter: the person was taken out of a record",
            "What the letter to the court says when a record could not be returned and the person was taken out of it instead."),
        CourtOrderLetterSetting(CourtOrders.ReturnOfRecordsLetter, "Letter: records returned",
            "What the letter that goes with the returned records says."),

        // ---- Records retention (roadmap 1.20R, D5 to D8) ----
        RetentionRulesSetting(RetentionRuleSet.Incidents, ConfigurationKeys.RecordsRetentionRulesIncidentsPending,
            "How long incident reports are kept", "an incident report with its case and every arrest and citation linked to it"),
        RetentionRulesSetting(RetentionRuleSet.Arrests, ConfigurationKeys.RecordsRetentionRulesArrestsPending,
            "How long arrests with no incident are kept", "an arrest linked to no incident"),
        RetentionRulesSetting(RetentionRuleSet.Citations, ConfigurationKeys.RecordsRetentionRulesCitationsPending,
            "How long citations with no incident are kept", "a citation linked to no incident"),
        RetentionRulesSetting(RetentionRuleSet.Others, ConfigurationKeys.RecordsRetentionRulesOtherPending,
            "How long unused index entries are kept", "a name, vehicle or property item that no record refers to any more (IndexEntry)"),
        new()
        {
            Key = ConfigurationKeys.RetentionOffenseBands,
            Area = SettingAreas.RecordsRetention,
            Title = "Retention band of each offense",
            Description = "Which band an incident's offenses put it in, by NIBRS code, as Band=codes pairs separated by commas, for " +
                          "example A=90D,C=90G, or None. A is the gravest and E the least. An offense left out is in the band the state's " +
                          "table has it in, or in A where there is none. A charge's band comes from its level instead, and a report has the " +
                          "gravest of them all. An offense moved to a graver band counts there at once; one moved to a lesser band, 30 days " +
                          "after the change. Needs retention.approve as well.",
            Kind = SettingKind.Structured,
            AllowedValues = RetentionBands.OfOffenses.Select(b => new SettingChoice(b.ToString(), $"Band {b}")).ToList(),
            DefaultFor = state => RetentionOffenseBands.Write(state.RecordsSchedule.OffenseBands),
            ToCanonical = v => RetentionOffenseBands.TryParse(v, out var bands, out _) ? RetentionOffenseBands.Write(bands) : v,
            Check = v => RetentionOffenseBands.TryParse(v, out _, out var error) ? null : $"{ConfigurationKeys.RetentionOffenseBands}: {error}",
            CheckForAgency = (v, context) =>
                context.State.RecordsSchedule.PlacedUnder(RetentionOffenseBands.FromSetting(v)) is { Count: > 0 } under
                    ? $"{ConfigurationKeys.RetentionOffenseBands}: {string.Join(", ", under)} can't be in a lesser band than the state's records schedule puts it."
                    : null,
            LegalBasisFor = state => state.RecordsSchedule.OffenseBands.Count > 0
                ? $"{state.Name}'s records schedule goes by the class of the offense, which a NIBRS code does not say. Each code is in the band of " +
                  "the gravest offense the state's own code table puts under it, and can't be in a lesser one; a code the table does not settle is " +
                  "the agency's to place, no lower than the gravest offense the table does show under it, or under the codes the state reports in its place."
                : null,
            ResolveWith = (stored, state) => RetentionOffenseBands.Write(
                state.RecordsSchedule.Graded(RetentionOffenseBands.FromSetting(stored ?? RetentionOffenseBands.None))),
            // A state the agency left still bands offenses by the agency's own table alone, so what this state's table hides from a comparison
            // here, as an offense it has in D anyway, is a loosening there (D6).
            Loosening = new(ConfigurationKeys.RetentionOffenseBandsPending, (from, to, settings) =>
            {
                var (before, after) = (RetentionOffenseBands.FromSetting(from), RetentionOffenseBands.FromSetting(to));
                var kept = new Dictionary<string, RetentionBand>(settings.RetentionStates
                    .Select(s => RetentionOffenseBands.FromSetting(settings.EffectiveIn(s, ConfigurationKeys.RetentionOffenseBands)))
                    .Prepend(before)
                    .Aggregate(after, (mix, inUse) => RetentionOffenseBands.WhileLooseningWaits(inUse, mix)), StringComparer.Ordinal);
                // A code the save raises that a state left has in no band stays in the gravest there, and is written as such: left out, this
                // state's table would have it in its own band again once the other is gone, under what was asked, while the change still waits.
                foreach (var code in after.Keys.Where(c => RetentionOffenseBands.Of(after, c) < RetentionOffenseBands.Of(before, c)))
                    kept.TryAdd(code, RetentionBand.A);
                return RetentionOffenseBands.Write(kept);
            }),
            Permission = Abstractions.Permissions.RetentionApprove,
        },
        new()
        {
            Key = ConfigurationKeys.RetentionApproval,
            Area = SettingAreas.RecordsRetention,
            Title = "Who may approve a destruction of records",
            Description = "AnotherUser: records proposed for destruction are approved by someone other than the person who proposed them. " +
                          "SameUserMayApprove: for a records unit of one. Asking for a second person applies at once; no longer asking, 30 " +
                          "days after the change. Needs retention.approve as well.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((RetentionApprovals.AnotherUser, "Someone other than the person who proposed it"),
                                    (RetentionApprovals.SameUserMayApprove, "The person who proposed it may approve it")),
            DefaultFor = _ => RetentionApprovals.AnotherUser,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.RetentionApproval, RetentionApprovals.All),
            Loosening = new(ConfigurationKeys.RetentionApprovalPending, (from, to, _settings) =>
                from == RetentionApprovals.SameUserMayApprove ? to : RetentionApprovals.AnotherUser),
            Permission = Abstractions.Permissions.RetentionApprove,
        },
        new()
        {
            Key = ConfigurationKeys.RetentionReviewDays,
            Area = SettingAreas.RecordsRetention,
            Title = "Days to look before a destruction is approved",
            Description = "How many days after records are proposed for destruction before the proposal may be approved, so that anybody who " +
                          "knows a reason to keep them can say so. A longer wait applies at once; a shorter one, 30 days after the change. " +
                          "Needs retention.approve as well.",
            Kind = SettingKind.WholeNumber,
            Minimum = 0,
            Maximum = 90,
            DefaultFor = _ => ConfigurationKeys.DefaultRetentionReviewDays.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(0, 90, "RetentionReviewDays must be a whole number of days between 0 and 90."),
            Loosening = new(ConfigurationKeys.RetentionReviewDaysPending, (from, to, _settings) => int.Parse(from) > int.Parse(to) ? from : to),
            Permission = Abstractions.Permissions.RetentionApprove,
        },
        new()
        {
            Key = ConfigurationKeys.RetentionHoldReviewMonths,
            Area = SettingAreas.RecordsRetention,
            Title = "Months until a hold on records is reviewed",
            Description = "The most months ahead the review date of a hold may be set. A review date that has passed releases nothing: the hold " +
                          "stays and is listed as overdue, so no change here lets a record go. Needs retention.approve as well.",
            Kind = SettingKind.WholeNumber,
            Minimum = 1,
            Maximum = 60,
            DefaultFor = _ => ConfigurationKeys.DefaultRetentionHoldReviewMonths.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(1, 60, "RetentionHoldReviewMonths must be a whole number of months between 1 and 60."),
            Permission = Abstractions.Permissions.RetentionApprove,
        },

        // ---- NIBRS submission (roadmap 1.15, Documents/specs/1.15-nibrs-submission.md, "Settings") ----
        new()
        {
            Key = ConfigurationKeys.NibrsSubmissionStartMonth,
            // This agency's own history, as its ORI is: a file from another agency must not move the month from which this
            // one reports (D21), so it is never exported and an import leaves it as it is.
            IdentifiesAgency = true,
            Area = SettingAreas.NibrsSubmission,
            Title = "First month reported to NIBRS from here",
            Description = "The month, written YYYY-MM, from which the agency reports NIBRS through Authority.Records. No report dated " +
                          "before it is sent: an agency begins NIBRS submissions on the first day of a month and must not report data " +
                          "for months before it (FBI NIBRS User Manual 5.1). An agency moving from another RMS starts with the month " +
                          "after the last one that system sent. Preparing a submission is refused until it is set.",
            Kind = SettingKind.Text,
            MaxLength = 7,
            UnsetMeans = "Not set: preparing a NIBRS submission is refused until it is set.",
            DefaultFor = _ => null,
            ToCanonical = Trim,
            Check = v => !NibrsSettings.TryParseStartMonth(v, out var first)
                ? $"NibrsSubmissionStartMonth is a month written YYYY-MM, from {NibrsSettings.FirstStartYear}-01, for example 2027-01."
                : first > LatestCurrentMonth()
                    ? "NibrsSubmissionStartMonth can't be after the current month."
                    : null,
        },
        new()
        {
            Key = ConfigurationKeys.NibrsHoldReportsWithErrors,
            Area = SettingAreas.NibrsSubmission,
            Title = "Hold back reports with NIBRS errors",
            Description = "Yes: a report the NIBRS check finds an error in stays out of the month's submission until it is corrected, " +
                          "so the agency's error rate stays under the FBI's 4 percent (NIBRS User Manual 5.2). No: it is sent, and the " +
                          "state program's edits decide; some state programs prefer this while an agency tests its submissions. A " +
                          "report the file cannot carry is held either way, and warnings never hold a report.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((NibrsSettings.Yes, "Yes"), (NibrsSettings.No, "No")),
            DefaultFor = _ => ConfigurationKeys.DefaultNibrsHoldReportsWithErrors,
            ToCanonical = v => NibrsSettings.Canonical(v) ?? v.Trim(),
            Check = ChoiceCheck(ConfigurationKeys.NibrsHoldReportsWithErrors, NibrsSettings.YesNo),
        },
        new()
        {
            Key = ConfigurationKeys.NibrsSubmissionDueDay,
            Area = SettingAreas.NibrsSubmission,
            Title = "NIBRS submission due by day",
            Description = "The day of the following month by which the agency aims to have sent a month's NIBRS submission: after it, " +
                          "the month shows as due. A target only: nothing is blocked after it. Confirm the " +
                          "state program's schedule.",
            Kind = SettingKind.WholeNumber,
            Minimum = ConfigurationKeys.MinNibrsSubmissionDueDay,
            Maximum = ConfigurationKeys.MaxNibrsSubmissionDueDay,
            DefaultFor = _ => ConfigurationKeys.DefaultNibrsSubmissionDueDay.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(ConfigurationKeys.MinNibrsSubmissionDueDay, ConfigurationKeys.MaxNibrsSubmissionDueDay,
                $"NibrsSubmissionDueDay must be a whole number between {ConfigurationKeys.MinNibrsSubmissionDueDay} and {ConfigurationKeys.MaxNibrsSubmissionDueDay}."),
        },

        // ---- Interfaces (roadmap 1G.0, Documents/specs/1G.0-interface-engine.md, "Settings"; D34) ----
        // Agency settings until the customization layers are built (3.11 D37: none takes the region layer). Changed with
        // interface.configure; the second-person rule with interface.activate, since it decides who may put a change live.
        InterfaceWholeNumber(ConfigurationKeys.InterfaceContentDays, "Days a message's content is kept",
            "How many days what a message carried is kept, encrypted, before it is deleted. Its summary, its outcome and the record of " +
            "what left the agency are kept longer. A hold on a record the message names keeps its content too.",
            ConfigurationKeys.MinInterfaceContentDays, ConfigurationKeys.MaxInterfaceContentDays, ConfigurationKeys.DefaultInterfaceContentDays),
        new()
        {
            Key = ConfigurationKeys.InterfaceCallDays,
            Area = SettingAreas.Interfaces,
            Title = "Days a call for service is kept",
            Description = "How many days a call dispatch sent is kept here, counted from when it came, before it is deleted with its caller and " +
                          "remarks. Not set: no call is deleted. A call a report was started from is kept as long as the report. Set it once " +
                          "whoever manages the agency's records has decided it: deletion cannot be undone, and nothing here yet holds back a call " +
                          "that a lawsuit, an audit or a records request asks for, so clear it while one is pending.",
            Kind = SettingKind.WholeNumber,
            StricterIs = Stricter.Higher,
            Minimum = ConfigurationKeys.MinInterfaceCallDays,
            Maximum = ConfigurationKeys.MaxInterfaceCallDays,
            StateMinimum = s => s.MinimumCallRetentionDays,
            DefaultFor = _ => null,
            UnsetMeans = "Not set: no call is deleted.",
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(ConfigurationKeys.MinInterfaceCallDays, ConfigurationKeys.MaxInterfaceCallDays,
                $"InterfaceCallDays must be a whole number of days between {ConfigurationKeys.MinInterfaceCallDays} and {ConfigurationKeys.MaxInterfaceCallDays}."),
            CheckForAgency = (v, ctx) => ctx.State.MinimumCallRetentionDays is { } floor && int.TryParse(v.Trim(), out var days) && days < floor
                ? $"InterfaceCallDays must be at least {floor} for an agency in {ctx.State.Name}" +
                  (ctx.State.CallRetentionAuthority is { } schedule ? $" ({schedule})." : ".")
                : null,
            LegalBasisFor = s => s.CallRetentionAuthority is { } schedule
                ? $"{schedule}. The agency must have adopted the schedule, and its records management officer looks at the records for historical value before any is disposed of."
                : "Confirm how long your state's records schedule has a dispatch record kept: it is not on file here.",
            // The floor is held here for every reader: a value under it, stored before the floor existed, deletes nothing.
            ResolveWith = (stored, s) =>
                stored is not null
                && IsWhole(stored, Math.Max(ConfigurationKeys.MinInterfaceCallDays, s.MinimumCallRetentionDays ?? 0),
                    ConfigurationKeys.MaxInterfaceCallDays, out var days)
                    ? days.ToString()
                    : null,
            Permission = Abstractions.Permissions.InterfaceConfigure,
        },
        InterfaceWholeNumber(ConfigurationKeys.InterfaceKeyGraceHours, "Hours an old key works after a rotation",
            "After a system's key is replaced, how many hours the old key still works, so the other party has time to change it. 0 stops it at once.",
            ConfigurationKeys.MinInterfaceKeyGraceHours, ConfigurationKeys.MaxInterfaceKeyGraceHours, ConfigurationKeys.DefaultInterfaceKeyGraceHours),
        InterfaceWholeNumber(ConfigurationKeys.InterfaceKeyLifetimeDays, "Days before a key must be replaced",
            "How many days a system's key works before it must be replaced. At most 365: the CJIS Security Policy has authenticators changed " +
            "every year. A change applies to the keys made after it. A key not used for 90 days stops working whatever this says. The secret that " +
            "messages to an outside system are signed with works as long: when it ends nothing is sent until another is stored.",
            ConfigurationKeys.MinInterfaceKeyLifetimeDays, ConfigurationKeys.MaxInterfaceKeyLifetimeDays, ConfigurationKeys.DefaultInterfaceKeyLifetimeDays,
            legalBasis: "CJIS Security Policy IA-5 f: authenticators changed at least every year; AC-2(3): a key unused for 90 days is disabled.",
            stricterIs: Stricter.Lower),
        InterfaceWholeNumber(ConfigurationKeys.InterfaceSendTries, "Tries before a message is marked failed",
            "How many times a message is tried before it is marked failed for a person to look at: one the other system did not " +
            "take, and one received that could not be processed because of an error on our side.",
            ConfigurationKeys.MinInterfaceSendTries, ConfigurationKeys.MaxInterfaceSendTries, ConfigurationKeys.DefaultInterfaceSendTries),
        InterfaceWholeNumber(ConfigurationKeys.InterfaceNoAnswerAlertMinutes, "Minutes without an answer before the alert",
            "How many minutes a connection goes without an answer, or a problem with its messages lasts, before the banner and the count " +
            "in the menu show it. The alert is in the application only: it wakes nobody.",
            ConfigurationKeys.MinInterfaceNoAnswerAlertMinutes, ConfigurationKeys.MaxInterfaceNoAnswerAlertMinutes, ConfigurationKeys.DefaultInterfaceNoAnswerAlertMinutes),
        InterfaceWholeNumber(ConfigurationKeys.InterfaceAlertDays, "Days a held or failed message stays in the alert",
            "How many days a message that is held or failed counts in the banner and in the menu. After that it still shows among the " +
            "connection's messages, for as long as what it carried is kept.",
            ConfigurationKeys.MinInterfaceAlertDays, ConfigurationKeys.MaxInterfaceAlertDays, ConfigurationKeys.DefaultInterfaceAlertDays),
        InterfaceWholeNumber(ConfigurationKeys.InterfaceQueueFlagMinutes, "Minutes before the review queue's oldest item is flagged",
            "How many minutes an item may wait in the inbound review queue before the queue flags it.",
            ConfigurationKeys.MinInterfaceQueueFlagMinutes, ConfigurationKeys.MaxInterfaceQueueFlagMinutes, ConfigurationKeys.DefaultInterfaceQueueFlagMinutes),
        InterfaceWholeNumber(ConfigurationKeys.InterfaceCallDraftDays, "Days after a call that a draft report is still started",
            "On a connection set to start draft reports from its calls (its page, Incoming data): how many days after dispatch received a call " +
            "one is still started. An older call waits in the review queue, so sending or uploading old calls starts no reports.",
            ConfigurationKeys.MinInterfaceCallDraftDays, ConfigurationKeys.MaxInterfaceCallDraftDays, ConfigurationKeys.DefaultInterfaceCallDraftDays),
        InterfaceWholeNumber(ConfigurationKeys.InterfaceAcceptLockWaitMinutes, "Minutes to wait for a report that is being edited",
            "On a connection set to put dispatch's corrections into reports: when somebody is editing the report, the correction is tried again " +
            "each minute for this long, then left in the review queue for a person. 0: it is left there at the first look. A longer wait changes " +
            "nothing a shorter one would not: nobody's lock is ever taken or broken.",
            ConfigurationKeys.MinInterfaceAcceptLockWaitMinutes, ConfigurationKeys.MaxInterfaceAcceptLockWaitMinutes,
            ConfigurationKeys.DefaultInterfaceAcceptLockWaitMinutes),
        new()
        {
            Key = ConfigurationKeys.InterfaceSecondPersonActivates,
            Area = SettingAreas.Interfaces,
            Title = "A second person must put a change live",
            Description = "On: the person who last changed a connection cannot put it live; someone else who may turn connections on " +
                          "must. A change that has a connection accept more incoming data automatically also waits until someone else " +
                          "confirms it. Off: one person may do both.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((AttachmentSettingValues.On, "On: a second person puts it live"), (AttachmentSettingValues.Off, "Off: one person may do both")),
            DefaultFor = _ => ConfigurationKeys.DefaultInterfaceSecondPersonActivates,
            ToCanonical = v => AttachmentSettingValues.ParseOnOff(v) ?? v.Trim(),
            Check = ChoiceCheck(ConfigurationKeys.InterfaceSecondPersonActivates, [AttachmentSettingValues.On, AttachmentSettingValues.Off]),
            // Who may switch the rule off decides who may put a change live by themselves (D35).
            Permission = Abstractions.Permissions.InterfaceActivate,
        },

        // ---- State and national lookups (roadmap 1G.1, Documents/specs/1G.1-state-and-national-lookups.md, "Settings") ----
        new()
        {
            Key = ConfigurationKeys.LookupReasonRequired,
            Area = SettingAreas.Lookups,
            Title = "Every lookup needs a reason",
            Description = "On: whoever runs a lookup names the record it is for or types why. Off: they may leave it out. The reason is kept with the lookup, " +
                          "encrypted, for the agency's coordinator and an auditor.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((AttachmentSettingValues.On, "On: a record or a typed reason"), (AttachmentSettingValues.Off, "Off: the reason may be left out")),
            DefaultFor = _ => ConfigurationKeys.DefaultLookupReasonRequired,
            ToCanonical = v => AttachmentSettingValues.ParseOnOff(v) ?? v.Trim(),
            Check = ChoiceCheck(ConfigurationKeys.LookupReasonRequired, [AttachmentSettingValues.On, AttachmentSettingValues.Off]),
            Permission = Abstractions.Permissions.LookupConfigure,
        },
        LookupWholeNumber(ConfigurationKeys.LookupWaitSeconds, "Seconds to wait for each source",
            "How many seconds the state and national files are waited for. A file that is silent then shows \"no answer in time\", which is not \"no record\". " +
            "An answer that comes later is still shown while the answers are held.",
            ConfigurationKeys.MinLookupWaitSeconds, ConfigurationKeys.MaxLookupWaitSeconds, ConfigurationKeys.DefaultLookupWaitSeconds),
        LookupWholeNumber(ConfigurationKeys.LookupAnswerMinutes, "Minutes the answers can be read",
            "How many minutes the answers to a lookup can be read by the person who asked, after the last one came. Then they are gone: nothing of an answer is " +
            "kept. Never longer than an hour from the lookup.",
            ConfigurationKeys.MinLookupAnswerMinutes, ConfigurationKeys.MaxLookupAnswerMinutes, ConfigurationKeys.DefaultLookupAnswerMinutes, Stricter.Lower),
        LookupWholeNumber(ConfigurationKeys.LookupsPerHour, "Lookups one person may run in an hour",
            "How many lookups one person may run in an hour. Each is a logged transaction on the state's system in that person's name.",
            ConfigurationKeys.MinLookupsPerHour, ConfigurationKeys.MaxLookupsPerHour, ConfigurationKeys.DefaultLookupsPerHour, Stricter.Lower),
        LookupWholeNumber(ConfigurationKeys.LookupExpiryWarningDays, "Days of warning before an operator's date runs out",
            "How many days before a certification or a year of security training runs out the operator list says so. On the day after it runs out the person " +
            "can run no lookup.",
            ConfigurationKeys.MinLookupExpiryWarningDays, ConfigurationKeys.MaxLookupExpiryWarningDays, ConfigurationKeys.DefaultLookupExpiryWarningDays),

        // ---- Reports and statistics (roadmap 1.21, Documents/specs/1.21-reports.md, "Configuration and defaults") ----
        new()
        {
            Key = ConfigurationKeys.ReportWeekStartsOn,
            Area = SettingAreas.Reports,
            Title = "Report weeks start on",
            Description = "The first day of a week in reports grouped by week, as the agency runs its weekly crime meetings.",
            Kind = SettingKind.Choice,
            AllowedValues = ReportSettingValues.Weekdays.Select(d => new SettingChoice(d, d)).ToList(),
            DefaultFor = _ => ConfigurationKeys.DefaultReportWeekStartsOn,
            ToCanonical = v => ReportSettingValues.CanonicalWeekday(v) ?? v.Trim(),
            Check = ChoiceCheck(ConfigurationKeys.ReportWeekStartsOn, ReportSettingValues.Weekdays),
        },
        new()
        {
            Key = ConfigurationKeys.ReportFiscalYearStartMonth,
            Area = SettingAreas.Reports,
            Title = "Fiscal year starts in",
            Description = "The month the city's or county's budget year starts in, for reports grouped by fiscal year.",
            Kind = SettingKind.Choice,
            AllowedValues = ReportSettingValues.Months.Select(m => new SettingChoice(m, ReportSettingValues.MonthName(m))).ToList(),
            DefaultFor = s => s.DefaultFiscalYearStartMonth.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ToCanonical = ReportSettingValues.CanonicalMonth,
            Check = v => ReportSettingValues.Months.Contains(v.Trim()) ? null
                : "ReportFiscalYearStartMonth must be a month from 1 (January) to 12 (December).",
        },
        new()
        {
            Key = ConfigurationKeys.ReportPeriodAnchorDate,
            Area = SettingAreas.Reports,
            Title = "First day of a 28-day period",
            Description = "The first day of any one of the agency's 28-day crime meeting periods, as a yyyy-MM-dd date; the other " +
                          "periods run 28 days apart from it, before and after.",
            Kind = SettingKind.Structured,
            DefaultFor = _ => ConfigurationKeys.DefaultReportPeriodAnchorDate,
            ToCanonical = v => ReportSettingValues.TryParseAnchorDate(v) is { } date
                ? date.ToString(ReportSettingValues.DateFormat, System.Globalization.CultureInfo.InvariantCulture)
                : v.Trim(),
            Check = v => ReportSettingValues.TryParseAnchorDate(v) is null
                ? "ReportPeriodAnchorDate must be a date written yyyy-MM-dd, from 2000 to 2100, for example 2026-01-04."
                : null,
        },
        new()
        {
            Key = ConfigurationKeys.PublicMinimumCellCount,
            Area = SettingAreas.Reports,
            Title = "Smallest count in public statistics",
            Description = "In public statistics, a count of people by age, sex, race or ethnicity, or of juvenile arrests, that is " +
                          "above zero but below this number prints as \"fewer than\" it, so that a person cannot be picked out.",
            Kind = SettingKind.WholeNumber,
            Minimum = ConfigurationKeys.MinPublicMinimumCellCount,
            Maximum = ConfigurationKeys.MaxPublicMinimumCellCount,
            DefaultFor = _ => ConfigurationKeys.DefaultPublicMinimumCellCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(ConfigurationKeys.MinPublicMinimumCellCount, ConfigurationKeys.MaxPublicMinimumCellCount,
                $"PublicMinimumCellCount must be a whole number between {ConfigurationKeys.MinPublicMinimumCellCount} and {ConfigurationKeys.MaxPublicMinimumCellCount}."),
        },
        new()
        {
            Key = ConfigurationKeys.PublicLocationPrecision,
            Area = SettingAreas.Reports,
            Title = "Locations in public outputs",
            Description = "HundredBlock gives a location on the media blotter and in public statistics as its hundred block (\"1200 block " +
                          "of N Main St\"). Area gives only its area (its ZIP code, or the beat or other area chosen below), for an agency " +
                          "where a block may hold a single house.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((ReportSettingValues.HundredBlock, "The hundred block"), (ReportSettingValues.Area, "The area only")),
            DefaultFor = _ => ReportSettingValues.HundredBlock,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.PublicLocationPrecision, ReportSettingValues.LocationPrecisions),
        },
        new()
        {
            Key = ConfigurationKeys.PublicAreaLayer,
            Area = SettingAreas.Reports,
            Title = "Areas in public outputs",
            Description = "What the media blotter and public statistics give as a location's area. Zip gives its ZIP code. Any other choice " +
                          "gives the area of your own boundaries of that kind (\"Beat 11\"), once one area layer of that kind is marked as " +
                          "usable in public outputs and its boundaries are in force; until then, and while two such layers are in force, the ZIP " +
                          "code is given.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices([
                (ReportSettingValues.ZipArea, "ZIP code"),
                .. AreaLayerKinds.All.Select(k => (k, k == AreaLayerKinds.Other ? "Another kind of area" : AreaLayerKinds.Title(k)))]),
            DefaultFor = _ => ReportSettingValues.ZipArea,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.PublicAreaLayer, ReportSettingValues.PublicAreaChoices),
        },
        new()
        {
            Key = ConfigurationKeys.PublicSensitiveOffensesExtra,
            Area = SettingAreas.Reports,
            Title = "More offenses kept off public outputs",
            Description = "Offenses the media blotter reduces to the kind of crime and the date, and public statistics give only " +
                          "agency-wide, besides those always treated so: rape, sodomy, sexual assault with an object, criminal sexual " +
                          "contact, incest, statutory rape and human trafficking, which an agency can never remove. " +
                          "Pornography/obscene material (370), which holds child pornography, is added here by default, so its rows " +
                          "print no place; an agency may take it out.",
            Kind = SettingKind.ChoiceList,
            AllowedValues = ReportSettingValues.ExtraSensitiveOffenseChoices.Select(o => new SettingChoice(o.Code, $"{o.Code} {o.Name}")).ToList(),
            DefaultFor = _ => ReportSettingValues.DefaultExtraSensitiveOffenses,
            ToCanonical = ReportSettingValues.CanonicalExtraSensitiveOffenses,
            Check = v => ReportSettingValues.TryParseExtraSensitiveOffenses(v) is null
                ? $"PublicSensitiveOffensesExtra must be \"{ReportSettingValues.None}\" or NIBRS Group A offense codes separated by commas, " +
                  $"for example 13B,09A. {string.Join(", ", ReportSettingValues.FixedSensitiveOffenses)} are always treated as sensitive, so they cannot be added."
                : null,
            // ReportSettingValues.ExtraSensitiveOffenses: a stored code no longer accepted is left out and the others kept.
            ResolveWith = (stored, _state) =>
                stored is null ? ReportSettingValues.DefaultExtraSensitiveOffenses
                : ReportSettingValues.ExtraSensitiveOffenses(stored) is { Count: > 0 } codes ? string.Join(",", codes)
                : ReportSettingValues.None,
        },
        new()
        {
            Key = ConfigurationKeys.BlotterTimePrecision,
            Area = SettingAreas.Reports,
            Title = "Times on the media blotter",
            Description = "How precisely the media blotter gives when an offense occurred: to the hour, within a four-hour block, or " +
                          "the date alone, as local press practice expects.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((ReportSettingValues.ToTheHour, "To the hour"),
                                    (ReportSettingValues.ToFourHours, "Within a four-hour block"),
                                    (ReportSettingValues.DateWithoutTime, "The date only")),
            DefaultFor = _ => ReportSettingValues.ToTheHour,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.BlotterTimePrecision, ReportSettingValues.TimePrecisions),
        },
        new()
        {
            Key = ConfigurationKeys.PublicOutputIssueSeparation,
            Area = SettingAreas.Reports,
            Title = "Who may issue a media blotter or public statistics",
            Description = "AnotherUser: nobody who prepared a media blotter or a public statistics table, or confirmed a row held on " +
                          "it, may issue it, so a second person reads it before it leaves the agency. PreparerMayIssue: for a unit of one.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((ReportSettingValues.AnotherUser, "Someone who did not prepare it"),
                                    (ReportSettingValues.PreparerMayIssue, "The person who prepared it may issue it")),
            DefaultFor = _ => ReportSettingValues.AnotherUser,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.PublicOutputIssueSeparation, ReportSettingValues.Separations),
            // This switches off a two-person rule over outputs the administrator is kept out of (reports.public is restricted
            // access), so admin.config alone does not change it: it also takes reports.public, as the court order register's
            // confirmation takes court-order.confirm. Neither does reports.public alone: the set command needs admin.config.
            Permission = Modules.Records.Application.Abstractions.Permissions.ReportsPublic,
        },
        new()
        {
            Key = ConfigurationKeys.PublicOutputPreparerRoles,
            Area = SettingAreas.Reports,
            Title = "Who may prepare a media blotter or public statistics",
            Description = "The roles whose members may prepare the media blotter and public statistics for issue (Command, by default). " +
                          "A role named here must hold reports.public, restricted.juvenile and restricted.sensitive in this agency, " +
                          "since preparing reads juvenile and sensitive records to leave them out. Issuing takes reports.public alone, " +
                          "so someone outside these roles can read and issue what was prepared. None: nobody prepares them.",
            Kind = SettingKind.ChoiceList,
            NamesRoles = true,
            AllowedValues = DefaultRoleChoices,
            DefaultFor = _ => ConfigurationKeys.DefaultPublicOutputPreparerRoles,
            ToCanonical = PublicOutputPreparerRoles.Canonical,
            Check = v => PublicOutputPreparerRoles.TryParse(v) is null
                ? $"PublicOutputPreparerRoles must be {PublicOutputPreparerRoles.None} or one or more of the agency's roles, separated by commas."
                : null,
            CheckForAgency = (v, ctx) =>
            {
                if (PublicOutputPreparerRoles.TryParse(v) is not { } roles)
                    return null;
                if (NamedRoles.Refusal(roles, ctx.Roles, ctx.AgencyId) is { } notNamed)
                    return $"PublicOutputPreparerRoles: {notNamed}";
                var lacking = PublicOutputPreparerRoles.Lacking(roles, ctx.Roles, ctx.AgencyId);
                return lacking.Count == 0 ? null
                    : "PublicOutputPreparerRoles: " + string.Join("; ", lacking.Select(l => $"{NamedRoles.InAList(ctx.Roles.NameOf(ctx.AgencyId, l.Role))} does not hold {string.Join(", ", l.Missing)}")) +
                      " in this agency. Give the role those permissions on the Roles page first, or leave it out.";
            },
            // It hands out the preparing of what leaves the agency, which the administrator is kept out of (reports.public is
            // restricted access): admin.config alone does not change it, as the issue separation takes reports.public too
            // (the owner's ruling on question 2, as SealedWarrantNotice and CourtOrderConfirmation take their permissions).
            Permission = Modules.Records.Application.Abstractions.Permissions.ReportsPublic,
            // PublicOutputPreparerRoles.Parse: an unparsable stored value reads as the default.
            ResolveWith = (stored, _state) => PublicOutputPreparerRoles.Canonical(
                string.Join(",", PublicOutputPreparerRoles.Parse(stored)) is { Length: > 0 } joined ? joined : PublicOutputPreparerRoles.None),
        },
        new()
        {
            Key = ConfigurationKeys.PublicStatisticsRestrictedRecords,
            Area = SettingAreas.Reports,
            Title = "Sealed and restricted records in public statistics",
            Description = "Count (recommended): public statistics count sealed, nondisclosure-restricted and internal records, as the " +
                          "agency's NIBRS submission counts them, so its published figures match what the state and the FBI publish " +
                          "from that submission. No such record is ever named, listed or put on a media blotter. LeaveOut: they are " +
                          "not counted, and every table says its figures differ from the agency's NIBRS submission.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((ReportSettingValues.CountRestricted, "Count them, as the NIBRS submission does"),
                                    (ReportSettingValues.LeaveRestrictedOut, "Leave them out")),
            DefaultFor = _ => ReportSettingValues.CountRestricted,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.PublicStatisticsRestrictedRecords, ReportSettingValues.RestrictedRecordChoices),
            // It decides what leaves the agency, which the administrator is kept out of: as the issue separation, it takes
            // reports.public as well as admin.config.
            Permission = Modules.Records.Application.Abstractions.Permissions.ReportsPublic,
        },
        new()
        {
            Key = ConfigurationKeys.BlotterMarking,
            Area = SettingAreas.Reports,
            Title = "Media blotter and public statistics marking",
            Description = $"The agency's line on every page of the media blotter and of public statistics. At most {ConfigurationKeys.MaxBlotterMarkingLength} " +
                          "characters; blank prints none.",
            Kind = SettingKind.Text,
            MaxLength = ConfigurationKeys.MaxBlotterMarkingLength,
            DefaultFor = _ => ConfigurationKeys.DefaultBlotterMarking,
            ToCanonical = Trim,
            Check = v => v.Trim().Length <= ConfigurationKeys.MaxBlotterMarkingLength ? null
                : $"BlotterMarking is at most {ConfigurationKeys.MaxBlotterMarkingLength} characters.",
        },
        new()
        {
            Key = ConfigurationKeys.BlotterNeutralChargeLabel,
            Area = SettingAreas.Reports,
            Title = "Charge label on the media blotter",
            Description = "What the media blotter prints in place of an arrest charge's name when the charge is an offense against a " +
                          "person, a robbery, a nonviolent family offense or pornography, or has no NIBRS code, since a charge's name " +
                          "can say that a family member or a child was involved; and, when charges are named by their NIBRS offense, " +
                          "when the charge's offense is not settled. The charge's level still prints. From 1 to " +
                          $"{ConfigurationKeys.MaxBlotterNeutralChargeLabelLength} characters.",
            Kind = SettingKind.Text,
            MaxLength = ConfigurationKeys.MaxBlotterNeutralChargeLabelLength,
            DefaultFor = _ => ConfigurationKeys.DefaultBlotterNeutralChargeLabel,
            ToCanonical = Trim,
            Check = v => !string.IsNullOrWhiteSpace(v) && v.Trim().Length <= ConfigurationKeys.MaxBlotterNeutralChargeLabelLength ? null
                : $"BlotterNeutralChargeLabel is printed in place of a charge's name, from 1 to {ConfigurationKeys.MaxBlotterNeutralChargeLabelLength} characters.",
        },
        new()
        {
            Key = ConfigurationKeys.BlotterChargeWording,
            Area = SettingAreas.Reports,
            Title = "Charge names on the media blotter",
            Description = "How the media blotter names an arrest's charge. NibrsOffense prints the FBI's name for the charge's NIBRS " +
                          "offense (\"Burglary/Breaking & Entering\"), as it names an incident's offenses. CatalogDescription prints the " +
                          "charge catalog's description, which can name a family member, a child or a protective order. Either way, a " +
                          "charge whose kind can reveal family violence or a child prints the charge label above, and a charge the " +
                          "catalog maps to several NIBRS offenses, none of them settled for the arrest, prints it too under NibrsOffense.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((ReportSettingValues.NibrsOffenseName, "The NIBRS offense name"),
                                    (ReportSettingValues.CatalogDescription, "The charge catalog's description")),
            DefaultFor = _ => ReportSettingValues.NibrsOffenseName,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.BlotterChargeWording, ReportSettingValues.ChargeWordings),
        },

        // ---- Maps ----
        new()
        {
            Key = ConfigurationKeys.MapStartCoordinates,
            Area = SettingAreas.Maps,
            Title = "Map starting point",
            Description = "Latitude and longitude, in decimal degrees, the location map opens on, for example 30.2672,-97.7431.",
            Kind = SettingKind.Coordinates,
            DefaultFor = _ => ConfigurationKeys.DefaultMapStartCoordinates,
            ToCanonical = MapCoordinates.Canonical,
            Check = v => MapCoordinates.IsValid(v) ? null
                : "MapStartCoordinates must be latitude,longitude in decimal degrees, latitude -90 to 90 and longitude -180 to 180, for example 30.2672,-97.7431.",
            // The map pages use any two numbers that parse.
            ResolveWith = (stored, _state) => MapCoordinates.TryParse(stored, out _, out _) ? MapCoordinates.Canonical(stored!) : ConfigurationKeys.DefaultMapStartCoordinates,
        },

        // ---- Hot spots on the analytics map (roadmap 2.8) ----
        new()
        {
            Key = ConfigurationKeys.HotSpotCellMeters,
            Area = SettingAreas.Maps,
            Title = "Hot-spot cell size (metres)",
            Description = "The side, in metres, of each square of the hot-spot layer on the analytics map. A smaller square shows more detail and is more likely to hold fewer than the minimum count and be left out. From 100 to 2,000; a change takes effect on the next load of the map.",
            Kind = SettingKind.WholeNumber,
            Minimum = ConfigurationKeys.MinHotSpotCellMeters,
            Maximum = ConfigurationKeys.MaxHotSpotCellMeters,
            DefaultFor = _ => ConfigurationKeys.DefaultHotSpotCellMeters.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(ConfigurationKeys.MinHotSpotCellMeters, ConfigurationKeys.MaxHotSpotCellMeters,
                $"HotSpotCellMeters must be a whole number between {ConfigurationKeys.MinHotSpotCellMeters} and {ConfigurationKeys.MaxHotSpotCellMeters}."),
            // HotSpotSettings.CellMeters: a whole number in range, otherwise the default.
            ResolveWith = (stored, _state) => Modules.Records.Application.Reports.Queries.HotSpotSettings.CellMeters(stored).ToString(),
        },
        new()
        {
            Key = ConfigurationKeys.HotSpotWindowDays,
            Area = SettingAreas.Maps,
            Title = "Hot-spot window (days)",
            Description = "How many days, ending today, the hot-spot layer on the analytics map counts, each record by its own date. From 7 to 180; a change takes effect on the next load of the map.",
            Kind = SettingKind.WholeNumber,
            Minimum = ConfigurationKeys.MinHotSpotWindowDays,
            Maximum = ConfigurationKeys.MaxHotSpotWindowDays,
            DefaultFor = _ => ConfigurationKeys.DefaultHotSpotWindowDays.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(ConfigurationKeys.MinHotSpotWindowDays, ConfigurationKeys.MaxHotSpotWindowDays,
                $"HotSpotWindowDays must be a whole number between {ConfigurationKeys.MinHotSpotWindowDays} and {ConfigurationKeys.MaxHotSpotWindowDays}."),
            // HotSpotSettings.WindowDays: a whole number in range, otherwise the default.
            ResolveWith = (stored, _state) => Modules.Records.Application.Reports.Queries.HotSpotSettings.WindowDays(stored).ToString(),
        },
        new()
        {
            Key = ConfigurationKeys.HotSpotMinimumCount,
            Area = SettingAreas.Maps,
            Title = "Hot-spot minimum count",
            Description = "The fewest records a hot-spot square must hold to be shown. A square below it is left out, so no square can point at one house or one person. The agency may set it higher than 3 for sparser areas, never lower. From 3 to 100; a change takes effect on the next load of the map.",
            Kind = SettingKind.WholeNumber,
            Minimum = ConfigurationKeys.MinHotSpotMinimumCount,
            Maximum = ConfigurationKeys.MaxHotSpotMinimumCount,
            DefaultFor = _ => ConfigurationKeys.DefaultHotSpotMinimumCount.ToString(),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(ConfigurationKeys.MinHotSpotMinimumCount, ConfigurationKeys.MaxHotSpotMinimumCount,
                $"HotSpotMinimumCount must be a whole number between {ConfigurationKeys.MinHotSpotMinimumCount} and {ConfigurationKeys.MaxHotSpotMinimumCount}."),
            // HotSpotSettings.MinimumCount: a whole number in range, otherwise the default.
            ResolveWith = (stored, _state) => Modules.Records.Application.Reports.Queries.HotSpotSettings.MinimumCount(stored).ToString(),
        },

        // ---- Maintenance notice (2.9) ----
        new()
        {
            Key = ConfigurationKeys.MaintenanceNoticeMessage,
            Area = SettingAreas.Notices,
            Title = "Maintenance notice",
            Description = $"A message shown as a banner to everyone signed in to your agency until the time below, for example \"The system restarts for an update; save your work first.\" The banner shows the scheduled time in your agency's time zone, so the message need not repeat it. At most {ConfigurationKeys.MaxMaintenanceNoticeLength} characters. Unset, no banner. Reset it after the maintenance.",
            Kind = SettingKind.Text,
            MaxLength = ConfigurationKeys.MaxMaintenanceNoticeLength,
            UnsetMeans = "No banner",
            DefaultFor = _ => null,
            ToCanonical = Trim,
            Check = v => !string.IsNullOrWhiteSpace(v) && v.Trim().Length <= ConfigurationKeys.MaxMaintenanceNoticeLength ? null
                : $"MaintenanceNoticeMessage is the text of the banner, from 1 to {ConfigurationKeys.MaxMaintenanceNoticeLength} characters. Reset the setting to remove the banner.",
            ResolveWith = (stored, _state) => MaintenanceNotice.Message(stored),
        },
        new()
        {
            Key = ConfigurationKeys.MaintenanceNoticeAtUtc,
            Area = SettingAreas.Notices,
            Title = "Maintenance time (UTC)",
            Description = "When the maintenance begins, as a UTC date and time such as 2026-12-07T09:07:00Z. The banner shows until then and the notice has no effect without it.",
            Kind = SettingKind.Text,
            UnsetMeans = "No banner",
            DefaultFor = _ => null,
            ToCanonical = v => MaintenanceNotice.TryParseAt(v, out var at) ? MaintenanceNotice.Canonical(at) : v.Trim(),
            Check = v => MaintenanceNotice.TryParseAt(v, out _) ? null
                : "MaintenanceNoticeAtUtc must be a UTC date and time, for example 2026-12-07T09:07:00Z. Reset the setting to remove the banner.",
            ResolveWith = (stored, _state) => MaintenanceNotice.TryParseAt(stored, out var at) ? MaintenanceNotice.Canonical(at) : null,
        },

        // ---- Users and roles (roadmap 1.3R) ----
        new()
        {
            Key = ConfigurationKeys.AssignmentEndingNoticeDays,
            Area = SettingAreas.UsersAndRoles,
            Title = "Mark assignments about to end (days)",
            Description = "How many days ahead the personnel and role screens mark a unit assignment, or a role given for dates, that is " +
                          "about to end. An assignment ends on its last day either way. 0 marks none.",
            Kind = SettingKind.WholeNumber,
            Minimum = ConfigurationKeys.MinAssignmentEndingNoticeDays,
            Maximum = ConfigurationKeys.MaxAssignmentEndingNoticeDays,
            DefaultFor = _ => ConfigurationKeys.DefaultAssignmentEndingNoticeDays.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(ConfigurationKeys.MinAssignmentEndingNoticeDays, ConfigurationKeys.MaxAssignmentEndingNoticeDays,
                $"AssignmentEndingNoticeDays must be a whole number of days between {ConfigurationKeys.MinAssignmentEndingNoticeDays} and {ConfigurationKeys.MaxAssignmentEndingNoticeDays}."),
        },

        // ---- Search (roadmap 1.14, D19): agency choices no law fixes ----
        new()
        {
            Key = ConfigurationKeys.SearchResultsPerGroup,
            Area = SettingAreas.Search,
            Title = "Results shown for each kind",
            Description = "How many persons, locations, incidents and so on the search shows for each kind before \"More\". " +
                          "\"More\" lists the rest of that kind, up to 200.",
            Kind = SettingKind.WholeNumber,
            Minimum = ConfigurationKeys.MinSearchResultsPerGroup,
            Maximum = ConfigurationKeys.MaxSearchResultsPerGroup,
            DefaultFor = _ => ConfigurationKeys.DefaultSearchResultsPerGroup.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(ConfigurationKeys.MinSearchResultsPerGroup, ConfigurationKeys.MaxSearchResultsPerGroup,
                $"SearchResultsPerGroup must be a whole number between {ConfigurationKeys.MinSearchResultsPerGroup} and {ConfigurationKeys.MaxSearchResultsPerGroup}."),
        },
        new()
        {
            Key = ConfigurationKeys.SearchSoundsLike,
            Area = SettingAreas.Search,
            Title = "Names that sound alike",
            Description = "On: a search for a person also lists, after the exact matches and marked as such, persons whose last or " +
                          "first name sounds like a word typed (Smyth for Smith), the commonest way a misspelt name is missed. " +
                          "Off: only names that match what was typed.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((SearchSettings.On, "On: list names that sound alike"), (SearchSettings.Off, "Off: exact matches only")),
            DefaultFor = _ => ConfigurationKeys.DefaultSearchSoundsLike,
            ToCanonical = v => SearchSettings.Parse(v) ?? v.Trim(),
            Check = ChoiceCheck(ConfigurationKeys.SearchSoundsLike, [SearchSettings.On, SearchSettings.Off]),
        },

        // ---- Each user's own list of recently opened records (roadmap 5.1) ----
        new()
        {
            Key = ConfigurationKeys.RecentRecordsDays,
            Area = SettingAreas.RecentRecords,
            Title = "Days a record stays under Recent",
            Description = "How many days after a user last opened a record it stays on their own Recent list. Only the user sees the list, " +
                          "and they can clear it. The audit log is separate and is not shortened by this.",
            Kind = SettingKind.WholeNumber,
            Minimum = ConfigurationKeys.MinRecentRecordsDays,
            Maximum = ConfigurationKeys.MaxRecentRecordsDays,
            DefaultFor = _ => ConfigurationKeys.DefaultRecentRecordsDays.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(ConfigurationKeys.MinRecentRecordsDays, ConfigurationKeys.MaxRecentRecordsDays,
                $"RecentRecordsDays must be a whole number of days between {ConfigurationKeys.MinRecentRecordsDays} and {ConfigurationKeys.MaxRecentRecordsDays}."),
        },

        // ---- The home page's notifications (roadmap 4.4) ----
        new()
        {
            Key = ConfigurationKeys.WorkNoticeDays,
            Area = SettingAreas.HomePage,
            Title = "Days a notification stays",
            Description = "How many days a notification, such as a report that was returned or a case that was assigned, stays on a user's " +
                          "home page when they do not clear it. Each user sees only their own. The record keeps its own history.",
            Kind = SettingKind.WholeNumber,
            Minimum = ConfigurationKeys.MinWorkNoticeDays,
            Maximum = ConfigurationKeys.MaxWorkNoticeDays,
            DefaultFor = _ => ConfigurationKeys.DefaultWorkNoticeDays.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(ConfigurationKeys.MinWorkNoticeDays, ConfigurationKeys.MaxWorkNoticeDays,
                $"WorkNoticeDays must be a whole number of days between {ConfigurationKeys.MinWorkNoticeDays} and {ConfigurationKeys.MaxWorkNoticeDays}."),
        },

        // ---- Sign-in and sessions (roadmap 1.5): who stays signed in is user administration, so admin.users too (D9) ----
        new()
        {
            Key = ConfigurationKeys.SessionAbsoluteLimitHours,
            Area = SettingAreas.SignInAndSessions,
            Title = "Session limit (hours)",
            Description = "How many hours after signing in a session ends, however active the user is; they then sign in again with " +
                          "their password and second factor. Someone who belongs to several agencies gets the shortest limit among them. " +
                          "A change reaches sessions already open within a minute or two.",
            Kind = SettingKind.WholeNumber,
            Layers = SettingLayers.Region | SettingLayers.Agency,
            StricterIs = Stricter.Lower,
            Minimum = ConfigurationKeys.MinSessionAbsoluteLimitHours,
            Maximum = ConfigurationKeys.MaxSessionAbsoluteLimitHours,
            DefaultFor = _ => ConfigurationKeys.DefaultSessionAbsoluteLimitHours.ToString(global::System.Globalization.CultureInfo.InvariantCulture),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(ConfigurationKeys.MinSessionAbsoluteLimitHours, ConfigurationKeys.MaxSessionAbsoluteLimitHours,
                $"SessionAbsoluteLimitHours must be a whole number of hours from {ConfigurationKeys.MinSessionAbsoluteLimitHours} " +
                $"to {ConfigurationKeys.MaxSessionAbsoluteLimitHours}."),
            LegalBasisFor = _ => "CJIS Security Policy IA-5 j (10) and IA-5 o (2): a session is re-authenticated at least every 12 hours.",
            Permission = Modules.Records.Application.Abstractions.Permissions.AdminUsers,
        },
        new()
        {
            Key = ConfigurationKeys.SessionIdleLockMinutes,
            Area = SettingAreas.SignInAndSessions,
            Title = "Idle lock (minutes)",
            Description = "How many minutes without typing, clicking or scrolling lock a session. A locked session can do nothing " +
                          "until the user gives their password again, and their authenticator or recovery code too once they have " +
                          $"been away {ConfigurationKeys.SessionUnlockSecondFactorMinutes} minutes. Someone who belongs to several agencies " +
                          "gets the shortest among them. The server applies a change to sessions already open within a minute or two; " +
                          "a page already open learns of it when it next checks.",
            Kind = SettingKind.WholeNumber,
            Layers = SettingLayers.Region | SettingLayers.Agency,
            StricterIs = Stricter.Lower,
            Minimum = ConfigurationKeys.MinSessionIdleLockMinutes,
            Maximum = ConfigurationKeys.MaxSessionIdleLockMinutes,
            DefaultFor = _ => ConfigurationKeys.DefaultSessionIdleLockMinutes.ToString(global::System.Globalization.CultureInfo.InvariantCulture),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(ConfigurationKeys.MinSessionIdleLockMinutes, ConfigurationKeys.MaxSessionIdleLockMinutes,
                $"SessionIdleLockMinutes must be a whole number of minutes from {ConfigurationKeys.MinSessionIdleLockMinutes} " +
                $"to {ConfigurationKeys.MaxSessionIdleLockMinutes}."),
            LegalBasisFor = _ => "CJIS Security Policy IA-5 j (11) and AC-11: a session locks after at most 30 minutes of inactivity.",
            Permission = Modules.Records.Application.Abstractions.Permissions.AdminUsers,
        },
        new()
        {
            Key = ConfigurationKeys.PrivilegedReauthenticationMinutes,
            Area = SettingAreas.SignInAndSessions,
            Title = "Password again for administrator changes (minutes)",
            Description = "How long after giving their password an administrator may keep making changes to users, roles, units, agencies, " +
                          "outside systems' keys, and sign-in and audit settings before they are asked for it again. 0 asks before every change. " +
                          "Reading is never asked for. The same time applies to anyone who replaces their own authenticator app or recovery codes. " +
                          "Someone who belongs to several agencies gets the shortest among them. " +
                          "A change reaches sessions already open within a minute or two.",
            Kind = SettingKind.WholeNumber,
            Layers = SettingLayers.Region | SettingLayers.Agency,
            StricterIs = Stricter.Lower,
            Minimum = ConfigurationKeys.MinPrivilegedReauthenticationMinutes,
            Maximum = ConfigurationKeys.MaxPrivilegedReauthenticationMinutes,
            DefaultFor = _ => ConfigurationKeys.DefaultPrivilegedReauthenticationMinutes.ToString(global::System.Globalization.CultureInfo.InvariantCulture),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(ConfigurationKeys.MinPrivilegedReauthenticationMinutes, ConfigurationKeys.MaxPrivilegedReauthenticationMinutes,
                $"PrivilegedReauthenticationMinutes must be a whole number of minutes from {ConfigurationKeys.MinPrivilegedReauthenticationMinutes} " +
                $"to {ConfigurationKeys.MaxPrivilegedReauthenticationMinutes}."),
            LegalBasisFor = _ => "CJIS Security Policy IA-11: a user is authenticated again before a privileged function.",
            Permission = Modules.Records.Application.Abstractions.Permissions.AdminUsers,
        },
        new()
        {
            Key = ConfigurationKeys.PasswordMinimumLength,
            Area = SettingAreas.SignInAndSessions,
            Title = "Minimum password length",
            Description = "The fewest characters a password may have, spaces included. There are no other composition rules: a long " +
                          $"passphrase of ordinary words is welcome, up to {ConfigurationKeys.MaxPasswordLength} characters. Applies to " +
                          "accounts whose own agency is this one, when a password is set or changed, not to passwords already set. " +
                          "Every password is also refused when it is on the list of common passwords bundled with the application " +
                          $"(version {ConfigurationKeys.BannedPasswordListVersion}), or contains the person's name, user name or e-mail " +
                          "name, the agency's name or code, or \"Authority Records\".",
            Kind = SettingKind.WholeNumber,
            StricterIs = Stricter.Higher,
            Minimum = ConfigurationKeys.MinPasswordMinimumLength,
            Maximum = ConfigurationKeys.MaxPasswordMinimumLength,
            DefaultFor = _ => ConfigurationKeys.DefaultPasswordMinimumLength.ToString(global::System.Globalization.CultureInfo.InvariantCulture),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(ConfigurationKeys.MinPasswordMinimumLength, ConfigurationKeys.MaxPasswordMinimumLength,
                $"PasswordMinimumLength must be a whole number of characters from {ConfigurationKeys.MinPasswordMinimumLength} " +
                $"to {ConfigurationKeys.MaxPasswordMinimumLength}."),
            LegalBasisFor = _ => "CJIS Security Policy IA-5(1)(a)(5): a password has at least 8 characters.",
            Permission = Modules.Records.Application.Abstractions.Permissions.AdminUsers,
        },
        new()
        {
            Key = ConfigurationKeys.PasswordMaxAgeDays,
            Area = SettingAreas.SignInAndSessions,
            Title = "Longest password age (days)",
            Description = "How many days a password may be used. The first sign-in after that asks for a new one before anything else. " +
                          "Applies to accounts whose own agency is this one, and counts from the day each person last set their password, " +
                          "or, for a password set before this was kept, from the first sign-in after that. A sign-in also asks for a new " +
                          "password when the one used has come onto the list of common or leaked passwords. A shorter age applies from the " +
                          "next sign-in. Whoever is asked for a new password sets it before they go on in any other session they have open, " +
                          "and those sessions end when it is set.",
            Kind = SettingKind.WholeNumber,
            StricterIs = Stricter.Lower,
            Minimum = ConfigurationKeys.MinPasswordMaxAgeDays,
            Maximum = ConfigurationKeys.MaxPasswordMaxAgeDays,
            DefaultFor = _ => ConfigurationKeys.DefaultPasswordMaxAgeDays.ToString(global::System.Globalization.CultureInfo.InvariantCulture),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(ConfigurationKeys.MinPasswordMaxAgeDays, ConfigurationKeys.MaxPasswordMaxAgeDays,
                $"PasswordMaxAgeDays must be a whole number of days from {ConfigurationKeys.MinPasswordMaxAgeDays} " +
                $"to {ConfigurationKeys.MaxPasswordMaxAgeDays}."),
            LegalBasisFor = _ => "CJIS Security Policy IA-5 f: authenticators are changed annually, read here to include passwords.",
            Permission = Modules.Records.Application.Abstractions.Permissions.AdminUsers,
        },

        // ---- Keyboard shortcuts (roadmap 5.3 and 3.11, D12): the region's, the agency's over them, and a person's own over both ----
        Shortcut(ConfigurationKeys.HotkeyNew, "New", "start a new record", ClientHotkeysDto.Default.New),
        Shortcut(ConfigurationKeys.HotkeyModify, "Modify", "open a record for editing", ClientHotkeysDto.Default.Modify),
        Shortcut(ConfigurationKeys.HotkeySave, "Save", "save", ClientHotkeysDto.Default.Save),
        Shortcut(ConfigurationKeys.HotkeyRelease, "Release", "stop editing and release the record's lock", ClientHotkeysDto.Default.Release),

        // ---- Display (roadmap 3.11, D26): a person's own defaults, used on a device where they have chosen nothing ----
        new()
        {
            Key = ConfigurationKeys.Theme,
            Area = SettingAreas.Display,
            Title = "Screen theme",
            Description = "Whether the screens are light or dark. System follows the device. A choice made on a device comes first on that device.",
            Kind = SettingKind.Choice,
            Purpose = SettingPurpose.Experience,
            Layers = SettingLayers.User,
            AllowedValues = Choices((DisplayThemes.System, "System"), (DisplayThemes.Light, "Light"), (DisplayThemes.Dark, "Dark")),
            DefaultFor = _ => DisplayThemes.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.Theme, DisplayThemes.All),
        },
        new()
        {
            Key = ConfigurationKeys.Density,
            Area = SettingAreas.Display,
            Title = "Screen density",
            Description = "How large the controls and rows are. Automatic makes them larger where there is a touch screen. A choice made on a device " +
                          "comes first on that device.",
            Kind = SettingKind.Choice,
            Purpose = SettingPurpose.Experience,
            Layers = SettingLayers.User,
            AllowedValues = Choices(
                (DisplayDensities.Automatic, "Automatic"), (DisplayDensities.Standard, "Standard"),
                (DisplayDensities.Comfortable, "Touch"), (DisplayDensities.Compact, "Compact")),
            DefaultFor = _ => DisplayDensities.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.Density, DisplayDensities.All),
        },

        // ---- A person's own lists (roadmap 3.11 PR 9b): the columns each leaves out and the filter it starts with ----
        .. ListSettings.Definitions(),

        // ---- By role (roadmap 3.11, D20 to D22): what an agency gives the people of a role, and whose settings somebody with several gets ----
        new()
        {
            Key = ConfigurationKeys.StartingScreen,
            Area = SettingAreas.Display,
            Title = "Starting screen",
            Description = "Where a person starts after signing in or changing agency: the home page, the first record list they can read, or search. A screen the " +
                          "person can't open is passed over for them. An agency may set it for everyone or for a role, and a person may choose " +
                          "their own unless it is locked.",
            Kind = SettingKind.Choice,
            Purpose = SettingPurpose.Experience,
            Layers = SettingLayers.Agency | SettingLayers.Role | SettingLayers.User,
            AllowedValues = Choices(
                (StartingScreens.Home, "Home"), (StartingScreens.FirstList, "First list they can read"), (StartingScreens.Search, "Search")),
            OpenedBy = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
            {
                [StartingScreens.Home] = [Abstractions.Permissions.RecordsRead],
                [StartingScreens.FirstList] = RecordListReads,
                [StartingScreens.Search] = [Abstractions.Permissions.RecordsRead],
            },
            DefaultFor = _ => StartingScreens.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.StartingScreen, StartingScreens.All),
        },
        // ---- The home page (Documents/specs/web-home.md): what it shows of the work a person may do. Permission says what a
        // person may do; these say what their job is. None opens a queue to anybody: each card is read with its own permission. ----
        HomeWorkSetting(ConfigurationKeys.HomeReviewWork, "Home page: review queues",
            "the reports, supplements, arrest reports, field contacts and requests to reopen that wait for a reviewer"),
        HomeWorkSetting(ConfigurationKeys.HomeCaseQueues, "Home page: case queues",
            "the cases to screen, to assign and to approve, and those to watch"),
        HomeWorkSetting(ConfigurationKeys.HomeRecordsWork, "Home page: records queues",
            "the records unit's work: reports to check, incoming data, records requests, state reports to fix, possible duplicate names and cases ready to file"),
        new()
        {
            Key = ConfigurationKeys.HomeNewButtons,
            Area = SettingAreas.Display,
            Title = "Home page: New buttons",
            Description = "Where the home page has the buttons that start an incident report, arrest, citation or field contact: first on the page, " +
                          "under what is waiting, or not at all (the menu and each list still start one). Automatic goes by the person's roles: " +
                          "first for an officer, lower for a patrol supervisor. " + HomeNote,
            Kind = SettingKind.Choice,
            Purpose = SettingPurpose.Experience,
            Layers = SettingLayers.Agency | SettingLayers.Role | SettingLayers.User,
            AllowedValues = Choices(
                (HomeNewButtonPlaces.Automatic, "Automatic"), (HomeNewButtonPlaces.First, "First on the page"),
                (HomeNewButtonPlaces.Lower, "Under what is waiting"), (HomeNewButtonPlaces.Hidden, "Not shown")),
            DefaultFor = _ => HomeNewButtonPlaces.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.HomeNewButtons, HomeNewButtonPlaces.All),
        },
        new()
        {
            Key = ConfigurationKeys.HomeNumbers,
            Area = SettingAreas.Display,
            Title = "Home page: the agency's numbers",
            Description = "How much of the agency's numbers the foot of the home page shows to somebody who may run reports: the counts with " +
                          "the trend and the most reported offenses, three counts on one row, or nothing (the Analytics page has them all). " +
                          "Automatic goes by the person's roles: in full for command staff and analysts, three counts for a supervisor. " + HomeNote,
            Kind = SettingKind.Choice,
            Purpose = SettingPurpose.Experience,
            Layers = SettingLayers.Agency | SettingLayers.Role | SettingLayers.User,
            AllowedValues = Choices(
                (HomeNumberSizes.Automatic, "Automatic"), (HomeNumberSizes.Full, "In full"),
                (HomeNumberSizes.Brief, "Three counts"), (HomeNumberSizes.Hidden, "Not shown")),
            DefaultFor = _ => HomeNumberSizes.Default,
            ToCanonical = Trim,
            Check = ChoiceCheck(ConfigurationKeys.HomeNumbers, HomeNumberSizes.All),
        },
        new()
        {
            Key = ConfigurationKeys.RoleOrder,
            Area = SettingAreas.Display,
            Title = "Role order",
            Description = "The agency's roles from the highest-ranked down. Somebody who holds several gets the settings of the first of them, " +
                          "such as its starting screen. It decides nothing about access: what a person may do comes from all their roles, " +
                          "whatever the order. Roles left out come after those listed.",
            Kind = SettingKind.ChoiceList,
            Ordered = true,
            Purpose = SettingPurpose.Experience,
            Permission = Abstractions.Permissions.AdminRoles,
            NamesRoles = true,
            AllowedValues = DefaultRoleChoices,
            DefaultFor = _ => RoleOrder.DefaultValue,
            ToCanonical = RoleOrder.Canonical,
            Check = RoleOrder.Problem,
            CheckForAgency = (v, ctx) => RoleOrder.Unknown(v, ctx.Roles, ctx.AgencyId) is { Count: > 0 } unknown
                ? $"RoleOrder: {string.Join(", ", unknown)} {(unknown.Count == 1 ? "is not a role" : "are not roles")} of this agency."
                : null,
        },

        // ---- Audit: the audit log's own settings (roadmap 1.4, D6 and D20), changed only through SetAuditSettingsCommand ----
        new()
        {
            Key = ConfigurationKeys.AuditAccessRetentionDays,
            Area = SettingAreas.Audit,
            Title = "How long access entries are kept",
            Description = "How many days the agency's access entries in the audit log are kept: views, searches, prints, exports, " +
                          $"sign-ins and refusals. From {ConfigurationKeys.MinAuditAccessRetentionDays} (one year, the CJIS minimum) to " +
                          $"{ConfigurationKeys.MaxAuditAccessRetentionDays}; three years by default, a whole triennial audit by the " +
                          "state's CJIS Systems Agency. Change, account and integrity entries are never removed. Older access " +
                          "entries are removed daily, behind a checkpoint that keeps the log verifiable. A longer period applies at " +
                          "once; a shorter one at least 30 days after it is saved, so nobody can shorten it and remove their own entries " +
                          "the same day. Each change of the period is recorded in the audit log.",
            Kind = SettingKind.WholeNumber,
            StricterIs = Stricter.Higher,
            Minimum = ConfigurationKeys.MinAuditAccessRetentionDays,
            Maximum = ConfigurationKeys.MaxAuditAccessRetentionDays,
            DefaultFor = _ => ConfigurationKeys.DefaultAuditAccessRetentionDays.ToString(global::System.Globalization.CultureInfo.InvariantCulture),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(ConfigurationKeys.MinAuditAccessRetentionDays, ConfigurationKeys.MaxAuditAccessRetentionDays,
                $"AuditAccessRetentionDays must be a whole number of days from {ConfigurationKeys.MinAuditAccessRetentionDays} " +
                $"to {ConfigurationKeys.MaxAuditAccessRetentionDays}."),
            LegalBasisFor = _ => "CJIS Security Policy AU-11: audit records are kept for at least one year.",
            Permission = Modules.Records.Application.Abstractions.Permissions.AuditManage,
            Scope = SettingScope.Audit,
        },
        new()
        {
            Key = ConfigurationKeys.AuditPurgeSuspended,
            Area = SettingAreas.Audit,
            Title = "Keep every access entry",
            Description = "While yes, none of the agency's access entries is removed, however old: for litigation or an internal " +
                          "investigation. Once it is no again, entries older than the retention period are removed 30 days later, " +
                          "as after a shorter period is saved. Each hold and its end is recorded in the audit log.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((AuditSettingValues.False, "No: remove access entries older than the retention period"),
                                    (AuditSettingValues.True, "Yes: remove none")),
            DefaultFor = _ => AuditSettingValues.False,
            ToCanonical = AuditSettingValues.Canonical,
            Check = ChoiceCheck(ConfigurationKeys.AuditPurgeSuspended, AuditSettingValues.TrueOrFalse),
            Permission = Modules.Records.Application.Abstractions.Permissions.AuditManage,
            Scope = SettingScope.Audit,
        },
        new()
        {
            Key = ConfigurationKeys.AuditRecordReferenceReads,
            Area = SettingAreas.Audit,
            Title = "Record every reference read",
            Description = "Whether the audit log also records successful reference reads: picklists, the charge catalog, settings " +
                          "reads and lock state. They hold no criminal justice information or person data, so by " +
                          "default they are recorded only when refused or failed. Some CSAs ask for every read to be recorded. It " +
                          "only adds entries: no kind of record access can be left out of the audit log. A change applies from the " +
                          "next reference read (within a minute on another server). Lock renewals are not reads and are not recorded.",
            Kind = SettingKind.Choice,
            AllowedValues = Choices((AuditSettingValues.False, "No: only refused and failed reference reads"),
                                    (AuditSettingValues.True, "Yes: every reference read")),
            DefaultFor = _ => AuditSettingValues.False,
            ToCanonical = AuditSettingValues.Canonical,
            Check = ChoiceCheck(ConfigurationKeys.AuditRecordReferenceReads, AuditSettingValues.TrueOrFalse),
            LegalBasisFor = _ => "CJIS Security Policy AU-12 b: designated staff select which events are logged.",
            Permission = Modules.Records.Application.Abstractions.Permissions.AuditManage,
            Scope = SettingScope.Audit,
        },
        new()
        {
            Key = ConfigurationKeys.AuditIdentifierLookupsPerHour,
            Area = SettingAreas.Audit,
            Title = "Identifier lookups per hour",
            Description = "How many different identifiers (an SSN, a license, a phone number, a date of birth...) each user may look " +
                          "up in the audit log in an hour, to find who searched for or recorded it. Each lookup tests the value " +
                          "against the whole log, so the limit keeps anyone from trying guesses at a number with few possible " +
                          "values. Looking up the same identifier again within the hour (the next page, another filter) does not " +
                          "count again. Every lookup is recorded in the audit log, with the identifier's token, never the " +
                          $"identifier. From {ConfigurationKeys.MinAuditIdentifierLookupsPerHour} (the lookup is off) to " +
                          $"{ConfigurationKeys.MaxAuditIdentifierLookupsPerHour}; {ConfigurationKeys.DefaultAuditIdentifierLookupsPerHour} " +
                          "by default. A change applies from the next lookup.",
            Kind = SettingKind.WholeNumber,
            Minimum = ConfigurationKeys.MinAuditIdentifierLookupsPerHour,
            Maximum = ConfigurationKeys.MaxAuditIdentifierLookupsPerHour,
            DefaultFor = _ => ConfigurationKeys.DefaultAuditIdentifierLookupsPerHour.ToString(global::System.Globalization.CultureInfo.InvariantCulture),
            ToCanonical = WholeNumber,
            Check = WholeNumberCheck(ConfigurationKeys.MinAuditIdentifierLookupsPerHour, ConfigurationKeys.MaxAuditIdentifierLookupsPerHour,
                $"AuditIdentifierLookupsPerHour must be a whole number from {ConfigurationKeys.MinAuditIdentifierLookupsPerHour} " +
                $"to {ConfigurationKeys.MaxAuditIdentifierLookupsPerHour}."),
            Permission = Modules.Records.Application.Abstractions.Permissions.AuditManage,
            Scope = SettingScope.Audit,
        },

        // ---- System: written by the application, never by an administrator ----
        new()
        {
            Key = ConfigurationKeys.ReadModelRebuildSchedule,
            Area = SettingAreas.System,
            Title = "Read model rebuild schedule",
            Description = "Declared but not read by anything yet; hidden until a follow-up wires it up or removes it.",
            Kind = SettingKind.Text,
            Scope = SettingScope.System,
            DefaultFor = _ => "Off",
        },
        new()
        {
            Key = ConfigurationKeys.ReadModelRebuildLastRunUtc,
            Area = SettingAreas.System,
            Title = "Last read model rebuild",
            Description = "Declared but not written by anything yet.",
            Kind = SettingKind.Text,
            Scope = SettingScope.System,
            DefaultFor = _ => null,
        },
        WaitingSetting(ConfigurationKeys.EvidenceIntakeWitnessPending, "Witnessed intake, the change that waits"),
        WaitingSetting(ConfigurationKeys.EvidenceCategoryClassesPending, "Retention class of each evidence category, the change that waits"),
        WaitingSetting(ConfigurationKeys.EvidenceRetentionRulesPending, "How long evidence is kept, the change that waits"),
        WaitingSetting(ConfigurationKeys.EvidenceDispositionSignOffsPending, "Sign-offs before evidence is disposed of, the change that waits"),
        WaitingSetting(ConfigurationKeys.EvidenceDestructionWitnessPending, "Witness of a destruction, the change that waits"),
        WaitingSetting(ConfigurationKeys.RecordsRetentionRulesIncidentsPending, "How long incident reports are kept, the change that waits"),
        WaitingSetting(ConfigurationKeys.RecordsRetentionRulesArrestsPending, "How long arrests with no incident are kept, the change that waits"),
        WaitingSetting(ConfigurationKeys.RecordsRetentionRulesCitationsPending, "How long citations with no incident are kept, the change that waits"),
        WaitingSetting(ConfigurationKeys.RecordsRetentionRulesOtherPending, "How long unused index entries are kept, the change that waits"),
        WaitingSetting(ConfigurationKeys.RetentionOffenseBandsPending, "Retention band of each offense, the change that waits"),
        WaitingSetting(ConfigurationKeys.RetentionApprovalPending, "Who may approve a destruction of records, the change that waits"),
        WaitingSetting(ConfigurationKeys.RetentionReviewDaysPending, "Days to look before a destruction is approved, the change that waits"),
        new()
        {
            Key = ConfigurationKeys.RetentionFormerStates,
            Area = SettingAreas.System,
            Title = "Former states whose records schedule still applies",
            Description = "Each state the agency left while its own schedule let records go, with the time that state's records schedule, and how " +
                          "grave it has each offense, stop applying, 30 days after the change. Written when the agency's state changes.",
            Kind = SettingKind.Text,
            Scope = SettingScope.System,
            DefaultFor = _ => null,
        },
        new()
        {
            Key = ConfigurationKeys.EvidenceFormerStates,
            Area = SettingAreas.System,
            Title = "Former states whose evidence rules still apply",
            Description = "Each state the agency left while it held evidence, with the time its evidence rules stop applying, 30 days after " +
                          "the change. Written when the agency's state changes.",
            Kind = SettingKind.Text,
            Scope = SettingScope.System,
            DefaultFor = _ => null,
        },
        new()
        {
            Key = ConfigurationKeys.AddedFieldsEnabled,
            Area = SettingAreas.System,
            Title = "Fields of the agency's own on incident reports",
            Description = "Whether administrators can add fields to incident reports. Off until a public copy of a report can hold their " +
                          "answers; on for the demo, which holds no real report.",
            Kind = SettingKind.Text,
            Scope = SettingScope.System,
            DefaultFor = _ => AddedFields.AddedFieldsAvailability.Off,
        },
    ];

    /// <summary>One part of the agency's records schedule (roadmap 1.20R, D5): the rules of one <see cref="RetentionRuleSet"/>.</summary>
    private static SettingDefinition RetentionRulesSetting(RetentionRuleSet set, string waitingKey, string title, string what) => new()
    {
        Key = set.Key,
        Area = SettingAreas.RecordsRetention,
        Title = title,
        Description = $"How long {what} is kept, as Name=Rule pairs separated by commas: " +
                      (set == RetentionRuleSet.Others
                          ? "Keep, or whole years after its last use and the item of the agency's records schedule that says so, as 10y|item. "
                          : "one for each band of its gravest offense, A (the gravest) to E, and N for no offense. A rule is Keep, or whole years " +
                            "after everything in it ended and the item of the agency's records schedule that says so, as 10y|item. A report is kept " +
                            "past that until each prosecution is recorded as concluded, unless the rule adds |WithoutConclusion; and while an " +
                            "offense is not cleared, in bands A and B unless the rule adds |UnclearedToo, in the others where it adds " +
                            "|KeepUncleared. A graver band is kept at least as long as a lesser one. ") +
                      "Add |NotOnStateSchedule where the state's schedule doesn't list these records. A name left out is Keep, and nothing is " +
                      "destroyed by the passing of time alone. A stricter rule applies at once; a looser one, 30 days after the change. Needs " +
                      "retention.approve as well.",
        Kind = SettingKind.Structured,
        AllowedValues = set.Slots.Select(s => new SettingChoice(s.Name, s.Band is { } band
            ? band == RetentionBand.N ? "No offense" : $"Band {band}"
            : "Unused index entries")).ToList(),
        DefaultFor = _ => set.DefaultValue,
        ToCanonical = v => set.TryParse(v, out var rules, out _) ? set.Write(rules) : v,
        Check = v => !set.TryParse(v, out var rules, out var error) ? $"{set.Key}: {error}"
            : set.OrderProblem(rules) is { } problem ? $"{set.Key}: {problem}"
            : null,
        CheckForAgency = (v, context) => context.State.RecordsSchedule.Problem(set, set.FromSetting(v)) is { } problem ? $"{set.Key}: {problem}" : null,
        LegalBasisFor = state => state.RecordsSchedule.IsIssued
            ? $"{state.Name} issues a records schedule for local governments, and nothing may be kept for less than it says. Where no period of it can be applied here, a rule can only be Keep.{LeastOf(set, state.RecordsSchedule)}"
            : null,
        // A value stored in another state never goes under this one's schedule (D7).
        ResolveWith = (stored, state) => set.Write(set.InState(set.FromSetting(stored), state.RecordsSchedule)),
        Loosening = new(waitingKey, (from, to, _settings) => set.Write(set.WhileLooseningWaits(set.FromSetting(from), set.FromSetting(to)))),
        Permission = Abstractions.Permissions.RetentionApprove,
    };

    /// <summary>
    /// What the schedule allows at the least, in the form the setting takes, and what it keeps whatever the rules say (D7): offered beside the
    /// setting, applied by nothing. Empty where it has no period for any of them.
    /// </summary>
    private static string LeastOf(RetentionRuleSet set, StateRecordsSchedule schedule)
    {
        var least = set.Slots.ToDictionary(s => s.Name, schedule.Least, StringComparer.Ordinal);
        if (RetentionRuleSet.KeepsEverything(least))
            return string.Empty;
        var arrest = set == RetentionRuleSet.Incidents ? schedule.Floor(RetentionSeries.ArrestAlone, RetentionBand.D) : RetentionFloor.NotOnFile;
        return $" The least it allows is {set.Write(least)}." +
               (arrest.Kind == RetentionFloorKind.Years
                   ? $" Whatever the rules say, a report with an arrest in bands A to D is kept at least {arrest.Years} years ({arrest.Citation})." +
                     (schedule.KeepsUncleared is { } uncleared
                         ? $" A report with an offense or a charge no arrest or citation has cleared is kept for good ({uncleared}), and so is a " +
                           "report with no offense or charge of its own, even where its arrest or citation has one (driving while intoxicated, for example)."
                         : string.Empty)
                   : string.Empty);
    }

    /// <summary>Holds a loosening until it takes effect (<see cref="SettingWaits"/>): when, then the value.</summary>
    private static SettingDefinition WaitingSetting(string key, string title) => new()
    {
        Key = key,
        Area = SettingAreas.System,
        Title = title,
        Description = "A change that makes the setting looser, with the time it takes effect. Written when the setting is changed.",
        Kind = SettingKind.Text,
        Scope = SettingScope.System,
        DefaultFor = _ => null,
    };

    /// <summary>
    /// A report's default sections, stored as the sections left out (<see cref="SettingDefinition.ListsLeftOut"/>), so a
    /// section added later prints for every agency until it unticks it. The settings page ticks the sections that print.
    /// </summary>
    private static SettingDefinition PrintSectionsSetting(string key, string title, IReadOnlyList<string> allowed) => new()
    {
        Key = key,
        Area = SettingAreas.PrintsAndExports,
        Title = title,
        Description = "The sections a report prints with when someone prints it with your agency's default sections; they can still " +
                      "choose other sections for one print. Stored as the sections left out, so a section added in a later version " +
                      "prints until it is unticked here.",
        Kind = SettingKind.ChoiceList,
        ListsLeftOut = true,
        AllowedValues = allowed.Select(c => new SettingChoice(c, PrintSections.Label(c))).ToList(),
        DefaultFor = _ => PrintSections.None,
        ToCanonical = v => PrintSections.TryParse(v, allowed, out var codes, out _) ? JoinOrNone(codes, PrintSections.None) : v,
        Check = v => PrintSections.TryParse(v, allowed, out _, out var error) ? null : $"{key}: {error}",
        // PrintSections.PrintedByDefault prints every section this value does not list: none left out when unset or invalid.
        ResolveWith = (stored, _state) =>
            JoinOrNone(allowed.Except(PrintSections.PrintedByDefault(stored, allowed), StringComparer.Ordinal), PrintSections.None),
    };

    /// <summary>The wording of a letter to a court about an order (roadmap 1.20, D10).</summary>
    private static SettingDefinition CourtOrderLetterSetting(string kind, string title, string description)
    {
        var key = CourtOrderSettings.LetterTextKey(kind);
        return new()
        {
            Key = key,
            Area = SettingAreas.CourtOrders,
            Title = title,
            Description = $"{description} The order's details, and the law it rests on where that is on file, are printed above it. Have your legal " +
                          $"adviser read the wording. At most {ConfigurationKeys.MaxCourtOrderLetterLength} characters.",
            Kind = SettingKind.Text,
            MaxLength = ConfigurationKeys.MaxCourtOrderLetterLength,
            UnsetMeans = "No wording: the letter cannot be printed until there is one",
            DefaultFor = s => s.DefaultCourtOrderLetterText(kind),
            ToCanonical = Trim,
            Check = v => !string.IsNullOrWhiteSpace(v) && v.Trim().Length <= ConfigurationKeys.MaxCourtOrderLetterLength ? null
                : $"{key} is the wording of a letter to a court about an order, from 1 to {ConfigurationKeys.MaxCourtOrderLetterLength} characters. Reset the setting to use the default.",
            LegalBasisFor = s => s.CourtOrderLetterAuthority(kind) is { } law ? $"An agency in {s.Name} must send this letter where it applies ({law})." : null,
        };
    }

    /// <summary>
    /// One of the agency's compliment and complaint contacts, which the state's citation prints (Texas: Code of Criminal
    /// Procedure art. 2B.0053(b)(4)). Empty by default; offered and printed only where the state has the duty
    /// (<see cref="StateProfile.CitationComplaintContactAuthority"/>). The value is this agency's own, so it is never
    /// exported and an import leaves it as it is.
    /// </summary>
    private static SettingDefinition ComplaintContactSetting(
        string key, string title, string description, int maxLength, Func<string, bool> isShaped, string refusal) => new()
    {
        Key = key,
        IdentifiesAgency = true,
        Area = SettingAreas.Citations,
        AppliesIn = st => st.CitationComplaintContactAuthority is not null,
        Title = title,
        Description = description,
        Kind = SettingKind.Text,
        MaxLength = maxLength,
        UnsetMeans = "Not printed",
        DefaultFor = _ => null,
        ToCanonical = Trim,
        Check = v => isShaped(v) ? null : refusal,
        LegalBasisFor = s => s.CitationComplaintContactAuthority is { } law
            ? $"An agency in {s.Name} must give the telephone number, mailing address and e-mail address to make a compliment or " +
              $"complaint about each ticket, citation or warning ({law}). Printing them on the citation is one way to do that."
            : null,
        // GetCitationPrintNoticesHandler: the trimmed value when it has the shape, nothing otherwise, and nothing at all in a
        // state without the duty, whatever is stored.
        ResolveWith = (stored, s) =>
            s.CitationComplaintContactAuthority is not null && stored?.Trim() is { } value && isShaped(value) ? value : null,
    };

    private static SettingDefinition NumberFormat(string key, string title, string defaultFormat) => new()
    {
        Key = key,
        Area = SettingAreas.Numbering,
        Title = title,
        Description = "How new numbers are written: yyyy or yy is the year, mm the month, dd the day, and one run of x the sequence, " +
                      "zero-padded to its length. The year is required because the sequence restarts every year. Existing numbers never change. " +
                      "Keep a prefix or a separator such as a dash: a number of nine or ten bare digits looks like a social security or " +
                      "telephone number, so the audit trail masks it wherever someone searches for it.",
        Kind = SettingKind.NumberFormat,
        DefaultFor = _ => defaultFormat,
        // Surrounding spaces would be written into every number (" 2026-000001").
        ToCanonical = Trim,
        Check = FormatCheck(key),
        // The number generators use the stored format as it is.
        ResolveWith = (stored, _state) => stored ?? defaultFormat,
    };
}
