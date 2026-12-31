using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces.Systems;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Architecture guard: every command and query in the application layer names the permission it needs, so the
/// server, not a page attribute or a hidden button, decides who can change or read records (issue #125, roadmap
/// 1.3). A new request without <see cref="RequiresPermissionAttribute"/> fails this test, unless it is on the closed list
/// of a person's own settings (<see cref="OwnAccountRequestAttribute"/>), which ask only that somebody is signed in, or on
/// that of what an outside system may send with its key (<see cref="InterfaceCallerRequestAttribute"/>).
/// </summary>
public sealed class CommandAuthorizationCoverageTests
{
    public static TheoryData<Type> Commands()
    {
        var data = new TheoryData<Type>();
        foreach (var type in CommandTypes())
            data.Add(type);
        return data;
    }

    [Fact]
    public void Commands_are_discovered()
    {
        // Guards the discovery below against silently matching nothing after a refactor.
        Assert.True(CommandTypes().Count() > 50);
    }

    public static TheoryData<Type> Queries()
    {
        var data = new TheoryData<Type>();
        foreach (var type in RequestTypes(".Queries."))
            data.Add(type);
        return data;
    }

    [Fact]
    public void Queries_are_discovered()
    {
        Assert.True(RequestTypes(".Queries.").Count() > 40);
    }

    [Theory]
    [MemberData(nameof(Queries))]
    public void Every_query_requires_a_known_permission(Type query) => Every_command_requires_a_known_permission(query);

    /// <summary>
    /// Super's requests: the cross-jurisdiction audit log and its integrity status (reads), acknowledging an alert on a
    /// log the agencies share (roadmap 1.4 PR 5e, D20), resetting an agency's role to its default (roadmap 1.3 PR 7b), the
    /// maintenance notice for every agency, which no agency owns (roadmap 1.6 PR 5, D32), clearing, unread, the narrative
    /// templates of a former jurisdiction administrator, who has no agency (roadmap 3.11 PR 13c; the owner's ruling of 23 December),
    /// and unlocking an administrator nobody else can unlock (roadmap 1.5; the owner's yes of 26 December).
    /// Each needs a super.* permission only Super holds.
    /// </summary>
    private static readonly string[] SuperRequests =
        ["GetSuperAuditLogsQuery", "GetSuperAuditStatusQuery", "AcknowledgeSuperAuditAlertCommand", "ResetAgencyRoleAsSuperCommand",
         "GetInstallationNoticeForSuperQuery", "SetInstallationNoticeCommand", "ClearInstallationNoticeCommand",
         "GetFormerAdministratorTemplatesQuery", "DeleteFormerAdministratorTemplatesCommand",
         "GetLockedOutAdministratorsQuery", "UnlockLockedOutAdministratorCommand", "GetDemoVisitsQuery"];

    [Theory]
    [MemberData(nameof(Queries))]
    public void Only_Supers_own_queries_admit_Super(Type query)
    {
        // Super's only reads are the cross-jurisdiction audit log, its integrity, the notice it sets for every agency, how many
        // templates each former jurisdiction administrator left and which administrators are locked out; agency records stay with
        // agency staff.
        var roles = RolePermissions.RolesWith(PermissionOf(query) ?? "");
        if (SuperRequests.Contains(query.Name))
            Assert.Equal([RoleNames.Super], roles);
        else
            Assert.DoesNotContain(RoleNames.Super, roles);
    }

    [Theory]
    [MemberData(nameof(Commands))]
    public void Every_command_requires_a_known_permission(Type command)
    {
        var permission = PermissionOf(command);

        Assert.True(permission is not null, $"{command.FullName} has no [RequiresPermission]. Add one (see Permissions).");
        Assert.Contains(permission, Permissions.All);
        Assert.NotEmpty(RolePermissions.RolesWith(permission!));
    }

    [Theory]
    [MemberData(nameof(Commands))]
    public void No_command_admits_Super(Type command)
    {
        // Super provisions jurisdictions; it has no agency records access of its own. Its commands acknowledge an alert on a log
        // the agencies share, which no agency may silence (D20), and reset an agency's role to its default, which gives back a
        // permission nobody in the agency can (roadmap 1.3 PR 7b, D37), and set and clear the notice for every agency (roadmap 1.6
        // PR 5, D32), and delete what a former jurisdiction administrator kept for themselves (3.11 PR 13c), and unlock an
        // administrator nobody else can (1.5); only Super holds their permissions.
        var roles = RolePermissions.RolesWith(PermissionOf(command) ?? "");
        if (SuperRequests.Contains(command.Name))
            Assert.Equal([RoleNames.Super], roles);
        else
            Assert.DoesNotContain(RoleNames.Super, roles);
    }

    public static TheoryData<Type> AllRequests()
    {
        var data = new TheoryData<Type>();
        foreach (var type in RequestTypes().Where(t => !IsOwnAccount(t) && !IsForSystems(t)))
            data.Add(type);
        return data;
    }

    internal static bool IsOwnAccount(Type request) => request.IsDefined(typeof(OwnAccountRequestAttribute), inherit: false);

