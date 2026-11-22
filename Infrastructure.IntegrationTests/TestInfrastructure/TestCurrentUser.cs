using Modules.Records.Application.Abstractions;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>
/// Current user for integration tests that run the real MediatR pipeline. Every command carries
/// <see cref="RequiresRoleAttribute"/>, so a test needs a user in a role; the default is an
/// agency Admin, which every command group admits.
/// </summary>
public sealed class TestCurrentUser(params string[] roles) : ICurrentUserContext
{
    private readonly string[] _roles = roles.Length == 0 ? [RoleNames.Admin] : roles;

    public TestCurrentUser() : this([]) { }

    public bool IsInRole(string roleName) => _roles.Contains(roleName);

    public bool IsDemoUser => false;
}
