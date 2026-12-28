using System.Globalization;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.Reports;

/// <summary>
/// The agency's report settings, read through the settings catalog (roadmap 1.21, <c>Documents/specs/1.21-reports.md</c>,
/// "Configuration and defaults"). What the law or the specification fixes (counts follow visibility, the fixed sensitive
/// offenses, the limits) is not here: only what agencies differ on.
/// </summary>
/// <param name="State">The agency's state, which the fiscal year's default follows (D44).</param>
/// <param name="WeekStartsOn">The first day of a report week (D3).</param>
/// <param name="FiscalYearStartMonth">The month, 1 to 12, the agency's fiscal year starts in (D3).</param>
/// <param name="PeriodAnchorDate">The first day of one of the agency's 28-day periods; the others run 28 days apart (D3).</param>
/// <param name="PublicMinimumCellCount">The smallest count public statistics print (D43).</param>
/// <param name="PublicLocationPrecision">How precisely public outputs give a location (D42).</param>
/// <param name="PublicSensitiveOffensesExtra">The NIBRS codes treated as sensitive on public outputs besides the fixed ones (D39(b)).</param>
/// <param name="BlotterTimePrecision">How precisely the media blotter gives when an offense occurred (D38).</param>
/// <param name="PublicOutputIssueSeparation">Who may issue a prepared public output (D40).</param>
/// <param name="BlotterMarking">The agency's line on the media blotter and public statistics (D41).</param>
/// <remarks>
/// The owner's rulings on the spec's questions 2 and 6 are <see cref="PreparerRoles"/> and
/// <see cref="PublicStatisticsCountRestricted"/>; the ruling of 4 December on charge names is <see cref="BlotterNeutralChargeLabel"/>,
/// and that of 6 December <see cref="BlotterChargeWording"/>.
/// </remarks>
public sealed record ReportSettings(
    StateProfile State,
    DayOfWeek WeekStartsOn,
    int FiscalYearStartMonth,
    DateOnly PeriodAnchorDate,
    int PublicMinimumCellCount,
    string PublicLocationPrecision,
    IReadOnlyList<string> PublicSensitiveOffensesExtra,
    string BlotterTimePrecision,
    string PublicOutputIssueSeparation,
    string BlotterMarking)
{
    /// <summary>The agency's time zone: the calendar a run's dates and "today" are read in (D3).</summary>
    public TimeZoneInfo TimeZone { get; init; } = AgencyTimeZone.FromConfigValue(null);

    /// <summary>The agency's date at <paramref name="nowUtc"/>.</summary>
    public DateOnly Today(DateTime nowUtc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), TimeZone));

    /// <summary>What public outputs give as a place's area (1.12, D24): <see cref="ReportSettingValues.ZipArea"/> or one of <see cref="AreaLayerKinds"/>.</summary>
    public string PublicAreaLayer { get; init; } = ReportSettingValues.ZipArea;

    /// <summary>The Cases setting a case's "no recent activity" is measured against when a report runs (D9).</summary>
    public int CaseStalledAfterDays { get; init; } = ConfigurationKeys.DefaultCaseStalledAfterDays;

    /// <summary>The roles whose members may prepare a public output (the owner's ruling on question 2; default Command).</summary>
    public IReadOnlyList<string> PreparerRoles { get; init; } = [RoleNames.Command];

    /// <summary>
    /// Whether public statistics count sealed, nondisclosure-restricted and Internal records, as the NIBRS submission does (the
    /// owner's ruling on question 6; default yes, D37).
    /// </summary>
    public bool PublicStatisticsCountRestricted { get; init; } = true;

    /// <summary>
    /// What the media blotter prints in place of an arrest charge's catalog description for the offense categories that can
    /// reveal family violence or a child (the owner's ruling of 4 December; <see cref="Public.BlotterChargeNames"/>).
    /// </summary>
    public string BlotterNeutralChargeLabel { get; init; } = ConfigurationKeys.DefaultBlotterNeutralChargeLabel;

    /// <summary>
    /// How the media blotter names an arrest's charge outside the labelled categories (the owner's ruling of 6 December,
    /// ruling 2): by its NIBRS offense name (the default) or by the catalog's description.
    /// </summary>
    public string BlotterChargeWording { get; init; } = ReportSettingValues.NibrsOffenseName;

    /// <summary>True when nobody who prepared a public output, or confirmed one of its held rows, may issue it (D40).</summary>
    public bool RequiresAnotherIssuer => PublicOutputIssueSeparation != ReportSettingValues.PreparerMayIssue;

    /// <summary>Every NIBRS code public outputs treat as sensitive (D39(b)): the fixed ones and the agency's additions.</summary>
    public IReadOnlySet<string> SensitiveOffenses =>
        ReportSettingValues.FixedSensitiveOffenses.Concat(PublicSensitiveOffensesExtra).ToHashSet(StringComparer.Ordinal);

    public static async Task<ReportSettings> ReadAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        return new ReportSettings(
            settings.State,
            ReportSettingValues.Weekday(settings.Effective(ConfigurationKeys.ReportWeekStartsOn)),
            settings.EffectiveInt(ConfigurationKeys.ReportFiscalYearStartMonth),
            ReportSettingValues.AnchorDate(settings.Effective(ConfigurationKeys.ReportPeriodAnchorDate)),
            settings.EffectiveInt(ConfigurationKeys.PublicMinimumCellCount),
            settings.Effective(ConfigurationKeys.PublicLocationPrecision) ?? ReportSettingValues.HundredBlock,
            ReportSettingValues.ExtraSensitiveOffenses(settings.Effective(ConfigurationKeys.PublicSensitiveOffensesExtra)),
            settings.Effective(ConfigurationKeys.BlotterTimePrecision) ?? ReportSettingValues.ToTheHour,
            settings.Effective(ConfigurationKeys.PublicOutputIssueSeparation) ?? ReportSettingValues.AnotherUser,
            settings.Effective(ConfigurationKeys.BlotterMarking) ?? ConfigurationKeys.DefaultBlotterMarking)
        {
            TimeZone = AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId)),
            PublicAreaLayer = settings.Effective(ConfigurationKeys.PublicAreaLayer) ?? ReportSettingValues.ZipArea,
            CaseStalledAfterDays = int.TryParse(settings.Effective(ConfigurationKeys.CaseStalledAfterDays), out var stalled) && stalled is >= 1 and <= 365
                ? stalled
                : ConfigurationKeys.DefaultCaseStalledAfterDays,
            PreparerRoles = PublicOutputPreparerRoles.Parse(settings.Effective(ConfigurationKeys.PublicOutputPreparerRoles)),
            PublicStatisticsCountRestricted =
                settings.Effective(ConfigurationKeys.PublicStatisticsRestrictedRecords) != ReportSettingValues.LeaveRestrictedOut,
            BlotterNeutralChargeLabel = settings.Effective(ConfigurationKeys.BlotterNeutralChargeLabel) ?? ConfigurationKeys.DefaultBlotterNeutralChargeLabel,
            // Anything but the catalog's description is the NIBRS name: a stored value the catalog no longer accepts fails
            // to the wording that says less.
            BlotterChargeWording = settings.Effective(ConfigurationKeys.BlotterChargeWording) == ReportSettingValues.CatalogDescription
                ? ReportSettingValues.CatalogDescription
                : ReportSettingValues.NibrsOffenseName,
        };
    }
}

