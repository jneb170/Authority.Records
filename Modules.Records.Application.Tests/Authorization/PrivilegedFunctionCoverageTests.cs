using System.Reflection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Commands.DeleteAgencyConfiguration;
using Modules.Records.Application.Configurations.Commands.ResetAgencySetting;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Region;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Architecture guard (roadmap 1.5 PR 7b, D19; CJIS IA-11, AC-6(1)): every request that changes something under one of the
/// permissions of <see cref="PrivilegedPermissions"/> asks for the password again. A new administrator's command without
/// <see cref="PrivilegedFunctionAttribute"/> fails here.
/// </summary>
public sealed class PrivilegedFunctionCoverageTests
{
    /// <summary>
    /// Privileged although their permission is not one of the list, each with why. A command added here asks everybody who may send
    /// it for their password.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> PrivilegedByWhatTheyDo = new Dictionary<string, string>
    {
        ["ImportAgencyConfigurationCommand"] = "A configuration file holds roles, separation rules and sign-in settings beside the rest.",
    };

    /// <summary>Privileged for some of the settings they may name (<see cref="ISometimesPrivileged"/>), which the tests below pin.</summary>
    private static readonly string[] PrivilegedForSomeSettings =
    [
        nameof(DeleteAgencyConfigurationCommand), nameof(ResetAgencySettingCommand), nameof(ResetRegionSettingCommand),
        nameof(SetAgencyConfigurationCommand), nameof(SetRegionSettingCommand),
    ];

    private static bool IsRead(Type request) => request.Name.EndsWith("Query", StringComparison.Ordinal);

    private static bool IsPrivileged(Type request) => request.IsDefined(typeof(PrivilegedFunctionAttribute), inherit: false);

    [Fact]
    public void Every_change_under_a_privileged_permission_asks_for_the_password_again()
    {
        var changes = CommandAuthorizationCoverageTests.RequestTypes()
            .Where(t => !IsRead(t) && CommandAuthorizationCoverageTests.PermissionOf(t) is { } permission && PrivilegedPermissions.All.Contains(permission))
            .ToList();

        // Guards the discovery against matching nothing after a refactor.
        Assert.True(changes.Count > 50, $"Only {changes.Count} were found.");
        Assert.All(changes, t => Assert.True(IsPrivileged(t),
            $"{t.FullName} changes something under {CommandAuthorizationCoverageTests.PermissionOf(t)}. Add [PrivilegedFunction]."));
    }

    [Fact]
    public void Nothing_else_asks_but_what_is_listed_with_its_reason()
    {
        var others = CommandAuthorizationCoverageTests.RequestTypes()
            .Where(t => IsPrivileged(t) && !PrivilegedPermissions.All.Contains(CommandAuthorizationCoverageTests.PermissionOf(t) ?? ""))
            .Select(t => t.Name);

        Assert.Equal(PrivilegedByWhatTheyDo.Keys.Order(StringComparer.Ordinal), others.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Reading_never_asks()
    {
        // By name, and by what it is audited as: a read whose name does not end in "Query" is found by the second.
        AuditKind[] changes = [AuditKind.Admin, AuditKind.Change, AuditKind.AuditRead];
        Assert.All(CommandAuthorizationCoverageTests.RequestTypes().Where(IsPrivileged), t =>
        {
            Assert.False(IsRead(t), $"{t.Name} is a read.");
            Assert.Contains(t.GetCustomAttribute<AuditedAttribute>()!.Kind, changes);
        });
    }

    [Fact]
    public void Each_privileged_permission_guards_something()
    {
        // admin.agencies and super.jurisdictions are also those of the agency and jurisdiction services, which send no request:
        // AdminServiceAuditProxy asks for them.
        var used = CommandAuthorizationCoverageTests.RequestTypes().Where(IsPrivileged)
            .Select(CommandAuthorizationCoverageTests.PermissionOf).ToHashSet(StringComparer.Ordinal);

        Assert.Equal([Permissions.AdminAgencies], PrivilegedPermissions.All.Where(p => !used.Contains(p)));
    }

    [Fact]
    public void Only_the_setting_commands_ask_for_some_of_what_they_may_name()
    {
        var sometimes = CommandAuthorizationCoverageTests.RequestTypes().Where(t => typeof(ISometimesPrivileged).IsAssignableFrom(t)).ToList();

        Assert.Equal(PrivilegedForSomeSettings, sometimes.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(sometimes, IsPrivileged);
        // Not shown on the request itself, so its audit row stays what the person sent.
        Assert.All(sometimes, t => Assert.DoesNotContain(t.GetProperties(), p =>
            p.Name is nameof(ISometimesPrivileged.IsPrivileged) or nameof(ISometimesPrivileged.HandlerAlsoRequires)));
    }

    /// <summary>
    /// The settings an agency's change of which asks: the sign-in and session limits, who may give whom which access, who reads the
    /// records under a nondisclosure order, what a unit's scope covers, and the order of the roles. A setting added with an administrator's permission lands here by itself.
    /// </summary>
    [Fact]
    public void These_are_the_privileged_settings()
    {
        Assert.Equal(
            [
                ConfigurationKeys.NondisclosureAccess, ConfigurationKeys.OrganizationScope, ConfigurationKeys.PasswordMaxAgeDays,
                ConfigurationKeys.PasswordMinimumLength, ConfigurationKeys.PrivilegedReauthenticationMinutes,
                // How long records are kept (roadmap 1.20R, D8): what lets them be destroyed.
                ConfigurationKeys.RecordsRetentionRulesArrests, ConfigurationKeys.RecordsRetentionRulesCitations,
                ConfigurationKeys.RecordsRetentionRulesIncidents, ConfigurationKeys.RecordsRetentionRulesOther,
                ConfigurationKeys.RetentionApproval, ConfigurationKeys.RetentionHoldReviewMonths, ConfigurationKeys.RetentionOffenseBands,
                ConfigurationKeys.RetentionReviewDays,
                ConfigurationKeys.RoleOrder, ConfigurationKeys.SessionAbsoluteLimitHours, ConfigurationKeys.SessionIdleLockMinutes,
                ConfigurationKeys.UserAdminRestrictedMode,
            ],
            SettingsCatalog.All.Where(d => PrivilegedSettings.IsForAgency(d.Key)).Select(d => d.Key).Order(StringComparer.Ordinal));
        Assert.Equal(
            [ConfigurationKeys.PrivilegedReauthenticationMinutes, ConfigurationKeys.SessionAbsoluteLimitHours, ConfigurationKeys.SessionIdleLockMinutes],
            SettingsCatalog.All.Where(d => PrivilegedSettings.IsForRegion(d.Key)).Select(d => d.Key).Order(StringComparer.Ordinal));
        // The audit trail's own are written by SetAuditSettingsCommand alone, which always asks; the setting commands refuse them.
        Assert.All(SettingsCatalog.All.Where(d => d.Scope == SettingScope.Audit), d =>
        {
            Assert.True(d.IsPrivileged);
            Assert.False(PrivilegedSettings.IsForAgency(d.Key));
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("NoSuchSetting")]
    public void A_key_that_is_no_setting_is_refused_without_asking(string? key)
    {
        Assert.All(
            new ISometimesPrivileged[]
            {
                new SetAgencyConfigurationCommand(key!, "1"), new ResetAgencySettingCommand(key!), new DeleteAgencyConfigurationCommand(key!),
                new SetRegionSettingCommand(key!, "1", false), new ResetRegionSettingCommand(key!),
            },
            request => Assert.False(request.IsPrivileged));
    }
}
