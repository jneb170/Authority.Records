using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Tests.Users;

namespace Modules.Records.Application.Tests.Roles;

/// <summary>
/// The last-administrator rule over time (roadmap 1.3R, R14): what counts as an administrator of an agency on a day, that a change
/// which leaves a later day with none is refused naming the first, and that a day with none already is nobody's doing. The paths that
/// ask it are <c>LastAdministratorApiTests</c>'; the turn it takes across instances is <c>PostgresAccessChangeLockTests</c>'.
/// </summary>
public sealed class LastAdministratorRuleTests
{
    private static readonly Guid North = Guid.Parse("40000000-0000-0000-0000-000000000001");
    private static readonly Guid South = Guid.Parse("40000000-0000-0000-0000-000000000002");
    private static readonly Guid Avery = Guid.Parse("50000000-0000-0000-0000-000000000001");
    private static readonly Guid Blake = Guid.Parse("50000000-0000-0000-0000-000000000002");
    private static readonly Guid Casey = Guid.Parse("50000000-0000-0000-0000-000000000003");
    private const string Desk = "custom-desk12345678";

    private readonly UserAdministrationFakes _f = new(Avery);

    public LastAdministratorRuleTests()
    {
        _f.AgencyNames.Names[North] = "North Agency";
        _f.AgencyNames.Names[South] = "South Agency";
        // A role of North's own that administers it, as Admin does.
        _f.Permissions.Set(North, Desk, Permissions.AdminUsers, Permissions.AdminRoles, Permissions.ConfigRead);
    }

    private DateOnly Today => _f.Days.Today;

    private AssignedRole For(string role, int from, int? to = null, Guid? agency = null) =>
        new(agency ?? North, role, Today.AddDays(from), to is { } last ? Today.AddDays(last) : null);

    /// <summary>An account of North with these standing roles and assignments.</summary>
    private UserRoleAccount Person(Guid id, string[] standing, params AssignedRole[] assigned) =>
        _f.Roles.Accounts[id] = _f.Account(id, standing, [North]) with { Assignments = assigned };

    private Task Change(UserRoleAccount before, UserRoleAccount? after) => _f.Administrators().ThrowIfLeftWithoutAsync(before, after, default);

    private async Task<LastAdministratorRefusedException> RefusedFrom(int day, UserRoleAccount before, UserRoleAccount? after)
    {
        var refused = await Assert.ThrowsAsync<LastAdministratorRefusedException>(() => Change(before, after));
        Assert.Equal(day, refused.Date.DayNumber - Today.DayNumber);
        return refused;
    }

    private static UserRoleAccount Without(UserRoleAccount account) => account with { Roles = [], Assignments = [] };

    [Fact]
    public async Task Nobody_else_is_an_administrator_so_the_last_one_stays_whichever_way_they_would_go()
    {
        var last = Person(Avery, [RoleNames.Admin]);
        Person(Blake, [RoleNames.Officer]);

        foreach (var after in new[] { Without(last), last with { IsActive = false }, last with { Agencies = [South], HomeAgencyId = South }, null })
        {
            var refused = await RefusedFrom(0, last, after);
            Assert.StartsWith("North Agency would be left with no administrator: an active user of the agency, with a home agency, ", refused.Message);
            Assert.EndsWith("Make another user an administrator there first.", refused.Message);
        }
        // Whatever leaves them one is no matter: another role, a different name, one agency more.
        await Change(last, last with { Roles = [RoleNames.Admin, RoleNames.Officer], Agencies = [North, South] });
        await Change(last, last with { Roles = [], Assignments = [For(Desk, 0)] });
    }

    [Fact]
    public async Task One_who_is_an_administrator_until_a_date_stands_in_until_that_date_alone()
    {
        var last = Person(Avery, [RoleNames.Admin]);
        Person(Blake, [], For(RoleNames.Admin, 0, 9));

        var refused = await RefusedFrom(10, last, Without(last));
        Assert.StartsWith($"North Agency (from {Today.AddDays(10):yyyy-MM-dd}) would be left with no administrator", refused.Message);
        Assert.EndsWith("Make another user an administrator there first, for those days too.", refused.Message);

        // Until the day they start, nobody does.
        Person(Blake, [], For(RoleNames.Admin, 1));
        Assert.DoesNotContain("(from", (await RefusedFrom(0, last, Without(last))).Message);

        // From today for good, they do.
        Person(Blake, [], For(RoleNames.Admin, 0));
        await Change(last, Without(last));
        await Change(last, null);
    }

