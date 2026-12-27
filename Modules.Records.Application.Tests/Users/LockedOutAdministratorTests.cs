using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Users;
using Modules.Records.Application.Users.Commands.UnlockLockedOutAdministrator;
using Modules.Records.Application.Users.Queries.GetLockedOutAdministrators;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Tests.Users;

/// <summary>
/// Whom a Super user may unlock (roadmap 1.5): an administrator nobody else can unlock now, and nobody else. Who can sign in is read
/// from the accounts in <c>AccountLockoutsTests</c>; the unlock over the real host, with its audit rows, is
/// <c>LockedOutAdministratorHostTests</c>'.
/// </summary>
public sealed class LockedOutAdministratorTests
{
    private static readonly Guid Super = Guid.Parse("40000000-0000-0000-0000-000000000001");
    private static readonly Guid Avery = Guid.Parse("40000000-0000-0000-0000-000000000002");
    private static readonly Guid Blake = Guid.Parse("40000000-0000-0000-0000-000000000003");
    private static readonly Guid Casey = Guid.Parse("40000000-0000-0000-0000-000000000004");
    private static readonly Guid North = Guid.Parse("40000000-0000-0000-0000-00000000000a");
    private static readonly Guid South = Guid.Parse("40000000-0000-0000-0000-00000000000b");
    private const string Desk = "custom-desk12345678";

    private readonly UserAdministrationFakes _f = new(Super);

    public LockedOutAdministratorTests()
    {
        _f.AgencyNames.Names[North] = "North Agency";
        _f.AgencyNames.Names[South] = "South Agency";
        // Avery is locked out in every test, and administers North unless a test says otherwise.
        _f.Account(Avery, [RoleNames.Admin], [North]);
        _f.SignIns.Locked.Add(Avery);
    }

    private async Task<IReadOnlyList<LockedOutAdministratorDto>> List() =>
        await new GetLockedOutAdministratorsHandler(_f.SignIns, _f.Roles, _f.Unlocks(), _f.AgencyNames)
            .Handle(new GetLockedOutAdministratorsQuery(UserAdministrationFakes.Jurisdiction), default);

    private Task Unlock(Guid? person = null) =>
        new UnlockLockedOutAdministratorHandler(_f.Roles, _f.Unlocks(), _f.SignIns, _f.Users)
            .Handle(new UnlockLockedOutAdministratorCommand(person ?? Avery), default);

    private async Task AssertUnlocks()
    {
        Assert.True(Assert.Single(await List(), p => p.UserId == Avery).CanUnlock);
        _f.Users.Calls.Clear();
        await Unlock();
        Assert.Equal(["Unlock"], _f.Users.Calls);
    }

    private async Task AssertAnotherCan()
    {
        Assert.False(Assert.Single(await List(), p => p.UserId == Avery).CanUnlock);
        _f.Users.Calls.Clear();
        Assert.Equal("super-unlock.another-administrator", (await Assert.ThrowsAsync<DomainException>(() => Unlock())).Code);
        Assert.Empty(_f.Users.Calls);
    }

    private async Task AssertNotThere(Guid person)
    {
        Assert.DoesNotContain(await List(), p => p.UserId == person);
        _f.Users.Calls.Clear();
        Assert.Equal(UserAccountRefusals.NotFoundMessage, (await Assert.ThrowsAsync<InvalidOperationException>(() => Unlock(person))).Message);
        Assert.Empty(_f.Users.Calls);
    }

    [Fact]
    public async Task An_agencys_only_administrator_is_unlocked_and_nothing_else_of_theirs_is_changed()
    {
        // Neither somebody who manages no users there, nor another agency's administrator, can unlock them.
        _f.Account(Blake, [RoleNames.Supervisor, RoleNames.Command], [North]);
        _f.Account(Casey, [RoleNames.Admin], [South]);

        var listed = Assert.Single(await List());
        Assert.Equal((Avery, true, true), (listed.UserId, listed.HasHomeAgency, listed.CanUnlock));
        Assert.Equal(["North Agency"], listed.Agencies);
        await AssertUnlocks();
        Assert.Empty(_f.Roles.RoleWrites);

        // It is said of one whom the unlock alone does not let in.
        Assert.False(listed.TemporaryPasswordExpired);
        _f.SignIns.Expired.Add(Avery);
        Assert.True(Assert.Single(await List()).TemporaryPasswordExpired);
    }

    [Fact]
    public async Task One_whom_another_administrator_can_unlock_is_left_to_them_until_that_one_cannot_sign_in()
    {
        _f.Account(Blake, [RoleNames.Admin], [North]);
        await AssertAnotherCan();

        // Locked out too: then nobody is left, and either may be unlocked.
        _f.SignIns.Locked.Add(Blake);
        await AssertUnlocks();
        await Unlock(Blake);
        _f.SignIns.Locked.Remove(Blake);

        // Never signed in, and the temporary password has run out.
        _f.SignIns.Expired.Add(Blake);
        await AssertUnlocks();
        _f.SignIns.Expired.Clear();
        await AssertAnotherCan();

        _f.Account(Blake, [RoleNames.Admin], [North], active: false);
        await AssertUnlocks();

        // A Super user works in no agency, so holds nothing there, whatever else the account is.
        _f.Account(Blake, [RoleNames.Admin, RoleNames.Super], [North]);
        await AssertUnlocks();
    }