/// <summary>The stored forms of the report settings, parsed and checked the same way by the catalog and the reader.</summary>
public static class ReportSettingValues
{
    public const string None = "None";
    public const string DateFormat = "yyyy-MM-dd";

    /// <summary>The days a week may start on, Sunday first, as <see cref="DayOfWeek"/> names them.</summary>
    public static readonly IReadOnlyList<string> Weekdays = Enum.GetValues<DayOfWeek>().Select(d => d.ToString()).ToList();

    /// <summary>The months a fiscal year may start in, "1" to "12".</summary>
    public static readonly IReadOnlyList<string> Months = Enumerable.Range(1, 12).Select(m => m.ToString(CultureInfo.InvariantCulture)).ToList();

    public static string MonthName(string month) =>
        CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(int.Parse(month, CultureInfo.InvariantCulture));

    // PublicLocationPrecision (D42).
    public const string HundredBlock = "HundredBlock";
    public const string Area = "Area";
    public static readonly IReadOnlyList<string> LocationPrecisions = [HundredBlock, Area];

    // PublicAreaLayer (1.12, D24).
    public const string ZipArea = "Zip";
    public static readonly IReadOnlyList<string> PublicAreaChoices = [ZipArea, .. AreaLayerKinds.All];

    // BlotterTimePrecision (D38).
    public const string ToTheHour = "Hour";
    public const string ToFourHours = "FourHours";
    public const string DateWithoutTime = "DateOnly";
    public static readonly IReadOnlyList<string> TimePrecisions = [ToTheHour, ToFourHours, DateWithoutTime];

