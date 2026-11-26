using Modules.Records.Application.Abstractions;

namespace Modules.Records.UI.Helpers;

/// <summary>
/// What a page of a switched-off module says (roadmap 1.3), the same in the interactive router
/// (<c>Components/ModuleSwitchedOff.razor</c>) and on the access-denied page a full page load is sent to. It names the
/// module and, when the agency switched off a module it depends on, that one; it never blames the user's role.
/// </summary>
/// <param name="Module">The page's module.</param>
/// <param name="SwitchedOff">The module the agency switched off: <paramref name="Module"/> itself, or one it depends on.</param>
public sealed record ModuleSwitchedOffText(ModuleInfo Module, ModuleInfo SwitchedOff)
{
    public string Title => $"{Module.Name} is switched off for this agency";

    public string Message => SwitchedOff.Key == Module.Key
        ? "Your agency doesn't use this part of Authority Records. An administrator can switch it back on."
        : $"It needs {SwitchedOff.Name}, which is switched off for this agency. An administrator can switch it back on.";
}
