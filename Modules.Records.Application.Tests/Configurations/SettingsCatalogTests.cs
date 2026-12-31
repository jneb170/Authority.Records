using Modules.Records.Application.Attachments;
using Modules.Records.Domain.Evidence;
using Modules.Records.Domain.Retention;
using Modules.Records.Domain.FieldContacts;
using Modules.Records.Application.Release;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Vehicles;
using System.Reflection;
using System.Text.RegularExpressions;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Citations;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Configurations.Commands.ResetAgencySetting;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Validators;
using Modules.Records.Application.Incidents;
using Modules.Records.Application.Tests.Infrastructure;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Configurations;

/// <summary>
/// The guard tests of the settings catalog (roadmap 1.26, <c>Documents/specs/1.26-agency-configuration.md</c>): every
/// key is declared, no key is read by a string literal, every default is valid, and the catalog says what each key's
/// reader actually does.
/// </summary>
public sealed class SettingsCatalogTests
{
    /// <summary>Keys are the <see cref="ConfigurationKeys"/> string constants whose value is their own name.</summary>
    // A retired setting keeps its key (stored rows and older configuration files still name it) and leaves the catalog.
    private static IReadOnlyList<string> KeyConstants() =>
        typeof(ConfigurationKeys).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f is { IsLiteral: true } && f.FieldType == typeof(string) && (string?)f.GetRawConstantValue() == f.Name)
            .Select(f => f.Name)
            .Where(k => !ConfigurationKeys.RetiredSettings.ContainsKey(k))
            .ToList();

    [Fact]
    public void A_retired_setting_is_a_key_that_left_the_catalog_and_says_where_its_choice_went()
    {
        Assert.Contains(ConfigurationKeys.InterfaceCallDrafts, ConfigurationKeys.RetiredSettings.Keys);
        Assert.All(ConfigurationKeys.RetiredSettings, retired =>
        {
            Assert.Null(SettingsCatalog.Find(retired.Key));
            Assert.Equal(retired.Key, typeof(ConfigurationKeys).GetField(retired.Key)?.GetRawConstantValue());
            Assert.EndsWith(".", retired.Value);
        });
    }

    [Fact]
    public void Every_configuration_key_is_declared_in_the_catalog()
    {
        var undeclared = KeyConstants().Where(k => SettingsCatalog.Find(k) is null).ToList();
        Assert.True(undeclared.Count == 0,
            "Declare these settings in SettingsCatalog (Modules.Records.Application/Configurations/Settings/SettingsCatalog.cs): " +
            string.Join(", ", undeclared));
    }

    [Fact]
    public void Every_catalog_key_is_a_configuration_key_declared_once()
    {
        var keys = KeyConstants();
        Assert.All(SettingsCatalog.All, d => Assert.Contains(d.Key, keys));
        Assert.Equal(SettingsCatalog.All.Count, SettingsCatalog.All.Select(d => d.Key).Distinct().Count());
    }

    [Fact]
    public void Every_string_constant_is_a_key_or_a_default()
    {
        // A key is found by its value being its name. So every other key-shaped string constant (one word, no spaces)
        // must be a Default..., and no Default... may be spelled like its own name; a key spelled otherwise
        // ("agency.foo") would escape every guard. Printed text (PrintInternalCopyLine) is not key-shaped.
        var strings = typeof(ConfigurationKeys).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Where(f => Regex.IsMatch((string)f.GetRawConstantValue()!, @"^[A-Za-z][A-Za-z0-9._-]*$") || f.Name.StartsWith("Default", StringComparison.Ordinal));
        Assert.All(strings, f =>
        {
            var value = (string?)f.GetRawConstantValue();
            var isDefault = f.Name.StartsWith("Default", StringComparison.Ordinal);
            Assert.True(isDefault != (value == f.Name),
                $"ConfigurationKeys.{f.Name}: a key's value must be its name, and any other text constant must be named Default...");
        });
    }

    [Fact]
    public void Every_definition_has_an_area_title_and_description()
    {
        Assert.All(SettingsCatalog.All, d =>
        {
            Assert.Contains(d.Area, SettingAreas.All);
            Assert.False(string.IsNullOrWhiteSpace(d.Title), d.Key);
            Assert.False(string.IsNullOrWhiteSpace(d.Description), d.Key);
            if (d.Kind == SettingKind.WholeNumber)
                Assert.True(d.Minimum is not null && d.Maximum is not null, $"{d.Key} needs its range.");
            if (d.Kind is SettingKind.Choice or SettingKind.ChoiceList)
                Assert.NotEmpty(d.AllowedValues);
        });
    }

    [Fact]
    public void The_drug_order_offers_every_reportable_drug_type_and_defaults_by_state()
    {
        // Roadmap 1.10N, D7: the settings page's hint lists the codes the order takes, A to P and U.
        var definition = SettingsCatalog.Get(ConfigurationKeys.NibrsDrugPriority);

        Assert.Equal(Modules.Records.Domain.Common.Nibrs.NibrsDrugPriorities.ReportableCodes, definition.AllowedValues.Select(c => c.Code));
        Assert.Equal("D,H,P,A,B,L,F,G,J,I,K,M,N,O,C,E,U", definition.Default(StateProfile.Texas));
        Assert.Equal("D,H,A,B,L,F,G,J,I,K,M,N,O,P,C,E,U", definition.Default(new StateProfile("OK")));
        Assert.Equal(Modules.Records.Application.Abstractions.Permissions.AdminConfig, definition.Permission);
    }

    [Fact]
    public void Required_settings_are_the_state_and_the_time_zone()
        => Assert.Equal([ConfigurationKeys.AgencyState, ConfigurationKeys.TimeZoneId], SettingsCatalog.RequiredKeys.Order());

    public static TheoryData<string, string> DefinitionsByState()
    {
        var data = new TheoryData<string, string>();
        foreach (var definition in SettingsCatalog.All)
            foreach (var (code, _) in UsStates.All)
                data.Add(definition.Key, code);
        return data;
    }

    [Theory]
    [MemberData(nameof(DefinitionsByState))]
    public void Each_default_is_valid_canonical_and_fits_the_column(string key, string stateCode)
    {
        var definition = SettingsCatalog.Get(key);
        var state = new StateProfile(stateCode);
        var value = definition.Default(state);
        if (value is null)
            return;

        Assert.Null(definition.Validate(value, new SettingContext(state, Guid.NewGuid(), new DefaultAgencyRoles())));
        Assert.Equal(value, definition.Canonical(value));
        Assert.True(value.Length <= ConfigurationKeys.MaxValueLength);
        Assert.Equal(value, definition.Resolve(null, state));
    }

    [Theory]
    [InlineData(ConfigurationKeys.AmbiguousLocalTime)]
    [InlineData(ConfigurationKeys.NonexistentLocalTime)]
    [InlineData(ConfigurationKeys.TimeDisplayFormat)]
    [InlineData(ConfigurationKeys.NameDuplicateIdentifierMatch)]
    [InlineData(ConfigurationKeys.NameDuplicateStrongMatch)]
    [InlineData(ConfigurationKeys.CaseIntakeMode)]
    [InlineData(ConfigurationKeys.CaseClosureApproval)]
    [InlineData(ConfigurationKeys.CaseFilingChecklistMode)]
    [InlineData(ConfigurationKeys.PropertyDuplicateMatch)]
    [InlineData(ConfigurationKeys.LocationDuplicateOnCreate)]
    [InlineData(ConfigurationKeys.PropertyStolenNotice)]
    [InlineData(ConfigurationKeys.VehicleDuplicateMatch)]
    [InlineData(ConfigurationKeys.VehicleDuplicateVinMatch)]
    [InlineData(ConfigurationKeys.VehicleIndexFromCitations)]
    [InlineData(ConfigurationKeys.OrganizationScope)]
    [InlineData(ConfigurationKeys.UserAdminRestrictedMode)]
    [InlineData(ConfigurationKeys.ReportApprovalMode)]
    [InlineData(ConfigurationKeys.ReportApprovalNibrsErrors)]
    [InlineData(ConfigurationKeys.ReportAmendmentMode)]
    [InlineData(ConfigurationKeys.SupplementWriting)]
    [InlineData(ConfigurationKeys.CitationCorrectionReason)]
    [InlineData(ConfigurationKeys.ReportWeekStartsOn)]
    [InlineData(ConfigurationKeys.ReportFiscalYearStartMonth)]
    [InlineData(ConfigurationKeys.PublicLocationPrecision)]
    [InlineData(ConfigurationKeys.PublicAreaLayer)]
    [InlineData(ConfigurationKeys.BlotterTimePrecision)]
    [InlineData(ConfigurationKeys.PublicOutputIssueSeparation)]
    [InlineData(ConfigurationKeys.PublicStatisticsRestrictedRecords)]
    [InlineData(ConfigurationKeys.FieldContactReview)]
    [InlineData(ConfigurationKeys.FieldContactDisposalConfirmation)]
    [InlineData(ConfigurationKeys.FieldContactSearchPurpose)]
    public void A_choice_offers_exactly_its_modes(string key)
    {
        IReadOnlyList<string> modes = key switch
        {
            ConfigurationKeys.AmbiguousLocalTime => AmbiguousLocalTimeModes.All,
            ConfigurationKeys.NonexistentLocalTime => NonexistentLocalTimeModes.All,
            ConfigurationKeys.TimeDisplayFormat => TimeDisplayFormats.All,
            ConfigurationKeys.NameDuplicateIdentifierMatch => NameDuplicateIdentifierModes.All,
            ConfigurationKeys.NameDuplicateStrongMatch => NameDuplicateStrongMatchModes.All,
            ConfigurationKeys.CaseIntakeMode => CaseIntakeModes.All,
            ConfigurationKeys.CaseClosureApproval => CaseClosureApprovalModes.All,
            ConfigurationKeys.PropertyDuplicateMatch => PropertyDuplicateMatchModes.All,
            ConfigurationKeys.LocationDuplicateOnCreate => LocationDuplicateOnCreateModes.All,
            ConfigurationKeys.PropertyStolenNotice => PropertyStolenNoticeModes.All,
            ConfigurationKeys.VehicleDuplicateMatch => VehicleDuplicateMatchModes.All,
            ConfigurationKeys.VehicleDuplicateVinMatch => VehicleDuplicateVinMatchModes.All,
            ConfigurationKeys.VehicleIndexFromCitations => VehicleIndexFromCitationsModes.All,
            ConfigurationKeys.OrganizationScope => OrganizationScopes.All,
            ConfigurationKeys.UserAdminRestrictedMode => SeparationModes.All,
            ConfigurationKeys.ReportApprovalMode => ReportApprovalModes.All,
            ConfigurationKeys.ReportApprovalNibrsErrors => ReportApprovalNibrsModes.All,
            ConfigurationKeys.ReportAmendmentMode => ReportAmendmentModes.All,
            ConfigurationKeys.SupplementWriting => SupplementWriters.All,
            ConfigurationKeys.CitationCorrectionReason => CitationCorrectionReasonModes.All,
            ConfigurationKeys.ReportWeekStartsOn => ReportSettingValues.Weekdays,
            ConfigurationKeys.ReportFiscalYearStartMonth => ReportSettingValues.Months,
            ConfigurationKeys.PublicLocationPrecision => ReportSettingValues.LocationPrecisions,
            ConfigurationKeys.PublicAreaLayer => ReportSettingValues.PublicAreaChoices,
            ConfigurationKeys.BlotterTimePrecision => ReportSettingValues.TimePrecisions,
            ConfigurationKeys.PublicOutputIssueSeparation => ReportSettingValues.Separations,
            ConfigurationKeys.PublicStatisticsRestrictedRecords => ReportSettingValues.RestrictedRecordChoices,
            ConfigurationKeys.FieldContactReview => FieldContactReviewModes.Modes,
            ConfigurationKeys.FieldContactDisposalConfirmation => FieldContactDisposalConfirmations.All,
            ConfigurationKeys.FieldContactSearchPurpose => FieldContactSearchPurposes.All,
            _ => CaseFilingChecklistModes.All,
        };
        var definition = SettingsCatalog.Get(key);
        Assert.Equal(SettingKind.Choice, definition.Kind);
        Assert.Equal(modes, definition.AllowedValues.Select(c => c.Code));
    }

    // ---- No literal keys ----

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Authority.Records.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private static readonly Regex Comments = new(@"//[^\n]*|/\*.*?\*/|@\*.*?\*@", RegexOptions.Singleline | RegexOptions.Compiled);

    [Fact]
    public void No_production_code_names_a_setting_by_a_string_literal()
    {
        var root = RepositoryRoot();
        string[] projects = ["Modules.Records.Domain", "Modules.Records.Application", "Modules.Records.UI", "Shared.Infrastructure", "Api"];
        var keys = KeyConstants().ToHashSet(StringComparer.Ordinal);
        var hits = new List<string>();

        foreach (var project in projects)
        {
            var dir = Path.Combine(root, project);
            if (!Directory.Exists(dir))
                continue;
            var files = Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal))
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                         && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                         && !f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                         && !f.EndsWith("ConfigurationKeys.cs", StringComparison.Ordinal));
            foreach (var file in files)
            {
                var code = Comments.Replace(File.ReadAllText(file), string.Empty);
                foreach (Match m in Regex.Matches(code, "\"([A-Za-z]+)\""))
                    if (keys.Contains(m.Groups[1].Value))
                        hits.Add($"{Path.GetRelativePath(root, file)}: \"{m.Groups[1].Value}\"");
            }
        }

        Assert.True(hits.Count == 0, "Read settings through their ConfigurationKeys constant: " + string.Join("; ", hits));
    }

    // ---- The catalog says what the readers do ----

    public static TheoryData<string, string?> StoredValues() => new()
    {
        { ConfigurationKeys.AgencyState, null }, { ConfigurationKeys.AgencyState, "co" }, { ConfigurationKeys.AgencyState, " ok " }, { ConfigurationKeys.AgencyState, "ZZ" },
        { ConfigurationKeys.AdultCriminalAge, null }, { ConfigurationKeys.AdultCriminalAge, "18" }, { ConfigurationKeys.AdultCriminalAge, "16" }, { ConfigurationKeys.AdultCriminalAge, "40" },
        { ConfigurationKeys.CaseFilingDisclosureLaw, null }, { ConfigurationKeys.CaseFilingDisclosureLaw, " Rule 16 " }, { ConfigurationKeys.CaseFilingDisclosureLaw, "  " },
        { ConfigurationKeys.LockTimeoutSeconds, null }, { ConfigurationKeys.LockTimeoutSeconds, "900" }, { ConfigurationKeys.LockTimeoutSeconds, "30" }, { ConfigurationKeys.LockTimeoutSeconds, "-5" },
        { ConfigurationKeys.NarrativeLockTimeoutSeconds, null }, { ConfigurationKeys.NarrativeLockTimeoutSeconds, "7200" }, { ConfigurationKeys.NarrativeLockTimeoutSeconds, "10" }, { ConfigurationKeys.NarrativeLockTimeoutSeconds, "x" },
        { ConfigurationKeys.LockTakeoverRoles, null }, { ConfigurationKeys.LockTakeoverRoles, "admin; Records" }, { ConfigurationKeys.LockTakeoverRoles, "None" }, { ConfigurationKeys.LockTakeoverRoles, "Dispatcher" }, { ConfigurationKeys.LockTakeoverRoles, "Nobody" },
        { ConfigurationKeys.CaseIntakeMode, null }, { ConfigurationKeys.CaseIntakeMode, " Manual " }, { ConfigurationKeys.CaseIntakeMode, "Later" },
        { ConfigurationKeys.VehicleRequiredFields, null }, { ConfigurationKeys.VehicleRequiredFields, "plate,make" }, { ConfigurationKeys.VehicleRequiredFields, "None" }, { ConfigurationKeys.VehicleRequiredFields, "Wheels" },
        { ConfigurationKeys.VehicleDuplicateMatch, null }, { ConfigurationKeys.VehicleDuplicateMatch, " Advise " }, { ConfigurationKeys.VehicleDuplicateMatch, "Block" },
        { ConfigurationKeys.VehicleDuplicateVinMatch, null }, { ConfigurationKeys.VehicleDuplicateVinMatch, "RequireReason" }, { ConfigurationKeys.VehicleDuplicateVinMatch, "Allow" },
        { ConfigurationKeys.VehicleStatusSupervised, null }, { ConfigurationKeys.VehicleStatusSupervised, "released, impounded" }, { ConfigurationKeys.VehicleStatusSupervised, "None" }, { ConfigurationKeys.VehicleStatusSupervised, "Seized" },
        { ConfigurationKeys.VehicleStatusNotice, null }, { ConfigurationKeys.VehicleStatusNotice, " Stolen " }, { ConfigurationKeys.VehicleStatusNotice, "None" }, { ConfigurationKeys.VehicleStatusNotice, "Everything" },
        { ConfigurationKeys.VehicleIndexFromCitations, null }, { ConfigurationKeys.VehicleIndexFromCitations, " Off " }, { ConfigurationKeys.VehicleIndexFromCitations, "Sometimes" },
        { ConfigurationKeys.CaseStalledAfterDays, null }, { ConfigurationKeys.CaseStalledAfterDays, "7" }, { ConfigurationKeys.CaseStalledAfterDays, "0" },
        { ConfigurationKeys.CaseSupplementIntervalDays, null }, { ConfigurationKeys.CaseSupplementIntervalDays, "0" }, { ConfigurationKeys.CaseSupplementIntervalDays, "400" },
        { ConfigurationKeys.CaseFilingInCustodyDays, null }, { ConfigurationKeys.CaseFilingInCustodyDays, "3" }, { ConfigurationKeys.CaseFilingInCustodyDays, "31" },
        { ConfigurationKeys.CaseSolvabilityThreshold, null }, { ConfigurationKeys.CaseSolvabilityThreshold, "5" }, { ConfigurationKeys.CaseSolvabilityThreshold, "-1" },
        { ConfigurationKeys.CaseClosureApproval, null }, { ConfigurationKeys.CaseClosureApproval, "SelfApproval" }, { ConfigurationKeys.CaseClosureApproval, "Anyone" },
        { ConfigurationKeys.OrganizationScope, null }, { ConfigurationKeys.OrganizationScope, " Units " }, { ConfigurationKeys.OrganizationScope, "Divisions" },
        { ConfigurationKeys.UserAdminRestrictedMode, null }, { ConfigurationKeys.UserAdminRestrictedMode, " Enforce " }, { ConfigurationKeys.UserAdminRestrictedMode, "Off" }, { ConfigurationKeys.UserAdminRestrictedMode, "Strict" },
        { ConfigurationKeys.IncidentRequiredFields, null }, { ConfigurationKeys.IncidentRequiredFields, "charge,location" }, { ConfigurationKeys.IncidentRequiredFields, "None" }, { ConfigurationKeys.IncidentRequiredFields, "Weather" },
        { ConfigurationKeys.CitationIssueRequiredFields, null }, { ConfigurationKeys.CitationIssueRequiredFields, "VehiclePlate" }, { ConfigurationKeys.CitationIssueRequiredFields, "None" }, { ConfigurationKeys.CitationIssueRequiredFields, "Weather" },
        { ConfigurationKeys.CitationMinimumDaysToAppearance, null }, { ConfigurationKeys.CitationMinimumDaysToAppearance, "21" }, { ConfigurationKeys.CitationMinimumDaysToAppearance, "3" }, { ConfigurationKeys.CitationMinimumDaysToAppearance, "90" },
        { ConfigurationKeys.TimeZoneId, null }, { ConfigurationKeys.TimeZoneId, "America/Denver" }, { ConfigurationKeys.TimeZoneId, "Mountain Standard Time" }, { ConfigurationKeys.TimeZoneId, "Mars/Olympus" },
        { ConfigurationKeys.IncidentDuplicateWindowMinutes, null }, { ConfigurationKeys.IncidentDuplicateWindowMinutes, "090" }, { ConfigurationKeys.IncidentDuplicateWindowMinutes, "2000" },
        { ConfigurationKeys.CitationFineAlternativesNotice, null }, { ConfigurationKeys.CitationFineAlternativesNotice, " Ask the court about payment plans. " }, { ConfigurationKeys.CitationFineAlternativesNotice, "  " },
        { ConfigurationKeys.CitationComplaintPhone, null }, { ConfigurationKeys.CitationComplaintPhone, " (972) 555-0100 ext. 4 " }, { ConfigurationKeys.CitationComplaintPhone, "call us" }, { ConfigurationKeys.CitationComplaintPhone, " " },
        { ConfigurationKeys.CitationComplaintMailingAddress, null }, { ConfigurationKeys.CitationComplaintMailingAddress, " PO Box 100, Example, TX 75000 " }, { ConfigurationKeys.CitationComplaintMailingAddress, "PO Box 100\nExample" }, { ConfigurationKeys.CitationComplaintMailingAddress, new string('A', 151) },
        { ConfigurationKeys.CitationComplaintEmail, null }, { ConfigurationKeys.CitationComplaintEmail, " complaints@example.org " }, { ConfigurationKeys.CitationComplaintEmail, "a@b.org, c@d.org" }, { ConfigurationKeys.CitationComplaintEmail, "complaints" },
        { ConfigurationKeys.CitationCorrectionReason, null }, { ConfigurationKeys.CitationCorrectionReason, " Optional " }, { ConfigurationKeys.CitationCorrectionReason, "optional" }, { ConfigurationKeys.CitationCorrectionReason, "Never" },
        { FilingCustodyDays, null }, { FilingCustodyDays, "5" }, { FilingCustodyDays, "45" },
        { ConfigurationKeys.MaintenanceNoticeMessage, null }, { ConfigurationKeys.MaintenanceNoticeMessage, " Restart at 09:07 " }, { ConfigurationKeys.MaintenanceNoticeMessage, " " }, { ConfigurationKeys.MaintenanceNoticeMessage, new string('M', 301) },
        { ConfigurationKeys.MaintenanceNoticeAtUtc, null }, { ConfigurationKeys.MaintenanceNoticeAtUtc, " 2026-12-07T09:07:00Z " }, { ConfigurationKeys.MaintenanceNoticeAtUtc, "2026-12-07T04:07:00-05:00" }, { ConfigurationKeys.MaintenanceNoticeAtUtc, "2026-12-07 09:07" }, { ConfigurationKeys.MaintenanceNoticeAtUtc, "soon" },
        { ConfigurationKeys.PrintHeaderText, null }, { ConfigurationKeys.PrintHeaderText, " City of Example PD " }, { ConfigurationKeys.PrintHeaderText, " " }, { ConfigurationKeys.PrintHeaderText, new string('H', 121) },
        { ConfigurationKeys.PrintMarking, null }, { ConfigurationKeys.PrintMarking, "" }, { ConfigurationKeys.PrintMarking, " Law enforcement only. " }, { ConfigurationKeys.PrintMarking, new string('M', 201) },
        { ConfigurationKeys.PseudonymPrintNotice, null }, { ConfigurationKeys.PseudonymPrintNotice, "" }, { ConfigurationKeys.PseudonymPrintNotice, " Ask Records first. " },
        { ConfigurationKeys.IncidentPrintSectionsOff, null }, { ConfigurationKeys.IncidentPrintSectionsOff, "NARRATIVES, persons" }, { ConfigurationKeys.IncidentPrintSectionsOff, "none" },
        { ConfigurationKeys.IncidentPrintSectionsOff, "weather" }, { ConfigurationKeys.IncidentPrintSectionsOff, "persons,offenses,property,narratives,links,case" },
        { ConfigurationKeys.ArrestPrintSectionsOff, null }, { ConfigurationKeys.ArrestPrintSectionsOff, "photo" }, { ConfigurationKeys.ArrestPrintSectionsOff, " " },
        { ConfigurationKeys.CasePrintSectionsOff, null }, { ConfigurationKeys.CasePrintSectionsOff, "tasks,screening" }, { ConfigurationKeys.CasePrintSectionsOff, "None" },
        { ConfigurationKeys.ExportMaxRows, null }, { ConfigurationKeys.ExportMaxRows, "2500" }, { ConfigurationKeys.ExportMaxRows, "99" },
        { ConfigurationKeys.ReportApprovalRequired, null }, { ConfigurationKeys.ReportApprovalRequired, "supplement; INCIDENT" }, { ConfigurationKeys.ReportApprovalRequired, "none" },
        { ConfigurationKeys.ReportApprovalRequired, "Arrest" }, { ConfigurationKeys.ReportApprovalRequired, "Citation" }, { ConfigurationKeys.ReportApprovalRequired, " " },
        { ConfigurationKeys.ReportApprovalMode, null }, { ConfigurationKeys.ReportApprovalMode, " SelfApproval " }, { ConfigurationKeys.ReportApprovalMode, "selfapproval" }, { ConfigurationKeys.ReportApprovalMode, "Anyone" },
        { ConfigurationKeys.ReportApprovalNibrsErrors, null }, { ConfigurationKeys.ReportApprovalNibrsErrors, "Block" }, { ConfigurationKeys.ReportApprovalNibrsErrors, "Ignore" },
        { ConfigurationKeys.ReportAmendmentMode, null }, { ConfigurationKeys.ReportAmendmentMode, "RequiresReapproval" }, { ConfigurationKeys.ReportAmendmentMode, "Never" },
        { ConfigurationKeys.SupplementWriting, null }, { ConfigurationKeys.SupplementWriting, "Case" }, { ConfigurationKeys.SupplementWriting, " ReportWriters " },
        { ConfigurationKeys.SupplementWriting, "Involved" }, { ConfigurationKeys.SupplementWriting, "case" }, { ConfigurationKeys.SupplementWriting, "Anyone" },
        { ConfigurationKeys.AffidavitForm, null }, { ConfigurationKeys.AffidavitForm, "Oath" }, { ConfigurationKeys.AffidavitForm, " Declaration " },
        { ConfigurationKeys.AffidavitForm, "Verbal" },
        { ConfigurationKeys.AffidavitAddedLine, null }, { ConfigurationKeys.AffidavitAddedLine, " I ask the magistrate to find probable cause. " },
        { ConfigurationKeys.AffidavitAddedLine, " " }, { ConfigurationKeys.AffidavitAddedLine, new string('A', 501) },
        { ConfigurationKeys.OwnNarrativeTemplates, null }, { ConfigurationKeys.OwnNarrativeTemplates, " Off " }, { ConfigurationKeys.OwnNarrativeTemplates, "On" },
        { ConfigurationKeys.OwnNarrativeTemplates, "Some" },
        { ConfigurationKeys.FamilyViolenceLethality, null }, { ConfigurationKeys.FamilyViolenceLethality, " On " }, { ConfigurationKeys.FamilyViolenceLethality, "off" },
        { ConfigurationKeys.FamilyViolenceLethality, "Always" },
        { ConfigurationKeys.AgencyOri, null }, { ConfigurationKeys.AgencyOri, " tx0000000 " }, { ConfigurationKeys.AgencyOri, "TX-12345" },
        { ConfigurationKeys.NibrsReportsCargoTheft, null }, { ConfigurationKeys.NibrsReportsCargoTheft, "no" }, { ConfigurationKeys.NibrsReportsCargoTheft, "Maybe" },
        { ConfigurationKeys.ReleaseResponseDays, null }, { ConfigurationKeys.ReleaseResponseDays, "5" }, { ConfigurationKeys.ReleaseResponseDays, "0" }, { ConfigurationKeys.ReleaseResponseDays, "61" },
        { ConfigurationKeys.ReleaseResponseDayKind, null }, { ConfigurationKeys.ReleaseResponseDayKind, "CalendarDays" }, { ConfigurationKeys.ReleaseResponseDayKind, "Fortnights" },
        { ConfigurationKeys.ReleaseDueSoonBusinessDays, null }, { ConfigurationKeys.ReleaseDueSoonBusinessDays, "0" }, { ConfigurationKeys.ReleaseDueSoonBusinessDays, "11" },
        { ConfigurationKeys.ReleaseObservedOptionalHolidays, null }, { ConfigurationKeys.ReleaseObservedOptionalHolidays, "yomkippur, GoodFriday" },
        { ConfigurationKeys.ReleaseObservedOptionalHolidays, "none" }, { ConfigurationKeys.ReleaseObservedOptionalHolidays, "Diwali" },
        { ConfigurationKeys.ReleaseObservedHolidayDays, null }, { ConfigurationKeys.ReleaseObservedHolidayDays, "2027-07-05" }, { ConfigurationKeys.ReleaseObservedHolidayDays, "July 5" },
        { ConfigurationKeys.ReleaseNonBusinessDays, null }, { ConfigurationKeys.ReleaseNonBusinessDays, " 2026-12-31, 2026-12-28,2026-12-31" }, { ConfigurationKeys.ReleaseNonBusinessDays, "31/12/2026" },
        { ConfigurationKeys.ReleaseIssueSeparation, null }, { ConfigurationKeys.ReleaseIssueSeparation, "PreparerMayIssue" }, { ConfigurationKeys.ReleaseIssueSeparation, "Anyone" },
        { ConfigurationKeys.ReleaseCopyMarking, null }, { ConfigurationKeys.ReleaseCopyMarking, "" }, { ConfigurationKeys.ReleaseCopyMarking, " Copy for the requester. " }, { ConfigurationKeys.ReleaseCopyMarking, new string('M', 201) },
        { ConfigurationKeys.ReleaseRedactionNotice, null }, { ConfigurationKeys.ReleaseRedactionNotice, " Ask us about any redaction. " }, { ConfigurationKeys.ReleaseRedactionNotice, new string('N', 501) },
        { ConfigurationKeys.ReleaseOfficerTitle, null }, { ConfigurationKeys.ReleaseOfficerTitle, " Records Supervisor " }, { ConfigurationKeys.ReleaseOfficerTitle, new string('T', 101) },
        { ConfigurationKeys.ReleaseLetterAddressLine, null }, { ConfigurationKeys.ReleaseLetterAddressLine, " 100 Main Street, Example City " }, { ConfigurationKeys.ReleaseLetterAddressLine, new string('A', 201) },
        { ConfigurationKeys.ReleaseFeeRates, null },
        { ConfigurationKeys.ReleaseFeeRates, " standardpage = 10, OversizePage=50,Disc=100,Dvd=300,VhsTape=250,AudioCassette=100,Labor=1500,Programming=2850,OverheadPercent=20,Mainframe=1000,Midsize=150,ClientServer=220,Pc=100 " },
        { ConfigurationKeys.ReleaseFeeRates, "StandardPage=10" },
        { ConfigurationKeys.ReleaseLargeStaff, null }, { ConfigurationKeys.ReleaseLargeStaff, " yes " }, { ConfigurationKeys.ReleaseLargeStaff, "Maybe" },
        { ConfigurationKeys.NibrsArrestTypeMap, null }, { ConfigurationKeys.NibrsArrestTypeMap, " OnView = o , Custodial=T " }, { ConfigurationKeys.NibrsArrestTypeMap, "OnView=Q" },
        { ConfigurationKeys.NibrsDrugPriority, null }, { ConfigurationKeys.NibrsDrugPriority, " e; a b,c,d,f,g,h,i,j,k,l,m,n,o,p,u " },
        { ConfigurationKeys.NibrsDrugPriority, "D,H,A" }, { ConfigurationKeys.NibrsDrugPriority, "A,B,C,D,E,F,G,H,I,J,K,L,M,N,O,P,X" },
        { ConfigurationKeys.CourtOrderConfirmation, null }, { ConfigurationKeys.CourtOrderConfirmation, " SameUserMayConfirm " }, { ConfigurationKeys.CourtOrderConfirmation, "Nobody" },
        // Days to report an arrest (post-MVP item 5), read through AgencySettings: more than the state's seven is read as seven.
        { ConfigurationKeys.ArrestReportDays, null }, { ConfigurationKeys.ArrestReportDays, " 05 " }, { ConfigurationKeys.ArrestReportDays, "8" },
        { ConfigurationKeys.ArrestReportDays, "0" }, { ConfigurationKeys.ArrestReportDays, "61" }, { ConfigurationKeys.ArrestReportDays, "soon" },
        { ConfigurationKeys.ArrestMagistrateHours, null }, { ConfigurationKeys.ArrestMagistrateHours, " 036 " }, { ConfigurationKeys.ArrestMagistrateHours, "72" },
        { ConfigurationKeys.ArrestMagistrateHours, "0" }, { ConfigurationKeys.ArrestMagistrateHours, "97" }, { ConfigurationKeys.ArrestMagistrateHours, "two days" },
        { ConfigurationKeys.ArrestMisdemeanorReleaseHours, null }, { ConfigurationKeys.ArrestMisdemeanorReleaseHours, "12" }, { ConfigurationKeys.ArrestMisdemeanorReleaseHours, "48" },
        { ConfigurationKeys.ArrestFelonyReleaseHours, null }, { ConfigurationKeys.ArrestFelonyReleaseHours, "24" }, { ConfigurationKeys.ArrestFelonyReleaseHours, "-1" },
        { ConfigurationKeys.ArrestMagistrateWarningHours, null }, { ConfigurationKeys.ArrestMagistrateWarningHours, "0" }, { ConfigurationKeys.ArrestMagistrateWarningHours, "97" },
        { ConfigurationKeys.ArrestReleaseWarningHours, null }, { ConfigurationKeys.ArrestReleaseWarningHours, " 8 " }, { ConfigurationKeys.ArrestReleaseWarningHours, "soon" },
        { ConfigurationKeys.ArrestWarrantTypes, null }, { ConfigurationKeys.ArrestWarrantTypes, " Warrant ,Capias" }, { ConfigurationKeys.ArrestWarrantTypes, "" },
        // A juvenile's custody (post-MVP item 6): more than the state's six hours or ten days is read as the state's.
        { ConfigurationKeys.JuvenileProcessingHours, null }, { ConfigurationKeys.JuvenileProcessingHours, " 04 " }, { ConfigurationKeys.JuvenileProcessingHours, "7" },
        { ConfigurationKeys.JuvenileProcessingHours, "0" }, { ConfigurationKeys.JuvenileProcessingWarningHours, null }, { ConfigurationKeys.JuvenileProcessingWarningHours, "0" },
        { ConfigurationKeys.JuvenileProcessingWarningHours, "97" }, { ConfigurationKeys.JuvenileParentNoticeHours, null }, { ConfigurationKeys.JuvenileParentNoticeHours, " 1 " },
        { ConfigurationKeys.JuvenileParentNoticeHours, "0" }, { ConfigurationKeys.JuvenileParentNoticeHours, "25" }, { ConfigurationKeys.JuvenileParentNoticeHours, "promptly" },
        { ConfigurationKeys.JuvenileReferralDays, null }, { ConfigurationKeys.JuvenileReferralDays, "5" }, { ConfigurationKeys.JuvenileReferralDays, "11" },
        { ConfigurationKeys.JuvenileReferralDays, "61" }, { ConfigurationKeys.JuvenileReferralWarningDays, null }, { ConfigurationKeys.JuvenileReferralWarningDays, "0" },
        { ConfigurationKeys.JuvenileReferralWarningDays, "31" },
        // The interface engine's settings (roadmap 1G.0, D34), read through InterfaceSettings.
        { ConfigurationKeys.InterfaceContentDays, null }, { ConfigurationKeys.InterfaceContentDays, " 30 " },
        { ConfigurationKeys.InterfaceContentDays, "29" }, { ConfigurationKeys.InterfaceContentDays, "366" }, { ConfigurationKeys.InterfaceContentDays, "forever" },
        { ConfigurationKeys.InterfaceCallDays, null }, { ConfigurationKeys.InterfaceCallDays, " 0800 " }, { ConfigurationKeys.InterfaceCallDays, "730" },
        { ConfigurationKeys.InterfaceCallDays, "364" }, { ConfigurationKeys.InterfaceCallDays, "3651" },
        { ConfigurationKeys.InterfaceKeyGraceHours, null }, { ConfigurationKeys.InterfaceKeyGraceHours, "0" },
        { ConfigurationKeys.InterfaceKeyGraceHours, "-1" }, { ConfigurationKeys.InterfaceKeyGraceHours, "73" },
        { ConfigurationKeys.InterfaceKeyLifetimeDays, null }, { ConfigurationKeys.InterfaceKeyLifetimeDays, "30" },
        { ConfigurationKeys.InterfaceKeyLifetimeDays, "29" }, { ConfigurationKeys.InterfaceKeyLifetimeDays, "366" },
        { ConfigurationKeys.InterfaceSendTries, null }, { ConfigurationKeys.InterfaceSendTries, "3" },
        { ConfigurationKeys.InterfaceSendTries, "2" }, { ConfigurationKeys.InterfaceSendTries, "21" },
        { ConfigurationKeys.InterfaceNoAnswerAlertMinutes, null }, { ConfigurationKeys.InterfaceNoAnswerAlertMinutes, "60" },
        { ConfigurationKeys.InterfaceNoAnswerAlertMinutes, "0" }, { ConfigurationKeys.InterfaceNoAnswerAlertMinutes, "61" },
        { ConfigurationKeys.InterfaceAlertDays, null }, { ConfigurationKeys.InterfaceAlertDays, "30" },
        { ConfigurationKeys.InterfaceAlertDays, "0" }, { ConfigurationKeys.InterfaceAlertDays, "31" },
        { ConfigurationKeys.InterfaceQueueFlagMinutes, null }, { ConfigurationKeys.InterfaceQueueFlagMinutes, "1440" },
        { ConfigurationKeys.InterfaceQueueFlagMinutes, "4" }, { ConfigurationKeys.InterfaceQueueFlagMinutes, "1441" },
        { ConfigurationKeys.InterfaceAcceptLockWaitMinutes, null }, { ConfigurationKeys.InterfaceAcceptLockWaitMinutes, "0" },
        { ConfigurationKeys.InterfaceAcceptLockWaitMinutes, "120" }, { ConfigurationKeys.InterfaceAcceptLockWaitMinutes, "121" },
        { ConfigurationKeys.InterfaceCallDraftDays, null }, { ConfigurationKeys.InterfaceCallDraftDays, "30" },
        { ConfigurationKeys.InterfaceCallDraftDays, "0" }, { ConfigurationKeys.InterfaceCallDraftDays, "31" },
        { ConfigurationKeys.InterfaceSecondPersonActivates, null }, { ConfigurationKeys.InterfaceSecondPersonActivates, " on " },
        { ConfigurationKeys.InterfaceSecondPersonActivates, "Off" }, { ConfigurationKeys.InterfaceSecondPersonActivates, "Sometimes" },
        // State and national lookups (1G.1, "Settings"): an answer is never kept past 30 minutes, and an odd value is the default.
        { ConfigurationKeys.LookupReasonRequired, null }, { ConfigurationKeys.LookupReasonRequired, " off " }, { ConfigurationKeys.LookupReasonRequired, "Maybe" },
        { ConfigurationKeys.LookupWaitSeconds, null }, { ConfigurationKeys.LookupWaitSeconds, "45" }, { ConfigurationKeys.LookupWaitSeconds, "0" }, { ConfigurationKeys.LookupWaitSeconds, "9999" },
        { ConfigurationKeys.LookupAnswerMinutes, null }, { ConfigurationKeys.LookupAnswerMinutes, "10" }, { ConfigurationKeys.LookupAnswerMinutes, "30" },
        { ConfigurationKeys.LookupAnswerMinutes, "0" }, { ConfigurationKeys.LookupAnswerMinutes, "31" },
        { ConfigurationKeys.LookupsPerHour, null }, { ConfigurationKeys.LookupsPerHour, "20" }, { ConfigurationKeys.LookupsPerHour, "9" }, { ConfigurationKeys.LookupsPerHour, "100000" },
        { ConfigurationKeys.LookupExpiryWarningDays, null }, { ConfigurationKeys.LookupExpiryWarningDays, "14" }, { ConfigurationKeys.LookupExpiryWarningDays, "9999" },
        { ConfigurationKeys.CourtOrderTargetDays, null }, { ConfigurationKeys.CourtOrderTargetDays, " 014 " }, { ConfigurationKeys.CourtOrderTargetDays, "0" }, { ConfigurationKeys.CourtOrderTargetDays, "366" },
        // An order of nondisclosure (3.3 D15, D26): an access value nobody knows closes the records, a citation nobody knows names no order.
        { ConfigurationKeys.NondisclosureAccess, null }, { ConfigurationKeys.NondisclosureAccess, " PermissionOnly " }, { ConfigurationKeys.NondisclosureAccess, "Nobody" },
        { ConfigurationKeys.NondisclosureReleaseCitation, null }, { ConfigurationKeys.NondisclosureReleaseCitation, " Specific " }, { ConfigurationKeys.NondisclosureReleaseCitation, "Loud" },
        // How a court order ends (3.3 D10, D28): the state's wording of a letter, or none outside a state whose law asks for it.
        { ConfigurationKeys.CourtOrderKeepsCourtReference, null }, { ConfigurationKeys.CourtOrderKeepsCourtReference, " on " }, { ConfigurationKeys.CourtOrderKeepsCourtReference, "Maybe" },
        { ConfigurationKeys.CourtOrderLetterSealingVerified, null }, { ConfigurationKeys.CourtOrderLetterSealingVerified, " The records are sealed. " },
        { ConfigurationKeys.CourtOrderLetterNoRecords, null }, { ConfigurationKeys.CourtOrderLetterNoRecords, " " },
        { ConfigurationKeys.CourtOrderLetterCannotIdentify, null }, { ConfigurationKeys.CourtOrderLetterCannotIdentify, "Please send the arrest number." },
        { ConfigurationKeys.CourtOrderLetterObliteration, null }, { ConfigurationKeys.CourtOrderLetterObliteration, new string('A', 501) },
        { ConfigurationKeys.CourtOrderLetterReturnOfRecords, null }, { ConfigurationKeys.CourtOrderLetterReturnOfRecords, "The records are enclosed." },
        { ConfigurationKeys.ReportWeekStartsOn, null }, { ConfigurationKeys.ReportWeekStartsOn, " monday " }, { ConfigurationKeys.ReportWeekStartsOn, "Funday" },
        { ConfigurationKeys.ReportFiscalYearStartMonth, null }, { ConfigurationKeys.ReportFiscalYearStartMonth, "07" },
        { ConfigurationKeys.ReportFiscalYearStartMonth, "13" }, { ConfigurationKeys.ReportFiscalYearStartMonth, "October" },
        { ConfigurationKeys.ReportPeriodAnchorDate, null }, { ConfigurationKeys.ReportPeriodAnchorDate, " 2025-12-28 " },
        { ConfigurationKeys.ReportPeriodAnchorDate, "2026-13-01" }, { ConfigurationKeys.ReportPeriodAnchorDate, "1999-12-26" },
        // Records' check of approved reports (post-MVP item 14): a day, or off; "On" is turned into a day before it is stored.
        { ConfigurationKeys.RecordsReviewFrom, null }, { ConfigurationKeys.RecordsReviewFrom, " 2026-12-01 " }, { ConfigurationKeys.RecordsReviewFrom, " off " },
        { ConfigurationKeys.RecordsReviewFrom, "On" }, { ConfigurationKeys.RecordsReviewFrom, "2026-13-01" }, { ConfigurationKeys.RecordsReviewFrom, "soon" },
        { ConfigurationKeys.PublicMinimumCellCount, null }, { ConfigurationKeys.PublicMinimumCellCount, " 010 " },
        { ConfigurationKeys.PublicMinimumCellCount, "4" }, { ConfigurationKeys.PublicMinimumCellCount, "21" },
        { ConfigurationKeys.AssignmentEndingNoticeDays, null }, { ConfigurationKeys.AssignmentEndingNoticeDays, " 07 " },
        { ConfigurationKeys.AssignmentEndingNoticeDays, "0" }, { ConfigurationKeys.AssignmentEndingNoticeDays, "61" },
        { ConfigurationKeys.SearchResultsPerGroup, null }, { ConfigurationKeys.SearchResultsPerGroup, " 025 " },
        { ConfigurationKeys.SearchResultsPerGroup, "4" }, { ConfigurationKeys.SearchResultsPerGroup, "51" },
        { ConfigurationKeys.SearchSoundsLike, null }, { ConfigurationKeys.SearchSoundsLike, " off " }, { ConfigurationKeys.SearchSoundsLike, "Maybe" },
        { ConfigurationKeys.AttachmentFileKinds, null }, { ConfigurationKeys.AttachmentFileKinds, " pdf " },
        { ConfigurationKeys.AttachmentFileKinds, "None" }, { ConfigurationKeys.AttachmentFileKinds, "Image,Video" },
        { ConfigurationKeys.AttachmentMaxFileMegabytes, null }, { ConfigurationKeys.AttachmentMaxFileMegabytes, " 010 " },
        { ConfigurationKeys.AttachmentMaxFileMegabytes, "0" }, { ConfigurationKeys.AttachmentMaxFileMegabytes, "101" },
        { ConfigurationKeys.AttachmentMaxPerRecord, null }, { ConfigurationKeys.AttachmentMaxPerRecord, "50" },
        { ConfigurationKeys.AttachmentMaxPerRecord, "9" }, { ConfigurationKeys.AttachmentMaxPerRecord, "many" },
        { ConfigurationKeys.AttachmentTypeRequired, null }, { ConfigurationKeys.AttachmentTypeRequired, " off " },
        { ConfigurationKeys.AttachmentTypeRequired, "Maybe" },
        { ConfigurationKeys.PublicLocationPrecision, null }, { ConfigurationKeys.PublicLocationPrecision, " Area " }, { ConfigurationKeys.PublicLocationPrecision, "Street" },
        { ConfigurationKeys.PublicAreaLayer, null }, { ConfigurationKeys.PublicAreaLayer, " Beat " }, { ConfigurationKeys.PublicAreaLayer, "Neighborhood" },
        { ConfigurationKeys.PublicSensitiveOffensesExtra, null }, { ConfigurationKeys.PublicSensitiveOffensesExtra, "13b, 09a" },
        { ConfigurationKeys.PublicSensitiveOffensesExtra, "none" }, { ConfigurationKeys.PublicSensitiveOffensesExtra, "11A" },
        { ConfigurationKeys.PublicSensitiveOffensesExtra, "13B,99Z" },
        { ConfigurationKeys.BlotterTimePrecision, null }, { ConfigurationKeys.BlotterTimePrecision, "FourHours" }, { ConfigurationKeys.BlotterTimePrecision, "Minute" },
        { ConfigurationKeys.PublicOutputIssueSeparation, null }, { ConfigurationKeys.PublicOutputIssueSeparation, " PreparerMayIssue " },
        { ConfigurationKeys.PublicOutputIssueSeparation, "Anyone" },
        { ConfigurationKeys.BlotterMarking, null }, { ConfigurationKeys.BlotterMarking, "" }, { ConfigurationKeys.BlotterMarking, " For the press. " },
        { ConfigurationKeys.BlotterMarking, new string('B', ConfigurationKeys.MaxBlotterMarkingLength + 1) },
        { ConfigurationKeys.BlotterNeutralChargeLabel, null }, { ConfigurationKeys.BlotterNeutralChargeLabel, " Charge withheld " },
        { ConfigurationKeys.BlotterNeutralChargeLabel, "  " },
        { ConfigurationKeys.BlotterNeutralChargeLabel, new string('L', ConfigurationKeys.MaxBlotterNeutralChargeLabelLength + 1) },
        { ConfigurationKeys.BlotterChargeWording, null }, { ConfigurationKeys.BlotterChargeWording, " CatalogDescription " },
        { ConfigurationKeys.BlotterChargeWording, "Statute" },
        { ConfigurationKeys.PublicOutputPreparerRoles, null }, { ConfigurationKeys.PublicOutputPreparerRoles, " records , command " },
        { ConfigurationKeys.PublicOutputPreparerRoles, "none" }, { ConfigurationKeys.PublicOutputPreparerRoles, "Command,Janitor" },
        { ConfigurationKeys.PublicStatisticsRestrictedRecords, null }, { ConfigurationKeys.PublicStatisticsRestrictedRecords, " LeaveOut " },
        { ConfigurationKeys.PublicStatisticsRestrictedRecords, "Hide" },
        // The audit log's own settings (roadmap 1.4 PR 5c): never a retention under the CJIS year.
        { ConfigurationKeys.AuditAccessRetentionDays, null }, { ConfigurationKeys.AuditAccessRetentionDays, " 0730 " },
        { ConfigurationKeys.AuditAccessRetentionDays, "364" }, { ConfigurationKeys.AuditAccessRetentionDays, "36501" }, { ConfigurationKeys.AuditAccessRetentionDays, "x" },
        { ConfigurationKeys.AuditPurgeSuspended, null }, { ConfigurationKeys.AuditPurgeSuspended, " True " }, { ConfigurationKeys.AuditPurgeSuspended, "yes" },
        { ConfigurationKeys.AuditRecordReferenceReads, null }, { ConfigurationKeys.AuditRecordReferenceReads, "TRUE" }, { ConfigurationKeys.AuditRecordReferenceReads, "1" },
        // Roadmap 1.4 PR 6b2: the identifier lookups each user may make in an hour, 0 (off) to 100.
        { ConfigurationKeys.AuditIdentifierLookupsPerHour, null }, { ConfigurationKeys.AuditIdentifierLookupsPerHour, " 05 " },
        { ConfigurationKeys.AuditIdentifierLookupsPerHour, "0" }, { ConfigurationKeys.AuditIdentifierLookupsPerHour, "101" },
        { ConfigurationKeys.AuditIdentifierLookupsPerHour, "-1" }, { ConfigurationKeys.AuditIdentifierLookupsPerHour, "x" },
        { ConfigurationKeys.PseudonymOnScreens, null }, { ConfigurationKeys.PseudonymOnScreens, " off " }, { ConfigurationKeys.PseudonymOnScreens, "x" },
        // When an organization's contact is due for review (roadmap 1.13, D13, A9), read by the people view, the location's
        // organizations and the person's profile through AgencySettings.
        { ConfigurationKeys.OrganizationContactReviewMonths, null }, { ConfigurationKeys.OrganizationContactReviewMonths, " 06 " },
        { ConfigurationKeys.OrganizationContactReviewMonths, "0" }, { ConfigurationKeys.OrganizationContactReviewMonths, "61" },
        { ConfigurationKeys.OrganizationContactReviewMonths, "-1" }, { ConfigurationKeys.OrganizationContactReviewMonths, "yearly" },
        // An agency's hazard notes on places (roadmap 1.12, D17), read by the note's commands and by whoever is shown one.
        { ConfigurationKeys.PremiseNoteReviewMonths, null }, { ConfigurationKeys.PremiseNoteReviewMonths, " 06 " },
        { ConfigurationKeys.PremiseNoteReviewMonths, "0" }, { ConfigurationKeys.PremiseNoteReviewMonths, "37" }, { ConfigurationKeys.PremiseNoteReviewMonths, "never" },
        { ConfigurationKeys.PremiseNoteLapseDays, null }, { ConfigurationKeys.PremiseNoteLapseDays, "0" }, { ConfigurationKeys.PremiseNoteLapseDays, " 030 " },
        { ConfigurationKeys.PremiseNoteLapseDays, "366" }, { ConfigurationKeys.PremiseNoteLapseDays, "-1" }, { ConfigurationKeys.PremiseNoteLapseDays, "never" },
        { ConfigurationKeys.PremiseNotesSharedInJurisdiction, null }, { ConfigurationKeys.PremiseNotesSharedInJurisdiction, " on " },
        { ConfigurationKeys.PremiseNotesSharedInJurisdiction, "yes" },
        // Roadmap 5.1: how long a user's own recent list goes back, read by the list and by the daily pass.
        { ConfigurationKeys.RecentRecordsDays, null }, { ConfigurationKeys.RecentRecordsDays, " 07 " }, { ConfigurationKeys.RecentRecordsDays, "0" },
        { ConfigurationKeys.RecentRecordsDays, "91" }, { ConfigurationKeys.RecentRecordsDays, "ever" },
        // Roadmap 4.4: how long the home page keeps a notification, read by the page and by the daily pass.
        { ConfigurationKeys.WorkNoticeDays, null }, { ConfigurationKeys.WorkNoticeDays, " 07 " }, { ConfigurationKeys.WorkNoticeDays, "0" },
        { ConfigurationKeys.WorkNoticeDays, "91" }, { ConfigurationKeys.WorkNoticeDays, "ever" },
        // Roadmap 1.5: never past the CJIS 12 hours.
        { ConfigurationKeys.SessionAbsoluteLimitHours, null }, { ConfigurationKeys.SessionAbsoluteLimitHours, " 08 " },
        { ConfigurationKeys.SessionAbsoluteLimitHours, "13" }, { ConfigurationKeys.SessionAbsoluteLimitHours, "0" }, { ConfigurationKeys.SessionAbsoluteLimitHours, "x" },
        // Roadmap 1.5 PR 3a: never past the CJIS 30 minutes.
        { ConfigurationKeys.SessionIdleLockMinutes, null }, { ConfigurationKeys.SessionIdleLockMinutes, " 015 " },
        { ConfigurationKeys.SessionIdleLockMinutes, "31" }, { ConfigurationKeys.SessionIdleLockMinutes, "4" }, { ConfigurationKeys.SessionIdleLockMinutes, "x" },
        // Roadmap 1.5 PR 7b: 0 asks before every change, and never past 15 minutes.
        { ConfigurationKeys.PrivilegedReauthenticationMinutes, null }, { ConfigurationKeys.PrivilegedReauthenticationMinutes, " 00 " },
        { ConfigurationKeys.PrivilegedReauthenticationMinutes, "16" }, { ConfigurationKeys.PrivilegedReauthenticationMinutes, "-1" },
        { ConfigurationKeys.PrivilegedReauthenticationMinutes, "x" },
        // Roadmap 1.5 PR 6a: never below the CJIS 8 characters.
        { ConfigurationKeys.PasswordMinimumLength, null }, { ConfigurationKeys.PasswordMinimumLength, " 016 " },
        { ConfigurationKeys.PasswordMinimumLength, "7" }, { ConfigurationKeys.PasswordMinimumLength, "65" }, { ConfigurationKeys.PasswordMinimumLength, "x" },
        // Roadmap 1.5 PR 6b: never past the CJIS year.
        { ConfigurationKeys.PasswordMaxAgeDays, null }, { ConfigurationKeys.PasswordMaxAgeDays, " 090 " },
        { ConfigurationKeys.PasswordMaxAgeDays, "29" }, { ConfigurationKeys.PasswordMaxAgeDays, "366" }, { ConfigurationKeys.PasswordMaxAgeDays, "never" },
    };

    /// <summary>What the print reader falls back to for the heading when the agency has none and its name is unknown.</summary>
    private const string NoHeading = "Police records";

    private sealed class NoNameDirectory : Modules.Records.Application.Abstractions.ICaseAssigneeDirectory
    {
        public Task<IReadOnlyList<Modules.Records.Application.Abstractions.CaseAssigneeDto>> GetAssigneesAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Modules.Records.Application.Abstractions.CaseAssigneeDto>>([]);
        public Task<bool> CanHoldCasesAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    /// <summary>Stands for <see cref="ConfigurationKeys.CaseFilingInCustodyDays"/> read by its second reader, <c>CaseFilingSupport</c>.</summary>
    private const string FilingCustodyDays = ConfigurationKeys.CaseFilingInCustodyDays + "@CaseFilingSupport";

    /// <summary>
    /// Keys whose reader is the record-number generator, checked against the real database in
    /// <c>Infrastructure.IntegrationTests/Configurations/RecordNumberFormatReaderTests</c>.
    /// </summary>
    private static readonly string[] FormatKeys = [ConfigurationKeys.IncidentFormat, ConfigurationKeys.ArrestFormat, ConfigurationKeys.CitationFormat];

    /// <summary>
    /// Keys a region may hold, whose readers are checked against the real database, with and without a region's value, in
    /// <c>Infrastructure.IntegrationTests/Configurations/RegionSettingsReaderTests</c>.
    /// </summary>
    private static readonly string[] RegionKeys =
    [
        ConfigurationKeys.HotkeyNew, ConfigurationKeys.HotkeyModify, ConfigurationKeys.HotkeySave, ConfigurationKeys.HotkeyRelease,
        ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier, ConfigurationKeys.MustCloseAllArrests, ConfigurationKeys.MustCloseAllCitations,
    ];

    /// <summary>
    /// Keys only a person holds (roadmap 3.11, D26), whose reader is <see cref="MySettings"/> (<c>MySettingsTests</c>) and, on the device,
    /// <c>web/src/theme/preferences.ts</c>, whose own tests cover it. A record list's (PR 9b) are read by <c>web/src/lists/listSettings.ts</c>, whose own
    /// tests cover it, and <c>RecordListSettingsTests</c> holds the values to what it applies.
    /// </summary>
    private static readonly string[] PersonKeys = [ConfigurationKeys.Theme, ConfigurationKeys.Density, .. ListKeys];

    /// <summary>The columns and the starting filter of each record list.</summary>
    private static IEnumerable<string> ListKeys => ListSettings.All.SelectMany(l => new[] { l.ColumnsKey, l.FilterKey }).OfType<string>();

    /// <summary>Keys read for a person by their role (roadmap 3.11, D20 to D22): <c>MySettingsTests</c> and <c>RoleOrderTests</c>.</summary>
    private static readonly string[] RoleKeys = [ConfigurationKeys.StartingScreen, ConfigurationKeys.RoleOrder];

    /// <summary>
    /// Keys the server has no reader of: the web app's home page reads them from the person's own settings and arranges itself
    /// (<c>web/src/features/home/layout.ts</c>, tested in <c>layout.test.ts</c>). The values it knows are held to the catalog's
    /// by <c>HomeSettingsTests</c>.
    /// </summary>
    private static readonly string[] HomeKeys =
    [
        ConfigurationKeys.HomeReviewWork, ConfigurationKeys.HomeCaseQueues, ConfigurationKeys.HomeRecordsWork,
        ConfigurationKeys.HomeNewButtons, ConfigurationKeys.HomeNumbers,
    ];

    [Fact]
    public void Every_setting_has_a_reader_test()
    {
        var covered = StoredValues().Select(row => ((string)row[0]).Split('@')[0])
            .Concat(SharedParseValues().Select(row => (string)row[0]))
            .Concat(FormatKeys)
            .Concat(RegionKeys)
            .Concat(PersonKeys)
            .Concat(RoleKeys)
            .Concat(HomeKeys)
            .ToHashSet(StringComparer.Ordinal);
        var missing = SettingsCatalog.All.Where(d => d.Scope != SettingScope.System && !covered.Contains(d.Key)).Select(d => d.Key).ToList();
        Assert.True(missing.Count == 0,
            "Add a reader test for these settings (StoredValues, SharedParseValues, RecordNumberFormatReaderTests or RegionSettingsReaderTests): " + string.Join(", ", missing));
    }

    /// <summary>
    /// Each key's real reader, against a database holding <paramref name="stored"/> (and, for the state-dependent
    /// keys, a Texas agency), returns what <see cref="SettingDefinition.Resolve"/> says it does.
    /// </summary>
    [Theory]
    [MemberData(nameof(StoredValues))]
    public Task Each_reader_does_what_the_catalog_says(string key, string? stored) =>
        ReaderDoesWhatTheCatalogSaysAsync(key, stored, agencyState: null);

    /// <summary>
    /// The same for an agency outside Texas, whose defaults and floors differ and which has no Texas notice: a reader that
    /// resolved a value without the agency's own state would answer with Texas's.
    /// </summary>
    [Theory]
    [MemberData(nameof(StoredValues))]
    public Task Each_reader_does_what_the_catalog_says_outside_Texas(string key, string? stored) =>
        ReaderDoesWhatTheCatalogSaysAsync(key, stored, agencyState: "OK");

    /// <summary>
    /// The readers' answers to values the settings page refuses today and an older version or an import may have stored,
    /// written out: the readers take the catalog's answer (roadmap 3.11 PR 2), so comparing the two cannot show a changed
    /// answer. These are the answers the readers gave when each parsed the row itself.
    /// </summary>
    [Theory]
    [InlineData(ConfigurationKeys.LockTimeoutSeconds, "30", "TX", "30")]
    [InlineData(ConfigurationKeys.LockTimeoutSeconds, "0", "TX", "600")]
    [InlineData(ConfigurationKeys.LockTimeoutSeconds, "86401", "TX", "86401")]
    [InlineData(ConfigurationKeys.NarrativeLockTimeoutSeconds, "30", "TX", "30")]
    [InlineData(ConfigurationKeys.NarrativeLockTimeoutSeconds, "x", "TX", "14400")]
    [InlineData(ConfigurationKeys.LockTakeoverRoles, "admin; Records", "TX", "Admin,Records")]
    [InlineData(ConfigurationKeys.LockTakeoverRoles, "Nobody,Admin", "TX", "Supervisor,Admin")]
    [InlineData(ConfigurationKeys.LockTakeoverRoles, "none", "TX", "None")]
    [InlineData(ConfigurationKeys.AdultCriminalAge, "16", "TX", "17")]
    [InlineData(ConfigurationKeys.AdultCriminalAge, "40", "TX", "17")]
    [InlineData(ConfigurationKeys.AdultCriminalAge, "17", "OK", "17")]
    [InlineData(ConfigurationKeys.AdultCriminalAge, null, "OK", "18")]
    [InlineData(ConfigurationKeys.CitationMinimumDaysToAppearance, "3", "TX", "10")]
    [InlineData(ConfigurationKeys.CitationMinimumDaysToAppearance, "61", "TX", "10")]
    [InlineData(ConfigurationKeys.CitationMinimumDaysToAppearance, "3", "OK", "3")]
    [InlineData(ConfigurationKeys.CaseClosureApproval, "selfapproval", "TX", "Supervisor")]
    [InlineData(ConfigurationKeys.CaseClosureApproval, " SelfApproval ", "TX", "SelfApproval")]
    [InlineData(ConfigurationKeys.CaseIntakeMode, "manual", "TX", "Queue")]
    [InlineData(ConfigurationKeys.CaseStalledAfterDays, "366", "TX", "30")]
    [InlineData(ConfigurationKeys.CaseSupplementIntervalDays, "0", "TX", "0")]
    [InlineData(ConfigurationKeys.CaseFilingInCustodyDays, "31", "TX", "0")]
    [InlineData(ConfigurationKeys.IncidentDuplicateWindowMinutes, " 090 ", "TX", "90")]
    [InlineData(ConfigurationKeys.IncidentDuplicateWindowMinutes, "1441", "TX", "60")]
    [InlineData(ConfigurationKeys.IncidentRequiredFields, "Weather", "TX", "OccurredOn,Location,Narrative,FamilyViolence")]
    [InlineData(ConfigurationKeys.IncidentRequiredFields, "Weather", "OK", "OccurredOn,Location,Narrative")]
    [InlineData(ConfigurationKeys.IncidentRequiredFields, ",", "TX", "None")]
    [InlineData(ConfigurationKeys.TimeZoneId, "Mountain Standard Time", "TX", "America/Denver")]
    [InlineData(ConfigurationKeys.TimeZoneId, "Mars/Olympus", "TX", "America/Chicago")]
    [InlineData(ConfigurationKeys.ExportMaxRows, "99", "TX", "10000")]
    [InlineData(ConfigurationKeys.AgencyOri, " tx1234567 ", "TX", "TX1234567")]
    [InlineData(ConfigurationKeys.AgencyOri, "TX-12345", "TX", null)]
    [InlineData(ConfigurationKeys.NibrsReportsCargoTheft, "Maybe", "TX", "Yes")]
    public async Task A_stored_value_is_answered_as_it_was_when_each_reader_parsed_it(string key, string? stored, string agencyState, string? expected)
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var agencyId = Guid.NewGuid();
        db.AgencyConfigurations.Add(new AgencyConfiguration(Guid.NewGuid(), agencyId, ConfigurationKeys.AgencyState, agencyState));
        if (stored is not null)
            db.AgencyConfigurations.Add(new AgencyConfiguration(Guid.NewGuid(), agencyId, key, stored));
        await db.SaveChangesAsync();

        Assert.Equal(expected, await ReadAsync(db, agencyId, key));
    }

    /// <summary>
    /// The readers that acted on the agency's own row until roadmap 3.11 PR 3, and now on the value in use, answer as they
    /// did: the warrants', protection orders' and court orders' adult age and time zone, the orders' warning window, the
    /// hot spots' floor, which a stored value above the range raises to the largest and never lowers to the default, and the
    /// day an interface's agreement is judged on: at half past midnight in Dallas it is still the day before further west.
    /// </summary>
    [Theory]
    [InlineData("TX", null, null, 17, "America/Chicago")]
    [InlineData("TX", "16", "Mountain Standard Time", 17, "America/Denver")]
    [InlineData("TX", " 19 ", "Mars/Olympus", 19, "America/Chicago")]
    [InlineData("NV", null, " America/Los_Angeles ", 18, "America/Los_Angeles")]
    [InlineData("NV", "17", "", 17, "America/Chicago")]
    [InlineData("NV", "x", null, 18, "America/Chicago")]
    public async Task The_readers_that_took_the_stored_row_answer_as_they_did(
        string agencyState, string? storedAge, string? storedZone, int adultAge, string zone)
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var agencyId = Guid.NewGuid();
        void Store(string key, string? value)
        {
            if (value is not null)
                db.AgencyConfigurations.Add(new AgencyConfiguration(Guid.NewGuid(), agencyId, key, value));
        }
        Store(ConfigurationKeys.AgencyState, agencyState);
        Store(ConfigurationKeys.AdultCriminalAge, storedAge);
        Store(ConfigurationKeys.TimeZoneId, storedZone);
        Store(ConfigurationKeys.ProtectionOrderExpiringSoonDays, "91");
        Store(ConfigurationKeys.HotSpotCellMeters, " 500 ");
        Store(ConfigurationKeys.HotSpotWindowDays, "6");
        Store(ConfigurationKeys.HotSpotMinimumCount, "5000");
        await db.SaveChangesAsync();
        var ct = CancellationToken.None;

        var warrants = await Modules.Records.Application.Warrants.WarrantAgency.ReadAsync(db, agencyId, ct);
        Assert.Equal((agencyState, adultAge, zone), (warrants.State.Code, warrants.AdultCriminalAge, AgencyTimeZone.IanaId(warrants.TimeZone)));
        var orders = await Modules.Records.Application.ProtectionOrders.ProtectionOrderAgency.ReadAsync(db, agencyId, ct);
        Assert.Equal((agencyState, adultAge, zone), (orders.State.Code, orders.AdultCriminalAge, AgencyTimeZone.IanaId(orders.TimeZone)));
        Assert.Equal(ConfigurationKeys.DefaultProtectionOrderExpiringSoonDays, orders.ExpiringSoonDays);
        var courtOrders = await Modules.Records.Application.CourtOrderRegister.CourtOrderSettings.ReadAsync(db, agencyId, ct);
        Assert.Equal((agencyState, adultAge), (courtOrders.State.Code, courtOrders.AdultCriminalAge));
        Assert.Equal(
            (500, ConfigurationKeys.DefaultHotSpotWindowDays, ConfigurationKeys.MaxHotSpotMinimumCount),
            Modules.Records.Application.Reports.Queries.HotSpotSettings.Read(await AgencySettings.ReadAsync(db, agencyId, ct)));
        Assert.Equal(
            new DateOnly(2026, 1, zone == "America/Chicago" ? 15 : 14),
            Modules.Records.Application.Interfaces.Connections.InterfaceConnectionRules.AgencyToday(
                await AgencySettings.ReadAsync(db, agencyId, ct), new HalfPastMidnightInDallas()));
    }

    private sealed class HalfPastMidnightInDallas : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 1, 15, 6, 30, 0, TimeSpan.Zero);
    }

    private static async Task ReaderDoesWhatTheCatalogSaysAsync(string key, string? stored, string? agencyState)
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var agencyId = Guid.NewGuid();
        var state = StateProfile.FromConfigValue(agencyState);
        var settingKey = key.Split('@')[0];
        if (stored is not null)
            db.AgencyConfigurations.Add(new AgencyConfiguration(Guid.NewGuid(), agencyId, settingKey, stored));
        if (agencyState is not null && key != ConfigurationKeys.AgencyState)
            db.AgencyConfigurations.Add(new AgencyConfiguration(Guid.NewGuid(), agencyId, ConfigurationKeys.AgencyState, agencyState));
        await db.SaveChangesAsync();
        if (key == ConfigurationKeys.AgencyState)
            state = StateProfile.FromConfigValue(stored);

        var expected = SettingsCatalog.Get(settingKey).Resolve(stored, state);
        // The reader gives the holidays as a list, empty both for "None" and for a state with no optional holidays.
        if (key == ConfigurationKeys.ReleaseObservedOptionalHolidays)
            expected ??= ReleaseSettingValues.None;
        var actual = await ReadAsync(db, agencyId, key);

        Assert.Equal(expected, actual);
    }

    private static async Task<string?> ReadAsync(RecordPageSaveTestDbContext db, Guid agencyId, string key)
    {
        var ct = CancellationToken.None;
        static string List(IEnumerable<string> codes, string none) => codes.Any() ? string.Join(",", codes) : none;
        async Task<string?> LetterAsync(string kind) =>
            (await Modules.Records.Application.CourtOrderRegister.CourtOrderSettings.ReadAsync(db, agencyId, ct)).LetterTexts.GetValueOrDefault(kind);
        async Task<ArrestCustodyLimits> CustodyLimitsAsync() =>
            Modules.Records.Application.Arrests.Custody.ArrestsHeld.Limits(await AgencySettings.ReadAsync(db, agencyId, ct));
        async Task<JuvenileCustodyLimits> JuvenileLimitsAsync() =>
            Modules.Records.Application.Arrests.Custody.JuvenileCustody.Limits(await AgencySettings.ReadAsync(db, agencyId, ct));

        switch (key)
        {
            case ConfigurationKeys.AgencyState: return (await AgencyStateSettings.GetAsync(db, agencyId, ct)).State.Code;
            case ConfigurationKeys.AdultCriminalAge: return (await AgencyStateSettings.GetAsync(db, agencyId, ct)).AdultCriminalAge.ToString();
            case ConfigurationKeys.CaseFilingDisclosureLaw: return (await AgencyStateSettings.GetAsync(db, agencyId, ct)).DisclosureLaw;
            case ConfigurationKeys.LockTimeoutSeconds: return ((int)(await LockTimeoutResolver.ResolveAsync(db, agencyId, ct)).TotalSeconds).ToString();
            case ConfigurationKeys.NarrativeLockTimeoutSeconds:
                return ((int)(await LockTimeoutResolver.ResolveAsync(db, agencyId, key, ConfigurationKeys.DefaultNarrativeLockTimeoutSeconds, ct)).TotalSeconds).ToString();
            case ConfigurationKeys.LockTakeoverRoles: return List(await LockTakeoverRoles.ResolveAsync(db, agencyId, ct), LockTakeoverRoles.None);
            case ConfigurationKeys.CaseIntakeMode: return await CaseCommandSupport.GetIntakeModeAsync(db, agencyId, ct);
            case ConfigurationKeys.VehicleRequiredFields: return List((await VehicleSettings.GetAsync(db, agencyId, ct)).RequiredFields, VehicleRequiredFields.None);
            case ConfigurationKeys.VehicleDuplicateMatch: return (await VehicleSettings.GetAsync(db, agencyId, ct)).DuplicateMatch;
            case ConfigurationKeys.VehicleDuplicateVinMatch: return (await VehicleSettings.GetAsync(db, agencyId, ct)).DuplicateVinMatch;
            case ConfigurationKeys.VehicleStatusSupervised: return List((await VehicleSettings.GetAsync(db, agencyId, ct)).StatusSupervised, VehicleStatusValues.None);
            case ConfigurationKeys.VehicleStatusNotice: return List((await VehicleSettings.GetAsync(db, agencyId, ct)).StatusNotice, VehicleStatusValues.None);
            case ConfigurationKeys.VehicleIndexFromCitations: return (await VehicleSettings.GetAsync(db, agencyId, ct)).IndexFromCitations;
            case ConfigurationKeys.CaseStalledAfterDays: return (await CaseCommandSupport.GetClockAsync(db, agencyId, DateTime.UtcNow, ct)).StalledAfterDays.ToString();
            case ConfigurationKeys.CaseSupplementIntervalDays: return (await CaseCommandSupport.GetClockAsync(db, agencyId, DateTime.UtcNow, ct)).SupplementIntervalDays.ToString();
            case ConfigurationKeys.CaseFilingInCustodyDays: return (await CaseCommandSupport.GetClockAsync(db, agencyId, DateTime.UtcNow, ct)).InCustodyFilingDays.ToString();
            case ConfigurationKeys.TimeZoneId: return AgencyTimeZone.IanaId((await CaseCommandSupport.GetClockAsync(db, agencyId, DateTime.UtcNow, ct)).TimeZone);
            case ConfigurationKeys.CaseSolvabilityThreshold: return (await CaseCommandSupport.GetScreeningSettingsAsync(db, agencyId, ct)).Threshold.ToString();
            case ConfigurationKeys.CaseClosureApproval:
                return await CaseCommandSupport.AllowsSelfApprovalAsync(db, agencyId, ct) ? CaseClosureApprovalModes.SelfApproval : CaseClosureApprovalModes.Supervisor;
            case ConfigurationKeys.IncidentRequiredFields: return List(await IncidentReportReadiness.GetRequiredAsync(db, agencyId, ct), IncidentReportRequirements.None);
            case ConfigurationKeys.CitationIssueRequiredFields:
            {
                var policy = await CitationIssueReadiness.LoadPolicyAsync(db, agencyId, ct);
                return List(CitationIssueRequirements.Optional.Select(o => o.Code).Where(policy.AdditionalRequired.Contains), CitationIssueRequirements.None);
            }
            case ConfigurationKeys.CitationMinimumDaysToAppearance: return (await CitationIssueReadiness.LoadPolicyAsync(db, agencyId, ct)).MinimumDaysToAppearance.ToString();
            case ConfigurationKeys.IncidentDuplicateWindowMinutes:
                return (await Modules.Records.Application.Incidents.Queries.FindPossibleDuplicateIncidents.FindPossibleDuplicateIncidentsHandler
                    .GetWindowMinutesAsync(db, agencyId, ct)).ToString();
            case ConfigurationKeys.CitationFineAlternativesNotice:
                return (await new Modules.Records.Application.Citations.Queries.GetCitationPrintNotices.GetCitationPrintNoticesHandler(
                        db, new TestTenantProvider(Guid.NewGuid(), agencyId, Guid.NewGuid()))
                    .Handle(new Modules.Records.Application.Citations.Queries.GetCitationPrintNotices.GetCitationPrintNoticesQuery(), ct)).FineAlternatives;
            case ConfigurationKeys.CitationComplaintPhone:
            case ConfigurationKeys.CitationComplaintMailingAddress:
            case ConfigurationKeys.CitationComplaintEmail:
            {
                var notices = await new Modules.Records.Application.Citations.Queries.GetCitationPrintNotices.GetCitationPrintNoticesHandler(
                        db, new TestTenantProvider(Guid.NewGuid(), agencyId, Guid.NewGuid()))
                    .Handle(new Modules.Records.Application.Citations.Queries.GetCitationPrintNotices.GetCitationPrintNoticesQuery(), ct);
                return key switch
                {
                    ConfigurationKeys.CitationComplaintPhone => notices.ComplaintPhone,
                    ConfigurationKeys.CitationComplaintMailingAddress => notices.ComplaintMailingAddress,
                    _ => notices.ComplaintEmail,
                };
            }
            case ConfigurationKeys.PrintHeaderText:
            {
                var header = (await Modules.Records.Application.Printing.PrintSettings.ReadAsync(db, new NoNameDirectory(), agencyId, ct)).HeaderText;
                return header == NoHeading ? null : header;
            }
            // The prints read it through AgencySettings (ReportPrinter.PseudonymNoteAsync), as new code does.
            case ConfigurationKeys.MaintenanceNoticeMessage:
            case ConfigurationKeys.MaintenanceNoticeAtUtc: return (await AgencySettings.ReadAsync(db, agencyId, ct)).Effective(key);
            // The arrest's clocks and the list's custody filters read them together (post-MVP item 5).
            case ConfigurationKeys.ArrestMagistrateHours: return (await CustodyLimitsAsync()).MagistrateHours?.ToString();
            case ConfigurationKeys.ArrestMisdemeanorReleaseHours: return (await CustodyLimitsAsync()).MisdemeanorReleaseHours?.ToString();
            case ConfigurationKeys.ArrestFelonyReleaseHours: return (await CustodyLimitsAsync()).FelonyReleaseHours?.ToString();
            case ConfigurationKeys.ArrestMagistrateWarningHours: return (await CustodyLimitsAsync()).MagistrateWarningHours.ToString();
            case ConfigurationKeys.ArrestReleaseWarningHours: return (await CustodyLimitsAsync()).ReleaseWarningHours.ToString();
            case ConfigurationKeys.JuvenileProcessingHours: return (await JuvenileLimitsAsync()).ProcessingHours?.ToString();
            case ConfigurationKeys.JuvenileProcessingWarningHours: return (await JuvenileLimitsAsync()).ProcessingWarningHours.ToString();
            case ConfigurationKeys.JuvenileParentNoticeHours: return (await JuvenileLimitsAsync()).ParentNoticeHours.ToString();
            case ConfigurationKeys.JuvenileReferralDays: return (await JuvenileLimitsAsync()).ReferralDays?.ToString();
            case ConfigurationKeys.JuvenileReferralWarningDays: return (await JuvenileLimitsAsync()).ReferralWarningDays.ToString();
            case ConfigurationKeys.ArrestWarrantTypes:
                return string.Join("; ", ArrestWarrantTypes.FromSetting((await AgencySettings.ReadAsync(db, agencyId, ct)).Effective(key)));
            case ConfigurationKeys.ArrestReportDays:
            case ConfigurationKeys.PseudonymPrintNotice: return (await AgencySettings.ReadAsync(db, agencyId, ct)).Effective(key);
            case ConfigurationKeys.PrintMarking:
            {
                var marking = (await Modules.Records.Application.Printing.PrintSettings.ReadAsync(db, new NoNameDirectory(), agencyId, ct)).Marking;
                return marking[ConfigurationKeys.PrintInternalCopyLine.Length..].Trim();
            }
            // The reader gives the sections printed; the setting holds the others, those left out.
            case ConfigurationKeys.IncidentPrintSectionsOff:
                return List(PrintSections.Incident.Except((await Modules.Records.Application.Printing.PrintSettings.ReadAsync(db, new NoNameDirectory(), agencyId, ct)).IncidentSections), PrintSections.None);
            case ConfigurationKeys.ArrestPrintSectionsOff:
                return List(PrintSections.Arrest.Except((await Modules.Records.Application.Printing.PrintSettings.ReadAsync(db, new NoNameDirectory(), agencyId, ct)).ArrestSections), PrintSections.None);
            case ConfigurationKeys.CasePrintSectionsOff:
                return List(PrintSections.CaseReport.Except((await Modules.Records.Application.Printing.PrintSettings.ReadAsync(db, new NoNameDirectory(), agencyId, ct)).CaseSections), PrintSections.None);
            case ConfigurationKeys.ExportMaxRows:
                return (await Modules.Records.Application.Printing.PrintSettings.ReadAsync(db, new NoNameDirectory(), agencyId, ct)).ExportMaxRows.ToString();
            case ConfigurationKeys.OrganizationScope: return await Modules.Records.Application.Organization.OrganizationSettings.GetScopeAsync(db, agencyId, ct);
            // The separation checks read it (roadmap 1.3 PR 7c), with no user store needed for the mode.
            case ConfigurationKeys.UserAdminRestrictedMode:
                return (await new Modules.Records.Application.Roles.SeparationOfDuties(db, new NoRoles(), new NoAccounts(), new Roles.AgencyDays()).ReadAsync(agencyId, ct)).UserAdminRestrictedMode;
            case ConfigurationKeys.ReportApprovalRequired:
            {
                var required = new List<string>();
                foreach (var type in ReportApprovalTypes.All)
                    if ((await Modules.Records.Application.Incidents.Review.IncidentReviewSupport.GetPolicyAsync(db, agencyId, type, ct)).ApprovalRequired)
                        required.Add(type);
                return List(required, ReportApprovalTypes.None);
            }
            case ConfigurationKeys.ReportApprovalMode:
                return (await Modules.Records.Application.Incidents.Review.IncidentReviewSupport.GetPolicyAsync(db, agencyId, ReportApprovalTypes.Incident, ct)).Mode;
            case ConfigurationKeys.ReportApprovalNibrsErrors:
                return (await Modules.Records.Application.Incidents.Review.IncidentReviewSupport.GetPolicyAsync(db, agencyId, ReportApprovalTypes.Incident, ct)).NibrsMode;
            case ConfigurationKeys.ReportAmendmentMode:
                return (await Modules.Records.Application.Incidents.Review.IncidentReviewSupport.GetPolicyAsync(db, agencyId, ReportApprovalTypes.Incident, ct)).AmendmentMode;
            case ConfigurationKeys.SupplementWriting:
                return await Modules.Records.Application.Narratives.SupplementWriting.ChoiceAsync(db, agencyId, ct);
            case ConfigurationKeys.AffidavitForm:
                return await Modules.Records.Application.Arrests.Affidavits.AffidavitFormChoice.SettingAsync(db, agencyId, ct);
            case ConfigurationKeys.AffidavitAddedLine:
                return (await AgencySettings.ReadAsync(db, agencyId, ct)).Effective(ConfigurationKeys.AffidavitAddedLine);
            case ConfigurationKeys.OwnNarrativeTemplates:
                return await Modules.Records.Application.Narratives.Templates.TemplateLayers.OwnAllowedAsync(db, agencyId, ct)
                    ? AttachmentSettingValues.On : AttachmentSettingValues.Off;
            case ConfigurationKeys.FamilyViolenceLethality:
                return Modules.Records.Application.Incidents.FamilyViolence.FamilyViolenceSections.QuestionsOf(null, await AgencySettings.ReadAsync(db, agencyId, ct)).Lethality
                    ? AttachmentSettingValues.On : AttachmentSettingValues.Off;
            case ConfigurationKeys.CitationCorrectionReason:
                return await Modules.Records.Application.Citations.CitationCorrectionReasonRule.ReadModeAsync(db, agencyId, ct);
            case FilingCustodyDays: return (await Modules.Records.Application.Cases.Filing.CaseFilingSupport.GetSettingsAsync(db, agencyId, ct)).InCustodyDays.ToString();
            case ConfigurationKeys.AgencyOri: return (await AgencyNibrsSettings.GetAsync(db, agencyId, ct)).Ori;
            case ConfigurationKeys.NibrsArrestTypeMap:
                return string.Join("; ", (await AgencyNibrsSettings.GetAsync(db, agencyId, ct)).ArrestTypeMap.Entries.Select(e => $"{e.Key}={e.Value}"));
            case ConfigurationKeys.NibrsReportsCargoTheft:
                return (await AgencyNibrsSettings.GetAsync(db, agencyId, ct)).ReportsCargoTheft ? NibrsSettings.Yes : NibrsSettings.No;
            case ConfigurationKeys.NibrsDrugPriority:
                return Modules.Records.Domain.Common.Nibrs.NibrsDrugPriorities.Join((await AgencyNibrsSettings.GetAsync(db, agencyId, ct)).DrugPriority);
            case ConfigurationKeys.ReleaseResponseDays: return (await ReleaseSettings.ReadAsync(db, agencyId, ct)).ResponseDays.ToString();
            case ConfigurationKeys.ReleaseResponseDayKind: return (await ReleaseSettings.ReadAsync(db, agencyId, ct)).ResponseDayKind;
            case ConfigurationKeys.ReleaseDueSoonBusinessDays: return (await ReleaseSettings.ReadAsync(db, agencyId, ct)).DueSoonBusinessDays.ToString();
            case ConfigurationKeys.ReleaseObservedOptionalHolidays:
                return List((await ReleaseSettings.ReadAsync(db, agencyId, ct)).ObservedOptionalHolidays, ReleaseSettingValues.None);
            case ConfigurationKeys.ReleaseObservedHolidayDays:
            {
                var days = (await ReleaseSettings.ReadAsync(db, agencyId, ct)).ObservedHolidayDays;
                return days.Count == 0 ? null : string.Join(",", days.Select(d => d.ToString(ReleaseSettingValues.DateFormat, System.Globalization.CultureInfo.InvariantCulture)));
            }
            case ConfigurationKeys.ReleaseNonBusinessDays:
            {
                var days = (await ReleaseSettings.ReadAsync(db, agencyId, ct)).NonBusinessDays;
                return days.Count == 0 ? null : string.Join(",", days.Select(d => d.ToString(ReleaseSettingValues.DateFormat, System.Globalization.CultureInfo.InvariantCulture)));
            }
            case ConfigurationKeys.ReleaseIssueSeparation: return (await ReleaseSettings.ReadAsync(db, agencyId, ct)).IssueSeparation;
            case ConfigurationKeys.ReleaseCopyMarking: return (await ReleaseSettings.ReadAsync(db, agencyId, ct)).CopyMarking;
            case ConfigurationKeys.ReleaseRedactionNotice: return (await ReleaseSettings.ReadAsync(db, agencyId, ct)).RedactionNotice;
            case ConfigurationKeys.ReleaseOfficerTitle: return (await ReleaseSettings.ReadAsync(db, agencyId, ct)).OfficerTitle;
            case ConfigurationKeys.ReleaseLetterAddressLine: return (await ReleaseSettings.ReadAsync(db, agencyId, ct)).LetterAddressLine;
            case ConfigurationKeys.ReleaseFeeRates: return (await ReleaseSettings.ReadAsync(db, agencyId, ct)).FeeRates?.ToString();
            case ConfigurationKeys.ReleaseLargeStaff:
                return (await ReleaseSettings.ReadAsync(db, agencyId, ct)).LargeStaff switch { true => NibrsSettings.Yes, false => NibrsSettings.No, null => null };
            case ConfigurationKeys.NondisclosureReleaseCitation: return (await ReleaseSettings.ReadAsync(db, agencyId, ct)).NondisclosureCitation;
            // The agency's structure reads it through AgencySettings (UserOrganizationResolver).
            case ConfigurationKeys.NondisclosureAccess: return (await AgencySettings.ReadAsync(db, agencyId, ct)).Effective(key);
            case ConfigurationKeys.CourtOrderConfirmation:
                return (await Modules.Records.Application.CourtOrderRegister.CourtOrderSettings.ReadAsync(db, agencyId, ct)).Confirmation;
            case ConfigurationKeys.CourtOrderTargetDays:
                return (await Modules.Records.Application.CourtOrderRegister.CourtOrderSettings.ReadAsync(db, agencyId, ct)).TargetDays.ToString();
            case ConfigurationKeys.CourtOrderKeepsCourtReference:
                return (await Modules.Records.Application.CourtOrderRegister.CourtOrderSettings.ReadAsync(db, agencyId, ct)).KeepsCourtReference
                    ? AttachmentSettingValues.On : AttachmentSettingValues.Off;
            case ConfigurationKeys.CourtOrderLetterSealingVerified: return await LetterAsync(CourtOrders.SealingVerifiedLetter);
            case ConfigurationKeys.CourtOrderLetterNoRecords: return await LetterAsync(CourtOrders.NoRecordsLetter);
            case ConfigurationKeys.CourtOrderLetterCannotIdentify: return await LetterAsync(CourtOrders.CannotIdentifyLetter);
            case ConfigurationKeys.CourtOrderLetterObliteration: return await LetterAsync(CourtOrders.ObliterationLetter);
            case ConfigurationKeys.CourtOrderLetterReturnOfRecords: return await LetterAsync(CourtOrders.ReturnOfRecordsLetter);
            case ConfigurationKeys.ReportWeekStartsOn: return (await ReportSettings.ReadAsync(db, agencyId, ct)).WeekStartsOn.ToString();
            case ConfigurationKeys.ReportFiscalYearStartMonth: return (await ReportSettings.ReadAsync(db, agencyId, ct)).FiscalYearStartMonth.ToString();
            case ConfigurationKeys.ReportPeriodAnchorDate:
                return (await ReportSettings.ReadAsync(db, agencyId, ct)).PeriodAnchorDate.ToString(ReportSettingValues.DateFormat, System.Globalization.CultureInfo.InvariantCulture);
            case ConfigurationKeys.PublicMinimumCellCount: return (await ReportSettings.ReadAsync(db, agencyId, ct)).PublicMinimumCellCount.ToString();
            case ConfigurationKeys.RecordsReviewFrom:
                return Modules.Records.Application.Incidents.RecordsChecks.RecordsReviewSetting.From(await AgencySettings.ReadAsync(db, agencyId, ct))
                    is { } day ? day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : ConfigurationKeys.DefaultRecordsReviewFrom;
            // The search reads both through AgencySettings, as SearchAllHandler does.
            case ConfigurationKeys.AssignmentEndingNoticeDays:
            case ConfigurationKeys.SearchResultsPerGroup: return (await AgencySettings.ReadAsync(db, agencyId, ct)).EffectiveInt(key).ToString();
            case ConfigurationKeys.SearchSoundsLike: return (await AgencySettings.ReadAsync(db, agencyId, ct)).Effective(key);
            case ConfigurationKeys.AttachmentFileKinds: return string.Join(",", (await AttachmentSettings.ReadAsync(db, agencyId, ct)).FileKinds);
            case ConfigurationKeys.AttachmentMaxFileMegabytes: return (await AttachmentSettings.ReadAsync(db, agencyId, ct)).MaxFileMegabytes.ToString();
            case ConfigurationKeys.AttachmentMaxPerRecord: return (await AttachmentSettings.ReadAsync(db, agencyId, ct)).MaxPerRecord.ToString();
            case ConfigurationKeys.AttachmentTypeRequired:
                return (await AttachmentSettings.ReadAsync(db, agencyId, ct)).TypeRequired ? AttachmentSettingValues.On : AttachmentSettingValues.Off;
            case ConfigurationKeys.PublicLocationPrecision: return (await ReportSettings.ReadAsync(db, agencyId, ct)).PublicLocationPrecision;
            case ConfigurationKeys.PublicAreaLayer: return (await ReportSettings.ReadAsync(db, agencyId, ct)).PublicAreaLayer;
            case ConfigurationKeys.PublicSensitiveOffensesExtra:
                return List((await ReportSettings.ReadAsync(db, agencyId, ct)).PublicSensitiveOffensesExtra, ReportSettingValues.None);
            case ConfigurationKeys.BlotterTimePrecision: return (await ReportSettings.ReadAsync(db, agencyId, ct)).BlotterTimePrecision;
            case ConfigurationKeys.PublicOutputIssueSeparation: return (await ReportSettings.ReadAsync(db, agencyId, ct)).PublicOutputIssueSeparation;
            case ConfigurationKeys.BlotterMarking: return (await ReportSettings.ReadAsync(db, agencyId, ct)).BlotterMarking;
            case ConfigurationKeys.BlotterNeutralChargeLabel: return (await ReportSettings.ReadAsync(db, agencyId, ct)).BlotterNeutralChargeLabel;
            case ConfigurationKeys.BlotterChargeWording: return (await ReportSettings.ReadAsync(db, agencyId, ct)).BlotterChargeWording;
            case ConfigurationKeys.PublicOutputPreparerRoles:
                return List((await ReportSettings.ReadAsync(db, agencyId, ct)).PreparerRoles, PublicOutputPreparerRoles.None);
            case ConfigurationKeys.PublicStatisticsRestrictedRecords:
                return (await ReportSettings.ReadAsync(db, agencyId, ct)).PublicStatisticsCountRestricted
                    ? ReportSettingValues.CountRestricted
                    : ReportSettingValues.LeaveRestrictedOut;
            case ConfigurationKeys.AuditAccessRetentionDays:
                return (await Modules.Records.Application.Admin.AuditSettings.ReadAsync(db, agencyId, ct)).AccessRetentionDays.ToString();
            case ConfigurationKeys.AuditPurgeSuspended:
                return Modules.Records.Application.Admin.AuditSettingValues.Of((await Modules.Records.Application.Admin.AuditSettings.ReadAsync(db, agencyId, ct)).PurgeSuspended);
            case ConfigurationKeys.AuditRecordReferenceReads:
                return Modules.Records.Application.Admin.AuditSettingValues.Of((await Modules.Records.Application.Admin.AuditSettings.ReadAsync(db, agencyId, ct)).RecordReferenceReads);
            case ConfigurationKeys.AuditIdentifierLookupsPerHour:
                return (await Modules.Records.Application.Admin.AuditSettings.ReadAsync(db, agencyId, ct)).IdentifierLookupsPerHour.ToString();
            case ConfigurationKeys.PseudonymOnScreens:
                return await Modules.Records.Application.Release.Pseudonyms.PseudonymScreens.IsOnAsync(db, agencyId, ct)
                    ? Modules.Records.Application.Release.Pseudonyms.PseudonymScreens.On
                    : Modules.Records.Application.Release.Pseudonyms.PseudonymScreens.Off;
            case ConfigurationKeys.InterfaceContentDays: return (await InterfaceSettings.ReadAsync(db, agencyId, ct)).ContentDays.ToString();
            case ConfigurationKeys.InterfaceCallDays: return (await InterfaceSettings.ReadAsync(db, agencyId, ct)).CallDays?.ToString();
            case ConfigurationKeys.InterfaceKeyGraceHours: return (await InterfaceSettings.ReadAsync(db, agencyId, ct)).KeyGraceHours.ToString();
            case ConfigurationKeys.InterfaceKeyLifetimeDays: return (await InterfaceSettings.ReadAsync(db, agencyId, ct)).KeyLifetimeDays.ToString();
            case ConfigurationKeys.InterfaceSendTries: return (await InterfaceSettings.ReadAsync(db, agencyId, ct)).SendTries.ToString();
            case ConfigurationKeys.InterfaceNoAnswerAlertMinutes: return (await InterfaceSettings.ReadAsync(db, agencyId, ct)).NoAnswerAlertMinutes.ToString();
            case ConfigurationKeys.InterfaceAlertDays: return (await InterfaceSettings.ReadAsync(db, agencyId, ct)).AlertDays.ToString();
            case ConfigurationKeys.InterfaceQueueFlagMinutes: return (await InterfaceSettings.ReadAsync(db, agencyId, ct)).QueueFlagMinutes.ToString();
            case ConfigurationKeys.InterfaceAcceptLockWaitMinutes: return (await InterfaceSettings.ReadAsync(db, agencyId, ct)).AcceptLockWaitMinutes.ToString();
            case ConfigurationKeys.InterfaceCallDraftDays: return (await InterfaceSettings.ReadAsync(db, agencyId, ct)).CallDraftDays.ToString();
            case ConfigurationKeys.InterfaceSecondPersonActivates:
                return (await InterfaceSettings.ReadAsync(db, agencyId, ct)).SecondPersonActivates ? AttachmentSettingValues.On : AttachmentSettingValues.Off;
            case ConfigurationKeys.LookupReasonRequired:
            case ConfigurationKeys.LookupWaitSeconds:
            case ConfigurationKeys.LookupAnswerMinutes:
            case ConfigurationKeys.LookupsPerHour:
            case ConfigurationKeys.LookupExpiryWarningDays:
                return (await AgencySettings.ReadAsync(db, agencyId, ct)).Effective(key);
            case ConfigurationKeys.PremiseNotesSharedInJurisdiction: return (await AgencySettings.ReadAsync(db, agencyId, ct)).Effective(key);
            case ConfigurationKeys.PremiseNoteReviewMonths:
            case ConfigurationKeys.PremiseNoteLapseDays:
            case ConfigurationKeys.OrganizationContactReviewMonths:
            case ConfigurationKeys.RecentRecordsDays:
            case ConfigurationKeys.WorkNoticeDays:
            case ConfigurationKeys.SessionAbsoluteLimitHours:
            case ConfigurationKeys.SessionIdleLockMinutes:
            case ConfigurationKeys.PrivilegedReauthenticationMinutes:
            case ConfigurationKeys.PasswordMinimumLength:
            case ConfigurationKeys.PasswordMaxAgeDays:
                // Shared.Infrastructure's AgencySessionLimits and AgencyAccountRules resolve each agency's row through
                // AgencySettings, as here; their reads across agencies are tested in Infrastructure.IntegrationTests
                // (AgencySessionLimitsTests, PasswordRulesTests, AgencySettingsAcrossAgenciesTests).
                return (await AgencySettings.ReadAsync(db, agencyId, ct)).EffectiveInt(key).ToString();
            default: throw new ArgumentOutOfRangeException(nameof(key), key, "No reader test for this key.");
        }
    }

    public static TheoryData<string, string?> SharedParseValues() => new()
    {
        { ConfigurationKeys.AmbiguousLocalTime, null }, { ConfigurationKeys.AmbiguousLocalTime, " AssumeStandard " }, { ConfigurationKeys.AmbiguousLocalTime, "Guess" },
        { ConfigurationKeys.NonexistentLocalTime, "ShiftForward" }, { ConfigurationKeys.NonexistentLocalTime, "Skip" },
        { ConfigurationKeys.TimeDisplayFormat, "12h" }, { ConfigurationKeys.TimeDisplayFormat, "12H" },
        { ConfigurationKeys.NameDuplicateIdentifierMatch, "RequireReason" }, { ConfigurationKeys.NameDuplicateIdentifierMatch, "Allow" },
        { ConfigurationKeys.NameDuplicateStrongMatch, "RequireReason" }, { ConfigurationKeys.NameDuplicateStrongMatch, "Skip" },
        // What a new organization must carry (roadmap 1.13, D18), read by CreateName and SaveOrganizationDetails through AgencySettings.
        { ConfigurationKeys.OrganizationRequiredFields, null }, { ConfigurationKeys.OrganizationRequiredFields, " phone, type " },
        { ConfigurationKeys.OrganizationRequiredFields, "none" }, { ConfigurationKeys.OrganizationRequiredFields, "Type,Email" },
        // What a new location must carry (roadmap 1.12, D2), read by CreateLocation and SaveLocation through AgencySettings.
        { ConfigurationKeys.LocationRequiredFields, null }, { ConfigurationKeys.LocationRequiredFields, " county, zip " },
        { ConfigurationKeys.LocationRequiredFields, "none" }, { ConfigurationKeys.LocationRequiredFields, "Zip,Beat" },
        { ConfigurationKeys.LocationDuplicateOnCreate, null }, { ConfigurationKeys.LocationDuplicateOnCreate, " Advise " }, { ConfigurationKeys.LocationDuplicateOnCreate, "Block" },
        { ConfigurationKeys.CaseFilingChecklistMode, "Block" }, { ConfigurationKeys.CaseFilingChecklistMode, "Stop" },
        { ConfigurationKeys.PropertyDuplicateMatch, null }, { ConfigurationKeys.PropertyDuplicateMatch, " Advise " }, { ConfigurationKeys.PropertyDuplicateMatch, "Block" },
        { ConfigurationKeys.PropertyStolenNotice, null }, { ConfigurationKeys.PropertyStolenNotice, " AgencyName " }, { ConfigurationKeys.PropertyStolenNotice, "Everything" },
        { ConfigurationKeys.ProtectionOrderExpiringSoonDays, null }, { ConfigurationKeys.ProtectionOrderExpiringSoonDays, " 30 " },
        { ConfigurationKeys.ProtectionOrderExpiringSoonDays, "0" }, { ConfigurationKeys.ProtectionOrderExpiringSoonDays, "91" },
        { ConfigurationKeys.WarrantFirstValidationDays, null }, { ConfigurationKeys.WarrantFirstValidationDays, " 60 " },
        { ConfigurationKeys.WarrantFirstValidationDays, "29" }, { ConfigurationKeys.WarrantFirstValidationDays, "91" },
        { ConfigurationKeys.WarrantValidationMonths, null }, { ConfigurationKeys.WarrantValidationMonths, "6" },
        { ConfigurationKeys.WarrantValidationMonths, "0" }, { ConfigurationKeys.WarrantValidationMonths, "13" },
        { ConfigurationKeys.SealedWarrantNotice, null }, { ConfigurationKeys.SealedWarrantNotice, " RestrictedNotice " },
        { ConfigurationKeys.SealedWarrantNotice, " Hidden " }, { ConfigurationKeys.SealedWarrantNotice, "Shown" },
        { ConfigurationKeys.MapStartCoordinates, null }, { ConfigurationKeys.MapStartCoordinates, "30.1,-97.5" },
        { ConfigurationKeys.MapStartCoordinates, "130.1,-97.5" }, { ConfigurationKeys.MapStartCoordinates, "Austin" },
        { ConfigurationKeys.HotSpotCellMeters, null }, { ConfigurationKeys.HotSpotCellMeters, " 500 " },
        { ConfigurationKeys.HotSpotCellMeters, "99" }, { ConfigurationKeys.HotSpotCellMeters, "2001" }, { ConfigurationKeys.HotSpotCellMeters, "wide" },
        { ConfigurationKeys.HotSpotWindowDays, null }, { ConfigurationKeys.HotSpotWindowDays, "90" },
        { ConfigurationKeys.HotSpotWindowDays, "6" }, { ConfigurationKeys.HotSpotWindowDays, "181" },
        { ConfigurationKeys.HotSpotMinimumCount, null }, { ConfigurationKeys.HotSpotMinimumCount, "10" },
        { ConfigurationKeys.HotSpotMinimumCount, "2" }, { ConfigurationKeys.HotSpotMinimumCount, "1" }, { ConfigurationKeys.HotSpotMinimumCount, "101" },
        { ConfigurationKeys.CaseSolvabilityWeights, null }, { ConfigurationKeys.CaseSolvabilityWeights, "WitnessExists=3" }, { ConfigurationKeys.CaseSolvabilityWeights, "Luck=9" },
        { ConfigurationKeys.JuvenileRestrictionRoles, null }, { ConfigurationKeys.JuvenileRestrictionRoles, "Suspect,Arrestee" },
        { ConfigurationKeys.JuvenileRestrictionRoles, " Victim " }, { ConfigurationKeys.JuvenileRestrictionRoles, "Runaway,Suspect" },
        // Evidence custody (roadmap 1.11, D27): read from its intake (PR 3) through the domain's parse functions.
        { ConfigurationKeys.EvidenceTagSource, null }, { ConfigurationKeys.EvidenceTagSource, " PrePrinted " }, { ConfigurationKeys.EvidenceTagSource, "Scanned" },
        { ConfigurationKeys.EvidenceTagFormat, null }, { ConfigurationKeys.EvidenceTagFormat, " PE-yy-xxxx " },
        { ConfigurationKeys.EvidenceTagFormat, "EV:yyyy-xxxx" }, { ConfigurationKeys.EvidenceTagFormat, "ev-yyyy-xxxx" },
        { ConfigurationKeys.EvidenceBarcodeSymbology, null }, { ConfigurationKeys.EvidenceBarcodeSymbology, " QrCode " },
        { ConfigurationKeys.EvidenceBarcodeSymbology, "Code39" },
        { ConfigurationKeys.EvidenceLabelSize, null }, { ConfigurationKeys.EvidenceLabelSize, " Sheet " }, { ConfigurationKeys.EvidenceLabelSize, "A4" },
        { ConfigurationKeys.EvidenceIntakeWitness, null }, { ConfigurationKeys.EvidenceIntakeWitness, "firearm, currency" },
        { ConfigurationKeys.EvidenceIntakeWitness, "None" }, { ConfigurationKeys.EvidenceIntakeWitness, "Guns" },
        { ConfigurationKeys.EvidenceCategoryClasses, null }, { ConfigurationKeys.EvidenceCategoryClasses, "Firearm=firearm, Bike parts=General" },
        { ConfigurationKeys.EvidenceCategoryClasses, "None" }, { ConfigurationKeys.EvidenceCategoryClasses, "Firearm=Gun" },
        { ConfigurationKeys.EvidenceCategoryClasses, "Firearm=Firearm,firearm=General" },
        { ConfigurationKeys.EvidenceRetentionRules, null }, { ConfigurationKeys.EvidenceRetentionRules, " general=reportclosed:120 " },
        { ConfigurationKeys.EvidenceRetentionRules, "Biological=Intake:1,SexualAssaultKit=Intake:365" }, { ConfigurationKeys.EvidenceRetentionRules, "Guns=Intake:1" },
        { ConfigurationKeys.RecordsRetentionRulesIncidents, null }, { ConfigurationKeys.RecordsRetentionRulesIncidents, "E=5y|PS-1" },
        { ConfigurationKeys.RecordsRetentionRulesIncidents, "C=10y|PS-1|KeepUncleared,E=5y|PS-1|WithoutConclusion|NotOnStateSchedule" },
        { ConfigurationKeys.RecordsRetentionRulesIncidents, "E=5" }, { ConfigurationKeys.RecordsRetentionRulesIncidents, "Z=5y|PS-1" },
        { ConfigurationKeys.RecordsRetentionRulesArrests, null }, { ConfigurationKeys.RecordsRetentionRulesArrests, "E=5y|PS-1,N=2y|PS-2" },
        { ConfigurationKeys.RecordsRetentionRulesCitations, null }, { ConfigurationKeys.RecordsRetentionRulesCitations, "D=5y|PS-1,E=5y|PS-1" },
        { ConfigurationKeys.RecordsRetentionRulesOther, null }, { ConfigurationKeys.RecordsRetentionRulesOther, "IndexEntry=1y|GR-1" },
        { ConfigurationKeys.RecordsRetentionRulesOther, "Keep" },
        { ConfigurationKeys.RetentionOffenseBands, null }, { ConfigurationKeys.RetentionOffenseBands, "E=23C,D=13B 13C" },
        { ConfigurationKeys.RetentionOffenseBands, "None" }, { ConfigurationKeys.RetentionOffenseBands, "E=90Z" },
        { ConfigurationKeys.RetentionApproval, null }, { ConfigurationKeys.RetentionApproval, " SameUserMayApprove " },
        { ConfigurationKeys.RetentionApproval, "Nobody" },
        { ConfigurationKeys.RetentionReviewDays, null }, { ConfigurationKeys.RetentionReviewDays, " 030 " }, { ConfigurationKeys.RetentionReviewDays, "91" },
        { ConfigurationKeys.RetentionHoldReviewMonths, null }, { ConfigurationKeys.RetentionHoldReviewMonths, "24" },
        { ConfigurationKeys.RetentionHoldReviewMonths, "0" },
        { ConfigurationKeys.EvidenceDispositionSignOffs, null }, { ConfigurationKeys.EvidenceDispositionSignOffs, " prosecutor, caseofficer " },
        { ConfigurationKeys.EvidenceDispositionSignOffs, "None" }, { ConfigurationKeys.EvidenceDispositionSignOffs, "Prosecutor" },
        { ConfigurationKeys.EvidenceDispositionSignOffs, "Prosecutor,None" }, { ConfigurationKeys.EvidenceDispositionSignOffs, "1" },
        { ConfigurationKeys.EvidenceDispositionSignOffs, "" }, { ConfigurationKeys.EvidenceDispositionSignOffs, "Judge" },
        { ConfigurationKeys.EvidenceDestructionWitness, null }, { ConfigurationKeys.EvidenceDestructionWitness, " NotRequired " },
        { ConfigurationKeys.EvidenceDestructionWitness, "Optional" }, { ConfigurationKeys.EvidenceDestructionWitness, "notrequired" },
        { ConfigurationKeys.DigitalEvidenceLinkTemplates, null }, { ConfigurationKeys.DigitalEvidenceLinkTemplates, "none" },
        { ConfigurationKeys.DigitalEvidenceLinkTemplates, " BodyWornCamera = HTTPS://video.example.gov/v/{id} | InCarVideo=https://car.example.gov/?clip={id} " },
        { ConfigurationKeys.DigitalEvidenceLinkTemplates, "BodyWornCamera=http://video.example.gov/v/{id}" },
        { ConfigurationKeys.DigitalEvidenceLinkTemplates, "BodyWornCamera=https://{id}.example.gov/" },
        { ConfigurationKeys.DigitalEvidenceLinkTemplates, "BodyWornCamera=https://a.example.gov/{id}|bodyworncamera=https://b.example.gov/{id}" },
        // Field contacts (roadmap 1.17): every reader goes through the domain's FieldContactSettings.
        { ConfigurationKeys.FieldContactBasisRequiredKinds, null }, { ConfigurationKeys.FieldContactBasisRequiredKinds, " consensual " },
        { ConfigurationKeys.FieldContactBasisRequiredKinds, "None" }, { ConfigurationKeys.FieldContactBasisRequiredKinds, "Observation,Interview" },
        { ConfigurationKeys.FieldContactBasisRequiredKinds, "" }, { ConfigurationKeys.FieldContactBasisRequiredKinds, "2" },
        { ConfigurationKeys.FieldContactJuvenileRestrictionRoles, null }, { ConfigurationKeys.FieldContactJuvenileRestrictionRoles, "None" },
        { ConfigurationKeys.FieldContactJuvenileRestrictionRoles, "companion" }, { ConfigurationKeys.FieldContactJuvenileRestrictionRoles, "Passenger,Witness" },
        { ConfigurationKeys.FieldContactReview, null }, { ConfigurationKeys.FieldContactReview, " All " }, { ConfigurationKeys.FieldContactReview, "Stops" },
        { ConfigurationKeys.FieldContactRetentionMonths, null }, { ConfigurationKeys.FieldContactRetentionMonths, " 24 " },
        { ConfigurationKeys.FieldContactRetentionMonths, "11" }, { ConfigurationKeys.FieldContactRetentionMonths, "61" },
        { ConfigurationKeys.FieldContactJuvenileRetentionMonths, null }, { ConfigurationKeys.FieldContactJuvenileRetentionMonths, "6" },
        { ConfigurationKeys.FieldContactJuvenileRetentionMonths, "5" }, { ConfigurationKeys.FieldContactJuvenileRetentionMonths, "61" },
        { ConfigurationKeys.FieldContactDisposalConfirmation, null }, { ConfigurationKeys.FieldContactDisposalConfirmation, " SameUserMayConfirm " },
        { ConfigurationKeys.FieldContactDisposalConfirmation, "Nobody" },
        { ConfigurationKeys.FieldContactSearchPurpose, null }, { ConfigurationKeys.FieldContactSearchPurpose, "Required" },
        { ConfigurationKeys.FieldContactSearchPurpose, "required" },
        // The NIBRS submission's settings (roadmap 1.15), read by its preparation through NibrsSettings. A start month after
        // the current month is refused when set, so never stored: the reader need not know the clock.
        { ConfigurationKeys.NibrsSubmissionStartMonth, null }, { ConfigurationKeys.NibrsSubmissionStartMonth, " 2026-01 " },
        { ConfigurationKeys.NibrsSubmissionStartMonth, "2026-1" }, { ConfigurationKeys.NibrsSubmissionStartMonth, "1990-12" },
        { ConfigurationKeys.NibrsSubmissionStartMonth, "2026-13" }, { ConfigurationKeys.NibrsSubmissionStartMonth, "January" },
        { ConfigurationKeys.NibrsHoldReportsWithErrors, null }, { ConfigurationKeys.NibrsHoldReportsWithErrors, " no " },
        { ConfigurationKeys.NibrsHoldReportsWithErrors, "Maybe" },
        { ConfigurationKeys.NibrsSubmissionDueDay, null }, { ConfigurationKeys.NibrsSubmissionDueDay, " 28 " },
        { ConfigurationKeys.NibrsSubmissionDueDay, "0" }, { ConfigurationKeys.NibrsSubmissionDueDay, "29" }, { ConfigurationKeys.NibrsSubmissionDueDay, "soon" },
    };

    /// <summary>Keys read only inside a handler or a page: the catalog's Resolve and the reader share the parse function named here.</summary>
    [Theory]
    [MemberData(nameof(SharedParseValues))]
    public void Each_shared_parse_does_what_the_catalog_says(string key, string? stored)
    {
        var resolved = SettingsCatalog.Get(key).Resolve(stored, StateProfile.Texas);
        switch (key)
        {
            case ConfigurationKeys.AmbiguousLocalTime: Assert.Equal(AmbiguousLocalTimeModes.Normalize(stored), resolved); break;
            case ConfigurationKeys.NonexistentLocalTime: Assert.Equal(NonexistentLocalTimeModes.Normalize(stored), resolved); break;
            case ConfigurationKeys.TimeDisplayFormat: Assert.Equal(TimeDisplayFormats.Normalize(stored), resolved); break;
            case ConfigurationKeys.NameDuplicateIdentifierMatch:
                Assert.Equal(NameDuplicateIdentifierModes.Blocks(stored), resolved == NameDuplicateIdentifierModes.Block); break;
            case ConfigurationKeys.NameDuplicateStrongMatch:
                Assert.Equal(NameDuplicateStrongMatchModes.RequiresReason(stored), resolved == NameDuplicateStrongMatchModes.RequireReason); break;
            case ConfigurationKeys.CaseFilingChecklistMode: Assert.Equal(CaseFilingChecklistModes.Blocks(stored), resolved == CaseFilingChecklistModes.Block); break;
            case ConfigurationKeys.OrganizationRequiredFields:
                // The handlers parse the resolved value again: it must give the same list the stored value does.
                Assert.Equal(OrganizationRequiredFields.FromSetting(stored), OrganizationRequiredFields.FromSetting(resolved)); break;
            case ConfigurationKeys.LocationRequiredFields:
                Assert.Equal(LocationRequiredFields.FromSetting(stored), LocationRequiredFields.FromSetting(resolved)); break;
            case ConfigurationKeys.LocationDuplicateOnCreate: Assert.Equal(LocationDuplicateOnCreateModes.Resolve(stored), resolved); break;
            case ConfigurationKeys.PropertyDuplicateMatch: Assert.Equal(PropertyDuplicateMatchModes.Resolve(stored), resolved); break;
            case ConfigurationKeys.PropertyStolenNotice: Assert.Equal(PropertyStolenNoticeModes.Resolve(stored), resolved); break;
            case ConfigurationKeys.ProtectionOrderExpiringSoonDays:
                Assert.Equal(Modules.Records.Application.ProtectionOrders.ProtectionOrderSettings.ExpiringSoonDays(stored).ToString(), resolved); break;
            case ConfigurationKeys.WarrantFirstValidationDays:
                Assert.Equal(Modules.Records.Application.Warrants.WarrantSettings.FirstValidationDays(stored).ToString(), resolved); break;
            case ConfigurationKeys.WarrantValidationMonths:
                Assert.Equal(Modules.Records.Application.Warrants.WarrantSettings.ValidationMonths(stored).ToString(), resolved); break;
            case ConfigurationKeys.SealedWarrantNotice:
                Assert.Equal(Modules.Records.Application.Warrants.WarrantSettings.SealedNotice(stored), resolved); break;
            case ConfigurationKeys.MapStartCoordinates: Assert.Equal(MapCoordinates.FromConfigValue(stored), MapCoordinates.FromConfigValue(resolved)); break;
            case ConfigurationKeys.HotSpotCellMeters:
                Assert.Equal(Modules.Records.Application.Reports.Queries.HotSpotSettings.CellMeters(stored).ToString(), resolved); break;
            case ConfigurationKeys.HotSpotWindowDays:
                Assert.Equal(Modules.Records.Application.Reports.Queries.HotSpotSettings.WindowDays(stored).ToString(), resolved); break;
            case ConfigurationKeys.HotSpotMinimumCount:
                Assert.Equal(Modules.Records.Application.Reports.Queries.HotSpotSettings.MinimumCount(stored).ToString(), resolved); break;
            // Read by the restriction stamper in the persistence layer (roadmap 1.3), which always keeps the floor.
            case ConfigurationKeys.JuvenileRestrictionRoles:
                Assert.Equal(ConfigurationKeys.JuvenileRestrictionRolesFrom(stored).Order(StringComparer.Ordinal), resolved!.Split(','));
                Assert.Subset(ConfigurationKeys.JuvenileRestrictionRolesFrom(stored).ToHashSet(), ConfigurationKeys.JuvenileRestrictionRoleFloor.ToHashSet());
                break;
            case ConfigurationKeys.CaseSolvabilityWeights:
                Assert.Equal(SolvabilityWeights.TryParse(stored, out _, out _) && stored is not null, resolved is not null); break;
            case ConfigurationKeys.EvidenceTagSource: Assert.Equal(EvidenceTagSources.FromSetting(stored), resolved); break;
            case ConfigurationKeys.EvidenceTagFormat: Assert.Equal(EvidenceTags.FormatFromSetting(stored), resolved); break;
            case ConfigurationKeys.EvidenceBarcodeSymbology: Assert.Equal(EvidenceBarcodeSymbologies.FromSetting(stored), resolved); break;
            case ConfigurationKeys.EvidenceLabelSize: Assert.Equal(EvidenceLabelSizes.FromSetting(stored), resolved); break;
            case ConfigurationKeys.EvidenceIntakeWitness:
            {
                var classes = EvidenceIntakeWitness.FromSetting(stored);
                Assert.Equal(classes.Count == 0 ? EvidenceRetentionClasses.None : string.Join(",", classes), resolved);
                break;
            }
            case ConfigurationKeys.EvidenceCategoryClasses:
                // As its reader does (AgencySettings.EvidenceCategoryMapping).
                Assert.Equal(EvidenceCategoryClasses.Write(EvidenceCategoryClasses.AtLeast(
                    EvidenceCategoryClasses.FromSetting(stored), StateProfile.Texas.EvidenceRetentionFloors)), resolved);
                break;
            case ConfigurationKeys.EvidenceRetentionRules:
                // Its reader (EvidenceRetention.RulesFor) raises it to the floors of every state that binds the agency.
                Assert.Equal(EvidenceRetentionRules.Write(EvidenceRetentionRules.AtLeast(
                    EvidenceRetentionRules.FromSetting(stored), StateProfile.Texas.EvidenceRetentionFloors)), resolved);
                break;
            case ConfigurationKeys.RecordsRetentionRulesIncidents or ConfigurationKeys.RecordsRetentionRulesArrests
                or ConfigurationKeys.RecordsRetentionRulesCitations or ConfigurationKeys.RecordsRetentionRulesOther:
            {
                // Its reader (AgencyRetention) raises it to the schedule of every state that binds the agency.
                var set = RetentionRuleSet.All.Single(s => s.Key == key);
                Assert.Equal(set.Write(set.AtLeast(set.FromSetting(stored), [StateProfile.Texas.RecordsSchedule])), resolved);
                break;
            }
            case ConfigurationKeys.RetentionOffenseBands:
                Assert.Equal(RetentionOffenseBands.Write(RetentionOffenseBands.AtLeast(
                    RetentionOffenseBands.FromSetting(stored), StateProfile.Texas.RecordsSchedule.OffenseBands)), resolved);
                break;
            // Read from the requests of 1.20R PR 4 on, which take the catalog's answer.
            case ConfigurationKeys.RetentionApproval:
                Assert.Equal(stored?.Trim() == RetentionApprovals.SameUserMayApprove ? RetentionApprovals.SameUserMayApprove : RetentionApprovals.AnotherUser, resolved); break;
            case ConfigurationKeys.RetentionReviewDays:
                Assert.Equal(int.TryParse(stored, out var reviewDays) && reviewDays is >= 0 and <= 90 ? reviewDays : 14, int.Parse(resolved!)); break;
            case ConfigurationKeys.RetentionHoldReviewMonths:
                Assert.Equal(int.TryParse(stored, out var holdMonths) && holdMonths is >= 1 and <= 60 ? holdMonths : 12, int.Parse(resolved!)); break;
            case ConfigurationKeys.EvidenceDispositionSignOffs:
                Assert.Equal(EvidenceDispositionSignOffs.Write(EvidenceDispositionSignOffs.FromSetting(stored)), resolved); break;
            case ConfigurationKeys.EvidenceDestructionWitness:
                Assert.Equal(EvidenceDestructionWitness.IsRequired(stored), resolved == EvidenceDestructionWitness.Required); break;
            case ConfigurationKeys.DigitalEvidenceLinkTemplates:
                Assert.Equal(DigitalEvidenceLinks.Write(DigitalEvidenceLinks.FromSetting(stored)), resolved); break;
            case ConfigurationKeys.FieldContactBasisRequiredKinds:
                Assert.Equal(string.Join(",", FieldContactSettings.BasisRequiredKinds.FromSetting(stored)), resolved); break;
            case ConfigurationKeys.FieldContactJuvenileRestrictionRoles:
                Assert.Equal(string.Join(",", FieldContactSettings.JuvenileRestrictionRoles.FromSetting(stored)), resolved); break;
            case ConfigurationKeys.FieldContactReview: Assert.Equal(FieldContactSettings.Review(stored), resolved); break;
            case ConfigurationKeys.FieldContactRetentionMonths:
                Assert.Equal(FieldContactSettings.RetentionMonths(stored).ToString(), resolved); break;
            case ConfigurationKeys.FieldContactJuvenileRetentionMonths:
                Assert.Equal(FieldContactSettings.JuvenileRetentionMonths(stored).ToString(), resolved); break;
            case ConfigurationKeys.FieldContactDisposalConfirmation: Assert.Equal(FieldContactSettings.DisposalConfirmation(stored), resolved); break;
            case ConfigurationKeys.FieldContactSearchPurpose: Assert.Equal(FieldContactSettings.SearchPurpose(stored), resolved); break;
            case ConfigurationKeys.NibrsSubmissionStartMonth:
                Assert.Equal(NibrsSettings.TryParseStartMonth(stored, out var first) ? NibrsSettings.StartMonth(first) : null, resolved); break;
            case ConfigurationKeys.NibrsHoldReportsWithErrors:
                Assert.Equal(NibrsSettings.HoldsReportsWithErrors(stored), resolved == NibrsSettings.Yes); break;
            case ConfigurationKeys.NibrsSubmissionDueDay:
                Assert.Equal(NibrsSettings.SubmissionDueDay(stored).ToString(), resolved); break;
        }
    }

    // ---- New rules ----

    private static readonly SetAgencyConfigurationCommandValidator Validator = new();

    private static bool Accepts(string key, string value) => Validator.Validate(new SetAgencyConfigurationCommand(key, value)).IsValid;

    [Theory]
    [InlineData("yyyy-xxxxxx", true)]
    [InlineData("yy-mmdd-xxxx", true)]
    [InlineData("AR-yyyy-xxxxxx", true)]
    [InlineData("INC-xxxxxx", false)]   // no year: numbers would repeat every January
    [InlineData("yyyy-0001", false)]    // no sequence
    [InlineData("TX-yyyy-xxxx", false)] // the x in TX would become a digit
    [InlineData("", false)]
    public void A_number_format_needs_one_sequence_and_the_year(string format, bool accepted)
    {
        Assert.Equal(accepted, Accepts(ConfigurationKeys.IncidentFormat, format));
        Assert.Equal(accepted, Accepts(ConfigurationKeys.CitationFormat, format));
    }

    [Fact]
    public void A_number_format_fits_the_number_column()
        => Assert.False(Accepts(ConfigurationKeys.ArrestFormat, "yyyy-" + new string('x', 46)));

    [Theory]
    [InlineData("30.2672,-97.7431", true)]
    [InlineData(" 30.2672 , -97.7431 ", true)]
    [InlineData("91,0", false)]
    [InlineData("0,181", false)]
    [InlineData("Austin, TX", false)]
    public void Map_coordinates_must_be_in_range(string value, bool accepted)
        => Assert.Equal(accepted, Accepts(ConfigurationKeys.MapStartCoordinates, value));

    [Fact]
    public void An_unknown_or_system_key_is_refused()
    {
        Assert.False(Accepts("FavouriteColour", "Blue"));
        Assert.False(Accepts(ConfigurationKeys.ReadModelRebuildLastRunUtc, "2026-11-26T00:00:00Z"));
    }

    [Fact]
    public void The_audit_settings_are_refused_by_every_agency_settings_command()
    {
        // Roadmap 1.4 PR 5c (D20): only SetAuditSettingsCommand, under audit.manage, writes them.
        var audit = SettingsCatalog.All.Where(d => d.Scope == SettingScope.Audit).Select(d => d.Key).ToList();
        Assert.Equal(Modules.Records.Application.Admin.AuditSettings.Keys, audit);
        Assert.All(audit, key =>
        {
            Assert.False(Accepts(key, SettingsCatalog.Get(key).Default(StateProfile.Texas)!));
            Assert.False(new ResetAgencySettingCommandValidator().Validate(new ResetAgencySettingCommand(key)).IsValid);
            Assert.False(new DeleteAgencyConfigurationCommandValidator()
                .Validate(new Modules.Records.Application.Configurations.Commands.DeleteAgencyConfiguration.DeleteAgencyConfigurationCommand(key)).IsValid);
            Assert.Equal(Modules.Records.Application.Abstractions.Permissions.AuditManage, SettingsCatalog.Get(key).Permission);
        });
        // The CJIS floor (AU-11) and the default of three years.
        var retention = SettingsCatalog.Get(ConfigurationKeys.AuditAccessRetentionDays);
        Assert.Equal((365, 36500, "1095"), (retention.MinimumFor(StateProfile.Texas), retention.Maximum, retention.Default(StateProfile.Texas)));
    }

    [Fact]
    public void Every_sign_in_and_session_setting_needs_admin_users()
    {
        // Roadmap 1.5 (D9): the area's rule, for each setting a later PR adds to it as well as this one.
        var area = SettingsCatalog.All.Where(d => d.Area == SettingAreas.SignInAndSessions).ToList();
        Assert.NotEmpty(area);
        Assert.All(area, d => Assert.Equal(Modules.Records.Application.Abstractions.Permissions.AdminUsers, d.Permission));
    }

    [Fact]
    public void How_far_ahead_an_ending_assignment_is_marked_is_the_agencys_choice_from_none_to_sixty_days()
    {
        // Roadmap 1.3R: a notice on a screen, which no law sets and nothing else follows from.
        var notice = SettingsCatalog.Get(ConfigurationKeys.AssignmentEndingNoticeDays);
        Assert.Equal((SettingAreas.UsersAndRoles, 0, 60, "14"),
            (notice.Area, notice.MinimumFor(StateProfile.Texas), notice.Maximum, notice.Default(StateProfile.Texas)));
        Assert.Equal("14", notice.Default(new StateProfile("OK")));
        Assert.Null(notice.LegalBasis(StateProfile.Texas));
        Assert.All(new[] { "0", "1", "14", "60" }, value => Assert.Null(notice.Validate(value)));
        Assert.All(new[] { "-1", "61", "1.5", "two weeks", "" }, value => Assert.NotNull(notice.Validate(value)));
        Assert.Equal(("0", "14"), (notice.Resolve("0", StateProfile.Texas), notice.Resolve("90", StateProfile.Texas)));
    }

    [Fact]
    public void The_session_limit_is_bounded_by_the_cjis_policy_and_needs_admin_users()
    {
        // Roadmap 1.5 (D6, D8, D9): IA-5 j (10) fixes the 12-hour maximum, and who stays signed in is user administration.
        var limit = SettingsCatalog.Get(ConfigurationKeys.SessionAbsoluteLimitHours);
        Assert.Equal(SettingAreas.SignInAndSessions, limit.Area);
        Assert.Equal((1, 12, "12"), (limit.MinimumFor(StateProfile.Texas), limit.Maximum, limit.Default(StateProfile.Texas)));
        Assert.Equal(Modules.Records.Application.Abstractions.Permissions.AdminUsers, limit.Permission);
        Assert.Contains("IA-5 j (10)", limit.LegalBasis(StateProfile.Texas));
        Assert.Null(limit.Validate("8"));
        Assert.NotNull(limit.Validate("13"));
        Assert.NotNull(limit.Validate("0"));
        // A value stored outside the bounds is not used: the default is.
        Assert.Equal("12", limit.Resolve("24", StateProfile.Texas));
        Assert.Equal("6", limit.Resolve("6", StateProfile.Texas));
    }

    [Fact]
    public void The_idle_lock_is_bounded_by_the_cjis_policy_and_needs_admin_users()
    {
        // Roadmap 1.5 PR 3a (D5, D8, D9): IA-5 j (11) and AC-11 fix the 30-minute maximum, and the lock is user administration.
        var idle = SettingsCatalog.Get(ConfigurationKeys.SessionIdleLockMinutes);
        Assert.Equal(SettingAreas.SignInAndSessions, idle.Area);
        Assert.Equal((5, 30, "30"), (idle.MinimumFor(StateProfile.Texas), idle.Maximum, idle.Default(StateProfile.Texas)));
        Assert.Equal(Modules.Records.Application.Abstractions.Permissions.AdminUsers, idle.Permission);
        Assert.Contains("IA-5 j (11)", idle.LegalBasis(StateProfile.Texas));
        Assert.Contains("AC-11", idle.LegalBasis(StateProfile.Texas));
        Assert.Null(idle.Validate("15"));
        Assert.NotNull(idle.Validate("31"));
        Assert.NotNull(idle.Validate("4"));
        // A value stored outside the bounds is not used: the default is.
        Assert.Equal("30", idle.Resolve("60", StateProfile.Texas));
        Assert.Equal("10", idle.Resolve("10", StateProfile.Texas));
    }

    [Fact]
    public void The_window_for_administrator_changes_may_be_shorter_and_never_longer_and_needs_admin_users()
    {
        // Roadmap 1.5 PR 7b (D8, D9, D19): the owner chose 15 minutes by default, the longest, and 0 to ask before every change.
        var window = SettingsCatalog.Get(ConfigurationKeys.PrivilegedReauthenticationMinutes);
        Assert.Equal(SettingAreas.SignInAndSessions, window.Area);
        Assert.Equal((0, 15, "15"), (window.MinimumFor(StateProfile.Texas), window.Maximum, window.Default(StateProfile.Texas)));
        Assert.Equal(Modules.Records.Application.Abstractions.Permissions.AdminUsers, window.Permission);
        Assert.Contains("IA-11", window.LegalBasis(StateProfile.Texas));
        Assert.Null(window.Validate("0"));
        Assert.NotNull(window.Validate("16"));
        Assert.NotNull(window.Validate("-1"));
        Assert.True(window.IsPrivileged);
        // A value stored outside the bounds is not used: the default is.
        Assert.Equal("15", window.Resolve("60", StateProfile.Texas));
        Assert.Equal("0", window.Resolve("0", StateProfile.Texas));
    }

    [Fact]
    public void The_minimum_password_length_is_bounded_by_the_cjis_floor_and_needs_admin_users()
    {
        // Roadmap 1.5 PR 6a (D8, D9, D13): IA-5(1)(a)(5) fixes the floor of 8, the owner chose 12 by default, and the bundled
        // banned list's version is shown with it.
        var minimum = SettingsCatalog.Get(ConfigurationKeys.PasswordMinimumLength);
        Assert.Equal(SettingAreas.SignInAndSessions, minimum.Area);
        Assert.Equal((8, 64, "12"), (minimum.MinimumFor(StateProfile.Texas), minimum.Maximum, minimum.Default(StateProfile.Texas)));
        Assert.Equal(Modules.Records.Application.Abstractions.Permissions.AdminUsers, minimum.Permission);
        Assert.Contains("IA-5(1)(a)(5)", minimum.LegalBasis(StateProfile.Texas));
        Assert.Contains($"version {ConfigurationKeys.BannedPasswordListVersion}", minimum.Description);
        Assert.Null(minimum.Validate("8"));
        Assert.Null(minimum.Validate("64"));
        Assert.NotNull(minimum.Validate("7"));
        Assert.NotNull(minimum.Validate("65"));
        // A value stored outside the bounds is not used: the default is.
        Assert.Equal("12", minimum.Resolve("6", StateProfile.Texas));
        Assert.Equal("16", minimum.Resolve("16", StateProfile.Texas));
    }

    [Fact]
    public void The_longest_password_age_is_bounded_by_the_cjis_year_and_needs_admin_users()
    {
        // Roadmap 1.5 PR 6b (D8, D9, D14; spec "Owner decisions", 4): a year is the default and the longest, 30 days the shortest.
        var age = SettingsCatalog.Get(ConfigurationKeys.PasswordMaxAgeDays);
        Assert.Equal(SettingAreas.SignInAndSessions, age.Area);
        Assert.Equal((30, 365, "365"), (age.MinimumFor(StateProfile.Texas), age.Maximum, age.Default(StateProfile.Texas)));
        Assert.Equal(Modules.Records.Application.Abstractions.Permissions.AdminUsers, age.Permission);
        Assert.Contains("IA-5 f", age.LegalBasis(StateProfile.Texas));
        Assert.Null(age.Validate("30"));
        Assert.Null(age.Validate("365"));
        Assert.NotNull(age.Validate("29"));
        Assert.NotNull(age.Validate("366"));
        Assert.True(age.IsPrivileged);
        // A value stored outside the bounds is not used: the default is.
        Assert.Equal("365", age.Resolve("3650", StateProfile.Texas));
        Assert.Equal("90", age.Resolve("90", StateProfile.Texas));
    }

    [Theory]
    [InlineData("TX", "16", false)]
    [InlineData("TX", "17", true)]
    [InlineData("TX", "18", true)]
    [InlineData("CO", "16", true)] // no age on file for Colorado: only the 16 to 21 range applies
    public void The_adult_age_cannot_go_below_the_states(string state, string age, bool accepted)
    {
        var context = new SettingContext(new StateProfile(state), Guid.NewGuid(), new DefaultAgencyRoles());
        Assert.Equal(accepted, SettingsCatalog.Get(ConfigurationKeys.AdultCriminalAge).Validate(age, context) is null);
    }

    [Fact]
    public async Task Setting_the_adult_age_below_the_states_is_refused_by_the_handler()
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var agencyId = Guid.NewGuid();
        var handler = new SetAgencyConfigurationHandler(db, new TestTenantProvider(Guid.NewGuid(), agencyId, Guid.NewGuid()), new DefaultAgencyRoles());

        var error = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            handler.Handle(new SetAgencyConfigurationCommand(ConfigurationKeys.AdultCriminalAge, "16"), CancellationToken.None));
        Assert.Contains("at least 17", error.Message);
    }

    /// <summary>
    /// Roadmap 3.11 PR 5 (D15): name linking is the region's alone and the citation close rule is held back, so no agency
    /// settings command writes either. The refusal says why, not that the setting is unknown.
    /// </summary>
    [Fact]
    public async Task Values_an_agency_may_not_hold_are_refused_by_every_agency_settings_command_and_its_handler()
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var handler = new SetAgencyConfigurationHandler(db, new TestTenantProvider(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()), new DefaultAgencyRoles());

        var refusals = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier] = "is set for the whole region",
            [ConfigurationKeys.MustCloseAllCitations] = "a citation can't be closed yet",
            [ConfigurationKeys.Theme] = "is each person's own choice, not the agency's",
            [ConfigurationKeys.Density] = "is each person's own choice, not the agency's",
        };
        foreach (var key in ListKeys)
            refusals.Add(key, "is each person's own choice, not the agency's");
        Assert.Equal(refusals.Keys.Order(StringComparer.Ordinal),
            SettingsCatalog.All.Where(d => !SettingLayerRules.HeldByAgency(d)).Select(d => d.Key).Order(StringComparer.Ordinal));
        foreach (var (key, why) in refusals)
        {
            var value = SettingsCatalog.Get(key).Default(StateProfile.Texas)!;
            var results = new[]
            {
                Validator.Validate(new SetAgencyConfigurationCommand(key, value)),
                new ResetAgencySettingCommandValidator().Validate(new ResetAgencySettingCommand(key)),
                new DeleteAgencyConfigurationCommandValidator()
                    .Validate(new Modules.Records.Application.Configurations.Commands.DeleteAgencyConfiguration.DeleteAgencyConfigurationCommand(key)),
            };
            Assert.All(results, r => Assert.Contains(why, Assert.Single(r.Errors).ErrorMessage, StringComparison.Ordinal));

            var past = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
                handler.Handle(new SetAgencyConfigurationCommand(key, value), CancellationToken.None));
            Assert.Contains(why, past.Message, StringComparison.Ordinal);
        }
        Assert.Empty(db.AgencyConfigurations);
        // Nor does the setup of a new agency offer one.
        Assert.All(Modules.Records.Application.Configurations.Setup.AgencySetupChoices.Keys, key => Assert.DoesNotContain(key, refusals.Keys));
    }

    [Fact]
    public async Task The_agency_settings_handlers_refuse_an_audit_setting_even_past_their_validators()
    {
        // Roadmap 1.4 PR 5c (D20): a path that sends a handler the command without its validator still cannot write one.
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var agencyId = Guid.NewGuid();
        var tenant = new TestTenantProvider(Guid.NewGuid(), agencyId, Guid.NewGuid());
        db.AgencyConfigurations.Add(new AgencyConfiguration(Guid.NewGuid(), agencyId, ConfigurationKeys.AuditPurgeSuspended, "true"));
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => new SetAgencyConfigurationHandler(db, tenant, new DefaultAgencyRoles())
            .Handle(new SetAgencyConfigurationCommand(ConfigurationKeys.AuditPurgeSuspended, "false"), CancellationToken.None));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => new ResetAgencySettingHandler(db, tenant, new DefaultAgencyRoles())
            .Handle(new ResetAgencySettingCommand(ConfigurationKeys.AuditPurgeSuspended), CancellationToken.None));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            new Modules.Records.Application.Configurations.Commands.DeleteAgencyConfiguration.DeleteAgencyConfigurationHandler(db, tenant, new DefaultAgencyRoles())
                .Handle(new Modules.Records.Application.Configurations.Commands.DeleteAgencyConfiguration.DeleteAgencyConfigurationCommand(
                    ConfigurationKeys.AuditPurgeSuspended), CancellationToken.None));

        var row = Assert.Single(db.AgencyConfigurations.Where(c => c.AgencyId == agencyId));
        Assert.Equal(("true", false), (row.Value, row.IsDeleted));
    }

    [Fact]
    public async Task Moving_to_a_state_whose_floor_a_stored_value_is_under_is_refused()
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var agencyId = Guid.NewGuid();
        var handler = new SetAgencyConfigurationHandler(db, new TestTenantProvider(Guid.NewGuid(), agencyId, Guid.NewGuid()), new DefaultAgencyRoles());
        await handler.Handle(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "CO"), CancellationToken.None);
        await handler.Handle(new SetAgencyConfigurationCommand(ConfigurationKeys.AdultCriminalAge, "16"), CancellationToken.None);

        var error = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            handler.Handle(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "TX"), CancellationToken.None));
        Assert.Contains("at least 17", error.Message);
        Assert.Equal("CO", (await AgencyStateSettings.GetAsync(db, agencyId, CancellationToken.None)).State.Code);
    }

    // ---- Reset ----

    [Fact]
    public void A_required_setting_cannot_be_reset()
    {
        var validator = new ResetAgencySettingCommandValidator();
        Assert.False(validator.Validate(new ResetAgencySettingCommand(ConfigurationKeys.TimeZoneId)).IsValid);
        Assert.False(validator.Validate(new ResetAgencySettingCommand(ConfigurationKeys.AgencyState)).IsValid);
        Assert.False(validator.Validate(new ResetAgencySettingCommand("FavouriteColour")).IsValid);
        Assert.True(validator.Validate(new ResetAgencySettingCommand(ConfigurationKeys.CaseIntakeMode)).IsValid);
    }

    [Fact]
    public async Task Reset_removes_the_stored_value_and_setting_again_restores_the_row()
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var agencyId = Guid.NewGuid();
        var tenant = new TestTenantProvider(Guid.NewGuid(), agencyId, Guid.NewGuid());
        var set = new SetAgencyConfigurationHandler(db, tenant, new DefaultAgencyRoles());

        await set.Handle(new SetAgencyConfigurationCommand(ConfigurationKeys.CaseIntakeMode, CaseIntakeModes.Manual), CancellationToken.None);
        await new ResetAgencySettingHandler(db, tenant, new DefaultAgencyRoles()).Handle(new ResetAgencySettingCommand(ConfigurationKeys.CaseIntakeMode), CancellationToken.None);

        var row = Assert.Single(db.AgencyConfigurations.Where(c => c.Key == ConfigurationKeys.CaseIntakeMode));
        Assert.True(row.IsDeleted);

        await set.Handle(new SetAgencyConfigurationCommand(ConfigurationKeys.CaseIntakeMode, CaseIntakeModes.ReportingOfficer), CancellationToken.None);
        row = Assert.Single(db.AgencyConfigurations.Where(c => c.Key == ConfigurationKeys.CaseIntakeMode));
        Assert.False(row.IsDeleted);
        Assert.Equal(CaseIntakeModes.ReportingOfficer, row.Value);
    }

    [Fact]
    public void RequiredConfigurationKeys_follows_the_catalog()
        => Assert.Equal(SettingsCatalog.RequiredKeys.Order(), RequiredConfigurationKeys.All.Order());

    [Fact]
    public void AgencySettings_refuses_an_undeclared_key()
    {
        var settings = AgencySettings.From([new StoredSetting(ConfigurationKeys.CaseStalledAfterDays, "9", null)]);
        Assert.Equal(9, settings.EffectiveInt(ConfigurationKeys.CaseStalledAfterDays));
        Assert.Equal("30", settings.Effective(ConfigurationKeys.CaseSupplementIntervalDays));
        Assert.Throws<KeyNotFoundException>(() => settings.Effective("FavouriteColour"));
    }

    [Theory]
    [InlineData(ConfigurationKeys.IncidentDuplicateWindowMinutes, "060")]
    [InlineData(ConfigurationKeys.IncidentDuplicateWindowMinutes, "+60")]
    [InlineData(ConfigurationKeys.LockTakeoverRoles, "admin, supervisor")]
    [InlineData(ConfigurationKeys.IncidentRequiredFields, "narrative,familyviolence,occurredon,location")]
    [InlineData(ConfigurationKeys.CitationIssueRequiredFields, "officeridentifier;violationstatute")]
    [InlineData(ConfigurationKeys.OrganizationRequiredFields, " type ")]
    [InlineData(ConfigurationKeys.LocationRequiredFields, " none ")]
    [InlineData(ConfigurationKeys.MapStartCoordinates, " 39.82830, -98.5795 ")]
    [InlineData(ConfigurationKeys.IncidentFormat, " yyyy-xxxxxx ")]
    [InlineData(ConfigurationKeys.ReportWeekStartsOn, "sunday")]
    [InlineData(ConfigurationKeys.ReportFiscalYearStartMonth, "010")]
    [InlineData(ConfigurationKeys.ReportPeriodAnchorDate, " 2026-01-04 ")]
    [InlineData(ConfigurationKeys.PublicSensitiveOffensesExtra, " 370 ")]
    public void The_default_written_another_way_counts_as_the_default(string key, string stored)
        => Assert.True(SettingsCatalog.Get(key).IsDefault(stored, StateProfile.Texas));

    [Theory]
    [InlineData(ConfigurationKeys.LockTakeoverRoles, "Admin")]
    [InlineData(ConfigurationKeys.LockTakeoverRoles, "Supervisor,Admin,Records")]
    [InlineData(ConfigurationKeys.LockTakeoverRoles, "None")]
    [InlineData(ConfigurationKeys.IncidentRequiredFields, "OccurredOn,Location,Narrative")]
    [InlineData(ConfigurationKeys.CitationIssueRequiredFields, "ViolationStatute,OfficerIdentifier,VehiclePlate")]
    [InlineData(ConfigurationKeys.OrganizationRequiredFields, "None")]
    [InlineData(ConfigurationKeys.OrganizationRequiredFields, "Type,Phone")]
    [InlineData(ConfigurationKeys.LocationRequiredFields, "Zip")]
    [InlineData(ConfigurationKeys.IncidentDuplicateWindowMinutes, "61")]
    [InlineData(ConfigurationKeys.MapStartCoordinates, "39.8283,-98.5796")]
    [InlineData(ConfigurationKeys.ReportFiscalYearStartMonth, "1")]
    [InlineData(ConfigurationKeys.PublicSensitiveOffensesExtra, "13B")]
    // The owner's ruling of 6 December: 370 is the default, so an agency that takes it out has changed the setting.
    [InlineData(ConfigurationKeys.PublicSensitiveOffensesExtra, "none")]
    public void A_different_value_is_not_the_default(string key, string stored)
        => Assert.False(SettingsCatalog.Get(key).IsDefault(stored, StateProfile.Texas));

    [Fact]
    public async Task Saving_the_state_the_agency_already_has_is_not_refused()
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var agencyId = Guid.NewGuid();
        // Stored before the adult-age floor existed (read as 17 now).
        db.AgencyConfigurations.Add(new AgencyConfiguration(Guid.NewGuid(), agencyId, ConfigurationKeys.AdultCriminalAge, "16"));
        await db.SaveChangesAsync();
        var handler = new SetAgencyConfigurationHandler(db, new TestTenantProvider(Guid.NewGuid(), agencyId, Guid.NewGuid()), new DefaultAgencyRoles());

        await handler.Handle(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "tx"), CancellationToken.None);
    }

    [Fact]
    public async Task A_number_format_stored_with_spaces_shows_as_refused_with_the_form_it_is_used_in()
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var agencyId = Guid.NewGuid();
        // Saved before formats were trimmed: the generators would write the spaces into every number.
        db.AgencyConfigurations.Add(new AgencyConfiguration(Guid.NewGuid(), agencyId, ConfigurationKeys.IncidentFormat, " yyyy-xxxxxx "));
        await db.SaveChangesAsync();

        var view = await new Modules.Records.Application.Configurations.Queries.GetAgencySettings.GetAgencySettingsHandler(
                db, new TestTenantProvider(Guid.NewGuid(), agencyId, Guid.NewGuid()), new DefaultAgencyRoles())
            .Handle(new Modules.Records.Application.Configurations.Queries.GetAgencySettings.GetAgencySettingsQuery(), CancellationToken.None);
        var format = view.Areas.SelectMany(a => a.Settings).Single(s => s.Key == ConfigurationKeys.IncidentFormat);

        Assert.Equal(Modules.Records.Application.Configurations.Queries.GetAgencySettings.SettingStatus.Refused, format.Status);
        Assert.Equal(" yyyy-xxxxxx ", format.EffectiveValue);
        Assert.Contains("Save the setting again", format.Problem);
    }

    [Fact]
    public async Task A_setting_for_another_states_form_is_not_shown_and_cannot_be_set()
    {
        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var agencyId = Guid.NewGuid();
        db.AgencyConfigurations.Add(new AgencyConfiguration(Guid.NewGuid(), agencyId, ConfigurationKeys.AgencyState, "CO"));
        await db.SaveChangesAsync();
        var tenant = new TestTenantProvider(Guid.NewGuid(), agencyId, Guid.NewGuid());

        var view = await new Modules.Records.Application.Configurations.Queries.GetAgencySettings.GetAgencySettingsHandler(db, tenant, new DefaultAgencyRoles())
            .Handle(new Modules.Records.Application.Configurations.Queries.GetAgencySettings.GetAgencySettingsQuery(), CancellationToken.None);
        Assert.DoesNotContain(view.Areas.SelectMany(a => a.Settings), s => s.Key == ConfigurationKeys.CitationFineAlternativesNotice);

        var error = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            new SetAgencyConfigurationHandler(db, tenant, new DefaultAgencyRoles())
                .Handle(new SetAgencyConfigurationCommand(ConfigurationKeys.CitationFineAlternativesNotice, "Ask about payment plans."), CancellationToken.None));
        Assert.Contains("not used by an agency in Colorado", error.Message);

        // A value stored before the agency moved state shows, refused, so it can be seen and reset.
        db.AgencyConfigurations.Add(new AgencyConfiguration(Guid.NewGuid(), agencyId, ConfigurationKeys.CitationFineAlternativesNotice, "Old Texas wording."));
        await db.SaveChangesAsync();
        view = await new Modules.Records.Application.Configurations.Queries.GetAgencySettings.GetAgencySettingsHandler(db, tenant, new DefaultAgencyRoles())
            .Handle(new Modules.Records.Application.Configurations.Queries.GetAgencySettings.GetAgencySettingsQuery(), CancellationToken.None);
        var notice = view.Areas.SelectMany(a => a.Settings).Single(s => s.Key == ConfigurationKeys.CitationFineAlternativesNotice);
        Assert.Equal(Modules.Records.Application.Configurations.Queries.GetAgencySettings.SettingStatus.Refused, notice.Status);
        Assert.Null(notice.EffectiveValue);
    }

    [Theory]
    [InlineData(ConfigurationKeys.CitationComplaintPhone, "972-555-0100")]
    [InlineData(ConfigurationKeys.CitationComplaintMailingAddress, "PO Box 100, Example, CO 80000")]
    [InlineData(ConfigurationKeys.CitationComplaintEmail, "complaints@example.org")]
    public async Task A_complaint_contact_is_texas_only_and_prints_nowhere_else(string key, string value)
    {
        var definition = SettingsCatalog.Get(key);
        Assert.True(definition.Applies(StateProfile.Texas));
        Assert.False(definition.Applies(StateProfile.FromConfigValue("CO")));
        Assert.True(definition.IdentifiesAgency);
        Assert.Contains("art. 2B.0053(b)(4)", definition.LegalBasisFor!(StateProfile.Texas));
        Assert.Null(definition.LegalBasisFor(StateProfile.FromConfigValue("CO")));
        Assert.Null(definition.Default(StateProfile.Texas));

        await using var db = RecordPageSaveTestDbContextFactory.Create();
        var agencyId = Guid.NewGuid();
        db.AgencyConfigurations.Add(new AgencyConfiguration(Guid.NewGuid(), agencyId, ConfigurationKeys.AgencyState, "CO"));
        await db.SaveChangesAsync();
        var tenant = new TestTenantProvider(Guid.NewGuid(), agencyId, Guid.NewGuid());

        var error = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            new SetAgencyConfigurationHandler(db, tenant, new DefaultAgencyRoles())
                .Handle(new SetAgencyConfigurationCommand(key, value), CancellationToken.None));
        Assert.Contains("not used by an agency in Colorado", error.Message);

        // A value stored while the agency was in Texas prints nothing once it is not.
        db.AgencyConfigurations.Add(new AgencyConfiguration(Guid.NewGuid(), agencyId, key, value));
        await db.SaveChangesAsync();
        var notices = await new Modules.Records.Application.Citations.Queries.GetCitationPrintNotices.GetCitationPrintNoticesHandler(db, tenant)
            .Handle(new Modules.Records.Application.Citations.Queries.GetCitationPrintNotices.GetCitationPrintNoticesQuery(), CancellationToken.None);
        Assert.Null(notices.ComplaintPhone);
        Assert.Null(notices.ComplaintMailingAddress);
        Assert.Null(notices.ComplaintEmail);
    }

    [Theory]
    [InlineData("972-555-0100", true)]
    [InlineData("(972) 555-0100", true)]
    [InlineData("+1 972.555.0100", true)]
    [InlineData("972-555-0100 ext. 12", true)]
    [InlineData("972-555-0100x12", true)]
    [InlineData("311", true)]
    [InlineData("31", false)]
    [InlineData("1234567890123456", false)]
    [InlineData("972-555-CALL", false)]
    [InlineData("972-555-0100 or 0101", false)]
    [InlineData("972\n555-0100", false)]
    [InlineData("", false)]
    public void The_complaint_telephone_number_is_digits_with_separators(string value, bool accepted)
    {
        var refusal = SettingsCatalog.Get(ConfigurationKeys.CitationComplaintPhone).Validate(value);
        Assert.Equal(accepted, refusal is null);
        if (!accepted)
            Assert.StartsWith("Compliment and complaint telephone number is", refusal);
    }

    [Theory]
    [InlineData("complaints@example.org", true)]
    [InlineData("o'brien.complaints@police.example", true)]
    [InlineData("complaints@example", false)]
    [InlineData("complaints", false)]
    [InlineData("a@b.org, c@d.org", false)]
    [InlineData("Complaints <complaints@example.org>", false)]
    [InlineData("complaints@@example.org", false)]
    [InlineData("complaints@-example.org", false)]
    [InlineData("compl\u200Baints@example.org", false)]
    public void The_complaint_email_address_is_one_address(string value, bool accepted) =>
        Assert.Equal(accepted, SettingsCatalog.Get(ConfigurationKeys.CitationComplaintEmail).Validate(value) is null);

    [Theory]
    [InlineData("Office of Professional Standards, PO Box 100, Example, TX 75000", true)]
    [InlineData("PO Box 100\nExample, TX 75000", false)]
    [InlineData("PO Box 100\tExample", false)]
    [InlineData("PO Box \u202E001", false)]
    [InlineData("Office of Professional Standards\u2028PO Box 100", false)]
    [InlineData("   ", false)]
    public void The_complaint_mailing_address_is_one_line(string value, bool accepted) =>
        Assert.Equal(accepted,
            SettingsCatalog.Get(ConfigurationKeys.CitationComplaintMailingAddress).Validate(value) is null);

    private sealed class NoRoles : IAgencyRolePermissions
    {
        public IReadOnlySet<string> For(Guid agencyId, string role) => new HashSet<string>();
        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) => false;
        public void Invalidate(Guid agencyId) { }
    }

    private sealed class NoAccounts : IUserRoleStore
    {
        public Task<UserRoleAccount?> FindAsync(Guid userId, CancellationToken cancellationToken = default) => Task.FromResult<UserRoleAccount?>(null);
        public Task<IReadOnlyList<UserRoleAccount>> GetAgencyAccountsAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UserRoleAccount>>([]);
        public Task<IReadOnlyList<AccountWithoutHomeAgency>> GetAccountsWithoutHomeAgencyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AccountWithoutHomeAgency>>([]);
        public Task<IReadOnlyList<UserAccountRefusal>> SetRolesAsync(
            Guid userId, IReadOnlyCollection<string> remove, IReadOnlyCollection<string> add, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UserAccountRefusal>>([]);
    }
}
