using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Common.Behaviors;
using Modules.Records.Application.Configurations.Commands.DeleteAgencyConfiguration;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Mine;
using Modules.Records.Application.Configurations.Validators;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.SoftDeleteName;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Charges.Commands.DeleteCharge;
using Modules.Records.Application.Hotkeys;
using Modules.Records.Application.Incidents.Commands.CloseIncident;
using Modules.Records.Application.Interfaces.Systems;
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
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>Issue #125: role-guarded requests are enforced in the pipeline.</summary>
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

    /// <summary>
    /// Roadmap 3.11 PR 8: a person's own settings ask for a signed-in user and nothing else, so a Super user, an account in no
    /// agency and one whose role holds nothing have them, and nobody signed in does not.
    /// </summary>
    [Fact]
    public async Task A_persons_own_settings_need_a_signed_in_user_and_no_permission()
    {
        var query = new GetMySettingsQuery();
        var command = new SetMySettingsCommand([new MySettingChange(ConfigurationKeys.Theme, DisplayThemes.Dark)]);

        foreach (var role in new[] { RoleNames.Officer, RoleNames.Super, "NoSuchRole" })
        {
            Assert.True(await Run(query, role, tenant: new SignedInNoAgency(Guid.NewGuid())));
            Assert.True(await Run(command, role, tenant: new SignedInNoAgency(Guid.NewGuid())));
        }

        foreach (var nobody in new ITenantProvider[] { new SignedInNoAgency(Guid.Empty), new SignedInNoAgency(null) })
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(query, RoleNames.Admin, tenant: nobody));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(command, RoleNames.Admin, tenant: nobody));
        }
    }

    /// <summary>
    /// Roadmap 1G.0, D25: an outside system's key sends the requests marked for it and nothing else, whatever else would allow
    /// one (a role, the person's own settings); and nobody sends those without a key, an administrator included.
    /// </summary>
    [Fact]
    public async Task A_systems_key_sends_what_is_marked_for_it_and_nothing_else()
    {
        var called = new Called(new InterfaceCall(Guid.NewGuid(), Agency, Guid.NewGuid(), Guid.NewGuid(), "0123456789abcdef", InterfaceKeyMode.Live, DateTime.UtcNow));

        Assert.True(await Run(new PingInterfaceQuery(), "none", systems: called));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new GetPicklistItemsQuery(PicklistTypes.Sex), RoleNames.Admin, systems: called));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new GetIncidentByIdQuery(Guid.NewGuid()), RoleNames.Admin, systems: called));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new GetMySettingsQuery(), RoleNames.Admin, systems: called));

        foreach (var nobody in new IInterfaceCaller?[] { null, NoInterfaceCaller.Instance, new Called(null) })
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new PingInterfaceQuery(), RoleNames.Admin, systems: nobody));
    }

    private sealed class Called(InterfaceCall? call) : IInterfaceCaller
    {
        public InterfaceCall? Call => call;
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
        Assert.True(await Run(new GetPicklistItemsQuery(PicklistTypes.Sex), role));
        Assert.True(await Run(new GetIncidentByIdQuery(Guid.NewGuid()), role));
        Assert.True(await Run(new SearchNamesQuery(NameContains: "x"), role));
    }

    [Fact]
    public async Task A_dispatcher_looks_up_names_but_reads_no_reports_by_default()
    {
        // The default role set (roadmap 1.3 PR 6): a dispatcher reads the shared indices, not incidents.
        Assert.True(await Run(new GetPicklistItemsQuery(PicklistTypes.Sex), RoleNames.Dispatcher));
        Assert.True(await Run(new SearchNamesQuery(NameContains: "x"), RoleNames.Dispatcher));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new GetIncidentByIdQuery(Guid.NewGuid()), RoleNames.Dispatcher));
    }

    [Fact]
    public async Task An_auditor_reads_no_records()
    {
        Assert.True(await Run(new GetPicklistItemsQuery(PicklistTypes.Sex), RoleNames.Auditor));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new GetIncidentByIdQuery(Guid.NewGuid()), RoleNames.Auditor));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new SearchNamesQuery(NameContains: "x"), RoleNames.Auditor));
    }

    [Theory]
    [InlineData("none")]
    [InlineData(RoleNames.Super)]
    public async Task Records_queries_are_refused_without_an_agency_role(string role)
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new GetPicklistItemsQuery(PicklistTypes.Sex), role));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new GetIncidentByIdQuery(Guid.NewGuid()), role));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new GetMugshotContentQuery(Guid.NewGuid()), role));
    }

    [Fact]
    public async Task Audit_logs_are_limited_to_their_administrators()
    {
        var search = new AuditLogSearchRequest();
        Assert.True(await Run(new GetJurisdictionAuditLogsQuery(search), RoleNames.Admin));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new GetJurisdictionAuditLogsQuery(search), RoleNames.Supervisor));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new GetJurisdictionAuditLogsQuery(search), RoleNames.Super));

        Assert.True(await Run(new GetSuperAuditLogsQuery(search), RoleNames.Super));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new GetSuperAuditLogsQuery(search), RoleNames.Admin));
    }

    [Theory]
    [InlineData("none")]
    [InlineData(RoleNames.Super)]
    public async Task Records_commands_are_refused_without_an_agency_role(string role)
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(SampleCreateName(), role));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new SoftDeleteIncidentCommand(Guid.NewGuid()), role));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new AcquireArrestLockCommand(Guid.NewGuid()), role));
    }

    [Theory]
    [InlineData(RoleNames.Admin)]
    [InlineData(RoleNames.Supervisor)]
    [InlineData(RoleNames.Officer)]
    [InlineData(RoleNames.Records)]
    public async Task Record_writers_can_create_and_edit_records(string role)
    {
        Assert.True(await Run(SampleCreateName(), role));
        Assert.True(await Run(new AcquireArrestLockCommand(Guid.NewGuid()), role));
        Assert.True(await Run(new CloseIncidentCommand(Guid.NewGuid()), role));
    }

    [Fact]
    public async Task Dispatcher_is_read_only()
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(SampleCreateName(), RoleNames.Dispatcher));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new AcquireArrestLockCommand(Guid.NewGuid()), RoleNames.Dispatcher));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(SampleChargeOnIncident(), RoleNames.Dispatcher));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new SoftDeleteIncidentCommand(Guid.NewGuid()), RoleNames.Dispatcher));
        // Reading a picklist seeds its defaults on first use, which every reader must be able to trigger.
        Assert.True(await Run(new SeedDefaultPicklistItemsCommand(PicklistTypes.Sex), RoleNames.Dispatcher));
    }

    [Theory]
    [InlineData(RoleNames.Officer)]
    [InlineData(RoleNames.Records)]
    [InlineData(RoleNames.Dispatcher)]
    public async Task Only_supervisors_and_admins_delete_or_restore_records(string role)
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new SoftDeleteIncidentCommand(Guid.NewGuid()), role));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new RestoreIncidentCommand(Guid.NewGuid()), role));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new SoftDeleteNarrativeCommand(Guid.NewGuid()), role));

        Assert.True(await Run(new SoftDeleteIncidentCommand(Guid.NewGuid()), RoleNames.Supervisor));
        Assert.True(await Run(new RestoreIncidentCommand(Guid.NewGuid()), RoleNames.Admin));
    }

    [Theory]
    [InlineData(RoleNames.Officer)]
    [InlineData(RoleNames.Records)]
    [InlineData(RoleNames.Dispatcher)]
    public async Task Only_supervisors_and_admins_void_incidents_or_list_deleted_ones(string role)
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new VoidIncidentCommand(Guid.NewGuid(), "Duplicate"), role));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new GetDeletedIncidentsQuery(Guid.NewGuid()), role));

        Assert.True(await Run(new VoidIncidentCommand(Guid.NewGuid(), "Duplicate"), RoleNames.Supervisor));
        Assert.True(await Run(new GetDeletedIncidentsQuery(Guid.NewGuid()), RoleNames.Admin));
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
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new CreatePicklistItemCommand(PicklistTypes.Sex, "X", "X", 1), role));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new SetPicklistSettingCommand(PicklistTypes.Sex, true), role));
        Assert.True(await Run(new CreatePicklistItemCommand(PicklistTypes.Sex, "X", "X", 1), RoleNames.Supervisor));
    }

    [Fact]
    public async Task Only_admins_manage_the_charge_catalog_and_the_agencys_shortcuts()
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new DeleteChargeCommand(Guid.NewGuid()), RoleNames.Supervisor));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new UpdateAgencyHotkeysCommand(null, null, null, null), RoleNames.Supervisor));
        Assert.True(await Run(new DeleteChargeCommand(Guid.NewGuid()), RoleNames.Admin));
        // Officers still attach charges to their own records.
        Assert.True(await Run(SampleChargeOnIncident(), RoleNames.Officer));
    }

    [Fact]
    public async Task A_request_is_checked_against_the_permission_not_a_role_name()
    {
        // Records holds name.merge but not name.delete: the check follows the permission each request names.
        Assert.True(RolePermissions.For(RoleNames.Records).Contains(Permissions.NameMerge));
        Assert.False(RolePermissions.For(RoleNames.Records).Contains(Permissions.NameDelete));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Run(new SoftDeleteNameCommand(Guid.NewGuid()), RoleNames.Records));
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
            Run(new VoidIncidentCommand(Guid.NewGuid(), "Duplicate"), RoleNames.Officer,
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
        await RoleRefusal(() => Run(new VoidIncidentCommand(Guid.NewGuid(), "Duplicate"), RoleNames.Officer));
        // A core module (names) is never switched off, whatever is stored for it.
        await RoleRefusal(() => Run(new SoftDeleteNameCommand(Guid.NewGuid()), RoleNames.Records,
            modules: new SwitchedOff(ModuleCatalog.Names)));
        // No active agency (Super, or before one is chosen): no agency switched anything off.
        await RoleRefusal(() => Run(new VoidIncidentCommand(Guid.NewGuid(), "Duplicate"), RoleNames.Super,
            modules: new SwitchedOff(ModuleCatalog.Incidents), tenant: new NoAgency()));
    }

    private static readonly Guid Agency = Guid.NewGuid();

    private static object?[] Arguments(string role, IAgencyModules? modules, ITenantProvider? tenant, IInterfaceCaller? systems = null) =>
        [new UserInRole(role), modules ?? new SwitchedOff(), tenant ?? new FixedAgency(Agency), systems];

    private static async Task<bool> Run(
        IRequest request, string role, IAgencyModules? modules = null, ITenantProvider? tenant = null)
    {
        var reached = false;
        var behaviorType = typeof(AuthorizationBehavior<,>).MakeGenericType(request.GetType(), typeof(Unit));
        dynamic behavior = Activator.CreateInstance(behaviorType, Arguments(role, modules, tenant))!;
        RequestHandlerDelegate<Unit> next = _ => { reached = true; return Task.FromResult(Unit.Value); };
        await behavior.Handle((dynamic)request, next, CancellationToken.None);
        return reached;
    }

    /// <summary>Runs the behavior; returns true when it let the request through to the handler.</summary>
    private static async Task<bool> Run<TResponse>(
        IRequest<TResponse> request, string role, IAgencyModules? modules = null, ITenantProvider? tenant = null, IInterfaceCaller? systems = null)
    {
        var reached = false;
        var behaviorType = typeof(AuthorizationBehavior<,>).MakeGenericType(request.GetType(), typeof(TResponse));
        dynamic behavior = Activator.CreateInstance(behaviorType, Arguments(role, modules, tenant, systems))!;
        RequestHandlerDelegate<TResponse> next = _ => { reached = true; return Task.FromResult(default(TResponse)!); };
        await behavior.Handle((dynamic)request, next, CancellationToken.None);
        return reached;
    }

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

    /// <summary>Somebody who works in no agency; a null user is one the provider cannot read.</summary>
    private sealed class SignedInNoAgency(Guid? userId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => Guid.Empty;
        public Guid GetAgencyId() => throw new InvalidOperationException("Missing required claim: agency");
        public Guid GetUserId() => userId ?? throw new InvalidOperationException("Missing required claim: user");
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