    // PublicStatisticsRestrictedRecords (D37, question 6).
    public const string CountRestricted = "Count";
    public const string LeaveRestrictedOut = "LeaveOut";
    public static readonly IReadOnlyList<string> RestrictedRecordChoices = [CountRestricted, LeaveRestrictedOut];

    // BlotterChargeWording (the owner's ruling of 6 December, ruling 2).
    public const string NibrsOffenseName = "NibrsOffense";
    public const string CatalogDescription = "CatalogDescription";
    public static readonly IReadOnlyList<string> ChargeWordings = [NibrsOffenseName, CatalogDescription];

    // PublicOutputIssueSeparation (D40).
    public const string AnotherUser = "AnotherUser";
    public const string PreparerMayIssue = "PreparerMayIssue";
    public static readonly IReadOnlyList<string> Separations = [AnotherUser, PreparerMayIssue];

    /// <summary>
    /// The NIBRS codes every public output treats as sensitive, whatever the agency sets (D39(b)): rape, sodomy, sexual
    /// assault with an object, criminal sexual contact, incest, statutory rape and human trafficking.
    /// </summary>
    public static readonly IReadOnlyList<string> FixedSensitiveOffenses = ["11A", "11B", "11C", "11D", "36A", "36B", "64A", "64B"];

    /// <summary>
    /// What <c>PublicSensitiveOffensesExtra</c> holds until an agency sets it (the owner's ruling of 6 December, ruling 2):
    /// pornography/obscene material (370), which holds child pornography, so its rows print no place. Unlike the fixed codes,
    /// an agency may take it out.
    /// </summary>
    public const string DefaultExtraSensitiveOffenses = "370";

    /// <summary>The codes an agency may add: the Group A offenses a local agency reports, but the fixed ones, in code order.</summary>
    public static readonly IReadOnlyList<NibrsOffense> ExtraSensitiveOffenseChoices =
        NibrsOffenseFields.IncidentOffenses.Where(o => !FixedSensitiveOffenses.Contains(o.Code)).ToList();

    /// <summary>The proper-case weekday, or null when the value names none.</summary>
    public static string? CanonicalWeekday(string? value) =>
        Weekdays.FirstOrDefault(d => string.Equals(d, value?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The weekday a stored value names; Sunday when it names none.</summary>
    public static DayOfWeek Weekday(string? value) =>
        CanonicalWeekday(value) is { } day ? Enum.Parse<DayOfWeek>(day) : Enum.Parse<DayOfWeek>(ConfigurationKeys.DefaultReportWeekStartsOn);

    /// <summary>A month as a plain number ("010" as "10"), or the value trimmed when it is not one.</summary>
    public static string CanonicalMonth(string value) =>
        int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var month)
            ? month.ToString(CultureInfo.InvariantCulture)
            : value.Trim();

    /// <summary>The date of a stored yyyy-MM-dd value from 2000 to 2100, or null.</summary>
    public static DateOnly? TryParseAnchorDate(string? value) =>
        DateOnly.TryParseExact(value?.Trim(), DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
        && date.Year is >= 2000 and <= 2100
            ? date
            : null;

    /// <summary>The anchor a stored value names; the default anchor when it names none.</summary>
    public static DateOnly AnchorDate(string? value) =>
        TryParseAnchorDate(value) ?? TryParseAnchorDate(ConfigurationKeys.DefaultReportPeriodAnchorDate)!.Value;

    /// <summary>
    /// The codes of a comma-separated list, upper-cased and in code order, or null when one is not a code an agency may add
    /// (a fixed sensitive code included). "None" or blank is the empty list.
    /// </summary>
    public static IReadOnlyList<string>? TryParseExtraSensitiveOffenses(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || string.Equals(value.Trim(), None, StringComparison.OrdinalIgnoreCase))
            return [];
        var asked = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => c.ToUpperInvariant())
            .ToHashSet(StringComparer.Ordinal);
        var known = ExtraSensitiveOffenseChoices.Select(o => o.Code).Where(asked.Contains).ToList();
        return known.Count == asked.Count ? known : null;
    }

