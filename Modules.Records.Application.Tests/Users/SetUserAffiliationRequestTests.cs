using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Users;
using Modules.Records.Application.Users.Commands.SetUserAffiliation;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Tests.Users;

/// <summary>
/// Roadmap 1.3R PR 5c (R27): <see cref="SetUserAffiliationCommand"/> takes the turn the saves of an account take, which the API's tests
/// can't hold still. Who may mark whom is <c>RoleAssignmentApiTests</c>', against the real host.
/// </summary>
public sealed class SetUserAffiliationRequestTests
{
    private static readonly Guid North = Guid.Parse("40000000-0000-0000-0000-000000000001");
    private static readonly Guid South = Guid.Parse("40000000-0000-0000-0000-000000000002");
    private static readonly Guid Caller = Guid.Parse("50000000-0000-0000-0000-000000000001");
    private static readonly Guid Target = Guid.Parse("50000000-0000-0000-0000-000000000002");

    private readonly UserAdministrationFakes _f = new(Caller);
    private readonly Markers _said = new();

    public SetUserAffiliationRequestTests()
    {
        _f.Account(Caller, [RoleNames.Admin], [North]);
        _f.Account(Target, [RoleNames.Officer], [North, South]);
        _f.Users.Manageable = new ManagedUserDto(Target, "target@agency.example", "Tara", "Get", "Tara Get", true, North, [RoleNames.Officer], [], false, true);
    }

    [Fact]
    public async Task Nobody_is_marked_in_an_agency_they_are_being_taken_out_of()
    {
        Task marking;
        using (await LastAdministratorRule.SerializeAsync(default))
        {
            // Every port here answers at once, so a handler that did not wait would have found and marked them already.
            marking = MarkAsync();
            Assert.False(marking.IsCompleted);
            _f.Account(Target, [RoleNames.Officer], [South]);
        }

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => marking.WaitAsync(TimeSpan.FromMinutes(1)));
        Assert.Equal(UserAccountRefusals.NotFound().Message, refused.Message);
        Assert.Empty(_said.Set);
    }

    [Fact]
    public async Task A_marker_is_set_in_the_turn_of_the_agency_the_caller_works_in()
    {
        _f.Turns.Shared = true;
        _said.OnSet = () => Assert.Equal(1, _f.Turns.Held);

        await MarkAsync();

        Assert.Equal([(North, Target, UserAffiliation.Agency)], _said.Set);
        Assert.Equal([North], Assert.Single(_f.Turns.Taken));
        Assert.Equal(0, _f.Turns.Held);
    }

    private Task MarkAsync()
    {
        var tenant = new InNorth();
        // Finding the person reads their account alone: nothing else of the role requests is used.
        var people = new RoleAssignmentRequests(
            null!, tenant, _f.Users, _f.Roles, null!, _f.Assignment(), _f.Administrators(), _f.Permissions, null!, _f.Days);
        return new SetUserAffiliationHandler(tenant, people, _f.Users, _f.Assignment(), _f.Administrators(), _said)
            .Handle(new SetUserAffiliationCommand(Target, UserAffiliation.Agency), default);
    }

    private sealed class InNorth : ITenantProvider
    {
        public Guid GetJurisdictionId() => UserAdministrationFakes.Jurisdiction;
        public Guid GetAgencyId() => North;
        public Guid GetUserId() => Caller;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class Markers : IUserAffiliations
    {
        public List<(Guid AgencyId, Guid UserId, UserAffiliation? Affiliation)> Set { get; } = [];
        public Action? OnSet { get; set; }

        public Task<UserAffiliation?> GetAsync(Guid agencyId, Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<UserAffiliation?>(null);

        public Task<IReadOnlyDictionary<Guid, UserAffiliation>> GetAllAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<Guid, UserAffiliation>>(new Dictionary<Guid, UserAffiliation>());

        public Task SetAsync(Guid agencyId, Guid userId, UserAffiliation? affiliation, CancellationToken cancellationToken = default)
        {
            OnSet?.Invoke();
            Set.Add((agencyId, userId, affiliation));
            return Task.CompletedTask;
        }
    }
}
