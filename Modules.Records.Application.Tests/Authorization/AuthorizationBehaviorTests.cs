using MediatR;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Arrests.Commands.GenerateTestArrests;
using Modules.Records.Application.Common.Behaviors;
using Modules.Records.Application.Configurations.Commands.DeleteAgencyConfiguration;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Validators;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Charges.Commands.DeleteCharge;
using Modules.Records.Application.Charges.Commands.LinkChargeToIncident;
using Modules.Records.Application.Configurations.Commands.UpdateJurisdictionHotkeys;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Picklists.Commands.CreatePicklistItem;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.Picklists.Commands.SetPicklistSetting;
using Modules.Records.Application.Picklists.Queries.GetPicklistItems;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>Issue #125: role-guarded and demo-only requests are enforced in the pipeline.</summary>
public sealed class AuthorizationBehaviorTests
{
    [Theory]
    [InlineData(RoleNames.Supervisor)]
    [InlineData(RoleNames.Officer)]
    public async Task Supervisor_and_officer_cannot_change_settings_or_rebuild(string role)
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, "UTC"), role));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new DeleteAgencyConfigurationCommand(ConfigurationKeys.LockTimeoutSeconds), role));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new RebuildReadModelsCommand(), role));
    }

    [Fact]
    public async Task Admin_can_change_settings_and_rebuild()
    {
        Assert.True(await Run(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, "UTC"), RoleNames.Admin));
        Assert.True(await Run(new RebuildReadModelsCommand(), RoleNames.Admin));
    }

    [Fact]
    public async Task Test_data_is_refused_outside_demo_mode_even_for_admin()
    {
        var command = new GenerateTestArrestsCommand(1, DateTime.UtcNow, DateTime.UtcNow,
            TestDataRecordLinkStrategy.CreateNew, TestDataRecordLinkStrategy.CreateNew);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(command, RoleNames.Admin, demo: false));
        Assert.True(await Run(command, RoleNames.Supervisor, demo: true));
    }

    [Fact]
    public async Task Queries_without_attributes_are_not_affected()
    {
        Assert.True(await Run(new GetPicklistItemsQuery(PicklistTypes.Sex), role: "none", demo: false));
    }

    [Theory]
    [InlineData("none")]
    [InlineData(RoleNames.Super)]
    public async Task Records_commands_are_refused_without_an_agency_role(string role)
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(SampleCreateName(), role, demo: false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new SoftDeleteIncidentCommand(Guid.NewGuid()), role, demo: false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new AcquireArrestLockCommand(Guid.NewGuid()), role, demo: false));
    }

    [Theory]
    [InlineData(RoleNames.Admin)]
    [InlineData(RoleNames.Supervisor)]
    [InlineData(RoleNames.Officer)]
    [InlineData(RoleNames.Dispatcher)]
    [InlineData(RoleNames.Records)]
    public async Task Every_agency_role_can_send_records_commands(string role)
    {
        Assert.True(await Run(SampleCreateName(), role, demo: false));
        Assert.True(await Run(new SoftDeleteIncidentCommand(Guid.NewGuid()), role, demo: false));
    }

    [Theory]
    [InlineData(RoleNames.Officer)]
    [InlineData(RoleNames.Dispatcher)]
    [InlineData(RoleNames.Records)]
    public async Task Only_admins_and_supervisors_manage_picklists(string role)
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new CreatePicklistItemCommand(PicklistTypes.Sex, "X", "X", 1), role, demo: false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new SetPicklistSettingCommand(PicklistTypes.Sex, true), role, demo: false));
        Assert.True(await Run(new CreatePicklistItemCommand(PicklistTypes.Sex, "X", "X", 1), RoleNames.Supervisor, demo: false));
        // Seeding defaults runs inside the picklist query every role sends, so any agency role may trigger it.
        Assert.True(await Run(new SeedDefaultPicklistItemsCommand(PicklistTypes.Sex), role, demo: false));
    }

    [Fact]
    public async Task Only_admins_manage_the_charge_catalog_and_jurisdiction_settings()
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new DeleteChargeCommand(Guid.NewGuid()), RoleNames.Supervisor, demo: false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new UpdateJurisdictionHotkeysCommand(null, null, null, null), RoleNames.Supervisor, demo: false));
        Assert.True(await Run(new DeleteChargeCommand(Guid.NewGuid()), RoleNames.Admin, demo: false));
        // Officers still attach charges to their own records.
        Assert.True(await Run(new LinkChargeToIncidentCommand(Guid.NewGuid(), Guid.NewGuid()), RoleNames.Officer, demo: false));
    }

    [Fact]
    public void A_comma_separated_role_list_is_split_into_roles()
    {
        var attribute = new RequiresRoleAttribute(RoleGroups.AdminOrSupervisor, RoleNames.Admin);
        Assert.Equal([RoleNames.Admin, RoleNames.Supervisor], attribute.Roles);
    }

    private static CreateNameCommand SampleCreateName() =>
        new("Person", "Doe", null, null, null, null, null, null, null,
            null, null, null, null, null, null, null, null, null, false, null);

    [Fact]
    public void TimeZoneId_cannot_be_deleted_and_must_be_valid()
    {
        Assert.False(new DeleteAgencyConfigurationCommandValidator()
            .Validate(new DeleteAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId)).IsValid);
        Assert.True(new DeleteAgencyConfigurationCommandValidator()
            .Validate(new DeleteAgencyConfigurationCommand(ConfigurationKeys.MapStartCoordinates)).IsValid);

        var set = new SetAgencyConfigurationCommandValidator();
        Assert.True(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, "America/Chicago")).IsValid);
        Assert.False(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, "Mars/Olympus")).IsValid);
        Assert.False(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.LockTimeoutSeconds, "5")).IsValid);
        Assert.True(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.LockTimeoutSeconds, "600")).IsValid);
    }

    private static async Task<bool> Run(IRequest request, string role, bool demo = true)
    {
        var reached = false;
        var behaviorType = typeof(AuthorizationBehavior<,>).MakeGenericType(request.GetType(), typeof(Unit));
        dynamic behavior = Activator.CreateInstance(behaviorType, new UserInRole(role), Options.Create(new DemoModeOptions { Enabled = demo }))!;
        RequestHandlerDelegate<Unit> next = _ => { reached = true; return Task.FromResult(Unit.Value); };
        await behavior.Handle((dynamic)request, next, CancellationToken.None);
        return reached;
    }

    /// <summary>Runs the behavior; returns true when it let the request through to the handler.</summary>
    private static async Task<bool> Run<TResponse>(IRequest<TResponse> request, string role, bool demo = true)
    {
        var reached = false;
        var behaviorType = typeof(AuthorizationBehavior<,>).MakeGenericType(request.GetType(), typeof(TResponse));
        dynamic behavior = Activator.CreateInstance(behaviorType, new UserInRole(role), Options.Create(new DemoModeOptions { Enabled = demo }))!;
        RequestHandlerDelegate<TResponse> next = _ => { reached = true; return Task.FromResult(default(TResponse)!); };
        await behavior.Handle((dynamic)request, next, CancellationToken.None);
        return reached;
    }

    private sealed class UserInRole(string role) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => roleName == role;
        public bool IsDemoUser => false;
    }
}
