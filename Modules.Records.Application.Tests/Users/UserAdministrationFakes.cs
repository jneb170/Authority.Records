using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Narratives.Templates;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Tests.Roles;
using Modules.Records.Application.Users;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Tests.Users;

/// <summary>
/// The ports of user administration as the requests under <c>Users/</c> and <c>SetUserRolesCommand</c> see them (roadmap 1.3
/// PR 7b), each answering as told and recording what was asked of it, so a test sees the order of the checks and that a
/// refusal wrote nothing.
/// </summary>
internal sealed class UserAdministrationFakes
{
    public static readonly Guid Jurisdiction = Guid.Parse("10000000-0000-0000-0000-000000000001");

    public UserAdministrationFakes(Guid callerId) => Tenant = new FixedTenant(callerId);

    public FixedTenant Tenant { get; }
    public Port Users { get; } = new();
    public Store Roles { get; } = new();
    public PerAgencyRoles Permissions { get; } = new();
    public Agencies AgencyNames { get; } = new();
    public AgencyDays Days { get; } = new();
    public Writer Audit { get; } = new();
    public Lockouts SignIns { get; } = new();

    /// <summary>What a person kept for themselves; its deletion is noted among <see cref="Users"/>' calls, so a test sees the order.</summary>
    public OwnTemplates Templates => new(Users);

    /// <summary>
    /// Each agency's mode of <see cref="SeparationRules.UserAdminRestricted"/> (Warn, the default, unless a test sets one) and
    /// its pairs, which <see cref="Separation"/> checks with the real rules.
    /// </summary>
    public Dictionary<Guid, string> RestrictedModes { get; } = [];
    public Dictionary<Guid, List<(string First, string Second, string Mode)>> Pairs { get; } = [];

    /// <summary>The separation checks of roadmap 1.3 PR 7c over <see cref="RestrictedModes"/> and <see cref="Pairs"/>.</summary>
    public ISeparationOfDuties Separation() => new SeparationOfDuties(Permissions, Roles, Days, (agencyId, _) =>
    {
        List<ConflictRule> rules = [SeparationRules.UserAdminRestrictedIn(RestrictedModes.GetValueOrDefault(agencyId, "Warn"))];
        rules.AddRange(Pairs.GetValueOrDefault(agencyId, []).Select((p, i) => new ConflictRule(
            $"pair-{i}", $"{p.First} and {p.Second}", new HashSet<string>([p.First]), new HashSet<string>([p.Second]), p.Mode, Guid.Empty)));
        return Task.FromResult(new AgencySeparation(agencyId, rules));
    });

    public UserRoleAssignment Assignment() =>
        new(Roles, Users, Permissions, Days, Tenant, Audit, SystemAuditOrigin.Instance, Separation(), NullLogger<UserRoleAssignment>.Instance);

    /// <summary>Accounts made and given their roles over the same ports (roadmap 1.5 PR 9).</summary>
    public UserAccountOpening Opening() => new(Users, Roles, Assignment());

    /// <summary>The last-administrator rule (1.3R, R14) over the same accounts, roles and days.</summary>
    public LastAdministratorRule Administrators() => new(Roles, Permissions, Days, AgencyNames, Turns);

    /// <summary>Whom a Super user may unlock (roadmap 1.5), over the same accounts, roles and days, and <see cref="SignIns"/>.</summary>
    public LockedOutAdministratorRule Unlocks() => new(Roles, Permissions, Days, SignIns);

    /// <summary>The agencies each turn to change access was taken in, in order.</summary>
    public AccessTurns Turns { get; } = new();

    /// <summary>An account in the store, with every agency it belongs to; its home agency is the first unless told otherwise.</summary>
    public UserRoleAccount Account(Guid id, string[] roles, Guid[] agencies, bool active = true, Guid? home = null)
    {
        var account = new UserRoleAccount(id, Jurisdiction, home ?? agencies.FirstOrDefault(), active, roles, agencies);
        Roles.Accounts[id] = account;
        return account;
    }

