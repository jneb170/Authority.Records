namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Restricts a MediatR request to users who hold <see cref="Permission"/>, one of <see cref="Permissions"/>.
/// Enforced by <c>AuthorizationBehavior</c> for every sender, so a page's [Authorize] attribute is not the
/// only guard (issue #125, roadmap 1.3). Every command and query must carry it;
/// <c>CommandAuthorizationCoverageTests</c> fails otherwise.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class RequiresPermissionAttribute(string permission) : Attribute
{
    public string Permission { get; } = permission;
}

/// <summary>
/// The request generates fake records and is refused unless the host runs in demo mode
/// (<c>Demo:Enabled</c>), so it can never write test data into a real agency's records (#125).
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class DemoOnlyAttribute : Attribute;

/// <summary>Whether the host runs as the public demo. Bound from <c>Demo:Enabled</c> by the UI host.</summary>
public sealed class DemoModeOptions
{
    public bool Enabled { get; set; }
}
