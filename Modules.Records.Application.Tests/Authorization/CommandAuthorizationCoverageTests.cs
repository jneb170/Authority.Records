using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Architecture guard: every command and query in the application layer names the roles that may
/// send it, so the server, not a page attribute or a hidden button, decides who can change or read
/// records. A new request without <see cref="RequiresRoleAttribute"/> fails this test.
/// </summary>
public sealed class CommandAuthorizationCoverageTests
{
    private static readonly HashSet<string> KnownRoles =
    [
        RoleNames.Super, RoleNames.Admin, RoleNames.Supervisor,
        RoleNames.Officer, RoleNames.Investigator, RoleNames.Dispatcher, RoleNames.Records,
    ];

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
    public void Every_query_requires_a_known_role(Type query) => Every_command_requires_a_known_role(query);

    [Theory]
    [MemberData(nameof(Queries))]
    public void Only_the_super_audit_log_admits_Super(Type query)
    {
        // Super's only read is the cross-jurisdiction audit log; agency records stay with agency staff.
        var roles = query.GetCustomAttributes(typeof(RequiresRoleAttribute), inherit: false)
            .Cast<RequiresRoleAttribute>()
            .SingleOrDefault()?.Roles ?? [];
        if (query.Name == "GetSuperAuditLogsQuery")
            Assert.Equal([RoleNames.Super], roles);
        else
            Assert.DoesNotContain(RoleNames.Super, roles);
    }

    [Theory]
    [MemberData(nameof(Commands))]
    public void Every_command_requires_a_known_role(Type command)
    {
        var attribute = command.GetCustomAttributes(typeof(RequiresRoleAttribute), inherit: false)
            .Cast<RequiresRoleAttribute>()
            .SingleOrDefault();

        Assert.True(attribute is not null, $"{command.FullName} has no [RequiresRole]. Add one (see RoleGroups).");
        Assert.NotEmpty(attribute!.Roles);
        Assert.All(attribute.Roles, role => Assert.Contains(role, KnownRoles));
    }

    [Theory]
    [MemberData(nameof(Commands))]
    public void No_command_admits_Super(Type command)
    {
        // Super provisions jurisdictions; it has no agency records access of its own.
        var roles = command.GetCustomAttributes(typeof(RequiresRoleAttribute), inherit: false)
            .Cast<RequiresRoleAttribute>()
            .SingleOrDefault()?.Roles ?? [];
        Assert.DoesNotContain(RoleNames.Super, roles);
    }

    private static IEnumerable<Type> CommandTypes() => RequestTypes(".Commands.");

    private static IEnumerable<Type> RequestTypes(string namespaceSegment) =>
        typeof(DependencyInjection).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && t.Namespace?.Contains(namespaceSegment) == true)
            .Where(t => t.GetInterfaces().Any(i =>
                i == typeof(IRequest) || (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequest<>))))
            .OrderBy(t => t.FullName);
}