    internal sealed class FixedTenant(Guid userId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => Jurisdiction;
        public Guid GetAgencyId() => Guid.Empty;
        public Guid GetUserId() => userId;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    /// <summary>
    /// The turns to change access, noted for a test: those of one instance of the application alone, or of one that
    /// <see cref="Shared"/> the store with others, whose turns are held and given back.
    /// </summary>
    internal sealed class AccessTurns : IAccessChangeLock
    {
        public List<IReadOnlyCollection<Guid>> Taken { get; } = [];
        public bool Shared { get; set; }
        public int Held { get; private set; }

        /// <summary>What another instance did before this one had its turn.</summary>
        public Action? Before { get; set; }

        public Task<IAsyncDisposable?> TakeAsync(IReadOnlyCollection<Guid> agencies, CancellationToken cancellationToken = default)
        {
            Taken.Add(agencies);
            Before?.Invoke();
            if (!Shared)
                return Task.FromResult<IAsyncDisposable?>(null);
            Held++;
            return Task.FromResult<IAsyncDisposable?>(new Turn(this));
        }

        private sealed class Turn(AccessTurns turns) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                turns.Held--;
                return ValueTask.CompletedTask;
            }
        }
    }

    internal sealed class OwnTemplates(Port users) : IPeoplesOwnTemplates
    {
        public Task<int> CountAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult(3);

        /// <summary>Three each, but for whoever <see cref="Port.WithoutTemplates"/> names.</summary>
        public Task<IReadOnlyDictionary<Guid, int>> CountsAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, int>>(userIds.Where(id => !users.WithoutTemplates.Contains(id)).ToDictionary(id => id, _ => 3));

        public Task DeleteAllAsync(Guid userId, CancellationToken cancellationToken)
        {
            users.Calls.Add("DeleteTemplates");
            return Task.CompletedTask;
        }
    }

    /// <summary>The user administration port, answering as told.</summary>
    internal sealed class Port : IUserAccountAdministration
    {
        public ManagedUserDto? Manageable { get; set; }
        public bool Demo { get; set; }
        public HashSet<Guid> WithoutTemplates { get; } = [];
        public IReadOnlyList<ManagedUserDto> All { get; set; } = [];
        public List<string> Calls { get; } = [];
        public UserAccountChanges? Saved { get; private set; }
        public NewUserAccount? Created { get; private set; }
        public Guid CreatedId { get; set; } = Guid.Parse("20000000-0000-0000-0000-000000000002");
        public Action<Guid>? OnCreate { get; set; }
        public IReadOnlyList<UserAccountRefusal> DeleteRefusals { get; set; } = [];
        public IReadOnlyList<UserAccountRefusal> NewAccountRefusals { get; set; } = [];
        public IReadOnlyList<UserAccountRefusal> CreateRefusals { get; set; } = [];
        public Func<IReadOnlyList<UserAccountRefusal>>? OnUnlock { get; set; }

        public Task<IReadOnlyList<ManagedUserDto>> ListManageableAsync(Guid jurisdictionId) => Task.FromResult(All);
        public Task<ManagedUserDto?> FindManageableAsync(Guid userId) => Task.FromResult(Manageable);
        public Task<IReadOnlyList<string>> GetAssignableRolesAsync() => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<UserAgencyOptionDto>> GetAgencyOptionsAsync(Guid jurisdictionId) => Task.FromResult<IReadOnlyList<UserAgencyOptionDto>>([]);
        public Task<bool> IsProtectedDemoAccountAsync(Guid userId) => Task.FromResult(Demo);

        public Task<IReadOnlyList<UserAccountRefusal>> GetNewAccountRefusalsAsync(string firstName, string lastName, string email) =>
            Task.FromResult(NewAccountRefusals);

        public Task<UserAccountCreation> CreateAsync(NewUserAccount account)
        {
            if (CreateRefusals.Count > 0)
                return Done(new UserAccountCreation(CreateRefusals, null, null), "Create");
            Created = account;
            OnCreate?.Invoke(CreatedId);
            return Done(new UserAccountCreation([], CreatedId, "Harbor-Lantern-Quiet-42"), "Create");
        }

        public Task<IReadOnlyList<UserAccountRefusal>> UpdateAsync(Guid userId, UserAccountChanges changes)
        {
            Saved = changes;
            return Done<IReadOnlyList<UserAccountRefusal>>([], "Update");
        }

        public Task<UserPasswordReset> ResetPasswordAsync(Guid userId) => Done(new UserPasswordReset([], "Harbor-Lantern-Quiet-42"), "ResetPassword");
        public Task<IReadOnlyList<UserAccountRefusal>> UnlockAsync(Guid userId) => Done(OnUnlock?.Invoke() ?? [], "Unlock");
        public Task<IReadOnlyList<UserAccountRefusal>> ResetAuthenticatorAsync(Guid userId) => Done<IReadOnlyList<UserAccountRefusal>>([], "ResetAuthenticator");
        public Task<IReadOnlyList<UserAccountRefusal>> DeleteAsync(Guid userId) => Done(DeleteRefusals, "Delete");

        private Task<T> Done<T>(T answer, string call)
        {
            Calls.Add(call);
            return Task.FromResult(answer);
        }
    }

    /// <summary>The role writer's store: accounts by id, and each role write it was asked for.</summary>
    internal sealed class Store : IUserRoleStore
    {
        public Dictionary<Guid, UserRoleAccount> Accounts { get; } = [];
        public List<(Guid UserId, string[] Removed, string[] Added)> RoleWrites { get; } = [];

        public Task<UserRoleAccount?> FindAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Accounts.GetValueOrDefault(userId));

        /// <summary>How often accounts were read together.</summary>
        public int ReadsTogether { get; private set; }

        public Task<IReadOnlyList<UserRoleAccount>> FindManyAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
        {
            ReadsTogether++;
            return Task.FromResult<IReadOnlyList<UserRoleAccount>>([.. Accounts.Where(a => userIds.Contains(a.Key)).Select(a => a.Value)]);
        }

        public Task<IReadOnlyList<UserRoleAccount>> GetAgencyAccountsAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UserRoleAccount>>(Accounts.Values.Where(a => a.Agencies.Contains(agencyId)).ToList());

        public Task<IReadOnlyList<AccountWithoutHomeAgency>> GetAccountsWithoutHomeAgencyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AccountWithoutHomeAgency>>(Accounts.Values.Where(a => a.HomeAgencyId == Guid.Empty)
                .Select(a => new AccountWithoutHomeAgency(a, $"Person {a.UserId:N}", $"{a.UserId:N}@region.example", "Test County")).ToList());

        public Task<IReadOnlyList<UserAccountRefusal>> SetRolesAsync(
            Guid userId, IReadOnlyCollection<string> remove, IReadOnlyCollection<string> add, CancellationToken cancellationToken = default)
        {
            RoleWrites.Add((userId, remove.ToArray(), add.ToArray()));
            if (Accounts.TryGetValue(userId, out var account))
                Accounts[userId] = account with { Roles = account.Roles.Except(remove).Concat(add).ToList() };
            return Task.FromResult<IReadOnlyList<UserAccountRefusal>>([]);
        }
    }

    /// <summary>
    /// Each agency's roles: the code's defaults unless a test changes one there, and always the permissions a role keeps
    /// whatever the agency chooses (<see cref="RolePermissions.LockedFor"/>: Admin's admin.users, admin.roles and config.read).
    /// </summary>
    internal sealed class PerAgencyRoles : IAgencyRolePermissions
    {
        private readonly Dictionary<(Guid, string), IReadOnlySet<string>> _changed = [];

        public void Set(Guid agencyId, string role, params string[] permissions) =>
            _changed[(agencyId, role)] = permissions.ToHashSet(StringComparer.Ordinal);

        public IReadOnlySet<string> For(Guid agencyId, string role) =>
            _changed.TryGetValue((agencyId, role), out var changed)
                ? changed.Union(RolePermissions.LockedFor(role)).ToHashSet(StringComparer.Ordinal)
                : RolePermissions.For(role);

        /// <summary>The default roles, and any of the agency's own that a test set.</summary>
        public IReadOnlyList<string> ActiveRoles(Guid agencyId) =>
            [.. RoleNames.Agency, .. _changed.Keys.Where(k => k.Item1 == agencyId).Select(k => k.Item2).Except(RoleNames.All).Order(StringComparer.Ordinal)];

        public bool IsGranted(Guid agencyId, Guid userId, string permission, Func<string, bool> isInRole) =>
            IsGranted(agencyId, permission, isInRole);

        public bool IsGranted(Guid agencyId, string permission, Func<string, bool> isInRole) =>
            RoleNames.All.Where(isInRole).Any(role => For(agencyId, role).Contains(permission));

        public List<Guid> Invalidated { get; } = [];

        public void Invalidate(Guid agencyId) => Invalidated.Add(agencyId);
    }

    internal sealed class Agencies : IAgencyDirectory
    {
        public Dictionary<Guid, string> Names { get; } = [];

        public Task<AgencyListing?> FindAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Names.TryGetValue(agencyId, out var name) ? new AgencyListing(agencyId, Jurisdiction, name, "AG", true) : null);

        public Task<IReadOnlyList<AgencyListing>> ListActiveAsync(Guid jurisdictionId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AgencyListing>>([.. Names.Select(n => new AgencyListing(n.Key, Jurisdiction, n.Value, "AG", true))]);

        public Task<string?> GetJurisdictionStateAsync(Guid jurisdictionId, CancellationToken cancellationToken = default) => Task.FromResult<string?>("TX");
        public Task<bool> IsCodeInUseAsync(Guid jurisdictionId, string code, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task CreateAsync(Guid agencyId, Guid jurisdictionId, string name, string code, string? memberUserId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    /// <summary>Who is locked out, and who cannot sign in for another reason; everybody else can.</summary>
    internal sealed class Lockouts : IAccountLockouts
    {
        public HashSet<Guid> Locked { get; } = [];
        public HashSet<Guid> Expired { get; } = [];

        public Task<IReadOnlyList<LockedOutAccount>> GetLockedOutAsync(Guid jurisdictionId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LockedOutAccount>>(jurisdictionId != Jurisdiction
                ? []
                : [.. Locked.Order().Select(id => new LockedOutAccount(id, $"Person {id:N}", $"{id:N}@agency.example", Expired.Contains(id)))]);

        public Task<bool> IsLockedOutAsync(Guid userId, CancellationToken cancellationToken = default) => Task.FromResult(Locked.Contains(userId));

        public Task<IReadOnlySet<Guid>> GetAbleToSignInAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlySet<Guid>>(userIds.Except(Locked).Except(Expired).ToHashSet());
    }

    internal sealed class Writer : IAuditWriter
    {
        public List<AuditAccessEntry> Entries { get; } = [];
        public bool Fail { get; set; }

        public Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken)
        {
            if (Fail)
                throw new InvalidOperationException("The audit store is down.");
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }
}
