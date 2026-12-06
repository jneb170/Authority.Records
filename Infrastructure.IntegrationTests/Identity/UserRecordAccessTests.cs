using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Shared.Infrastructure;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Another user's access to an agency's records, read from the real Identity tables (roadmap 1.3, PR 4c): what decides
/// whether the holder of a record's lock may still see it once a restriction is applied.
/// </summary>
public sealed class UserRecordAccessTests : IDisposable
{
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid OtherAgency = Guid.NewGuid();

    private readonly EditableRoles _roles = new();
    private readonly UnitOrganization _organization = new();
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;

    public UserRecordAccessTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddHttpContextAccessor();
        services.AddDbContext<AuthDbContext>(o => o.UseSqlite(_connection));
        services.AddRecordsIdentity();
        services.AddSingleton<IAgencyRolePermissions>(_roles);
        services.AddSingleton<IUserOrganization>(_organization);
        services.AddScoped<IUserRecordAccess, UserRecordAccess>();
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.EnsureCreated();
    }

    private async Task<RecordAccess> AccessAsync(Guid userId, Guid agencyId)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IUserRecordAccess>().ForAsync(agencyId, userId);
    }

    [Fact]
    public async Task A_user_of_the_agency_gets_what_their_roles_hold_there()
    {
        var officer = await CreateUserAsync(RoleNames.Officer, Agency);
        var supervisor = await CreateUserAsync(RoleNames.Supervisor, Agency);

        var officers = await AccessAsync(officer, Agency);
        Assert.True(officers.CanReadIncidents);
        Assert.Equal(RecordRestrictions.None, officers.Qualifies);
        Assert.Equal(officer, officers.UserId);

        var supervisors = await AccessAsync(supervisor, Agency);
        Assert.True(supervisors.Qualifies.HasFlag(RecordRestrictions.Juvenile));
        Assert.True(supervisors.Qualifies.HasFlag(RecordRestrictions.Sensitive));
    }

    [Fact]
    public async Task A_member_of_the_agency_through_a_membership_counts_and_a_user_of_another_agency_does_not()
    {
        var member = await CreateUserAsync(RoleNames.Officer, OtherAgency, memberOf: Agency);
        var outsider = await CreateUserAsync(RoleNames.Supervisor, OtherAgency);

        Assert.True((await AccessAsync(member, Agency)).CanReadIncidents);
        var refused = await AccessAsync(outsider, Agency);
        Assert.False(refused.CanReadIncidents);
        Assert.Equal(RecordRestrictions.None, refused.Qualifies);
    }

    [Fact]
    public async Task An_inactive_or_unknown_user_sees_nothing()
    {
        var inactive = await CreateUserAsync(RoleNames.Supervisor, Agency, active: false);

        Assert.False((await AccessAsync(inactive, Agency)).CanReadIncidents);
        Assert.False((await AccessAsync(Guid.NewGuid(), Agency)).CanReadIncidents);
        Assert.False((await AccessAsync(inactive, Guid.Empty)).CanReadIncidents);
    }

    [Fact]
    public async Task A_role_the_agency_edited_decides_what_the_user_holds_there_and_other_agencies_keep_the_defaults()
    {
        var officer = await CreateUserAsync(RoleNames.Officer, Agency);
        var elsewhere = await CreateUserAsync(RoleNames.Officer, OtherAgency);
        // This agency's Officer role lost incident.read and gained the right to see juvenile records.
        _roles.Edit(Agency, RoleNames.Officer,
            RolePermissions.For(RoleNames.Officer).Where(p => p != Permissions.IncidentRead).Append(Permissions.RestrictedJuvenile).ToHashSet(StringComparer.Ordinal));

        var edited = await AccessAsync(officer, Agency);
        Assert.False(edited.CanReadIncidents);
        Assert.True(edited.Qualifies.HasFlag(RecordRestrictions.Juvenile));
        Assert.False(edited.Qualifies.HasFlag(RecordRestrictions.Sensitive));

        var untouched = await AccessAsync(elsewhere, OtherAgency);
        Assert.True(untouched.CanReadIncidents);
        Assert.Equal(RecordRestrictions.None, untouched.Qualifies);
    }

    [Fact]
    public async Task A_user_in_a_unit_gets_their_units_for_a_read_held_at_unit_scope_and_none_when_the_agency_does_not_scope_by_unit()
    {
        var officer = await CreateUserAsync(RoleNames.Officer, Agency);
        var unit = Guid.NewGuid();
        var below = Guid.NewGuid();
        _organization.Place(officer, [unit], [unit, below]);
        _roles.ScopeAt(PermissionScope.Unit);

        // The agency does not scope by unit yet (D8): the units are not read, and the read stays agency-wide.
        var unscoped = await AccessAsync(officer, Agency);
        Assert.Empty(unscoped.UnitSubtree);
        Assert.True(unscoped.ReadsAgencyWide);

        _organization.ScopeByUnit = true;
        var scoped = await AccessAsync(officer, Agency);
        Assert.Equal(new[] { unit, below }.Order(), scoped.UnitSubtree.Order());
        Assert.Equal(PermissionScope.Unit, scoped.ReadScopeOf(RestrictableRecordTypes.Incident));
        Assert.False(scoped.ReadsAgencyWide);
        Assert.True(scoped.UsesUnitScopes);
    }

    private async Task<Guid> CreateUserAsync(string role, Guid agencyId, bool active = true, Guid? memberOf = null)
    {
        using var scope = _provider.CreateScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        if (!await roles.RoleExistsAsync(role))
            await roles.CreateAsync(new IdentityRole(role));

        var email = $"{Guid.NewGuid():N}@example.com";
        var user = new ApplicationUser
        {
            UserName = email, Email = email, FirstName = "Pat", LastName = "Lee", IsActive = active, AgencyId = agencyId,
        };
        var created = await users.CreateAsync(user);
        Assert.True(created.Succeeded, string.Join("; ", created.Errors.Select(e => e.Description)));
        await users.AddToRoleAsync(user, role);
        if (memberOf is { } membership)
        {
            var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            db.UserAgencies.Add(ApplicationUserAgency.Create(user.Id, membership));
            await db.SaveChangesAsync();
        }
        return Guid.Parse(user.Id);
    }

    /// <summary>Every role holds its defaults, except where a test edits one in an agency; a test may hold reads at a scope.</summary>
    private sealed class EditableRoles : IAgencyRolePermissions
    {
        private readonly Dictionary<(Guid, string), IReadOnlySet<string>> _edited = [];
        private PermissionScope? _scope;

        public void Edit(Guid agencyId, string role, IReadOnlySet<string> permissions) => _edited[(agencyId, role)] = permissions;

        public void ScopeAt(PermissionScope scope) => _scope = scope;

        public IReadOnlySet<string> For(Guid agencyId, string role) =>
            _edited.TryGetValue((agencyId, role), out var edited) ? edited : RolePermissions.For(role);

        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) =>
            RoleNames.All.Where(isInRole).Any(role => For(agencyId, role).Contains(permission));

        public PermissionScope? ScopeOf(Guid agencyId, Guid userId, string permission, Func<string, bool> isInRole) =>
            IsGranted(agencyId, permission, isInRole) ? _scope ?? PermissionScope.Agency : null;

        public void Invalidate(Guid agencyId) { }
    }

    private sealed class UnitOrganization : IUserOrganization
    {
        private readonly Dictionary<Guid, UserOrganization> _placed = [];

        public bool ScopeByUnit { get; set; }

        public void Place(Guid userId, Guid[] units, Guid[] subtree) =>
            _placed[userId] = new UserOrganization(Agency, userId, DateOnly.MinValue, null,
                new HashSet<Guid>(units), new HashSet<Guid>(), new HashSet<Guid>(subtree), new HashSet<Guid>(), new HashSet<Guid>(subtree),
                new HashSet<Guid>(units));

        public UserOrganization For(Guid agencyId, Guid userId) => For(agencyId, userId, DateOnly.MinValue);

        public UserOrganization For(Guid agencyId, Guid userId, DateOnly on) =>
            _placed.TryGetValue(userId, out var placed) ? placed : UserOrganization.Unassigned(agencyId, userId, on);

        public bool ScopesByUnit(Guid agencyId) => ScopeByUnit;
        public DateOnly TodayIn(Guid agencyId) => DateOnly.MinValue;
        public void Invalidate(Guid agencyId) { }
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }
}
