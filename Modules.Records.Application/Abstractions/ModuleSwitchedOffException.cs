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
