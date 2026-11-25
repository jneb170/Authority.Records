using Modules.Records.Application.Abstractions;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>
/// Current user for integration tests that run the real MediatR pipeline. Every command carries
/// <see cref="RequiresPermissionAttribute"/>, so a test needs a user in a role that holds it; the default is an
/// agency Admin, which holds every agency permission.
/// </summary>
public sealed class TestCurrentUser(params string[] roles) : ICurrentUserContext
{
    private readonly string[] _roles = roles.Length == 0 ? [RoleNames.Admin] : roles;

    public TestCurrentUser() : this([]) { }

    public bool IsInRole(string roleName) => _roles.Contains(roleName);

    public bool IsDemoUser => false;
}