    [Fact]
    public async Task Several_who_follow_one_another_do_and_a_day_between_them_does_not()
    {
        var last = Person(Avery, [RoleNames.Admin]);
        Person(Blake, [], For(RoleNames.Admin, -3, 5));
        Person(Casey, [], For(Desk, 6));
        await Change(last, null);

        Person(Casey, [], For(Desk, 7));
        await RefusedFrom(6, last, null);
    }

    [Fact]
    public async Task A_day_that_has_no_administrator_already_is_not_the_changes_doing()
    {
        // A new agency's first administrator may be given for a time; what ends by its date asks nothing.
        var first = Person(Avery, [], For(RoleNames.Admin, 0, 10));
        Person(Blake, [RoleNames.Officer]);

        await Change(first with { Assignments = [] }, first);
        await Change(_f.Roles.Accounts[Blake], null);

        // To end it sooner leaves the days in between, and to end it on its last day none.
        await RefusedFrom(5, first, first with { Assignments = [For(RoleNames.Admin, 0, 4)] });
        await Change(first, first with { Assignments = [For(RoleNames.Admin, 0, 10)] });
    }

    [Fact]
    public async Task An_account_that_cannot_sign_in_or_only_Super_manages_is_no_administrator_of_the_agency()
    {
        var last = Person(Avery, [RoleNames.Admin]);
        _f.Account(Blake, [RoleNames.Admin], [North], active: false);
        _f.Account(Casey, [RoleNames.Admin], [North], home: Guid.Empty);
        await RefusedFrom(0, last, null);

        // Nor does a Super user, who works in no agency, whatever else they hold; and so the last one is not made one either.
        Person(Casey, [RoleNames.Admin, RoleNames.Super]);
        await RefusedFrom(0, last, null);
        await RefusedFrom(0, last, last with { Roles = [RoleNames.Admin, RoleNames.Super] });

        // Nor does one who holds only one of the two.
        _f.Permissions.Set(North, Desk, Permissions.AdminUsers, Permissions.ConfigRead);
        Person(Blake, [], For(Desk, 0));
        await RefusedFrom(0, last, null);

        // By two roles is as good as by one.
        _f.Permissions.Set(North, RoleNames.Records, Permissions.AdminRoles, Permissions.ConfigRead);
        Person(Blake, [RoleNames.Records], For(Desk, 0));
        await Change(last, null);
    }

    [Fact]
    public async Task Each_agency_of_the_person_is_asked_and_the_refusal_names_every_one_and_the_first_day()
    {
        var last = _f.Account(Avery, [RoleNames.Admin], [North, South], home: North);
        _f.Roles.Accounts[Blake] = _f.Account(Blake, [], [North, South], home: South) with { Assignments = [For(RoleNames.Admin, 0, 4), For(RoleNames.Admin, 0, agency: South)] };

        // South keeps one for good, so only North is left without, from the fifth day.
        Assert.DoesNotContain("South", (await RefusedFrom(5, last, null)).Message);

        _f.Roles.Accounts[Blake] = _f.Roles.Accounts[Blake] with { Assignments = [For(RoleNames.Admin, 0, 4), For(RoleNames.Admin, 0, 2, South)] };
        var refused = await RefusedFrom(3, last, null);
        Assert.Contains($"North Agency (from {Today.AddDays(5):yyyy-MM-dd}), South Agency (from {Today.AddDays(3):yyyy-MM-dd})", refused.Message);
    }

