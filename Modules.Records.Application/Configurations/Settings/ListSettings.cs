using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Settings;

/// <summary>A record list a person may set up for themselves (roadmap 3.11 PR 9b).</summary>
/// <param name="Name">The list as a person reads it, in the singular: "Incident".</param>
/// <param name="ColumnsKey">The setting that holds the columns the person left out.</param>
/// <param name="Columns">The columns that may be left out, by the id the screen gives them, in the list's order.</param>
/// <param name="FilterKey">The setting that holds the filter the list starts with, or null for a list that always starts with everything.</param>
/// <param name="Filters">The filters it may start with, the list's own start first.</param>
public sealed record ListSetting(
    string Name, string ColumnsKey, IReadOnlyList<SettingChoice> Columns, string? FilterKey = null, IReadOnlyList<SettingChoice>? Filters = null);

/// <summary>
/// The record lists of the menu and what a person may choose about each (roadmap 3.11 PR 9b): columns to leave out and a filter to
/// start with, both from closed sets (D18), so nothing typed is ever kept. The screens' half is <c>web/src/lists/recordLists.ts</c>;
/// <c>RecordListSettingsTests</c> holds the two together.
/// <para>
/// A column that can't be left out is not listed, and the screen always shows it: what names the row, its status, and what a reader acts
/// on for somebody's safety or a deadline (a warrant's cautions, an order's service and expiry, what tells two people of one name apart).
/// </para>
/// <para>
/// A starting filter never leaves out an active warrant or an order in force. The shared indexes (names, locations, property,
/// vehicles) have none: they are searched before a record is added, and a filter somebody forgot would hide the one already there.
/// Evidence has none because its tabs already say where to start.
/// </para>
/// </summary>
public static class ListSettings
{
    /// <summary>The stored value for no column left out.</summary>
    public const string None = "None";

    public static readonly IReadOnlyList<ListSetting> All =
    [
        new("Incident", ConfigurationKeys.IncidentListColumns,
            [
                new("recordNumber", "ID"), new("description", "Description"), new("arrests", "Arrests"), new("lock", "Lock"),
                new("reportingOfficer", "Officer"), new("created", "Created"),
            ],
            ConfigurationKeys.IncidentListFilter,
            [new("All", "Every current report"), new("Draft", "Draft"), new("Open", "Open"), new("Closed", "Closed")]),
        new("Call", ConfigurationKeys.CallListColumns,
            [new("received", "Received"), new("type", "Type"), new("where", "Address"), new("units", "Units")],
            ConfigurationKeys.CallListFilter,
            [new("All", "Every call"), new("Mine", "My calls only"), new("ReportNeeded", "Needs a report, has none")]),
        new("Arrest", ConfigurationKeys.ArrestListColumns,
            [
                new("photo", "Photo"), new("recordNumber", "Record #"), new("arrestNum", "Arrest #"), new("arrestedAt", "Arrested at"),
                new("lock", "Lock"), new("arrestingOfficer", "Officer"),
            ],
            ConfigurationKeys.ArrestListFilter,
            [new("All", "Every arrest"), new("Draft", "Draft"), new("Open", "Open"), new("Closed", "Closed")]),
        new("Citation", ConfigurationKeys.CitationListColumns,
            [
                new("citationNum", "Citation #"), new("defendant", "Defendant"), new("description", "Description"),
                new("issueDate", "Issue date"), new("lock", "Lock"),
            ],
            ConfigurationKeys.CitationListFilter,
            [
                new("All", "Every citation"), new("Issued", "Issued"), new("Pending", "Pending"),
                new("Correction", "Issued, needs correction"),
            ]),
        new("Field contact", ConfigurationKeys.FieldContactListColumns,
            [
                new("when", "When"), new("kind", "Kind"), new("reason", "Reason"), new("person", "Person"), new("place", "Place"),
                new("officer", "Officer"),
            ],
            ConfigurationKeys.FieldContactListFilter,
            [
                new("All", "Every contact"), new("Mine", "Reported by me"), new("Waiting", "Waiting for a review"),
                new("Draft", "Draft"), new("Submitted", "Submitted"),
            ]),
        new("Name", ConfigurationKeys.NameListColumns,
            [
                new("photo", "Photo"), new("middle", "Middle"), new("age", "Age"), new("recordNumber", "Record #"), new("lock", "Lock"),
            ]),
        new("Location", ConfigurationKeys.LocationListColumns,
            [
                new("recordNumber", "Record #"), new("city", "City"), new("zip", "ZIP"), new("place", "Common place"), new("lock", "Lock"),
            ]),
        new("Property", ConfigurationKeys.PropertyListColumns,
            [
                new("recordNumber", "Record #"), new("make", "Make"), new("model", "Model"), new("serial", "Serial number"),
                new("lock", "Lock"),
            ]),
        new("Evidence", ConfigurationKeys.EvidenceListColumns,
            [new("category", "Category"), new("where", "Where"), new("intake", "Intake recorded")]),
        new("Vehicle", ConfigurationKeys.VehicleListColumns,
            [
                new("recordNumber", "Record #"), new("year", "Year"), new("plate", "Current plate"), new("vin", "VIN"),
                new("color", "Color"), new("lock", "Lock"),
            ]),
        new("Warrant", ConfigurationKeys.WarrantListColumns,
            [new("warrantNumber", "Warrant #"), new("received", "Received"), new("validationDue", "Validation due")],
            ConfigurationKeys.WarrantListFilter,
            [new("Active", "Active"), new("All", "Every warrant")]),
        new("Protection order", ConfigurationKeys.ProtectionOrderListColumns,
            [new("type", "Type"), new("protected", "Protected"), new("issued", "Issued")],
            ConfigurationKeys.ProtectionOrderListFilter,
            [new("All", "Every order"), new("InForce", "In force")]),
    ];

