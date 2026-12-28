using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.DeleteAgencyConfiguration;
using Modules.Records.Application.Configurations.Commands.ResetAgencySetting;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Queries.GetAgencySettings;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.Organization;

/// <summary>
/// The owner's decision of 6 December 2026 (roadmap 1.3, PR 5, third part): changing the <c>OrganizationScope</c> setting back
/// to <c>AgencyWide</c> widens every unit and division grant to the whole agency at once (D8), so it needs <c>admin.roles</c>
/// as well as <c>admin.config</c>, on every path that changes it: setting it, resetting it, deleting it and importing a
/// configuration file. Changing it to <c>Units</c> narrows, and needs <c>admin.config</c> alone as before.
/// </summary>
public sealed class OrganizationScopeSettingTests : OrganizationHarness
{
    protected override void ConfigureServices(IServiceCollection services)
        => services.AddScoped<IAgencyNameLookup, NoAgencyNames>();

    private sealed class NoAgencyNames : IAgencyNameLookup
    {
        public Task<string?> GetNameAsync(Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }

    /// <summary>A Records role that may change settings but not roles: <c>admin.config</c> without <c>admin.roles</c>.</summary>
    private async Task ConfigWithoutRolesAsync()
    {
        await SetRolePermissionsAsync(AgencyA, RoleNames.Records, [.. RolePermissions.For(RoleNames.Records), Permissions.AdminConfig]);
        ActAs(OfficerA, AgencyA, RoleNames.Records);
        Assert.True(CurrentUserHas(Permissions.AdminConfig));
        Assert.False(CurrentUserHas(Permissions.AdminRoles));
    }

    private async Task<string?> ScopeAsync()
    {
        await using var db = CreateDb();
        return (await AgencySettings.ReadAsync(db, AgencyA, CancellationToken.None)).Effective(ConfigurationKeys.OrganizationScope);
    }

    [Fact]
    public async Task Changing_it_to_Units_needs_admin_config_alone()
    {
        await ConfigWithoutRolesAsync();

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.OrganizationScope, OrganizationScopes.Units));

        Assert.Equal(OrganizationScopes.Units, await ScopeAsync());
    }

    [Fact]
    public async Task Setting_resetting_or_deleting_it_back_to_AgencyWide_needs_admin_roles_as_well()
    {
        AsAdminA();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.OrganizationScope, OrganizationScopes.Units));
        await ConfigWithoutRolesAsync();

        foreach (var change in new Func<Task>[]
                 {
                     () => Send(new SetAgencyConfigurationCommand(ConfigurationKeys.OrganizationScope, OrganizationScopes.AgencyWide)),
                     () => Send(new ResetAgencySettingCommand(ConfigurationKeys.OrganizationScope)),
                     () => Send(new DeleteAgencyConfigurationCommand(ConfigurationKeys.OrganizationScope)),
                 })
        {
            var refused = await Assert.ThrowsAsync<UnauthorizedAccessException>(change);
            Assert.Contains(Permissions.AdminRoles, refused.Message);
            Assert.Equal(OrganizationScopes.Units, await ScopeAsync());
        }

        // Saving the value it has already moves nothing.
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.OrganizationScope, OrganizationScopes.Units));

        // The settings page offers only Units to them, so it offers nothing the save refuses.
        var setting = (await Send(new GetAgencySettingsQuery())).Areas.SelectMany(a => a.Settings)
            .Single(s => s.Key == ConfigurationKeys.OrganizationScope);
        Assert.Equal([OrganizationScopes.Units], setting.AllowedValues.Select(c => c.Code));

        // The administrator, who holds both, may.
        AsAdminA();
        Assert.Equal(OrganizationScopes.All.Order(), (await Send(new GetAgencySettingsQuery())).Areas.SelectMany(a => a.Settings)
            .Single(s => s.Key == ConfigurationKeys.OrganizationScope).AllowedValues.Select(c => c.Code).Order());
        await Send(new ResetAgencySettingCommand(ConfigurationKeys.OrganizationScope, ConfirmRestrictedAccess: true));
        Assert.Equal(OrganizationScopes.AgencyWide, await ScopeAsync());
    }

    [Fact]
    public async Task An_import_changes_it_back_to_AgencyWide_only_for_a_holder_of_admin_roles()
    {
        AsAdminA();
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.OrganizationScope, OrganizationScopes.Units));
        var exported = await Send(new ExportAgencyConfigurationQuery());
        var holding = exported with
        {
            Settings = [.. exported.Settings!.Where(s => s.Key != ConfigurationKeys.OrganizationScope),
                new ExportedSetting(ConfigurationKeys.OrganizationScope, OrganizationScopes.AgencyWide)],
        };
        var without = exported with { Settings = [.. exported.Settings!.Where(s => s.Key != ConfigurationKeys.OrganizationScope)] };
        await ConfigWithoutRolesAsync();

        foreach (var document in new[] { holding, without })
        {
            var row = (await Send(new PreviewAgencyConfigurationImportQuery(document))).Rows
                .Single(r => r.Section == ConfigurationSections.Settings && r.Key == ConfigurationKeys.OrganizationScope);
            Assert.Equal(ImportRowKind.Skipped, row.Kind);
            Assert.Contains(Permissions.AdminRoles, row.Reason);
        }

        // The administrator's preview would change it.
        AsAdminA();
        var allowed = (await Send(new PreviewAgencyConfigurationImportQuery(holding))).Rows
            .Single(r => r.Section == ConfigurationSections.Settings && r.Key == ConfigurationKeys.OrganizationScope);
        Assert.Equal(ImportRowKind.Change, allowed.Kind);
    }
}
