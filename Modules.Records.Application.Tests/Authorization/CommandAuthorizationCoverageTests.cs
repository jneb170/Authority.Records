using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Architecture guard: every command in the application layer names the roles that may send it,
/// so the server, not a page attribute or a hidden button, decides who can change records.
/// A new command without <see cref="RequiresRoleAttribute"/> fails this test.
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

    private static IEnumerable<Type> CommandTypes() =>
        typeof(DependencyInjection).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && t.Namespace?.Contains(".Commands.") == true)
            .Where(t => t.GetInterfaces().Any(i =>
                i == typeof(IRequest) || (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IRequest<>))))
            .OrderBy(t => t.FullName);
}
