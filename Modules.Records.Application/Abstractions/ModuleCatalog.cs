namespace Modules.Records.Application.Abstractions;

/// <summary>
/// One functional area of the application (roadmap 1.3, "Modules"): the permission areas it owns, whether an agency
/// may switch it off, and the modules it cannot work without.
/// </summary>
/// <param name="Key">Stable key, stored per agency and used in the API (<c>arrests</c>).</param>
/// <param name="Name">What the administrator sees.</param>
/// <param name="Areas">The permission areas it owns: the part of a permission name before the dot.</param>
/// <param name="Switchable">False for a core module every other module needs, which stays on.</param>
/// <param name="DependsOn">Modules it needs; switching one of them off switches this one off too.</param>
/// <param name="Description">What it covers, in plain language.</param>
public sealed record ModuleInfo(
    string Key,
    string Name,
    IReadOnlyList<string> Areas,
    bool Switchable,
    IReadOnlyList<string> DependsOn,
    string Description);

/// <summary>
/// The fixed list of modules (roadmap 1.3, decision D5). Every agency permission belongs to exactly one module,
/// through its area (<c>arrest.write</c> is in <see cref="Arrests"/>). A module an agency switches off takes every
/// one of its permissions away from everyone in that agency, so its pages, links, requests and API routes go with
/// it; <see cref="IAgencyModules"/> holds each agency's choice.
/// </summary>
/// <remarks>
/// A new functional area adds its row here with its permission area, normally switchable; <c>ModuleCatalogTests</c>
/// fails for a permission in no module or in two. The jurisdiction-level <c>super.*</c> powers belong to no module.
/// </remarks>
public static class ModuleCatalog
{
    public const string Incidents = "incidents";
    public const string Arrests = "arrests";
    public const string Citations = "citations";
    public const string Cases = "cases";
    public const string Names = "names";
    public const string Locations = "locations";
    public const string Property = "property";
    public const string Evidence = "evidence";
    public const string Vehicles = "vehicles";
    public const string ProtectionOrders = "protection-orders";
    public const string Warrants = "warrants";
    public const string Records = "records";
    public const string Restricted = "restricted";
    public const string Reference = "reference";
    public const string Administration = "administration";
    public const string Audit = "audit";
    public const string Release = "release";
    public const string CourtOrders = "court-orders";
    public const string Retention = "retention";
    public const string Reports = "reports";
    public const string Interfaces = "interfaces";
    public const string FieldContacts = "field-contacts";
    public const string Lookups = "lookups";

