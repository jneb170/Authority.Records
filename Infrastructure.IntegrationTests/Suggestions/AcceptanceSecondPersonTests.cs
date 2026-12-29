using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.DeleteAgencyConfiguration;
using Modules.Records.Application.Configurations.Commands.ResetAgencySetting;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Transfer;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// The agency's requirement of a second person (roadmap 1G.0 PR 23, second part, automatic acceptance A13; the owner, 28 December 2026): it holds "files of any
/// size" and their number, and it takes two people to switch it off, whichever way somebody tries.
/// </summary>
public sealed class AcceptanceSecondPersonTests : AcceptanceBatchHarness
{
    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        // What reading a file of settings asks for; none here touches a role.
        services.AddSingleton<IRoleAssignments, NoRoleAssignments>();
        services.AddSingleton<ISeparationOfDuties, NoSeparation>();
        services.AddSingleton<IAgencyNameLookup, NoNames>();
    }

    private sealed class NoSeparation : ISeparationOfDuties
    {
        public Task<AgencySeparation> ReadAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AgencySeparation(agencyId, [SeparationRules.UserAdminRestrictedIn(SeparationModes.Warn)]));

        public Task ThrowIfRoleChangesConflictAsync(
            Guid agencyId, IReadOnlyDictionary<string, RolePermissionChange> changes, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task ThrowIfUserChangeConflictsAsync(UserRoleAccount before, UserRoleAccount after, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class NoNames : IAgencyNameLookup
    {
        public Task<string?> GetNameAsync(Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult<string?>("Alder Police");
    }

    private async Task<string?> RequiredAsync()
    {
        await using var db = CreateDb();
        return (await db.AgencyConfigurations.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(c => c.AgencyId == AgencyA && c.Key == ConfigurationKeys.InterfaceSecondPersonActivates && !c.IsDeleted))?.Value;
    }

    private async Task<InterfaceFileRuleDto> FilesAsync(InterfaceConnection connection) => (await ShownAsync(connection)).Files;

    [Fact]
    public async Task Where_nobody_else_is_required_one_person_sets_files_of_any_size_and_the_number()
    {
        var connection = await DispatchAsync();
        await SecondPersonAsync(required: false);
        Assert.Equal((false, 30, 0), (await FilesAsync(connection) is var files ? (files.AnySize, files.LargestUnasked, files.Revision) : default));

        Assert.Equal(InterfaceAcceptanceChange.Set, await FileRuleAsync(connection, anySize: true, unasked: 200));

        files = await FilesAsync(connection);
        Assert.Equal((true, 200, 1, null), (files.AnySize, files.LargestUnasked, files.Revision, files.Proposal));
        Assert.Contains(await HistoryOfAsync(connection), l => l.Contains("files of any size are accepted without asking anyone", StringComparison.Ordinal));
        // The revision the change names is the one its maker read.
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new SetInterfaceFileRuleCommand(connection.Id, false, 30, 0)));
    }

    [Theory]
    [InlineData(true, 30)]
    [InlineData(false, 31)]
    public async Task Where_a_second_person_is_required_more_waits_for_one_and_less_holds_at_once(bool anySize, int unasked)
    {
        var connection = await DispatchAsync();
        await SecondPersonAsync(required: true);

        Assert.Equal(InterfaceAcceptanceChange.Proposed, await FileRuleAsync(connection, anySize, unasked));

        var files = await FilesAsync(connection);
        Assert.Equal((false, 30, (anySize, unasked, true)),
            (files.AnySize, files.LargestUnasked, (files.Proposal!.AnySize, files.Proposal.LargestUnasked, files.Proposal.ProposedByMe)));
        Assert.Equal(InterfaceConnection.SecondPersonCode, (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ConfirmInterfaceFileRuleCommand(connection.Id, files.Revision)))).Code);
        Assert.False((await StoredAsync(connection)).AcceptsFilesOfAnySize);

        AsSecondAdmin();
        await Send(new ConfirmInterfaceFileRuleCommand(connection.Id, files.Revision));
        files = await FilesAsync(connection);
        Assert.Equal((anySize, unasked, null), (files.AnySize, files.LargestUnasked, files.Proposal));

        // Less, by one person.
        AsAdmin();
        Assert.Equal(InterfaceAcceptanceChange.Set, await FileRuleAsync(connection, anySize: false, unasked: 5));
        Assert.Equal((false, 5), (await FilesAsync(connection) is var now ? (now.AnySize, now.LargestUnasked) : default));
        // And a proposal is taken back.
        await FileRuleAsync(connection, anySize: true, unasked: 5);
        await Send(new TakeBackInterfaceFileRuleProposalCommand(connection.Id, (await FilesAsync(connection)).Revision));
        Assert.Null((await FilesAsync(connection)).Proposal);
        Assert.False((await StoredAsync(connection)).AcceptsFilesOfAnySize);
    }

    [Fact]
    public async Task A_save_that_accepts_less_of_one_and_more_of_the_other_holds_the_less_at_once_and_says_both()
    {
        var connection = await DispatchAsync();
        await SecondPersonAsync(required: false);
        await FileRuleAsync(connection, anySize: true, unasked: 30);
        await SecondPersonAsync(required: true);

        // Files of any size are no longer wanted; the larger number waits for someone else.
        Assert.Equal(InterfaceAcceptanceChange.Proposed, await FileRuleAsync(connection, anySize: false, unasked: 200));

        var files = await FilesAsync(connection);
        Assert.Equal((false, 30, false, 200), (files.AnySize, files.LargestUnasked, files.Proposal!.AnySize, files.Proposal.LargestUnasked));
        Assert.False((await StoredAsync(connection)).AcceptsFilesOfAnySize);
        var history = await HistoryOfAsync(connection);
        Assert.Contains(history, l => l.Contains("30", StringComparison.Ordinal) && !l.Contains("any size", StringComparison.Ordinal) && !l.Contains("proposed", StringComparison.Ordinal));
        Assert.Contains(history, l => l.Contains("200", StringComparison.Ordinal) && l.Contains("proposed", StringComparison.Ordinal));

        AsSecondAdmin();
        await Send(new ConfirmInterfaceFileRuleCommand(connection.Id, files.Revision));
        Assert.Equal((false, 200), (await FilesAsync(connection) is var now ? (now.AnySize, now.LargestUnasked) : default));
    }

    [Fact]
    public async Task One_person_cannot_switch_the_requirement_off_in_any_way()
    {
        await DispatchAsync();
        await SecondPersonAsync(required: true);
        const string key = ConfigurationKeys.InterfaceSecondPersonActivates;

        foreach (var attempt in new Func<Task>[]
                 {
                     () => Send(new SetAgencyConfigurationCommand(key, "Off")),
                     () => Send(new ResetAgencySettingCommand(key)),
                     () => Send(new DeleteAgencyConfigurationCommand(key)),
                 })
        {
            AsAdmin();
            var refused = await Assert.ThrowsAsync<DomainException>(attempt);
            Assert.Equal((AgencyConfiguration.SecondPersonCode, AgencyConfiguration.EndNeedsSecondPerson), (refused.Code, refused.Message));
        }
        Assert.Equal("On", await RequiredAsync());

        // Nor by a file of settings, which says so and imports the rest.
        AsAdmin();
        var file = new AgencyConfigurationDocument(AgencyConfigurationDocument.FormatName, AgencyConfigurationDocument.CurrentVersion, Now,
            new ConfigurationSource("Source PD", "TX"), [ConfigurationSections.Settings],
            [new ExportedSetting(key, "Off"), new ExportedSetting(ConfigurationKeys.InterfaceAcceptLockWaitMinutes, "20")]);
        var preview = await Send(new PreviewAgencyConfigurationImportQuery(file));
        Assert.Equal(AgencyConfiguration.EndNeedsSecondPerson, preview.Rows.Single(r => r.Title == "A second person must put a change live").Reason);
        await Send(new ImportAgencyConfigurationCommand(file, file.Sections, preview.BaseFingerprint));
        Assert.Equal("On", await RequiredAsync());
        await using var db = CreateDb();
        Assert.Equal("20", (await db.AgencyConfigurations.IgnoreQueryFilters().SingleAsync(c => c.AgencyId == AgencyA && c.Key == ConfigurationKeys.InterfaceAcceptLockWaitMinutes)).Value);
    }

    [Fact]
    public async Task Two_people_switch_it_off_and_one_of_them_takes_a_proposal_back()
    {
        var connection = await DispatchAsync();
        AsAdmin();
        Assert.Equal(new InterfaceSecondPersonDto(false, null), await Send(new GetInterfaceSecondPersonQuery()));
        Assert.Equal(AgencyConfiguration.NoEndProposalCode, (await Assert.ThrowsAsync<DomainException>(() => Send(new ProposeInterfaceSecondPersonEndCommand()))).Code);
        await SecondPersonAsync(required: true);

        await Send(new ProposeInterfaceSecondPersonEndCommand());
        var read = await Send(new GetInterfaceSecondPersonQuery());
        Assert.Equal((true, true, Now), (read.Required, read.EndProposal!.ByMe, read.EndProposal.ProposedAtUtc));
        // It stands meanwhile, and the proposer confirms nothing.
        Assert.Equal(InterfaceAcceptanceChange.Proposed, await FileRuleAsync(connection, anySize: true, unasked: 30));
        Assert.Equal(AgencyConfiguration.SecondPersonCode, (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ConfirmInterfaceSecondPersonEndCommand(read.EndProposal.ProposedAtUtc)))).Code);
        Assert.Equal("On", await RequiredAsync());

        await Send(new TakeBackInterfaceSecondPersonEndCommand());
        Assert.Null((await Send(new GetInterfaceSecondPersonQuery())).EndProposal);
        AsSecondAdmin();
        Assert.Equal(AgencyConfiguration.NoEndProposalCode, (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ConfirmInterfaceSecondPersonEndCommand(Now)))).Code);

        // Proposed again: what the second person read is what they confirm.
        AsAdmin();
        await Send(new ProposeInterfaceSecondPersonEndCommand());
        AsSecondAdmin();
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(new ConfirmInterfaceSecondPersonEndCommand(Now.AddMinutes(-1))));
        read = await Send(new GetInterfaceSecondPersonQuery());
        Assert.False(read.EndProposal!.ByMe);
        await Send(new ConfirmInterfaceSecondPersonEndCommand(read.EndProposal.ProposedAtUtc));

        Assert.Equal("Off", await RequiredAsync());
        Assert.Equal(new InterfaceSecondPersonDto(false, null), await Send(new GetInterfaceSecondPersonQuery()));
        // The change is in the audit log by who confirmed it.
        await using var db = CreateDb();
        var changed = (await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().OrderBy(a => a.OccurredOnUtc).ToListAsync())
            .Last(a => a.Message.Contains(ConfigurationKeys.InterfaceSecondPersonActivates, StringComparison.Ordinal) || a.Payload.Contains(ConfigurationKeys.InterfaceSecondPersonActivates, StringComparison.Ordinal));
        Assert.Equal(UserB, changed.UserId);
    }

    [Fact]
    public async Task A_proposal_to_switch_it_off_lapses_after_a_week()
    {
        await DispatchAsync();
        await SecondPersonAsync(required: true);
        await Send(new ProposeInterfaceSecondPersonEndCommand());
        var proposed = Now;
        Time.Advance(TimeSpan.FromDays(7));

        AsSecondAdmin();
        Assert.Null((await Send(new GetInterfaceSecondPersonQuery())).EndProposal);
        Assert.Equal(AgencyConfiguration.NoEndProposalCode, (await Assert.ThrowsAsync<DomainException>(
            () => Send(new ConfirmInterfaceSecondPersonEndCommand(proposed)))).Code);
        Assert.Equal("On", await RequiredAsync());
    }

    [Fact]
    public async Task Who_may_not_turn_connections_on_neither_proposes_nor_confirms()
    {
        await DispatchAsync();
        await SecondPersonAsync(required: true);
        As(Supervisor);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ProposeInterfaceSecondPersonEndCommand()));
        // Who changes settings but turns no connection on.
        As(Supervisor, Permissions.AdminConfig);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ProposeInterfaceSecondPersonEndCommand()));
        AsAdmin();
        await Send(new ProposeInterfaceSecondPersonEndCommand());
        As(Supervisor, Permissions.AdminConfig);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ConfirmInterfaceSecondPersonEndCommand(Now)));
        Assert.Equal("On", await RequiredAsync());
    }
}