    /// <summary>
    /// The codes a stored list adds that are still codes an agency may add, in code order. A code no longer accepted (one a
    /// later version made always sensitive, or no longer lists) is left out and the others kept: the setting may only make
    /// public outputs stricter, so one stale code must not drop the rest.
    /// </summary>
    public static IReadOnlyList<string> ExtraSensitiveOffenses(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return [];
        var asked = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => c.ToUpperInvariant())
            .ToHashSet(StringComparer.Ordinal);
        return ExtraSensitiveOffenseChoices.Select(o => o.Code).Where(asked.Contains).ToList();
    }

    public static string CanonicalExtraSensitiveOffenses(string value) =>
        TryParseExtraSensitiveOffenses(value) is { } codes ? (codes.Count == 0 ? None : string.Join(",", codes)) : value.Trim();
}

/// <summary>
/// The roles whose members may prepare the media blotter and public statistics (the owner's ruling on the spec's question 2,
/// <see cref="ConfigurationKeys.PublicOutputPreparerRoles"/>): the agency's choice, Command by default. A role it names must
/// hold <c>reports.public</c>, <c>restricted.juvenile</c> and <c>restricted.sensitive</c> in the agency (D27, D37), or the
/// setting refuses it; the prepare commands check the preparer's own permissions again whatever the roles hold. It may name any
/// active role of the agency, its own roles included, by key (roadmap 1.3R, R16; <see cref="Roles.NamedRoles"/>).
/// </summary>
public static class PublicOutputPreparerRoles
{
    /// <summary>The setting value that names no role: nobody may prepare a public output.</summary>
    public const string None = "None";

    /// <summary>What a role must hold in the agency to be named (D27, D37).</summary>
    public static readonly IReadOnlyList<string> Needs = [Permissions.ReportsPublic, Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive];

    /// <summary>
    /// The keys of the roles named, the default roles in the order the code lists them and then the agency's own by key, or null
    /// when one is not a role's key. "None" is the empty list; a blank value is not accepted.
    /// </summary>
    public static IReadOnlyList<string>? TryParse(string? value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;
        if (string.Equals(trimmed, None, StringComparison.OrdinalIgnoreCase))
            return [];
        var roles = trimmed.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Roles.NamedRoles.KeyOf).ToList();
        return roles.Count == 0 || roles.Any(r => r is null)
            ? null
            : [.. RoleNames.Agency.Where(roles.Contains), .. roles.OfType<string>().Where(Roles.AgencyRoleNames.IsCustomKey).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    /// <summary>The roles a stored value names; the default (Command) when it names none that parse.</summary>
    public static IReadOnlyList<string> Parse(string? value) =>
        TryParse(value) ?? TryParse(ConfigurationKeys.DefaultPublicOutputPreparerRoles)!;

    /// <summary>The stored form: the roles in <see cref="TryParse"/>'s order, or "None".</summary>
    public static string Canonical(string value) =>
        TryParse(value) is { } roles ? (roles.Count == 0 ? None : string.Join(",", roles)) : value.Trim();

    /// <summary>
    /// The named roles that lack something a preparer needs in the agency, each with what it lacks. Preparing needs each at
    /// agency scope (roadmap 1.3, PR 5: <c>PublicOutputAccess</c>), so a restricted permission the role holds for some units only
    /// is named as lacking, "at agency scope".
    /// </summary>
    public static IReadOnlyList<(string Role, IReadOnlyList<string> Missing)> Lacking(
        IEnumerable<string> roles, IAgencyRolePermissions agencyRoles, Guid agencyId) =>
        roles.Select(r =>
            {
                var grants = agencyRoles.GrantsFor(agencyId, r);
                return (Role: r, Missing: (IReadOnlyList<string>)Needs
                    .Where(p => !grants.TryGetValue(p, out var scope) || scope != PermissionScope.Agency)
                    .Select(p => grants.ContainsKey(p) ? $"{p} at agency scope" : p)
                    .ToList());
            })
            .Where(x => x.Missing.Count > 0)
            .ToList();
}