    /// <summary>Every module, in the order the administrator sees them.</summary>
    public static readonly IReadOnlyList<ModuleInfo> All =
    [
        new(Incidents, "Incidents", ["incident"], Switchable: true, [], "Incident reports and their lifecycle."),
        new(Arrests, "Arrests", ["arrest"], Switchable: true, [], "Arrest records."),
        new(Citations, "Citations", ["citation"], Switchable: true, [], "Citations and their printed form."),
        new(Cases, "Cases", ["case"], Switchable: true, [Incidents], "Follow-up investigations on incidents."),
        new(ProtectionOrders, "Protection orders", ["protection-order"], Switchable: true, [], "Protective orders, magistrate's orders for emergency protection and bond conditions protecting a victim."),
        new(Warrants, "Warrants", ["warrant"], Switchable: true, [], "The warrants the agency holds for service, and the active warrants on a person's name record."),
        // Roadmap 1.17 (D1). Switchable, depending on none: a contact may be linked to a report, and need not be.
        new(FieldContacts, "Field contacts", ["fieldcontact"], Switchable: true, [],
            "Field interviews and stops: observations, consensual encounters, detentions and motor vehicle stops, kept apart from incident reports."),
        new(Names, "Master name index", ["name"], Switchable: false, [], "People and businesses, shared by the agencies of the jurisdiction."),
        new(Locations, "Locations", ["location"], Switchable: false, [], "The location index, shared by the agencies of the jurisdiction."),
        new(Property, "Property index", ["property"], Switchable: false, [], "The property index, shared by the agencies of the jurisdiction."),
        new(Vehicles, "Vehicle index", ["vehicle"], Switchable: false, [], "The vehicle index, shared by the agencies of the jurisdiction."),
        // Roadmap 1.11 (D23). Switchable, depending on none: custody is one agency's fact about a shared property item, and
        // switching it off refuses every evidence request and keeps the data.
        new(Evidence, "Property and evidence", ["evidence"], Switchable: true, [],
            "Evidence custody: storage locations, intake, the chain of custody, holds, disposition and audits."),
        new(Records, "On every record", ["records", "nibrs"], Switchable: false, [], "Narratives, people on reports, mugshots, related records, NIBRS report status and the home page."),
        new(Restricted, "Restricted records", ["restricted", "record"], Switchable: false, [],
            "Who sees juvenile, sensitive and internal records without taking part in them, and who marks a record Sensitive or Internal."),
        new(Reference, "Reference data", ["charge", "picklist", "config"], Switchable: false, [], "Charges, picklists and the agency's settings."),
        new(Administration, "Administration", ["admin", "demo"], Switchable: false, [], "Users, roles, settings and reference data."),
        new(Audit, "Audit", ["audit"], Switchable: false, [], "The audit log."),
        new(Release, "Records release", ["release"], Switchable: true, [], "Public information requests, their deadlines and redacted release copies."),
        // Not switchable: the queue carries statutory dates, and an order's effect never depends on a module being on.
        new(CourtOrders, "Court orders", ["court-order"], Switchable: false, [], "Expunction, nondisclosure and sealing orders the agency received, the records each covers and what was done."),
        // Roadmap 1.20R (D24). Switched off, nobody can see, propose, approve or carry out anything of it, so every record is kept.
        new(Retention, "Records retention", ["retention"], Switchable: true, [], "How long the agency keeps its records, holds on them, and their scheduled destruction."),
        // Roadmap 1.21 and 1.28 (D27). Depends on no module: a report over a switched-off module's records leaves that part out.
        new(Reports, "Reports and statistics", ["reports"], Switchable: true, [], "Standard reports, the analytics page, custom reports, and the media blotter and public statistics."),
        // Roadmap 1G.0 (D35). Switchable, depending on none: what other systems sent is accepted through the records' own
        // requests, which their own modules decide. Switched off, no connection moves anything and nothing of it is shown.
        new(Interfaces, "Interfaces", ["interface", "call"], Switchable: true, [],
            "Connections to other systems (dispatch, the jail, the prosecutor, the state), their review queue and monitor, what left the agency, and the calls for service dispatch sent."),
        // Roadmap 1G.1 (D6). Asked through the interface engine's connection to the state's switch, so it needs that module on.
        new(Lookups, "State and national lookups", ["lookup"], Switchable: true, [Interfaces],
            "Asking the state and national files about a person, a vehicle, a driver license or a piece of property, through the state's system. The answers are shown and not kept."),
    ];

    private static readonly IReadOnlyDictionary<string, ModuleInfo> ByKey =
        All.ToDictionary(m => m.Key, StringComparer.Ordinal);

    private static readonly IReadOnlyDictionary<string, ModuleInfo> ByArea =
        All.SelectMany(m => m.Areas.Select(a => (Area: a, Module: m)))
           .ToDictionary(x => x.Area, x => x.Module, StringComparer.Ordinal);

    /// <summary>The module with <paramref name="key"/>, or null.</summary>
    public static ModuleInfo? Find(string? key)
        => key is not null && ByKey.TryGetValue(key, out var module) ? module : null;

    /// <summary>The module <paramref name="permission"/> belongs to; null for the Super role's powers and unknown names.</summary>
    public static ModuleInfo? ForPermission(string permission)
        => ByArea.TryGetValue(AreaOf(permission), out var module) ? module : null;

    /// <summary>The part of a permission name before the dot: <c>arrest</c> for <c>arrest.write</c>.</summary>
    public static string AreaOf(string permission)
    {
        var dot = permission.IndexOf('.');
        return dot < 0 ? permission : permission[..dot];
    }

    /// <summary>
    /// The modules <paramref name="key"/> needs, directly or through another module, nearest first. Throws for a
    /// dependency cycle, which <c>ModuleCatalogTests</c> rules out.
    /// </summary>
    public static IReadOnlyList<string> DependenciesOf(string key)
    {
        var result = new List<string>();
        var pending = new Stack<string>(Find(key)?.DependsOn.Reverse() ?? []);
        while (pending.Count > 0)
        {
            var next = pending.Pop();
            if (next == key)
                throw new InvalidOperationException($"Module {key} depends on itself.");
            if (result.Contains(next))
                continue;
            result.Add(next);
            foreach (var dependency in Find(next)?.DependsOn.Reverse() ?? [])
                pending.Push(dependency);
        }
        return result;
    }

    /// <summary>The modules that need <paramref name="key"/>, directly or through another module.</summary>
    public static IReadOnlyList<string> DependantsOf(string key)
        => All.Where(m => DependenciesOf(m.Key).Contains(key)).Select(m => m.Key).ToArray();
}