    [Fact]
    public async Task A_role_that_loses_what_an_administrator_needs_is_refused_from_the_day_only_it_would_make_one()
    {
        var before = _f.Permissions.For(North, Desk);
        Dictionary<string, RolePermissionChange> Losing(string permission) =>
            new() { [Desk] = new(before, before.Where(p => p != permission).ToHashSet(StringComparer.Ordinal)) };
        Task Save(Dictionary<string, RolePermissionChange> changes) => _f.Administrators().ThrowIfRoleChangesLeaveWithoutAsync(North, changes, default);

        // Nobody holds it for a day on which nobody else is one.
        Person(Avery, [RoleNames.Admin]);
        Person(Blake, [], For(Desk, 0));
        await Save(Losing(Permissions.AdminRoles));

        // Avery is one until the seventh day alone.
        Person(Avery, [], For(RoleNames.Admin, 0, 6));
        foreach (var needed in new[] { Permissions.AdminUsers, Permissions.AdminRoles, Permissions.ConfigRead })
            Assert.Equal(Today.AddDays(7), (await Assert.ThrowsAsync<LastAdministratorRefusedException>(() => Save(Losing(needed)))).Date);

        // Another role that gains it in the same save makes up for it.
        var records = _f.Permissions.For(North, RoleNames.Records);
        Person(Casey, [RoleNames.Records]);
        await Save(new(Losing(Permissions.AdminRoles))
        {
            [RoleNames.Records] = new(records, records.Concat(before).ToHashSet(StringComparer.Ordinal)),
        });
    }

    [Fact]
    public async Task The_turn_is_taken_in_every_agency_of_the_person_as_they_are_once_it_is_had()
    {
        var turns = _f.Turns;
        turns.Shared = true;
        _f.Account(Blake, [RoleNames.Admin], [North]);
        turns.Before = () => _f.Account(Blake, [RoleNames.Admin], [North, South]);

        await using (await _f.Administrators().EnterForUserAsync(Blake, [], default))
        {
            // Another instance added South meanwhile, so the turn was given back and taken in both.
            Assert.Equal(2, turns.Taken.Count);
            Assert.Equal([North], turns.Taken[0]);
            Assert.Equal([North, South], turns.Taken[1].Order());
            Assert.Equal(1, turns.Held);
            // What the roles grant is read again too: another instance may have changed it.
            Assert.Equal([North, South], _f.Permissions.Invalidated.Order());
        }
        Assert.Equal(0, turns.Held);

        // A turn that fails is let go of, within the process too.
        turns.Before = () => throw new InvalidOperationException("The store is down.");
        await Assert.ThrowsAsync<InvalidOperationException>(() => _f.Administrators().EnterAsync(North, default));
        turns.Before = null;
        await (await _f.Administrators().EnterAsync(North, default)).DisposeAsync();
        Assert.Equal(0, turns.Held);
    }

    [Fact]
    public async Task Somebody_of_no_agency_waits_for_a_turn_too_so_an_agency_added_meanwhile_is_seen()
    {
        var turns = _f.Turns;
        turns.Shared = true;
        _f.Account(Blake, [RoleNames.Admin], []);
        turns.Before = () => _f.Account(Blake, [RoleNames.Admin], [North]);

        await using (await _f.Administrators().EnterForUserAsync(Blake, [], default))
        {
            Assert.Equal(2, turns.Taken.Count);
            Assert.Equal([Guid.Empty], turns.Taken[0]);
            Assert.Equal([North], turns.Taken[1]);
        }
        Assert.Equal(0, turns.Held);
    }

    [Fact]
    public async Task A_turn_not_had_in_time_is_a_refusal_whose_message_is_shown()
    {
        _f.Turns.Before = () => throw new TimeoutException("Of the store.");

        var refused = await Assert.ThrowsAsync<AccessChangeBusyException>(() => _f.Administrators().EnterAsync(North, default));

        Assert.Contains("Nothing was changed. Try again in a moment.", refused.Message);
        // What the API answers with the message, and the audit log keeps as a refusal, is what the application's own code throws.
        Assert.True(RequestExceptionClassifier.IsOurs(refused));
        Assert.Equal(AuditOutcomes.Rejected, RequestExceptionClassifier.Classify(refused));
        _f.Turns.Before = null;
        await (await _f.Administrators().EnterAsync(North, default)).DisposeAsync();
    }
}
