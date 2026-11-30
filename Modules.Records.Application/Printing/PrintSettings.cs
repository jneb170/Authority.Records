using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Printing;

/// <summary>
/// What an agency chose for its prints and exports (1.7), each with its code default when unset or invalid. Read
/// fresh for every print or export, from the agency's own configuration rows. The sections are those printed by default:
/// every section the agency did not leave out (<see cref="PrintSections.PrintedByDefault"/>).
/// </summary>
/// <param name="HeaderText">The heading on every print: the agency's setting, else its name.</param>
/// <param name="Marking">The full handling line: the fixed internal-copy line, then the agency's own wording.</param>
public sealed record PrintSettings(
    string HeaderText,
    string Marking,
    IReadOnlyList<string> IncidentSections,
    IReadOnlyList<string> ArrestSections,
    IReadOnlyList<string> CaseSections,
    int ExportMaxRows)
{
    private static readonly string[] Keys =
    [
        ConfigurationKeys.PrintHeaderText, ConfigurationKeys.PrintMarking, ConfigurationKeys.IncidentPrintSectionsOff,
        ConfigurationKeys.ArrestPrintSectionsOff, ConfigurationKeys.CasePrintSectionsOff, ConfigurationKeys.ExportMaxRows,
    ];

    public static async Task<PrintSettings> ReadAsync(
        IApplicationDbContext db, ICaseAssigneeDirectory directory, Guid agencyId, CancellationToken cancellationToken)
    {
        var values = await db.AgencyConfigurations.AsNoTracking()
            .Where(c => c.AgencyId == agencyId && Keys.Contains(c.Key))
            .ToDictionaryAsync(c => c.Key, c => c.Value, cancellationToken);

        string? Value(string key) => values.TryGetValue(key, out var v) ? v : null;

        var header = Value(ConfigurationKeys.PrintHeaderText)?.Trim();
        if (string.IsNullOrEmpty(header) || header.Length > ConfigurationKeys.MaxPrintHeaderTextLength)
            header = await directory.GetAgencyNameAsync(agencyId, cancellationToken) ?? "Police records";

        return new PrintSettings(
            header,
            MarkingFrom(Value(ConfigurationKeys.PrintMarking)),
            PrintSections.PrintedByDefault(Value(ConfigurationKeys.IncidentPrintSectionsOff), PrintSections.Incident),
            PrintSections.PrintedByDefault(Value(ConfigurationKeys.ArrestPrintSectionsOff), PrintSections.Arrest),
            PrintSections.PrintedByDefault(Value(ConfigurationKeys.CasePrintSectionsOff), PrintSections.CaseReport),
            ExportRows(Value(ConfigurationKeys.ExportMaxRows)));
    }

    /// <summary>What an export needs: the agency's row cap and the full handling line (internal-copy line, then the agency's marking).</summary>
    public static async Task<(int MaxRows, string Marking)> ExportSettingsAsync(
        IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        string[] keys = [ConfigurationKeys.ExportMaxRows, ConfigurationKeys.PrintMarking];
        var values = await db.AgencyConfigurations.AsNoTracking()
            .Where(c => c.AgencyId == agencyId && keys.Contains(c.Key))
            .Select(c => new { c.Key, c.Value })
            .ToListAsync(cancellationToken);
        string? Value(string key) => values.FirstOrDefault(v => v.Key == key)?.Value;

        return (ExportRows(Value(ConfigurationKeys.ExportMaxRows)), MarkingFrom(Value(ConfigurationKeys.PrintMarking)));
    }

    /// <summary>The internal-copy line, which cannot be removed, then the agency's marking or the default.</summary>
    internal static string MarkingFrom(string? setting)
    {
        var own = setting is null ? ConfigurationKeys.DefaultPrintMarking : setting.Trim();
        if (own.Length > ConfigurationKeys.MaxPrintMarkingLength)
            own = ConfigurationKeys.DefaultPrintMarking;
        return own.Length == 0 ? ConfigurationKeys.PrintInternalCopyLine : $"{ConfigurationKeys.PrintInternalCopyLine} {own}";
    }

    internal static int ExportRows(string? setting) =>
        int.TryParse(setting?.Trim(), out var rows) && rows is >= ConfigurationKeys.MinExportMaxRows and <= ConfigurationKeys.MaxExportMaxRows
            ? rows
            : ConfigurationKeys.DefaultExportMaxRows;
}
