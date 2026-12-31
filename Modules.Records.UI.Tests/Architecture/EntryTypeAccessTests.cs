using System.Text.RegularExpressions;

namespace Modules.Records.UI.Tests.Architecture;

/// <summary>
/// Roadmap 4.13, entry by type, E5: the type a report began from is an aid to entry and nothing else. What a report is stays
/// what its offenses and charges say, so no print, release copy, export, search, list, count, report builder, NIBRS code,
/// permission, readiness rule or retention rule may read the type. These are the only source files that may name an agency's
/// types, or the type and pattern a report keeps, each with why. A file that starts to read them fails until it is listed here
/// on purpose, and an entry whose file no longer needs it fails too.
/// </summary>
public sealed partial class EntryTypeAccessTests
{
    private static readonly Dictionary<string, string> Readers = new(StringComparer.Ordinal)
    {
        // What a type is.
        ["Modules.Records.Domain/Common/EntryPatterns.cs"] = "The patterns and what a type may say inside one.",
        ["Modules.Records.Domain/Entities/ReportEntryType.cs"] = "The type.",
        ["Modules.Records.Domain/DomainEvents/ReportEntryTypeDomainEvents.cs"] = "A change to the list, for the audit trail.",
        ["Shared.Infrastructure/Audit/AuditLogEntryFactory.cs"] = "Words those changes, and a draft's change of type, for the audit trail.",

        // The list: its defaults, the administrator's requests, the officer's choices.
        ["Modules.Records.Application/Incidents/EntryTypes/EntryTypeDefaults.cs"] = "Gives an agency its twelve defaults.",
        ["Modules.Records.Application/Incidents/EntryTypes/EntryTypeRequests.cs"] = "The entry type requests: the list, a save, on or off, the order, the choices for entry.",
        ["Modules.Records.Application/Incidents/EntryTypes/EntryTypeCharges.cs"] = "The charges a type names, looked up in the agency's catalog.",
        ["Modules.Records.Application/Configurations/Transfer/ConfigurationEntryTypes.cs"] = "The configuration file's section: the list alone.",
        ["Modules.Records.Application/Configurations/Transfer/AgencyConfigurationDocument.cs"] = "The file's shape of a type, and what a file may say of one.",
        ["Modules.Records.UI/Api/EntryTypeApiEndpoints.cs"] = "The routes of those requests and of the change of a draft's type.",

        // The report: begun from a type, changed to another while a draft, and its answer while a draft.
        ["Modules.Records.Domain/Entities/Incident.EntryType.cs"] = "The report's two columns and its change of type.",
        ["Modules.Records.Domain/DomainEvents/IncidentEntryTypeChangedDomainEvent.cs"] = "A draft's change of type, for the audit trail.",
        ["Modules.Records.Domain/Entities/Incident.cs"] = "A new report begins from its type.",
        ["Modules.Records.Domain/Factories/CreateIncidentRequest.cs"] = "Carries the type to the new report.",
        ["Modules.Records.Application/Incidents/Commands/CreateIncident/CreateIncidentCommand.cs"] = "The create request names the type.",
        ["Modules.Records.Application/Incidents/Commands/CreateIncident/CreateIncidentHandler.cs"] = "The create handler: looks the type up in the report's own agency.",
        ["Modules.Records.Application/Incidents/Validators/CreateIncidentCommandValidator.cs"] = "The create request's type is an id or nothing.",
        ["Modules.Records.Application/Incidents/EntryTypes/ChangeIncidentEntryType.cs"] = "Changes a draft's type.",
        ["Modules.Records.Application/Incidents/EntryTypes/IncidentEntryTypeReader.cs"] = "The report's answer: the type, of a draft only.",
        ["Modules.Records.Application/DTOs/IncidentDto.cs"] = "The report's answer carries it while the report is a draft.",
        ["Modules.Records.Application/Incidents/Queries/GetIncidentById/GetIncidentByIdHandler.cs"] = "Sets it on the answer through the reader, never on a report read as recorded.",
        ["Modules.Records.Application/Incidents/Queries/GetIncidentByRecordNumber/GetIncidentByRecordNumberHandler.cs"] = "The same, for a report read by its number.",
        ["Modules.Records.UI/Api/ApiContracts.cs"] = "The create body names the type.",
        ["Modules.Records.UI/Api/IncidentApiEndpoints.cs"] = "Passes the create body's type on.",
        ["Modules.Records.UI/Api/CallApiEndpoints.cs"] = "The same, for a report made from a call.",

        // The tables.
        ["Modules.Records.Application/Abstractions/IApplicationDbContext.cs"] = "Declares the table.",
        ["Shared.Infrastructure/Persistence/AppDbContext.cs"] = "Declares the table.",
        ["Shared.Infrastructure/Persistence/Configurations/ReportEntryTypeConfiguration.cs"] = "Maps the table.",
        ["Shared.Infrastructure/Persistence/Configurations/IncidentConfiguration.cs"] = "Maps the report's columns.",
        ["Modules.Records.Application/CourtOrderRegister/CourtOrderStoreCatalog.cs"] = "Names every table, to say this one holds no person's data.",
        ["Modules.Records.Application/Abstractions/DeletedRecordCatalog.cs"] = "Names every audited kind, to say a type is not a record that is deleted.",
        ["Modules.Records.Application/Common/Audit/Values/AuditValueCatalog.cs"] = "Names every kind of row, to say that a change to an agency's type keeps its old and new values in the audit log.",

        // The whole new report saved at once (PR 9a): it hands the type to the create, as the create's own request does.
        ["Modules.Records.Application/Incidents/Commands/StartReport/StartReportCommand.cs"] = "The request that saves a whole new report carries the type it begins from.",
        ["Modules.Records.Application/Incidents/Commands/StartReport/StartReportHandler.cs"] = "It finds the type before the number is taken, then hands it to the create.",
        ["Modules.Records.UI/Api/StartReportContracts.cs"] = "The HTTP request of the same.",
    };

