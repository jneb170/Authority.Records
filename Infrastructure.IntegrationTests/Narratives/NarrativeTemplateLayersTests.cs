using Authority.Records.Testing;
using FluentValidation;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Narratives.Templates;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Roles.Commands.ReinstateAgencyRole;
using Modules.Records.Application.Roles.Commands.RetireAgencyRole;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using From = Modules.Records.Domain.Common.NarrativeTemplateLayer;

namespace Infrastructure.IntegrationTests.Narratives;

/// <summary>
/// Roadmap 3.11 PR 13a, D32: narrative templates of a region, a role and a person beside the agency's, merged when a writer's list
/// is read, each layer able to hide what it has from above, through the real pipeline and the real <c>AppDbContext</c>.
/// </summary>
public sealed class NarrativeTemplateLayersTests : MasterIndexHarness
{
    private const string Officer = RoleNames.Officer;
    private const string Investigator = RoleNames.Investigator;
    private const string Reserve = "custom-abcdef123456";

    private const string Prompt = "Summary:\n[what happened]";

    public NarrativeTemplateLayersTests() => ActAs(UserA, AgencyA);

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IAgencyNameLookup, NoAgencyNames>();
        services.AddSingleton<IUserRoleStore, NoAccountsRoleStore>();
        services.AddSingleton<IRoleAssignments, NoRoleAssignments>();
    }

    // ---- The merged list ----

    [Fact]
    public async Task With_nothing_at_the_other_layers_a_writer_has_the_agencys_list_as_before()
    {
        await AgencysAsync("Theft");
        await AgencysAsync("Assault");

        Assert.Equal([("Assault", From.Agency), ("Theft", From.Agency)], await OfferedAsync(Officer));
        ActAs(UserB, AgencyB);
        Assert.Empty(await OfferedAsync(Officer));
    }

    [Fact]
    public async Task A_writer_has_their_own_their_roles_the_agencys_and_the_regions_in_that_order()
    {
        await RegionsAsync("Region B");
        await RegionsAsync("Region A");
        await AgencysAsync("Agency");
        await AgencysAsync("Investigators", Investigator);
        await MineAsync(Investigator, "Mine");

        Assert.Equal(
            [("Mine", From.User), ("Investigators", From.Role), ("Agency", From.Agency), ("Region A", From.Region), ("Region B", From.Region)],
            await OfferedAsync(Investigator));
        var offered = await Send(new GetNarrativeTemplatesForReportQuery([]));
        Assert.Equal([null, "Investigator", null, null, null], offered.Select(t => t.RoleName));
    }

    [Fact]
    public async Task The_offense_codes_choose_among_every_layers_alike()
    {
        await RegionsAsync("Region burglary", "220");
        await AgencysAsync("Role burglary", Officer, "220");
        await MineAsync(Officer, "My burglary", "220");
        await MineAsync(Officer, "My general");

        ActInRole(Officer);
        Assert.Equal(["My burglary", "My general", "Role burglary", "Region burglary"], (await Send(new GetNarrativeTemplatesForReportQuery(["220"]))).Select(t => t.Name));
        Assert.Equal(["My general"], (await Send(new GetNarrativeTemplatesForReportQuery(["13A"]))).Select(t => t.Name));
    }

    // ---- The region's ----

    [Fact]
    public async Task A_regions_template_reaches_every_agency_until_one_hides_it_and_the_region_sees_which()
    {
        var id = await RegionsAsync("Stolen vehicle");
        await ShowsAsync(AgencyA, true);
        await ShowsAsync(AgencyB, true);

        ActAs(UserA, AgencyA);
        await AdminAsync(new SetNarrativeTemplateHiddenCommand(id, Hidden: true));
        await AdminAsync(new SetNarrativeTemplateHiddenCommand(id, Hidden: true)); // already so: no second row
        await ShowsAsync(AgencyA, false);
        await ShowsAsync(AgencyB, true);
        Assert.Equal([await AgencyNameAsync(AgencyA)], (await RegionListAsync()).Single().HiddenBy);

        // The agency's administrator still has it on their page, to show it again.
        ActAs(UserA, AgencyA);
        Assert.Equal(("Stolen vehicle", From.Region, true), (await AdminListAsync()).Select(t => (t.Name, t.From, t.Hidden)).Single());
        await AdminAsync(new SetNarrativeTemplateHiddenCommand(id, Hidden: false));
        await ShowsAsync(AgencyA, true);
        Assert.Empty((await RegionListAsync()).Single().HiddenBy);
        Assert.Equal(["Region narrative template \"Stolen vehicle\" added for the region's agencies (0 offense codes).",
            "Region narrative template \"Stolen vehicle\" hidden from the agency's writers.",
            "Region narrative template \"Stolen vehicle\" shown again to the agency's writers."], (await RowsAsync()).Select(r => r.Message));

        async Task ShowsAsync(Guid agency, bool shown)
        {
            ActAs(UserA, agency);
            Assert.Equal(shown ? [("Stolen vehicle", From.Region)] : [], await OfferedAsync(Officer));
        }
    }

    [Fact]
    public async Task A_region_changes_its_template_everywhere_at_once_and_switches_it_off_for_all()
    {
        var id = await RegionsAsync("Stolen vehicle");
        await AsRegionAdminAsync(async () => await Send(new SaveRegionNarrativeTemplateCommand(id, "Stolen or recovered vehicle", ["240"], "New text", Edition: 1)));

        ActAs(UserA, AgencyB);
        ActInRole(Officer);
        var offered = (await Send(new GetNarrativeTemplatesForReportQuery(["240"]))).Single();
        Assert.Equal(("Stolen or recovered vehicle", "New text"), (offered.Name, offered.Text));

        await AsRegionAdminAsync(async () => Assert.False((await Send(new SetRegionNarrativeTemplateActiveCommand(id, false))).IsActive));
        ActInRole(Officer);
        Assert.Empty(await Send(new GetNarrativeTemplatesForReportQuery(["240"])));
        Assert.Empty(await AdminListAsync()); // an agency is not shown what its region offers nobody
        Assert.False((await RegionListAsync()).Single().IsActive);
    }

    [Fact]
    public async Task An_agencys_admin_neither_reads_nor_changes_the_regions_and_the_region_changes_no_agencys()
    {
        var regions = await RegionsAsync("Region");
        var agencys = await AgencysAsync("Agency");
        var roles = await AgencysAsync("Role", Officer);

        ActInRole(RoleNames.Admin);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetRegionNarrativeTemplatesQuery()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SaveRegionNarrativeTemplateCommand(null, "X", [], Prompt)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SetRegionNarrativeTemplateActiveCommand(regions, false)));
        await NotFoundAsync(() => Send(new SaveNarrativeTemplateCommand(regions, "Taken over", [], Prompt, Edition: 1)));
        await NotFoundAsync(() => Send(new SetNarrativeTemplateActiveCommand(regions, false)));

        foreach (var id in new[] { agencys, roles })
            await AsRegionAdminAsync(async () =>
            {
                await NotFoundAsync(() => Send(new SaveRegionNarrativeTemplateCommand(id, "Taken over", [], Prompt, Edition: 1)));
                await NotFoundAsync(() => Send(new SetRegionNarrativeTemplateActiveCommand(id, false)));
            });
        // Nothing of any agency is on the region's page.
        Assert.Equal(["Region"], (await RegionListAsync()).Select(t => t.Name));
    }

    /// <summary>The two tables have the jurisdiction's filter: another region's rows are nobody's here.</summary>
    [Fact]
    public async Task Another_regions_templates_are_never_offered()
    {
        await using (var db = CreateDb())
        {
            var elsewhere = Guid.NewGuid();
            db.LayerNarrativeTemplates.AddRange(
                new LayerNarrativeTemplate(elsewhere, NarrativeTemplateOwner.Region, NarrativeTemplateContent.Of("Theirs", [], Prompt), DateTime.UtcNow),
                new LayerNarrativeTemplate(elsewhere, NarrativeTemplateOwner.User(UserA), NarrativeTemplateContent.Of("Mine there", [], Prompt), DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        Assert.Empty(await OfferedAsync(Officer));
        Assert.Empty(await RegionListAsync());
    }

    // ---- A role's ----

    [Fact]
    public async Task A_roles_template_is_offered_to_its_people_in_that_agency_alone_and_roles_add_up()
    {
        await AgencysAsync("Patrol", Officer);
        await AgencysAsync("Follow-up", Investigator);

        Assert.Equal([("Patrol", From.Role)], await OfferedAsync(Officer));
        Assert.Equal([("Follow-up", From.Role)], await OfferedAsync(Investigator));
        Assert.Equal([("Follow-up", From.Role), ("Patrol", From.Role)], await OfferedAsync(Officer, Investigator));
        Assert.Empty(await OfferedAsync(RoleNames.Records));
        ActAs(UserA, AgencyB);
        Assert.Empty(await OfferedAsync(Officer));
        Assert.Empty(await AdminListAsync());
    }

    [Fact]
    public async Task A_role_hides_what_it_has_from_above_and_somebody_with_another_role_keeps_it()
    {
        var regions = await RegionsAsync("Region");
        var agencys = await AgencysAsync("Agency");
        foreach (var id in new[] { regions, agencys })
            await AdminAsync(new SetNarrativeTemplateHiddenCommand(id, Hidden: true, Role: Officer));

        Assert.Empty(await OfferedAsync(Officer));
        Assert.Equal(2, (await OfferedAsync(Investigator)).Count);
        Assert.Equal(2, (await OfferedAsync(Officer, Investigator)).Count); // the other role still gives them both
        Assert.All(await AdminListAsync(), t => Assert.Equal((false, Officer), (t.Hidden, t.HiddenForRoles.Single())));
        Assert.Empty((await RegionListAsync()).Single().HiddenBy); // the region is told what agencies hide, not what their roles do

        foreach (var id in new[] { regions, agencys })
            await AdminAsync(new SetNarrativeTemplateHiddenCommand(id, Hidden: true, Role: Investigator));
        Assert.Empty(await OfferedAsync(Officer, Investigator));

        // The answer to a change says who hides it as the list does.
        ActInRole(RoleNames.Admin);
        Assert.Equal([Investigator, Officer], (await Send(new SaveNarrativeTemplateCommand(agencys, "Agency's", [], Prompt, Edition: 1))).HiddenForRoles);
        Assert.Equal([Investigator, Officer], (await Send(new SetNarrativeTemplateActiveCommand(agencys, false))).HiddenForRoles);
        await Send(new SetNarrativeTemplateActiveCommand(agencys, true));

        // Somebody whose session holds no role of the agency has nothing hidden by one.
        Assert.Equal(2, (await OfferedAsync()).Count);
    }

    [Fact]
    public async Task What_one_agency_and_its_role_hide_the_same_role_in_another_agency_keeps()
    {
        var id = await RegionsAsync("Region");
        ActAs(UserB, AgencyB);
        await AdminAsync(new SetNarrativeTemplateHiddenCommand(id, Hidden: true, Role: Officer));
        Assert.Empty(await OfferedAsync(Officer));

        ActAs(UserA, AgencyA);
        Assert.Equal([("Region", From.Region)], await OfferedAsync(Officer));
        Assert.Empty((await AdminListAsync()).Single().HiddenForRoles);

        ActAs(UserB, AgencyB);
        await AdminAsync(new SetNarrativeTemplateHiddenCommand(id, Hidden: true));
        ActAs(UserA, AgencyA);
        Assert.False((await AdminListAsync()).Single().Hidden);
    }

    [Fact]
    public async Task What_cannot_be_hidden_is_refused()
    {
        var agencys = await AgencysAsync("Agency");
        var roles = await AgencysAsync("Patrol", Officer);

        ActInRole(RoleNames.Admin);
        var own = await Assert.ThrowsAsync<ValidationException>(() => Send(new SetNarrativeTemplateHiddenCommand(agencys, true)));
        Assert.Contains("Switch it off", own.Errors.Single().ErrorMessage);
        await NotFoundAsync(() => Send(new SetNarrativeTemplateHiddenCommand(roles, true)));
        await NotFoundAsync(() => Send(new SetNarrativeTemplateHiddenCommand(roles, true, Investigator)));
        await NotFoundAsync(() => Send(new SetNarrativeTemplateHiddenCommand(agencys, true, "custom-000000000000")), "role");
        ActAs(UserB, AgencyB);
        await NotFoundAsync(() => Send(new SetNarrativeTemplateHiddenCommand(agencys, true, Officer)));
    }

    [Fact]
    public async Task A_roles_template_is_changed_and_switched_off_as_the_agencys_are_and_stays_that_roles()
    {
        var id = await AgencysAsync("Patrol", Officer);

        ActInRole(RoleNames.Admin);
        var changed = await Send(new SaveNarrativeTemplateCommand(id, "Patrol report", ["220"], "New text", Edition: 1));
        Assert.Equal((From.Role, Officer, "Patrol officer"), (changed.From, changed.Role, changed.RoleName));
        await Assert.ThrowsAsync<ValidationException>(() => Send(new SaveNarrativeTemplateCommand(id, "Patrol report", [], "New text", Investigator, Edition: 2)));
        await Send(new SaveNarrativeTemplateCommand(id, "Patrol report", ["220"], "New text", Edition: 2)); // no change, no row
        await Send(new SaveNarrativeTemplateCommand(id, "Patrol report", ["220"], "New text", Edition: 2, Kind: NarrativeKinds.Statement));
        Assert.False((await Send(new SetNarrativeTemplateActiveCommand(id, false))).IsActive);
        Assert.Empty(await OfferedAsync(Officer));
        Assert.Equal([
            "Narrative template \"Patrol\" added for the role Patrol officer (0 offense codes).",
            "Narrative template \"Patrol report\" changed for the role Patrol officer (1 offense codes, text changed).",
            "Narrative template \"Patrol report\" changed for the role Patrol officer (1 offense codes, kind changed).",
            "Narrative template \"Patrol report\" switched off for the role Patrol officer."], (await RowsAsync()).Select(r => r.Message));
        Assert.All(await RowsAsync(), r => Assert.Equal((AgencyA, "NarrativeTemplate"), (r.AgencyId!.Value, r.RecordType)));

        ActInRole(RoleNames.Admin);
        ActAs(UserB, AgencyB);
        await NotFoundAsync(() => Send(new SaveNarrativeTemplateCommand(id, "Taken over", [], Prompt, Edition: 1)));
        await NotFoundAsync(() => Send(new SetNarrativeTemplateActiveCommand(id, true)));
    }

    [Fact]
    public async Task A_retired_roles_templates_are_kept_offered_to_nobody_and_not_changed_until_it_is_back()
    {
        await CustomAsync(Reserve, "Reserve officer");
        var id = await AgencysAsync("Reserve report", Reserve);
        Assert.Equal([("Reserve report", From.Role)], await OfferedAsync(Reserve));

        await RetireAsync(Reserve, retired: true);
        Assert.Empty(await OfferedAsync(Reserve));
        Assert.Equal(("Reserve officer", true, true), (await AdminListAsync()).Select(t => (t.RoleName, t.RoleRetired, t.IsActive)).Single());
        ActInRole(RoleNames.Admin);
        await Assert.ThrowsAsync<RoleRetiredException>(() => Send(new SaveNarrativeTemplateCommand(id, "X", [], Prompt, Edition: 1)));
        await Assert.ThrowsAsync<RoleRetiredException>(() => Send(new SetNarrativeTemplateActiveCommand(id, false)));
        await Assert.ThrowsAsync<RoleRetiredException>(() => Send(new SaveNarrativeTemplateCommand(null, "X", [], Prompt, Reserve)));

        // Nor does it start hiding what the agency gives everybody.
        var agencys = await AgencysAsync("Agency");
        await Assert.ThrowsAsync<RoleRetiredException>(() => Send(new SetNarrativeTemplateHiddenCommand(agencys, true, Reserve)));

        await RetireAsync(Reserve, retired: false);
        Assert.Equal([("Reserve report", From.Role), ("Agency", From.Agency)], await OfferedAsync(Reserve));
        Assert.DoesNotContain(await AdminListAsync(), t => t.RoleRetired);
    }

    [Fact]
    public async Task What_a_retired_role_hides_is_not_said_to_be_hidden_and_is_again_when_it_is_back()
    {
        await CustomAsync(Reserve, "Reserve officer");
        await RegionsAsync("Region");
        await AgencysAsync("Agency");
        foreach (var template in await AdminListAsync())
            await AdminAsync(new SetNarrativeTemplateHiddenCommand(template.Id, Hidden: true, Role: Reserve));
        Assert.All(await AdminListAsync(), t => Assert.Equal([Reserve], t.HiddenForRoles));

        await RetireAsync(Reserve, retired: true);
        Assert.All(await AdminListAsync(), t => Assert.Empty(t.HiddenForRoles));

        await RetireAsync(Reserve, retired: false);
        Assert.All(await AdminListAsync(), t => Assert.Equal([Reserve], t.HiddenForRoles));
        Assert.Empty(await OfferedAsync(Reserve));
    }

    // ---- A person's own ----

    [Fact]
    public async Task A_persons_own_follow_them_to_each_agency_and_nobody_else_reads_changes_or_deletes_them()
    {
        var id = await MineAsync(Officer, "Mine");
        ActAs(UserA, AgencyB);
        Assert.Equal([("Mine", From.User)], await OfferedAsync(Officer));

        ActAs(UserB, AgencyA);
        Assert.Empty(await OfferedAsync(Officer));
        Assert.Empty((await OwnPageAsync(Officer)).Templates);
        Assert.Empty(await AdminListAsync());
        Assert.Empty(await RegionListAsync());
        ActInRole(RoleNames.Admin);
        await NotFoundAsync(() => Send(new SaveMyNarrativeTemplateCommand(id, "Taken over", [], Prompt, Edition: 1)));
        await NotFoundAsync(() => Send(new DeleteMyNarrativeTemplateCommand(id)));
        await NotFoundAsync(() => Send(new SaveNarrativeTemplateCommand(id, "Taken over", [], Prompt, Edition: 1)));
        await NotFoundAsync(() => Send(new SetNarrativeTemplateHiddenCommand(id, true, Officer)));
        await NotFoundAsync(() => Send(new HideNarrativeTemplateFromMeCommand(id, true)));

        ActAs(UserA, AgencyA);
        ActInRole(Officer);
        Assert.Equal("Mine too", (await Send(new SaveMyNarrativeTemplateCommand(id, "Mine too", ["220"], Prompt, Edition: 1))).Name);
        await NotFoundAsync(() => Send(new HideNarrativeTemplateFromMeCommand(id, true))); // their own is deleted, not hidden
        await Send(new DeleteMyNarrativeTemplateCommand(id));
        await using var db = CreateDb();
        Assert.Empty(await db.LayerNarrativeTemplates.IgnoreQueryFilters().ToListAsync()); // nothing of it stays
        Assert.All(await RowsAsync(), r => Assert.Equal(("UserPreference", UserA), (r.RecordType, r.UserId!.Value)));
        Assert.Equal(["Created", "Updated", "Deleted"], (await RowsAsync()).Select(r => r.ActionType));
    }

    [Fact]
    public async Task Where_the_agency_lets_nobody_keep_their_own_they_are_kept_and_not_offered_and_may_still_be_deleted()
    {
        var id = await MineAsync(Officer, "Mine");
        ActInRole(RoleNames.Admin);
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.OwnNarrativeTemplates, "off"));

        Assert.Empty(await OfferedAsync(Officer));
        var page = await OwnPageAsync(Officer);
        Assert.Equal((false, true, "Mine"), (page.OwnAllowed, page.CanSave, page.Templates.Single().Name));
        foreach (var target in new Guid?[] { null, id })
            Assert.Equal("narrative-template.own-not-allowed",
                (await Assert.ThrowsAsync<DomainException>(() => Send(new SaveMyNarrativeTemplateCommand(target, "Another", [], Prompt, Edition: target is null ? null : 1)))).Code);

        // The rule is that agency's: the same person has theirs in the other one.
        ActAs(UserA, AgencyB);
        Assert.Equal([("Mine", From.User)], await OfferedAsync(Officer));
        ActAs(UserA, AgencyA);
        await Send(new DeleteMyNarrativeTemplateCommand(id));
        Assert.Empty((await OwnPageAsync(Officer)).Templates);
    }

    [Fact]
    public async Task A_person_hides_from_themselves_what_any_layer_gives_them_and_nobody_elses_list_changes()
    {
        var ids = new[] { await RegionsAsync("Region"), await AgencysAsync("Agency"), await AgencysAsync("Role", Officer) };
        var others = await AgencysAsync("Investigators", Investigator);
        ActInRole(Officer);
        foreach (var id in ids)
            await Send(new HideNarrativeTemplateFromMeCommand(id, true));
        await NotFoundAsync(() => Send(new HideNarrativeTemplateFromMeCommand(others, true)));

        Assert.Empty(await OfferedAsync(Officer));
        Assert.All((await OwnPageAsync(Officer)).Templates, t => Assert.True(t.Hidden));
        ActAs(UserB, AgencyA);
        Assert.Equal(3, (await OfferedAsync(Officer)).Count);
        Assert.All(await AdminListAsync(), t => Assert.False(t.Hidden));
        Assert.All(await RegionListAsync(), t => Assert.Empty(t.HiddenBy));

        ActAs(UserA, AgencyA);
        ActInRole(Officer);
        await Send(new HideNarrativeTemplateFromMeCommand(ids[0], false));
        Assert.Equal([("Region", From.Region)], await OfferedAsync(Officer));
    }

    [Fact]
    public async Task The_shared_demo_account_keeps_nothing_of_its_own()
    {
        var id = await AgencysAsync("Agency");
        ActInRole(Officer);
        ActAsDemoVisitor();
        Func<Task>[] changes =
        [
            () => Send(new SaveMyNarrativeTemplateCommand(null, "Mine", [], Prompt)),
            () => Send(new DeleteMyNarrativeTemplateCommand(id)),
            () => Send(new HideNarrativeTemplateFromMeCommand(id, true)),
        ];
        foreach (var change in changes)
            Assert.Equal("own-settings.shared-demo-account", (await Assert.ThrowsAsync<DomainException>(change)).Code);
        Assert.False((await OwnPageAsync(Officer)).CanSave);
    }

    [Fact]
    public async Task Only_somebody_who_writes_reports_has_templates_of_their_own()
    {
        ActInRole(RoleNames.Auditor);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetMyNarrativeTemplatesQuery()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new SaveMyNarrativeTemplateCommand(null, "Mine", [], Prompt)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new DeleteMyNarrativeTemplateCommand(Guid.NewGuid())));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new HideNarrativeTemplateFromMeCommand(Guid.NewGuid(), true)));
    }

    [Fact]
    public async Task Without_the_right_to_read_picklists_their_page_holds_their_own_alone()
    {
        var region = await RegionsAsync("Region");
        await AgencysAsync("Agency");
        await MineAsync(Officer, "Mine");

        ActInRole(Officer, RolePermissions.For(Officer).Where(p => p != Permissions.PicklistRead).ToHashSet(StringComparer.Ordinal));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetNarrativeTemplatesForReportQuery([])));
        Assert.Equal(["Mine"], (await Send(new GetMyNarrativeTemplatesQuery())).Templates.Select(t => t.Name));
        await NotFoundAsync(() => Send(new HideNarrativeTemplateFromMeCommand(region, true)));

        Assert.Equal(["Mine", "Agency", "Region"], (await OwnPageAsync(Officer)).Templates.Select(t => t.Name));
    }

    /// <summary>No agency's administrator is shown the change of somebody who was working in none of them.</summary>
    [Fact]
    public async Task What_somebody_working_in_no_agency_keeps_for_themselves_is_in_no_agencys_trail()
    {
        ActAs(UserA, Guid.Empty);
        await MineAsync(Officer, "Mine");

        var row = Assert.Single(await RowsAsync());
        Assert.Equal((null, null, UserA), (row.JurisdictionId, row.AgencyId, row.UserId!.Value));
    }

    /// <summary>What user administration does with the templates of somebody who has left: it counts and deletes them, and says no name.</summary>
    [Fact]
    public async Task Everything_one_person_kept_is_deleted_unread_and_nobody_elses()
    {
        await MineAsync(Officer, "Burglary of J. Doe");
        await MineAsync(Officer, "Theft");
        await AgencysAsync("Role", Officer);
        ActAs(UserB, AgencyA);
        await MineAsync(Officer, "Theirs");
        var before = (await RowsAsync()).Count;

        // One kept under another region too: it goes with the rest.
        await using (var seed = CreateDb())
        {
            seed.LayerNarrativeTemplates.Add(new LayerNarrativeTemplate(
                Guid.NewGuid(), NarrativeTemplateOwner.User(UserA), NarrativeTemplateContent.Of("Elsewhere", [], Prompt), DateTime.UtcNow));
            await seed.SaveChangesAsync();
        }
        var templates = Provider.GetRequiredService<IPeoplesOwnTemplates>();
        Assert.Equal(3, await templates.CountAsync(UserA, default));
        var nobody = Guid.NewGuid();
        Assert.Equal(new Dictionary<Guid, int> { [UserA] = 3, [UserB] = 1 }, await templates.CountsAsync([UserA, UserB, nobody], default));
        await templates.DeleteAllAsync(UserA, default);
        await templates.DeleteAllAsync(UserA, default); // nothing left: no second row
        Assert.Equal(0, await templates.CountAsync(UserA, default));

        await using var db = CreateDb();
        Assert.Equal(["Role", "Theirs"], await db.LayerNarrativeTemplates.IgnoreQueryFilters().Select(t => t.Name).OrderBy(n => n).ToListAsync());
        var row = Assert.Single((await RowsAsync()).Skip(before));
        Assert.Equal(("3 own narrative templates deleted unread by user administration.", UserA, UserB), (row.Message, row.AggregateId, row.UserId!.Value));
        Assert.DoesNotContain("Doe", row.Payload);
    }

    [Fact]
    public async Task Whoever_manages_templates_is_told_the_agencys_active_roles_by_name()
    {
        await CustomAsync(Reserve, "Reserve officer");
        ActInRole(RoleNames.Supervisor);
        var roles = await Send(new GetNarrativeTemplateRolesQuery());
        Assert.Contains(new NarrativeTemplateRoleDto(Investigator, "Investigator"), roles);
        Assert.DoesNotContain(roles, r => r.Role == RoleNames.Super);
        Assert.Contains(new NarrativeTemplateRoleDto(Reserve, "Reserve officer"), roles);
        ActInRole(RoleNames.Admin);
        await RetireAsync(Reserve, retired: true);
        ActInRole(RoleNames.Supervisor);
        Assert.DoesNotContain(await Send(new GetNarrativeTemplateRolesQuery()), r => r.Role == Reserve);
        ActInRole(Officer);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetNarrativeTemplateRolesQuery()));
    }

    // ---- What holds for every layer ----

    [Fact]
    public async Task A_change_made_from_an_older_copy_is_refused_whoever_the_template_belongs_to()
    {
        var region = await RegionsAsync("Region");
        var agencys = await AgencysAsync("Agency");
        var roles = await AgencysAsync("Role", Officer);
        var mine = await MineAsync(Officer, "Mine");

        await AsRegionAdminAsync(() => StaleAsync(
            async (name, text, edition) => (await Send(new SaveRegionNarrativeTemplateCommand(region, name, [], text, edition))).Edition));
        Assert.Equal("Theirs", (await RegionListAsync()).Single().Text);

        ActInRole(RoleNames.Admin);
        foreach (var id in new[] { agencys, roles })
            await StaleAsync(async (name, text, edition) => (await Send(new SaveNarrativeTemplateCommand(id, name, [], text, Edition: edition))).Edition);
        Assert.All((await AdminListAsync()), t => Assert.Equal("Theirs", t.Text));

        ActInRole(Officer);
        await StaleAsync(async (name, text, edition) => (await Send(new SaveMyNarrativeTemplateCommand(mine, name, [], text, edition))).Edition!.Value);
        Assert.Equal("Theirs", (await OwnPageAsync(Officer)).Templates.Single(t => t.From == From.User).Text);

        // Two people open the first edition; the second to save is refused, and may save once they have the new one.
        async Task StaleAsync(Func<string, string, long?, Task<long>> save)
        {
            var second = await save("First", "Theirs", 1);
            Assert.Equal(2, second);
            Assert.Equal("concurrency", (await Assert.ThrowsAsync<RecordVersionConflictException>(() => save("Second", Prompt, 1))).Code);
            Assert.Contains("edition", (await Assert.ThrowsAsync<ValidationException>(() => save("Second", Prompt, null))).Message);
            Assert.Equal(3, await save("Second", "Theirs", second));
        }
    }

    [Fact]
    public async Task Each_holder_keeps_only_so_many()
    {
        await using (var db = CreateDb())
        {
            var content = NarrativeTemplateContent.Of("Full", [], Prompt);
            foreach (var (owner, most) in new[]
                     {
                         (NarrativeTemplateOwner.Region, NarrativeTemplates.MaxPerRegion), (NarrativeTemplateOwner.Role(AgencyA, Officer), NarrativeTemplates.MaxPerRole),
                         (NarrativeTemplateOwner.User(UserA), NarrativeTemplates.MaxPerPerson),
                     })
                db.LayerNarrativeTemplates.AddRange(Enumerable.Range(0, most).Select(_ => new LayerNarrativeTemplate(JurisdictionId, owner, content, DateTime.UtcNow)));
            await db.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<ValidationException>(() => RegionsAsync("One more"));
        await Assert.ThrowsAsync<ValidationException>(() => AgencysAsync("One more", Officer));
        await Assert.ThrowsAsync<ValidationException>(() => MineAsync(Officer, "One more"));
        // Each has its own room: another role's and another person's are not full.
        await AgencysAsync("First", Investigator);
        ActAs(UserB, AgencyA);
        await MineAsync(Officer, "First");
    }

    [Fact]
    public async Task What_a_template_says_never_reaches_the_trail_and_a_regions_change_is_every_agencys_to_see()
    {
        const string marker = "PROMPT-MARKER-NOT-FOR-THE-TRAIL";
        await AsRegionAdminAsync(async () => await Send(new SaveRegionNarrativeTemplateCommand(null, "Call 123-45-6789", [], marker)));
        ActInRole(RoleNames.Admin);
        await Send(new SaveNarrativeTemplateCommand(null, "Role", [], marker, Officer));
        await Send(new SaveMyNarrativeTemplateCommand(null, "Mine", [], marker));

        await using var db = CreateDb();
        var all = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().ToListAsync();
        Assert.DoesNotContain(all, r => (r.Message + r.Payload).Contains(marker, StringComparison.Ordinal));
        Assert.All(all.Where(r => r.EventType == "LayerNarrativeTemplateChanged"), r => NoNumber(r, "123-45-6789"));
        Assert.DoesNotContain(all, r => (r.Message + r.Payload).Contains("123-45-6789", StringComparison.Ordinal));
        var rows = await RowsAsync();
        Assert.Equal([null, AgencyA, AgencyA], rows.Select(r => r.AgencyId));
        Assert.All(rows, r => Assert.Equal(JurisdictionId, r.JurisdictionId));
    }

    /// <summary>A name is typed text: an identifier in one reaches no row, whatever was done to the template.</summary>
    [Fact]
    public async Task An_identifier_in_a_name_reaches_no_change_row()
    {
        const string number = "123-45-6789";
        string Named(string whose) => $"{whose} {number}";
        var region = await RegionsAsync(Named("Region"));
        var roles = await AgencysAsync(Named("Role"), Investigator);
        var mine = await MineAsync(Officer, Named("Mine"));
        await AsRegionAdminAsync(async () =>
        {
            await Send(new SaveRegionNarrativeTemplateCommand(region, Named("Region's"), [], Prompt, Edition: 1));
            await Send(new SetRegionNarrativeTemplateActiveCommand(region, false));
            await Send(new SetRegionNarrativeTemplateActiveCommand(region, true));
        });
        await AdminAsync(new SetNarrativeTemplateHiddenCommand(region, true));
        await AdminAsync(new SetNarrativeTemplateHiddenCommand(region, false));
        await AdminAsync(new SetNarrativeTemplateHiddenCommand(region, true, Investigator));
        await Send(new SetNarrativeTemplateActiveCommand(roles, false));
        ActInRole(Officer);
        await Send(new HideNarrativeTemplateFromMeCommand(region, true));
        await Send(new SaveMyNarrativeTemplateCommand(mine, Named("My"), [], Prompt, Edition: 1));
        await Send(new DeleteMyNarrativeTemplateCommand(mine));

        var rows = await RowsAsync();
        Assert.Equal(["Activated", "Created", "Deactivated", "Deleted", "Hidden", "Shown", "Updated"], rows.Select(r => r.ActionType).Distinct().Order());
        Assert.All(rows, r => NoNumber(r, number));
    }

    // ---- Helpers ----

    private async Task<Guid> RegionsAsync(string name, params string[] codes)
    {
        var id = Guid.Empty;
        await AsRegionAdminAsync(async () => id = (await Send(new SaveRegionNarrativeTemplateCommand(null, name, codes, Prompt))).Id);
        return id;
    }

    private Task<Guid> AgencysAsync(string name) => AgencysAsync(name, null);

    private async Task<Guid> AgencysAsync(string name, string? role, params string[] codes)
    {
        ActInRole(RoleNames.Admin);
        return (await Send(new SaveNarrativeTemplateCommand(null, name, codes, Prompt, role))).Id;
    }

    private async Task<Guid> MineAsync(string role, string name, params string[] codes)
    {
        ActInRole(role, RolePermissions.For(Officer));
        return (await Send(new SaveMyNarrativeTemplateCommand(null, name, codes, Prompt))).Id;
    }

    private async Task AdminAsync(IRequest request)
    {
        ActInRole(RoleNames.Admin);
        await Send(request);
    }

    /// <summary>What a writer with these roles is offered for a report with no offense code.</summary>
    private async Task<List<(string, From)>> OfferedAsync(params string[] roles)
    {
        ActInRoles(RolePermissions.For(Officer), roles);
        return [.. (await Send(new GetNarrativeTemplatesForReportQuery([]))).Select(t => (t.Name, t.From))];
    }

    private async Task<MyNarrativeTemplatesDto> OwnPageAsync(string role)
    {
        ActInRole(role);
        return await Send(new GetMyNarrativeTemplatesQuery());
    }

    private async Task<IReadOnlyList<NarrativeTemplateDto>> AdminListAsync()
    {
        ActInRole(RoleNames.Admin);
        return await Send(new GetNarrativeTemplatesQuery());
    }

    private async Task<IReadOnlyList<RegionNarrativeTemplateDto>> RegionListAsync()
    {
        IReadOnlyList<RegionNarrativeTemplateDto> list = [];
        await AsRegionAdminAsync(async () => list = await Send(new GetRegionNarrativeTemplatesQuery()));
        return list;
    }

    private async Task<string> AgencyNameAsync(Guid agency) =>
        (await Provider.GetRequiredService<IAgencyDirectory>().ListActiveAsync(JurisdictionId)).Single(a => a.Id == agency).Name;

    private static async Task NotFoundAsync(Func<Task> act, string what = "Narrative template") =>
        Assert.Contains($"{what} not found", (await Assert.ThrowsAsync<InvalidOperationException>(act)).Message, StringComparison.OrdinalIgnoreCase);

    /// <summary>No part of the number that says whose it is, however it is written.</summary>
    private static void NoNumber(AuditLogReadModel row, string number)
    {
        IdentifierLeakAssert.NotInText(row.Message, IdentifierLeakAssert.SsnFragments(number));
        IdentifierLeakAssert.NotInJson(row.Payload!, IdentifierLeakAssert.SsnFragments(number));
    }

    /// <summary>The change rows of the layers' templates, oldest first.</summary>
    private async Task<List<AuditLogReadModel>> RowsAsync()
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.EventType == "LayerNarrativeTemplateChanged").OrderBy(a => a.OccurredOnUtc).ToListAsync();
    }

    private async Task CustomAsync(string key, string name)
    {
        await using var db = CreateDb();
        db.AgencyRoles.Add(AgencyRole.CreateCustom(JurisdictionId, AgencyA, key, name, null, Officer,
            [Permissions.RecordsRead, Permissions.IncidentRead], RoleGrants.StoredDefaults(Officer)));
        await db.SaveChangesAsync();
        Provider.GetRequiredService<IAgencyRolePermissions>().Invalidate(AgencyA);
    }

    private async Task RetireAsync(string key, bool retired)
    {
        await using var db = CreateDb();
        var version = (await db.AgencyRoles.AsNoTracking().SingleAsync(r => r.RoleName == key)).Version;
        ActInRole(RoleNames.Admin);
        await (retired ? Send(new RetireAgencyRoleCommand(key, version)) : Send(new ReinstateAgencyRoleCommand(key, version, ConfirmRestrictedAccess: true)));
    }

    private sealed class NoAgencyNames : IAgencyNameLookup
    {
        public Task<string?> GetNameAsync(Guid agencyId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    }
}
