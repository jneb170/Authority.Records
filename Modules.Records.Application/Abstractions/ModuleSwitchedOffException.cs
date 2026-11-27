namespace Modules.Records.Application.Abstractions;

/// <summary>
/// A request refused because the permission it needs belongs to a module the agency switched off, or to one whose
/// module depends on a switched-off one (roadmap 1.3). An <see cref="UnauthorizedAccessException"/>, so every caller
/// that handles a refusal still does, but it says plainly that the agency switched the module off rather than blame the
/// user's role: the HTTP API answers it with its own problem code (<c>module-switched-off</c>), naming the module.
/// </summary>
public sealed class ModuleSwitchedOffException(ModuleInfo module, ModuleInfo cause)
    : UnauthorizedAccessException(cause.Key == module.Key
        ? $"{module.Name} is switched off for this agency."
        : $"{module.Name} is switched off for this agency, because it needs {cause.Name}, which is switched off.")
{
    /// <summary>The module the request belongs to.</summary>
    public ModuleInfo Module { get; } = module;

    /// <summary>The module the agency switched off: <see cref="Module"/> itself, or a module it depends on.</summary>
    public ModuleInfo Cause { get; } = cause;
}

/// <summary>Which of an agency's modules are off, and why, for refusals and for what a client is told.</summary>
public static class SwitchedOffModules
{
    /// <summary>
    /// The module the agency switched off that keeps <paramref name="module"/> off (itself, or one it depends on), or
    /// null when the agency uses it. A module limited to units is not switched off: a user outside those units simply
    /// does not hold its permissions.
    /// </summary>
    public static ModuleInfo? CauseOf(this IAgencyModules modules, Guid agencyId, ModuleInfo module)
    {
        if (!module.Switchable || agencyId == Guid.Empty || modules.IsEnabled(agencyId, module.Key))
            return null;
        return modules.IsSwitchedOn(agencyId, module.Key)
            ? ModuleCatalog.DependenciesOf(module.Key).Select(ModuleCatalog.Find)
                .FirstOrDefault(d => d is not null && !modules.IsSwitchedOn(agencyId, d.Key)) ?? module
            : module;
    }

    /// <summary>Every module the agency does not use, each with the module that keeps it off, in catalogue order.</summary>
    public static IReadOnlyList<(ModuleInfo Module, ModuleInfo Cause)> Of(IAgencyModules modules, Guid agencyId) =>
        ModuleCatalog.All
            .Select(m => (Module: m, Cause: modules.CauseOf(agencyId, m)))
            .Where(x => x.Cause is not null)
            .Select(x => (x.Module, x.Cause!))
            .ToList();
}

/// <summary>
/// The refusal for a permission the caller does not hold (roadmap 1.3): <see cref="ModuleSwitchedOffException"/> when the
/// permission's module is switched off in <paramref name="agencyId"/>, the caller's active agency, or else the role
/// message. Used by the request guard and by a handler that checks a further permission itself, so both say the same.
/// </summary>
public static class PermissionRefusal
{
    public const string RoleMessage = "You don't have permission to do this.";

    /// <param name="modules">The agency's modules.</param>
    /// <param name="agencyId">The caller's active agency; <see cref="Guid.Empty"/> when there is none.</param>
    /// <param name="permission">The permission the caller lacks.</param>
    /// <param name="roleMessage">The message when the module is not the cause; <see cref="RoleMessage"/> by default.</param>
    public static UnauthorizedAccessException For(
        IAgencyModules modules, Guid agencyId, string permission, string? roleMessage = null)
    {
        try
        {
            if (ModuleCatalog.ForPermission(permission) is { Switchable: true } module
                && modules.CauseOf(agencyId, module) is { } cause)
                return new ModuleSwitchedOffException(module, cause);
        }
        catch (Exception)
        {
            // Saying why is best effort: if the agency's modules cannot be read, the refusal stands as a refusal (403),
            // never a server error.
        }

        return new UnauthorizedAccessException(roleMessage ?? RoleMessage);
    }
}
