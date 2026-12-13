namespace Modules.Records.Application.Roles;

/// <summary>
/// A role change that widens restricted access without saying so (roadmap 1.3R, R10): refused, naming each permission that
/// needs the confirmation, until the request carries <c>confirmRestrictedAccess</c>. A 422 <see cref="Code"/> over HTTP, with
/// <see cref="Permissions"/>.
/// </summary>
public sealed class ConfirmationRequiredException(IReadOnlyList<string> permissions)
    : InvalidOperationException(
        $"This change gives restricted access, or access to a module limited to some units: {string.Join(", ", permissions)}. Confirm it to save the change.")
{
    /// <summary>The problem code of this refusal.</summary>
    public const string Code = "confirmation-required";

    /// <summary>What needs the confirmation: each permission widened that is restricted access or of a module limited to units.</summary>
    public IReadOnlyList<string> Permissions { get; } = permissions;
}

/// <summary>
/// A change to a retired role (roadmap 1.3R, R5): it keeps its grants unchanged until reinstated. A 422 <see cref="Code"/>
/// over HTTP.
/// </summary>
public sealed class RoleRetiredException(string role)
    : InvalidOperationException($"The role {role} is retired. Reinstate it before changing it.")
{
    /// <summary>The problem code of this refusal.</summary>
    public const string Code = "role-retired";

    /// <summary>The retired role's key.</summary>
    public string Role { get; } = role;
}
