namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Restricts a MediatR request to users who hold <see cref="Permission"/>, one of <see cref="Permissions"/>.
/// Enforced by <c>AuthorizationBehavior</c> for every sender, so a page's [Authorize] attribute is not the
/// only guard (issue #125, roadmap 1.3). Every command and query must carry it, except a person's own settings
/// (<see cref="OwnAccountRequestAttribute"/>) and what an outside system sends with its connection's key
/// (<see cref="Interfaces.Systems.InterfaceCallerRequestAttribute"/>), each a closed list; <c>CommandAuthorizationCoverageTests</c>
/// fails otherwise.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class RequiresPermissionAttribute(string permission) : Attribute
{
    public string Permission { get; } = permission;
}

/// <summary>Whether the host runs as the public demo. Bound from <c>Demo:Enabled</c> by the UI host.</summary>
public sealed class DemoModeOptions
{
    public bool Enabled { get; set; }
}