    /// <summary>
    /// The requests that ask for a signed-in user and no permission (roadmap 3.11 PR 8): what a person keeps for themselves,
    /// which a Super user and somebody in no agency have too. A request added here is open to everybody who can sign in.
    /// </summary>
    [Fact]
    public void Only_a_persons_own_settings_ask_for_no_permission()
    {
        var own = RequestTypes().Where(IsOwnAccount).ToList();

        Assert.Equal(["GetMySettingsQuery", "SetMySettingsCommand"], own.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.All(own, t => Assert.Null(PermissionOf(t)));
        // None names whose: that is the session's to say.
        Assert.All(own, t => Assert.DoesNotContain(t.GetProperties(), p => p.Name.Contains("User", StringComparison.Ordinal)));
    }

    internal static bool IsForSystems(Type request) => request.IsDefined(typeof(InterfaceCallerRequestAttribute), inherit: false);

    /// <summary>
    /// The requests an outside system sends with its connection's key (roadmap 1G.0, D25), each with what the system may do by
    /// it. No person sends one and no permission allows it: the connection its key stands for does. A key does one thing, so a
    /// request added here widens what every key in every vendor's hands can do.
    /// </summary>
    [Fact]
    public void Only_these_requests_are_an_outside_systems_to_send()
    {
        var systems = RequestTypes().Where(IsForSystems).ToList();

        Assert.Equal(
            [
                ("GetReceivedMessageStatusQuery", "A system asks what became of a message it handed in. It reads a state, never content."),
                ("PingInterfaceQuery", "A system asks whether its key works and whether its connection takes messages now."),
                ("ReceiveInterfaceMessageCommand", "A system hands in one message of its connection. Nothing is read or changed until the inbound worker takes it."),
            ],
            systems.Select(t => (t.Name, t.GetCustomAttributes(typeof(InterfaceCallerRequestAttribute), false).Cast<InterfaceCallerRequestAttribute>().Single().Why))
                .OrderBy(t => t.Name, StringComparer.Ordinal));
        Assert.All(systems, t => Assert.True(PermissionOf(t) is null && !IsOwnAccount(t), $"{t.Name} is a person's or a system's, not both."));
        // None names whose: the connection, its agency and its key are the caller's.
        Assert.All(systems, t => Assert.DoesNotContain(t.GetProperties(),
            p => p.Name.Contains("Connection", StringComparison.Ordinal) || p.Name.Contains("Agency", StringComparison.Ordinal) || p.Name.Contains("Key", StringComparison.Ordinal)));
    }

    [Theory]
    [MemberData(nameof(AllRequests))]
    public void Every_request_in_any_folder_requires_a_known_permission_and_keeps_Super_out(Type request)
    {
        // The command and query theories above only see the .Commands. and .Queries. folders; requests such as
        // the lock-takeover and driver-licence-scan ones live elsewhere and must meet the same rules.
        Every_command_requires_a_known_permission(request);
        if (!SuperRequests.Contains(request.Name))
            Assert.DoesNotContain(RoleNames.Super, RolePermissions.RolesWith(PermissionOf(request)!));
        else
            Assert.Equal([RoleNames.Super], RolePermissions.RolesWith(PermissionOf(request)!));
    }

    [Fact]
    public void Every_permission_is_held_by_a_role_and_named_once()
    {
        Assert.Equal(Permissions.All.Count, Permissions.All.Distinct(StringComparer.Ordinal).Count());
        // Asking for a criminal history is held by nobody until an agency grants it (roadmap 1G.1, D6): the kind itself is a later PR.
        Assert.Empty(RolePermissions.RolesWith(Permissions.LookupHistory));
        Assert.All(Permissions.All.Where(p => p != Permissions.LookupHistory), p => Assert.NotEmpty(RolePermissions.RolesWith(p)));
        var catalogued = typeof(Permissions).GetFields()
            .Where(f => f.IsLiteral)
            .Select(f => (string)f.GetRawConstantValue()!);
        Assert.Equal(catalogued.Order(StringComparer.Ordinal), Permissions.All.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Agency_administration_is_separate_from_supervising_records()
    {
        // CJIS separates privileged administration from ordinary use: a supervisor holds none of the admin.*
        // permissions except picklists, which supervisors manage today.
        var supervisor = RolePermissions.For(RoleNames.Supervisor);
        Assert.Equal([Permissions.AdminPicklists], supervisor.Where(p => p.StartsWith("admin.", StringComparison.Ordinal)));
        Assert.DoesNotContain(RolePermissions.For(RoleNames.Super), p => !p.StartsWith("super.", StringComparison.Ordinal));
    }

    [Fact]
    public void Only_the_known_roles_grant_permissions_and_each_grants_what_the_tests_see()
    {
        // The baselines read the map through RolesWith, which walks RoleNames.All; the runtime check walks the
        // map itself. They agree only if the map holds no role outside RoleNames.All.
        foreach (var permission in Permissions.All)
        {
            Assert.False(RolePermissions.IsGranted(permission, role => !RoleNames.All.Contains(role)),
                $"A role outside RoleNames.All is granted '{permission}'.");
            foreach (var role in RoleNames.All)
                Assert.Equal(RolePermissions.For(role).Contains(permission), RolePermissions.IsGranted(permission, r => r == role));
        }
    }

    internal static string? PermissionOf(Type request) =>
        request.GetCustomAttributes(typeof(RequiresPermissionAttribute), inherit: false)
            .Cast<RequiresPermissionAttribute>()
            .SingleOrDefault()?.Permission;

    private static IEnumerable<Type> CommandTypes() => RequestTypes(".Commands.");

    internal static IEnumerable<Type> RequestTypes(string? namespaceSegment = null) =>
        typeof(DependencyInjection).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false })
            .Where(t => namespaceSegment is null || t.Namespace?.Contains(namespaceSegment) == true)
            .Where(t => t.GetInterfaces().Any(i =>
                i == typeof(IRequest) || (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequest<>))))
            .OrderBy(t => t.FullName);
}
