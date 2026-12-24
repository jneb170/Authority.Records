using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Narratives.Templates;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Users;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Tests.Users;

/// <summary>
/// Roadmap 3.11 PR 13b: an administrator deletes, unread, the narrative templates of somebody who has left, and nobody else's. The
/// rules are those of deleting the account; what is deleted is tested on a database in <c>NarrativeTemplateLayersTests</c>.
/// </summary>
public sealed class DepartedNarrativeTemplateTests
{
    private static readonly Guid Caller = Guid.Parse("30000000-0000-0000-0000-000000000001");
    private static readonly Guid Target = Guid.Parse("30000000-0000-0000-0000-000000000002");
    private static readonly Guid North = Guid.Parse("30000000-0000-0000-0000-00000000000a");
    private static readonly Guid South = Guid.Parse("30000000-0000-0000-0000-00000000000b");

    private static UserAdministrationFakes Fakes(string[] roles, bool active, Guid[]? agencies = null, bool manageable = true)
    {
        var f = new UserAdministrationFakes(Caller);
        f.Account(Caller, [RoleNames.Admin], [North]);
        f.Account(Target, roles, agencies ?? [North], active);
        f.Users.Manageable = manageable
            ? new ManagedUserDto(Target, "t@agency.example", "Tara", "Get", "Tara Get", active, North, roles, [], false, false)
            : null;
        return f;
    }

    private static Task<UserNarrativeTemplatesDto> Read(UserAdministrationFakes f) =>
        new GetUserNarrativeTemplatesHandler(f.Users, f.Roles, f.Permissions, f.Days, f.Templates).Handle(new GetUserNarrativeTemplatesQuery(Target), default);

    private static Task Delete(UserAdministrationFakes f) =>
        new DeleteUserNarrativeTemplatesHandler(f.Users, f.Roles, f.Assignment(), f.Permissions, f.Days, f.Templates)
            .Handle(new DeleteUserNarrativeTemplatesCommand(Target), default);

    [Theory]
    [InlineData(RoleNames.Officer, false)] // the account is closed
    [InlineData(RoleNames.Auditor, true)] // open, and no longer writes reports
    public async Task Those_of_somebody_who_has_left_are_counted_and_deleted(string role, bool active)
    {
        var f = Fakes([role], active);
        Assert.Equal(3, (await Read(f)).Count);
        await Delete(f);
        Assert.Equal(["DeleteTemplates"], f.Users.Calls);
    }

    [Fact]
    public async Task An_agency_that_took_report_writing_from_a_role_decides_it_not_the_roles_default()
    {
        // The default counts only for an account with no home agency (FormerAdministratorTemplateTests).
        var f = Fakes([RoleNames.Officer], active: true);
        f.Permissions.Set(North, RoleNames.Officer, Permissions.PicklistRead);
        Assert.Equal(3, (await Read(f)).Count);
        await Delete(f);
        Assert.Equal(["DeleteTemplates"], f.Users.Calls);
    }

    [Fact]
    public async Task Those_of_somebody_who_still_writes_reports_in_any_of_their_agencies_are_theirs()
    {
        var f = Fakes([RoleNames.Officer], active: true, agencies: [North, South]);
        f.Permissions.Set(North, RoleNames.Officer, Permissions.PicklistRead);
        Assert.Null((await Read(f)).Count);
        Assert.Equal("narrative-template.still-writes", (await Assert.ThrowsAsync<DomainException>(() => Delete(f))).Code);
        Assert.Empty(f.Users.Calls);
    }

    [Fact]
    public async Task Those_of_an_active_administrator_of_no_agency_are_theirs()
    {
        var f = Fakes([RoleNames.Admin], active: true, agencies: []);
        Assert.Null((await Read(f)).Count);
        Assert.Equal("narrative-template.still-writes", (await Assert.ThrowsAsync<DomainException>(() => Delete(f))).Code);
        Assert.Empty(f.Users.Calls);
    }

    [Fact]
    public async Task Somebody_the_administrator_does_not_manage_is_not_found()
    {
        var f = Fakes([RoleNames.Officer], active: false, manageable: false);
        Assert.Equal(UserAccountRefusals.NotFoundMessage, (await Assert.ThrowsAsync<InvalidOperationException>(() => Read(f))).Message);
        Assert.Equal(UserAccountRefusals.NotFoundMessage, (await Assert.ThrowsAsync<InvalidOperationException>(() => Delete(f))).Message);
        Assert.Empty(f.Users.Calls);
    }

    [Fact]
    public async Task Refused_as_deleting_the_account_is_for_a_demo_account_and_for_a_user_who_holds_more()
    {
        var demo = Fakes([RoleNames.Officer], active: false);
        demo.Users.Demo = true;
        await Assert.ThrowsAsync<DemoAccountRefusedException>(() => Delete(demo));

        var more = Fakes([RoleNames.InvestigationsSupervisor], active: false);
        more.Permissions.Set(North, RoleNames.Admin, RolePermissions.For(RoleNames.Admin).Where(p => p != Permissions.CaseSupervise).ToArray());
        Assert.Equal(UserRoleAssignmentRule.HoldsMoreTemplates, (await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Delete(more))).Message);
        Assert.Empty(demo.Users.Calls.Concat(more.Users.Calls));
    }
}