    /// <summary>The catalog's settings: each person's own alone (D36), so no agency or region sets how somebody else's list looks.</summary>
    internal static IEnumerable<SettingDefinition> Definitions() => All.SelectMany(list =>
        list is { FilterKey: { } key, Filters: { } filters } ? [Columns(list), Filter(list, key, filters)] : new[] { Columns(list) });

    private static SettingDefinition Columns(ListSetting list)
    {
        var all = list.Columns.Select(c => c.Code).ToList();
        return new()
        {
            Key = list.ColumnsKey,
            Area = SettingAreas.Display,
            Title = $"{list.Name} list columns left out",
            Description = $"The columns the {list.Name.ToLowerInvariant()} list leaves out for a person. Stored as the columns left out, so one " +
                          "added in a later version shows until they leave it out. An export or a print is not changed.",
            Kind = SettingKind.ChoiceList,
            ListsLeftOut = true,
            Purpose = SettingPurpose.Experience,
            Layers = SettingLayers.User,
            AllowedValues = list.Columns,
            DefaultFor = _ => None,
            ToCanonical = v => Unknown(v, all).Count == 0 ? Write(v, all) : v,
            Check = v => Unknown(v, all) is { Count: > 0 }
                ? $"{list.ColumnsKey} must be {None}, or a comma-separated list of: {string.Join(", ", all)}."
                : null,
            // A column that a later version no longer lets people leave out shows again; the others they left out stay out.
            ResolveWith = (stored, _) => stored is null ? None : Write(stored, all),
        };
    }

    private static SettingDefinition Filter(ListSetting list, string key, IReadOnlyList<SettingChoice> filters)
    {
        var all = filters.Select(f => f.Code).ToList();
        return new()
        {
            Key = key,
            Area = SettingAreas.Display,
            Title = $"{list.Name} list starting filter",
            Description = $"The filter the {list.Name.ToLowerInvariant()} list starts with for a person when it is opened with none. The list says " +
                          "so, and offers everything in one step.",
            Kind = SettingKind.Choice,
            Purpose = SettingPurpose.Experience,
            Layers = SettingLayers.User,
            AllowedValues = filters,
            DefaultFor = _ => all[0],
            ToCanonical = v => v.Trim(),
            Check = v => all.Contains(v.Trim()) ? null : $"{key} must be one of: {string.Join(", ", all)}.",
        };
    }

    private static string[] Codes(string value) => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The codes that are no column of the list; <see cref="None"/> is one unless it stands alone.</summary>
    private static List<string> Unknown(string value, List<string> all) =>
        value.Trim() == None ? [] : Codes(value).Where(c => !all.Contains(c)).ToList();

    /// <summary>The known columns once each, in the list's order.</summary>
    private static string Write(string value, List<string> all)
    {
        var chosen = Codes(value);
        var known = all.Where(chosen.Contains).ToList();
        return known.Count == 0 ? None : string.Join(",", known);
    }
}
