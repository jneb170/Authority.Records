using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Narratives.Templates;
using Modules.Records.Application.Users;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Tests.Users;

/// <summary>
/// Roadmap 3.11 PR 13c: Super lists and deletes, unread, the narrative templates of somebody who was a jurisdiction administrator, and
/// nobody else's. An agency's people stay with its administrator (<see cref="DepartedNarrativeTemplateTests"/>); what is deleted is
/// tested on a database in <c>NarrativeTemplateLayersTests</c>, and over HTTP in <c>FormerAdministratorApiTests</c>.
/// </summary>
public sealed class FormerAdministratorTemplateTests
{
    private static readonly Guid Super = Guid.Parse("40000000-0000-0000-0000-000000000001");
    private static readonly Guid Person = Guid.Parse("40000000-0000-0000-0000-000000000002");
    private static readonly Guid Other = Guid.Parse("40000000-0000-0000-0000-000000000003");
    private static readonly Guid North = Guid.Parse("40000000-0000-0000-0000-00000000000a");

    private static UserAdministrationFakes Fakes(string[] roles, bool active = true, Guid[]? memberOf = null, Guid? home = null)
    {
        var f = new UserAdministrationFakes(Super);
        f.Account(Person, roles, memberOf ?? [], active, home ?? Guid.Empty);
        return f;
    }

    private static async Task<IReadOnlyList<FormerAdministratorTemplatesDto>> List(UserAdministrationFakes f) =>
        await new GetFormerAdministratorTemplatesHandler(f.Roles, f.Permissions, f.Days, f.Templates).Handle(new GetFormerAdministratorTemplatesQuery(), default);

    private static Task Delete(UserAdministrationFakes f) =>
        new DeleteFormerAdministratorTemplatesHandler(f.Roles, f.Permissions, f.Days, f.Templates)
            .Handle(new DeleteFormerAdministratorTemplatesCommand(Person), default);

    [Theory]
    [InlineData(null, true)] // Super took the role away
    [InlineData(RoleNames.Admin, false)] // the account is closed
    [InlineData(RoleNames.Auditor, true)] // a role that writes no reports
    public async Task Those_of_somebody_who_left_are_listed_and_deleted(string? role, bool active)
    {
        // A member of an agency they set up, as a jurisdiction administrator is: still nobody but Super manages them.
        foreach (var memberOf in new Guid[][] { [], [North] })
        {
            var f = Fakes(role is null ? [] : [role], active, memberOf);

            var listed = Assert.Single(await List(f));
            Assert.Equal((Person, "Test County", 3), (listed.UserId, listed.Jurisdiction, listed.Count));
            await Delete(f);
            Assert.Equal(["DeleteTemplates"], f.Users.Calls);
        }
    }

    [Fact]
    public async Task Those_of_a_jurisdiction_administrator_are_theirs_even_when_their_agencys_administrators_write_no_reports()
    {
        foreach (var memberOf in new Guid[][] { [], [North] })
        {
            var f = Fakes([RoleNames.Admin], memberOf: memberOf);
            f.Permissions.Set(North, RoleNames.Admin, Permissions.PicklistRead);

            Assert.Empty(await List(f));
            Assert.Equal("narrative-template.still-writes", (await Assert.ThrowsAsync<DomainException>(() => Delete(f))).Code);
            Assert.Empty(f.Users.Calls);
        }
    }

    [Fact]
    public async Task Somebody_with_a_home_agency_and_somebody_unknown_are_not_there()
    {
        foreach (var f in new[] { Fakes([RoleNames.Officer], active: false, memberOf: [North], home: North), new UserAdministrationFakes(Super) })
        {
            Assert.Empty(await List(f));
            Assert.Equal(UserAccountRefusals.NotFoundMessage, (await Assert.ThrowsAsync<InvalidOperationException>(() => Delete(f))).Message);
            Assert.Empty(f.Users.Calls);
        }
    }

    [Fact]
    public async Task Somebody_who_left_none_is_not_listed()
    {
        var f = Fakes([]);
        f.Account(Other, [], [], home: Guid.Empty);
        f.Users.WithoutTemplates.Add(Person);
        Assert.Equal([Other], (await List(f)).Select(p => p.UserId));
    }

    [Fact]
    public void A_delete_names_a_person() =>
        Assert.False(new DeleteFormerAdministratorTemplatesValidator().Validate(new DeleteFormerAdministratorTemplatesCommand(Guid.Empty)).IsValid);
}
