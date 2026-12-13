using MediatR;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Common.Behaviors;
using Modules.Records.Application.Configurations.Commands.DeleteAgencyConfiguration;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Validators;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.SoftDeleteName;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Charges.Commands.DeleteCharge;
using Modules.Records.Application.Configurations.Commands.UpdateJurisdictionHotkeys;
using Modules.Records.Application.Incidents.Commands.CloseIncident;
using Modules.Records.Application.Incidents.Commands.RestoreIncident;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Incidents.Queries.GetDeletedIncidents;
using Modules.Records.Application.Narratives.Commands.SoftDeleteNarrative;
using Modules.Records.Application.Picklists.Commands.CreatePicklistItem;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.Picklists.Commands.SetPicklistSetting;
using Modules.Records.Application.Picklists.Queries.GetPicklistItems;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Mugshots.Queries.GetMugshotContent;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.ValueObjects;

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
        var command = new DemoOnlyProbe();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(command, RoleNames.Admin, demo: false));
        Assert.True(await Run(command, RoleNames.Supervisor, demo: true));
    }

    [Theory]
    [InlineData(RoleNames.Admin)]
    [InlineData(RoleNames.Supervisor)]
    [InlineData(RoleNames.Officer)]
    [InlineData(RoleNames.Records)]
    [InlineData(RoleNames.InvestigationsSupervisor)]
    [InlineData(RoleNames.RecordsSupervisor)]
    [InlineData(RoleNames.EvidenceTechnician)]
    [InlineData(RoleNames.InternalAffairs)]
    public async Task Agency_staff_can_read_records(string role)
    {
        Assert.True(await Run(new GetPicklistItemsQuery(PicklistTypes.Sex), role, demo: false));
        Assert.True(await Run(new GetIncidentByIdQuery(Guid.NewGuid()), role, demo: false));
        Assert.True(await Run(new SearchNamesQuery(NameContains: "x"), role, demo: false));
    }

    [Fact]
    public async Task A_dispatcher_looks_up_names_but_reads_no_reports_by_default()
    {
        // The default role set (roadmap 1.3 PR 6): a dispatcher reads the shared indices, not incidents.
        Assert.True(await Run(new GetPicklistItemsQuery(PicklistTypes.Sex), RoleNames.Dispatcher, demo: false));
        Assert.True(await Run(new SearchNamesQuery(NameContains: "x"), RoleNames.Dispatcher, demo: false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new GetIncidentByIdQuery(Guid.NewGuid()), RoleNames.Dispatcher, demo: false));
    }

    [Fact]
    public async Task An_auditor_reads_no_records()
    {
        Assert.True(await Run(new GetPicklistItemsQuery(PicklistTypes.Sex), RoleNames.Auditor, demo: false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new GetIncidentByIdQuery(Guid.NewGuid()), RoleNames.Auditor, demo: false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new SearchNamesQuery(NameContains: "x"), RoleNames.Auditor, demo: false));
    }

    [Theory]
    [InlineData("none")]
    [InlineData(RoleNames.Super)]
    public async Task Records_queries_are_refused_without_an_agency_role(string role)
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new GetPicklistItemsQuery(PicklistTypes.Sex), role, demo: false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new GetIncidentByIdQuery(Guid.NewGuid()), role, demo: false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new GetMugshotContentQuery(Guid.NewGuid()), role, demo: false));
    }

    [Fact]
    public async Task Audit_logs_are_limited_to_their_administrators()
    {
        var search = new AuditLogSearchRequest();
        Assert.True(await Run(new GetJurisdictionAuditLogsQuery(search), RoleNames.Admin, demo: false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new GetJurisdictionAuditLogsQuery(search), RoleNames.Supervisor, demo: false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new GetJurisdictionAuditLogsQuery(search), RoleNames.Super, demo: false));

        Assert.True(await Run(new GetSuperAuditLogsQuery(search), RoleNames.Super, demo: false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new GetSuperAuditLogsQuery(search), RoleNames.Admin, demo: false));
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
    [InlineData(RoleNames.Records)]
    public async Task Record_writers_can_create_and_edit_records(string role)
    {
        Assert.True(await Run(SampleCreateName(), role, demo: false));
        Assert.True(await Run(new AcquireArrestLockCommand(Guid.NewGuid()), role, demo: false));
        Assert.True(await Run(new CloseIncidentCommand(Guid.NewGuid()), role, demo: false));
    }

    [Fact]
    public async Task Dispatcher_is_read_only()
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(SampleCreateName(), RoleNames.Dispatcher, demo: false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new AcquireArrestLockCommand(Guid.NewGuid()), RoleNames.Dispatcher, demo: false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(SampleChargeOnIncident(), RoleNames.Dispatcher, demo: false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new SoftDeleteIncidentCommand(Guid.NewGuid()), RoleNames.Dispatcher, demo: false));
        // Reading a picklist seeds its defaults on first use, which every reader must be able to trigger.
        Assert.True(await Run(new SeedDefaultPicklistItemsCommand(PicklistTypes.Sex), RoleNames.Dispatcher, demo: false));
    }

    [Theory]
    [InlineData(RoleNames.Officer)]
    [InlineData(RoleNames.Records)]
    [InlineData(RoleNames.Dispatcher)]
    public async Task Only_supervisors_and_admins_delete_or_restore_records(string role)
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new SoftDeleteIncidentCommand(Guid.NewGuid()), role, demo: false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new RestoreIncidentCommand(Guid.NewGuid()), role, demo: false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new SoftDeleteNarrativeCommand(Guid.NewGuid()), role, demo: false));

        Assert.True(await Run(new SoftDeleteIncidentCommand(Guid.NewGuid()), RoleNames.Supervisor, demo: false));
        Assert.True(await Run(new RestoreIncidentCommand(Guid.NewGuid()), RoleNames.Admin, demo: false));
    }

    [Theory]
    [InlineData(RoleNames.Officer)]
    [InlineData(RoleNames.Records)]
    [InlineData(RoleNames.Dispatcher)]
    public async Task Only_supervisors_and_admins_void_incidents_or_list_deleted_ones(string role)
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new VoidIncidentCommand(Guid.NewGuid(), "Duplicate"), role, demo: false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new GetDeletedIncidentsQuery(Guid.NewGuid()), role, demo: false));

        Assert.True(await Run(new VoidIncidentCommand(Guid.NewGuid(), "Duplicate"), RoleNames.Supervisor, demo: false));
        Assert.True(await Run(new GetDeletedIncidentsQuery(Guid.NewGuid()), RoleNames.Admin, demo: false));
    }

    [Fact]
    public void Every_delete_and_restore_command_is_supervisory()
    {
        var commands = typeof(Modules.Records.Application.DependencyInjection).Assembly.GetTypes()
            .Where(t => t.Namespace?.Contains(".Commands.") == true
                && (t.Name.StartsWith("SoftDelete") || t.Name.StartsWith("Restore")) && t.Name.EndsWith("Command"))
            .ToList();

        Assert.NotEmpty(commands);
        // The records supervisor deletes and restores incidents, arrests and citations (roadmap 1.3 PR 6), not the indices.
        Assert.All(commands, t =>
        {
            var roles = RolePermissions.RolesWith(((RequiresPermissionAttribute)Attribute.GetCustomAttribute(t, typeof(RequiresPermissionAttribute))!).Permission);
            Assert.True(
                roles.SequenceEqual([RoleNames.Admin, RoleNames.Supervisor])
                || roles.SequenceEqual([RoleNames.Admin, RoleNames.Supervisor, RoleNames.RecordsSupervisor]),
                $"{t.Name}: {string.Join(", ", roles)}");
        });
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
    }

    [Fact]
    public async Task Only_admins_manage_the_charge_catalog_and_jurisdiction_settings()
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new DeleteChargeCommand(Guid.NewGuid()), RoleNames.Supervisor, demo: false));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new UpdateJurisdictionHotkeysCommand(null, null, null, null), RoleNames.Supervisor, demo: false));
        Assert.True(await Run(new DeleteChargeCommand(Guid.NewGuid()), RoleNames.Admin, demo: false));
        // Officers still attach charges to their own records.
        Assert.True(await Run(SampleChargeOnIncident(), RoleNames.Officer, demo: false));
    }

    [Fact]
    public async Task A_request_is_checked_against_the_permission_not_a_role_name()
    {
        // Records holds name.merge but not name.delete: the check follows the permission each request names.
        Assert.True(RolePermissions.For(RoleNames.Records).Contains(Permissions.NameMerge));
        Assert.False(RolePermissions.For(RoleNames.Records).Contains(Permissions.NameDelete));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new SoftDeleteNameCommand(Guid.NewGuid()), RoleNames.Records, demo: false));
    }

    private static CreateNameCommand SampleCreateName() =>
        new("Person", "Doe", null, null, null, null, null, null, null,
            null, null, null, null, null, null, null, null, null, false, null);

    /// <summary>A save of an incident's page that links a charge: an incident write, as every charge on a report now is.</summary>
    private static SaveIncidentPageCommand SampleChargeOnIncident() =>
        new(Guid.NewGuid(), new IncidentDetails { IncidentNum = "26-000001", Description = "Burglary", LocalNum = string.Empty },
            ChargeIdsToAdd: [Guid.NewGuid()]);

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

        // Solvability scoring: weights must name known factors; the threshold is 0 (off) to 1000.
        Assert.True(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.CaseSolvabilityWeights, "SuspectNamed=5; WitnessExists=2")).IsValid);
        Assert.True(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.CaseSolvabilityWeights, "")).IsValid);
        var badWeights = set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.CaseSolvabilityWeights, "Hunch=5"));
        Assert.False(badWeights.IsValid);
        Assert.Contains("Hunch=5", badWeights.Errors[0].ErrorMessage);
        Assert.True(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.CaseSolvabilityThreshold, "0")).IsValid);
        Assert.False(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.CaseSolvabilityThreshold, "-1")).IsValid);
        Assert.True(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.CaseClosureApproval, "SelfApproval")).IsValid);
        Assert.False(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.CaseClosureApproval, "Nobody")).IsValid);
        Assert.True(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.CaseFilingChecklistMode, "Block")).IsValid);
        Assert.False(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.CaseFilingChecklistMode, "Maybe")).IsValid);
        Assert.True(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.CaseFilingInCustodyDays, "0")).IsValid);
        Assert.True(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.CaseFilingInCustodyDays, "3")).IsValid);
        Assert.False(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.CaseFilingInCustodyDays, "31")).IsValid);

        // The agency's state is a USPS code; the settings that default from it have their own ranges.
        Assert.True(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "TX")).IsValid);
        Assert.True(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, " ok ")).IsValid);
        Assert.False(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "Texas")).IsValid);
        Assert.False(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "ZZ")).IsValid);
        Assert.True(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.AdultCriminalAge, "18")).IsValid);
        Assert.False(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.AdultCriminalAge, "15")).IsValid);
        Assert.False(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.AdultCriminalAge, "22")).IsValid);
        Assert.True(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.CaseFilingDisclosureLaw, "Penal Code section 1054.1")).IsValid);
        Assert.False(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.CaseFilingDisclosureLaw, " ")).IsValid);
        Assert.False(set.Validate(new SetAgencyConfigurationCommand(ConfigurationKeys.CaseFilingDisclosureLaw, new string('x', 201))).IsValid);

        // Deleting the state would quietly switch the agency back to Texas.
        var delete = new DeleteAgencyConfigurationCommandValidator();
        Assert.False(delete.Validate(new DeleteAgencyConfigurationCommand(ConfigurationKeys.AgencyState)).IsValid);
        Assert.True(delete.Validate(new DeleteAgencyConfigurationCommand(ConfigurationKeys.AdultCriminalAge)).IsValid);
    }

    [Fact]
    public async Task A_refusal_in_a_module_the_agency_switched_off_says_so_and_names_the_module()
    {
        // An Officer cannot void an incident whatever the modules; with incidents switched off, the refusal says that.
        var off = await Assert.ThrowsAsync<ModuleSwitchedOffException>(() =>
            Run(new VoidIncidentCommand(Guid.NewGuid(), "Duplicate"), RoleNames.Officer, demo: false,
                modules: new SwitchedOff(ModuleCatalog.Incidents)));
        Assert.Equal(ModuleCatalog.Incidents, off.Module.Key);
        Assert.Equal(ModuleCatalog.Incidents, off.Cause.Key);
        Assert.Equal("Incidents is switched off for this agency.", off.Message);
        Assert.IsAssignableFrom<UnauthorizedAccessException>(off);
    }

    [Fact]
    public async Task A_refusal_is_the_role_message_when_the_module_is_on_core_or_there_is_no_agency()
    {
        static async Task RoleRefusal(Func<Task> run) =>
            Assert.Equal("You don't have permission to do this.",
                (await Assert.ThrowsAsync<UnauthorizedAccessException>(run)).Message); // exactly this type, not the module's

        // The module is on: the user's role lacks the permission.
        await RoleRefusal(() => Run(new VoidIncidentCommand(Guid.NewGuid(), "Duplicate"), RoleNames.Officer, demo: false));
        // A core module (names) is never switched off, whatever is stored for it.
        await RoleRefusal(() => Run(new SoftDeleteNameCommand(Guid.NewGuid()), RoleNames.Records, demo: false,
            modules: new SwitchedOff(ModuleCatalog.Names)));
        // No active agency (Super, or before one is chosen): no agency switched anything off.
        await RoleRefusal(() => Run(new VoidIncidentCommand(Guid.NewGuid(), "Duplicate"), RoleNames.Super, demo: false,
            modules: new SwitchedOff(ModuleCatalog.Incidents), tenant: new NoAgency()));
    }

    private static readonly Guid Agency = Guid.NewGuid();

    private static object[] Arguments(string role, bool demo, IAgencyModules? modules, ITenantProvider? tenant) =>
        [new UserInRole(role), Options.Create(new DemoModeOptions { Enabled = demo }), modules ?? new SwitchedOff(),
            tenant ?? new FixedAgency(Agency)];

    private static async Task<bool> Run(
        IRequest request, string role, bool demo = true, IAgencyModules? modules = null, ITenantProvider? tenant = null)
    {
        var reached = false;
        var behaviorType = typeof(AuthorizationBehavior<,>).MakeGenericType(request.GetType(), typeof(Unit));
        dynamic behavior = Activator.CreateInstance(behaviorType, Arguments(role, demo, modules, tenant))!;
        RequestHandlerDelegate<Unit> next = _ => { reached = true; return Task.FromResult(Unit.Value); };
        await behavior.Handle((dynamic)request, next, CancellationToken.None);
        return reached;
    }

    /// <summary>Runs the behavior; returns true when it let the request through to the handler.</summary>
    private static async Task<bool> Run<TResponse>(
        IRequest<TResponse> request, string role, bool demo = true, IAgencyModules? modules = null, ITenantProvider? tenant = null)
    {
        var reached = false;
        var behaviorType = typeof(AuthorizationBehavior<,>).MakeGenericType(request.GetType(), typeof(TResponse));
        dynamic behavior = Activator.CreateInstance(behaviorType, Arguments(role, demo, modules, tenant))!;
        RequestHandlerDelegate<TResponse> next = _ => { reached = true; return Task.FromResult(default(TResponse)!); };
        await behavior.Handle((dynamic)request, next, CancellationToken.None);
        return reached;
    }

    /// <summary>A request of the demo-only kind (no request in the product is one since the test-data page went).</summary>
    [DemoOnly]
    [RequiresPermission(Permissions.DemoTestData)]
    private sealed record DemoOnlyProbe : IRequest;

    private sealed class UserInRole(string role) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => roleName == role;
        public bool IsDemoUser => false;
    }

    /// <summary>The agency's module switches: every module on but <paramref name="off"/>.</summary>
    private sealed class SwitchedOff(params string[] off) : IAgencyModules
    {
        public bool IsSwitchedOn(Guid agencyId, string moduleKey) => !off.Contains(moduleKey);
        public bool IsEnabled(Guid agencyId, string moduleKey) =>
            IsSwitchedOn(agencyId, moduleKey) && ModuleCatalog.DependenciesOf(moduleKey).All(d => IsSwitchedOn(agencyId, d));
        public bool Allows(Guid agencyId, string permission) => true;
        public bool Allows(Guid agencyId, Guid userId, string permission) => true;
        public IReadOnlySet<Guid>? LimitedTo(Guid agencyId, string moduleKey) => null;
        public void Invalidate(Guid agencyId) { }
    }

    private sealed class FixedAgency(Guid agencyId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => Guid.Empty;
        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => Guid.Empty;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    /// <summary>As the HTTP tenant provider answers a principal with no agency claim.</summary>
    private sealed class NoAgency : ITenantProvider
    {
        public Guid GetJurisdictionId() => Guid.Empty;
        public Guid GetAgencyId() => throw new InvalidOperationException("Missing required claim: agency");
        public Guid GetUserId() => Guid.Empty;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }
}