    [Fact]
    public async Task Whoever_reaches_the_person_on_the_Users_page_counts_as_another()
    {
        // A jurisdiction administrator, a member of each agency they set up.
        _f.Account(Blake, [RoleNames.Admin], [North], home: Guid.Empty);
        await AssertAnotherCan();

        // An administrator of another agency the person is a member of.
        _f.Account(Blake, [RoleNames.Admin], [South]);
        await AssertUnlocks();
        _f.Account(Avery, [RoleNames.Admin], [North, South], home: North);
        await AssertAnotherCan();
        Assert.Equal(["North Agency", "South Agency"], Assert.Single(await List()).Agencies);

        // By any role that manages users there, and by one assigned for today.
        _f.Account(Avery, [RoleNames.Admin], [North]);
        _f.Permissions.Set(North, Desk, Permissions.AdminUsers, Permissions.ConfigRead);
        var today = _f.Days.Today;
        var desk = _f.Account(Blake, [], [North]);
        _f.Roles.Accounts[Blake] = desk with { Assignments = [new(North, Desk, today, today)] };
        await AssertAnotherCan();
        _f.Roles.Accounts[Blake] = desk with { Assignments = [new(North, Desk, today.AddDays(1), null)] };
        await AssertUnlocks();

        // Not a colleague there who manages users only in another agency.
        _f.Permissions.Set(South, Desk, Permissions.AdminUsers, Permissions.ConfigRead);
        _f.Roles.Accounts[Blake] = _f.Account(Blake, [], [North, South]) with { Assignments = [new(South, Desk, today, null)] };
        await AssertUnlocks();
    }

    [Fact]
    public async Task An_administrator_by_a_role_of_the_agencys_own_is_one()
    {
        _f.Permissions.Set(North, Desk, Permissions.AdminUsers, Permissions.ConfigRead);
        var today = _f.Days.Today;
        _f.Roles.Accounts[Avery] = _f.Account(Avery, [], [North]) with { Assignments = [new(North, Desk, today.AddDays(-3), null)] };
        await AssertUnlocks();

        // Yesterday's administrator is none.
        _f.Roles.Accounts[Avery] = _f.Roles.Accounts[Avery] with { Assignments = [new(North, Desk, today.AddDays(-3), today.AddDays(-1))] };
        await AssertNotThere(Avery);
    }

    [Theory]
    [InlineData(false)] // has set up no agency yet
    [InlineData(true)]
    public async Task A_jurisdiction_administrator_is_unlocked_since_only_Super_manages_them(bool member)
    {
        _f.Account(Avery, [RoleNames.Admin], member ? [North] : [], home: Guid.Empty);
        // Not even by the administrator of an agency they set up, nor by another jurisdiction administrator.
        _f.Account(Blake, [RoleNames.Admin], [North]);
        _f.Account(Casey, [RoleNames.Admin], [North], home: Guid.Empty);

        await AssertUnlocks();
        Assert.False(Assert.Single(await List()).HasHomeAgency);
    }

    [Fact]
    public async Task Nobody_else_is_there_to_unlock()
    {
        // An officer waits for their administrator, even while that one is locked out; and Super for whoever runs the server.
        _f.Account(Blake, [RoleNames.Officer], [North]);
        _f.Account(Casey, [RoleNames.Super, RoleNames.Admin], [], home: Guid.Empty);
        _f.SignIns.Locked.UnionWith([Blake, Casey]);

        await AssertNotThere(Blake);
        await AssertNotThere(Casey);
        await AssertNotThere(Guid.Parse("40000000-0000-0000-0000-0000000000ff"));

        // Somebody with no home agency who is no administrator any more.
        _f.Account(Blake, [], [North], home: Guid.Empty);
        await AssertNotThere(Blake);
        Assert.Equal([Avery], (await List()).Select(p => p.UserId));
    }

    [Fact]
    public async Task An_administrator_who_is_not_locked_out_is_refused()
    {
        _f.SignIns.Locked.Clear();

        Assert.Empty(await List());
        Assert.Equal("super-unlock.not-locked", (await Assert.ThrowsAsync<DomainException>(() => Unlock())).Code);

        // Nor is anybody sent to a colleague who could have done it: they may have.
        _f.Account(Blake, [RoleNames.Admin], [North]);
        Assert.Equal("super-unlock.not-locked", (await Assert.ThrowsAsync<DomainException>(() => Unlock())).Code);
        Assert.Empty(_f.Users.Calls);
    }

    [Theory]
    [InlineData(true)] // by another Super user, at that moment
    [InlineData(false)]
    public async Task An_unlock_whose_save_was_refused_says_whether_somebody_else_did_it(bool unlockedMeanwhile)
    {
        _f.Users.OnUnlock = () =>
        {
            if (unlockedMeanwhile)
                _f.SignIns.Locked.Clear();
            return [new UserAccountRefusal("ConcurrencyFailure", "Optimistic concurrency failure, object has been modified.")];
        };

        if (unlockedMeanwhile)
            Assert.Equal("super-unlock.not-locked", (await Assert.ThrowsAsync<DomainException>(() => Unlock())).Code);
        else
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => Unlock());
    }

    [Fact]
    public async Task Everybody_who_is_locked_out_is_read_together()
    {
        // A whole agency can be locked out on purpose.
        for (var officer = 1; officer <= 30; officer++)
        {
            var id = Guid.Parse($"40000000-0000-0000-0001-{officer:D12}");
            _f.Account(id, [RoleNames.Officer], [North]);
            _f.SignIns.Locked.Add(id);
        }

        Assert.Equal([Avery], (await List()).Select(p => p.UserId));
        Assert.Equal(1, _f.Roles.ReadsTogether);
    }

    [Fact]
    public void Each_request_names_what_it_is_about()
    {
        Assert.False(new UnlockLockedOutAdministratorValidator().Validate(new UnlockLockedOutAdministratorCommand(Guid.Empty)).IsValid);
        Assert.False(new GetLockedOutAdministratorsValidator().Validate(new GetLockedOutAdministratorsQuery(Guid.Empty)).IsValid);
    }
}
