using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.ModuleAccess.Commands.SetAgencyModule;
using Modules.Records.Application.ModuleAccess.Queries.GetAgencyModules;

namespace Modules.Records.UI.Demo;

/// <summary>
/// Which modules the demo agency shows (roadmap 1.3): <c>Demo:DisabledModules</c> lists the module keys to switch off,
/// comma-separated, so unfinished modules can be hidden from the public demo by configuration alone. Every other
/// switchable module is switched on, so removing a key brings its module back on the next start.
/// </summary>
internal static class DemoModules
{
    public const string ConfigKey = "Demo:DisabledModules";

    /// <summary>
    /// Modules built on the server but with no screens yet: always switched off for the demo agency, whatever
    /// <see cref="ConfigKey"/> says, so a visitor never meets a module they cannot use. Remove a key when its screens
    /// merge. Warrants (roadmap 1.16) left the list with their React screens (PR 5), Reports (roadmap 1.21) with theirs
    /// (PR 6), Records release (roadmap 1.19) is on with its screens (PR 5) and its seeded requests, and Property and evidence
    /// (roadmap 1.11) with its React screens (its PR 9) and its seeded items. Interfaces (roadmap 1G.0) is on the list from
    /// its PR 1 (the connections and their routes) until its screens (PR 6) merge, and Field contacts (roadmap 1.17) from its
    /// PR 2 until its screens (PR 8a) merge.
    /// </summary>
    public static readonly IReadOnlyList<string> WithoutScreens = [ModuleCatalog.Interfaces, ModuleCatalog.FieldContacts];

    /// <summary>The modules the demo agency has switched off: those configured, and those without screens.</summary>
    public static IReadOnlyList<string> Disabled(string? value) => [.. Parse(value).Union(WithoutScreens, StringComparer.Ordinal)];

    /// <summary>
    /// The configured keys. Throws for an unknown key or a core module, so a typo stops the demo from starting
    /// instead of silently leaving a module on.
    /// </summary>
    public static IReadOnlyList<string> Parse(string? value)
    {
        var keys = (value ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        foreach (var key in keys)
        {
            var module = ModuleCatalog.Find(key)
                ?? throw new InvalidOperationException($"{ConfigKey}: \"{key}\" is not a module.");
            if (!module.Switchable)
                throw new InvalidOperationException($"{ConfigKey}: {module.Name} is a core module and cannot be switched off.");
        }

        return keys;
    }

    /// <summary>
    /// Brings the active agency's modules in line with <paramref name="disabled"/>, as the user the scope signed in
    /// (the demo admin), so each change goes through the command and is audited. With
    /// <paramref name="switchOff"/> false it only switches back on the modules no longer listed, so the seeding steps
    /// that follow can write their records; the listed ones are switched off once seeding is done.
    /// </summary>
    public static async Task ApplyAsync(
        ISender sender, IReadOnlyList<string> disabled, bool switchOff = true, CancellationToken cancellationToken = default)
    {
        var modules = await sender.Send(new GetAgencyModulesQuery(), cancellationToken);
        foreach (var module in modules.Where(m => m.Switchable))
        {
            var enabled = !disabled.Contains(module.Key);
            if (module.IsSwitchedOn != enabled && (enabled || switchOff))
                await sender.Send(new SetAgencyModuleCommand(module.Key, enabled, module.Version), cancellationToken);
        }
    }
}