    [Fact]
    public void Only_the_listed_files_read_an_agencys_types_or_the_type_a_report_began_from()
    {
        var matching = SettingsTableAccessTests.Sources().Where(f => TypeRead().IsMatch(f.Code)).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);

        var offenders = matching.Where(p => !Readers.ContainsKey(p)).Order(StringComparer.Ordinal).ToList();
        Assert.True(offenders.Count == 0,
            "These files read an agency's entry types or the type a report began from (roadmap 4.13, entry by type, E5). The type is an aid to entry: "
            + "a print, release copy, export, search, list, count, check or state report reads the report's offenses and charges instead. "
            + "If the file is part of entry, list it here with why:\n" + string.Join("\n", offenders));

        var stale = Readers.Keys.Where(p => !matching.Contains(p)).Order(StringComparer.Ordinal).ToList();
        Assert.True(stale.Count == 0, "These files are listed but no longer need it. Take them off the list:\n" + string.Join("\n", stale));
    }

    /// <summary>
    /// The front end's readers: the entry page and its list, which start a report from a type, and the administrator's screen
    /// of the types. A list, a print or a search shows what the report says instead. A draft's own screen may read the type (E5),
    /// through a helper kept in the entry folder: its "Change type", and its header's title (<c>draftType.ts</c>).
    /// </summary>
    private static readonly string[] WebFolders = ["web/src/features/incidents/entry/", "web/src/features/entry-types/"];

    [Fact]
    public void In_the_front_end_only_entry_and_the_administrators_screen_read_the_types()
    {
        var root = SettingsTableAccessTests.RepositoryRoot();
        var matching = Directory.EnumerateFiles(Path.Combine(root, "web", "src"), "*.ts*", SearchOption.AllDirectories)
            .Select(f => (Path: Path.GetRelativePath(root, f).Replace('\\', '/'), File: f))
            // The types generated from the API's document name every answer; they read none.
            .Where(f => !f.Path.EndsWith("/schema.gen.ts", StringComparison.Ordinal) && !f.Path.Contains(".test.", StringComparison.Ordinal))
            .Where(f => File.ReadLines(f.File).Any(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && WebTypeRead().IsMatch(l)))
            .Select(f => f.Path).Order(StringComparer.Ordinal).ToList();

        var offenders = matching.Where(p => !WebFolders.Any(f => p.StartsWith(f, StringComparison.Ordinal))).ToList();
        Assert.True(offenders.Count == 0,
            "These files of the front end read an agency's entry types or the type a report began from (roadmap 4.13, entry by type, E5). "
            + "Show what the report's offenses and charges say instead:\n" + string.Join("\n", offenders));
        Assert.All(WebFolders, folder => Assert.Contains(matching, p => p.StartsWith(folder, StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("  const theft = incident.entryType?.pattern === 'Theft';", true)]
    [InlineData("  const { entryType } = incident;", true)]
    [InlineData("    entryTypeId: page.type.id,", true)]
    [InlineData("export type EntryChoice = components['schemas']['EntryTypeChoiceDto'];", true)]
    [InlineData("  queryFn: () => unwrap(() => api.GET('/api/v1/entry-types/for-entry')),", true)]
    // The administrator's screen has a route and a menu entry, which read no type.
    [InlineData("import { entryTypeRoutes } from './features/entry-types/routes';", false)]
    [InlineData("        to: '/entry-types',", false)]
    public void The_front_ends_scan_finds_a_read_of_the_type_and_nothing_else(string line, bool found) => Assert.Equal(found, WebTypeRead().IsMatch(line));

    [Theory]
    [InlineData("        var type = await db.ReportEntryTypes.FirstAsync(ct);", true)]
    [InlineData("    public ReportEntryType? From { get; }", true)]
    [InlineData("        if (incident.EntryTypeId is not null)", true)]
    [InlineData("        var theft = incident.EntryPattern == \"Theft\";", true)]
    [InlineData("        var name = dto.EntryType?.Name;", true)]
    [InlineData("        return new IncidentEntryTypeDto(id, name, pattern);", true)]
    [InlineData("        catch (ReportEntryTypeSavedDomainEvent saved)", true)]
    [InlineData("        if (dto is { EntryType: not null })", true)]
    [InlineData("        var theft = dto is { Status: 0, EntryType.Pattern: \"Theft\" };", true)]
    // The list's own helpers and the patterns' names are not a read of a report's type.
    [InlineData("        await EntryTypeDefaults.EnsureAsync(db, tenant, ct);", false)]
    [InlineData("        var codes = EntryPatterns.Get(pattern).OffenseCodes;", false)]
    [InlineData("        var rows = plan.EntryTypes;", false)]
    [InlineData("            .Where(r => r.AggregateId == item.Id && r.EventType == EntryType)", false)]
    public void The_scan_finds_a_read_of_the_type_and_nothing_else(string line, bool found) => Assert.Equal(found, TypeRead().IsMatch(line));

    /// <summary>
    /// The table and its entity, a change event of the list, the report's two columns, the type's id on a request, the answer's own
    /// shape, and a read of the type from a request or an answer (<c>.EntryType</c>, or in a property pattern <c>EntryType:</c> and
    /// <c>EntryType.Name:</c>; the name alone is also the audit chain's word for a kind of entry).
    /// </summary>
    [GeneratedRegex(@"\b(ReportEntryTypes?|ReportEntryType\w*DomainEvent|EntryTypeId|EntryPattern|IncidentEntryType\w*)\b|\.EntryType\b|\bEntryType(\.\w+)*\s*:")]
    private static partial Regex TypeRead();

    /// <summary>The report's type on an answer or a request, the shapes the API answers types in, and its routes.</summary>
    [GeneratedRegex(@"\bentryType(Id)?\b|\b(Incident|Report)?EntryType\w*Dto\b|/api/v1/entry-types\b")]
    private static partial Regex WebTypeRead();
}
