using System.Text.Json;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities.Import;

/// <summary>Where an import project stands (roadmap 3.2).</summary>
public static class ImportProjectStatuses
{
    /// <summary>Extracts are being staged, mapped and rehearsed.</summary>
    public const string Preparing = "Preparing";
}

/// <summary>Why rows are kept out of staging.</summary>
public static class ImportExclusionReasons
{
    /// <summary>The source marks the record expunged: importing it would violate the order.</summary>
    public const string Expunged = "Expunged";

    /// <summary>The source deleted or voided the row and only hid it.</summary>
    public const string DeletedInSource = "DeletedInSource";

    /// <summary>A test or training record in the production source.</summary>
    public const string Test = "Test";

    public const string Other = "Other";

    public static readonly IReadOnlyList<string> All = [Expunged, DeletedInSource, Test, Other];
}

/// <summary>How an exclusion rule reads its column.</summary>
public static class ImportExclusionMatches
{
    /// <summary>The column holds one of the rule's values (compared without case or surrounding spaces).</summary>
    public const string AnyOf = "AnyOf";

    /// <summary>The column holds anything at all (an expunction date, a deleted-by user).</summary>
    public const string NotBlank = "NotBlank";

    public static readonly IReadOnlyList<string> All = [AnyOf, NotBlank];
}

/// <summary>
/// A rule that keeps rows of one source table out of staging (roadmap 3.2, decision D6): a row whose
/// <see cref="Column"/> matches is staged with its position and no content. The values are values of the legacy
/// system's own flags ("Y", "EXPUNGED"), not anybody's personal information.
/// </summary>
public sealed class ImportExclusionRule
{
    public const int ColumnMaxLength = 200;
    public const int ValueMaxLength = 200;
    public const int MaxValues = 50;
    public const int ValuesJsonMaxLength = 12_000;

    public Guid Id { get; private set; }
    public Guid ProjectId { get; private set; }

    /// <summary>The source table the rule applies to, as files name it.</summary>
    public string SourceTable { get; private set; } = string.Empty;

    /// <summary>The header of the column the rule reads.</summary>
    public string Column { get; private set; } = string.Empty;

    /// <summary>See <see cref="ImportExclusionMatches"/>.</summary>
    public string Match { get; private set; } = ImportExclusionMatches.AnyOf;

    /// <summary>The values that exclude a row, as a JSON array; empty for <see cref="ImportExclusionMatches.NotBlank"/>.</summary>
    public string ValuesJson { get; private set; } = "[]";

    /// <summary>See <see cref="ImportExclusionReasons"/>.</summary>
    public string Reason { get; private set; } = ImportExclusionReasons.Other;

    private ImportExclusionRule() { }

    internal ImportExclusionRule(Guid projectId, ImportExclusionRuleSpec spec)
    {
        Id = Guid.NewGuid();
        ProjectId = projectId;
        SourceTable = spec.SourceTable.Trim();
        Column = spec.Column.Trim();
        Match = spec.Match;
        Reason = spec.Reason;
        ValuesJson = JsonSerializer.Serialize(Normalize(spec.Values));
    }

    /// <summary>The rule's values, trimmed, without blanks or repeats.</summary>
    public IReadOnlyList<string> Values => JsonSerializer.Deserialize<List<string>>(ValuesJson) ?? [];

    /// <summary>True when the rule excludes a row whose column holds <paramref name="value"/>.</summary>
    public bool Excludes(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        return Match == ImportExclusionMatches.NotBlank
            ? text.Length > 0
            : Values.Contains(text, StringComparer.OrdinalIgnoreCase);
    }

    internal static List<string> Normalize(IEnumerable<string>? values) =>
        (values ?? [])
        .Select(v => v?.Trim() ?? string.Empty)
        .Where(v => v.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();
}

/// <summary>An exclusion rule as someone asks for it.</summary>
public sealed record ImportExclusionRuleSpec(
    string SourceTable, string Column, string Match, IReadOnlyList<string>? Values, string Reason);

/// <summary>
/// The conversion of one legacy records system of one agency (roadmap 3.2, decision D2). Its staged files, and later
/// its mappings, runs and the cross-reference of legacy keys, belong to it. <see cref="LegacySystem"/> is the name the
/// old system's keys are filed under, so it is fixed when the project is created.
/// </summary>
public sealed class ImportProject : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int NameMaxLength = 100;
    public const int LegacySystemMaxLength = 64;
    public const int DescriptionMaxLength = 2000;
    public const int SourceTableMaxLength = 100;
    public const int MaxExclusionRules = 200;

    private readonly List<ImportExclusionRule> _exclusionRules = [];

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>What the conversion team calls the project.</summary>
    public string Name { get; private set; } = string.Empty;

    /// <summary>The legacy system's name, unique per agency: the namespace of its keys.</summary>
    public string LegacySystem { get; private set; } = string.Empty;

    /// <summary>Notes: who extracts, how, what was agreed.</summary>
    public string? Description { get; private set; }

    /// <summary>See <see cref="ImportProjectStatuses"/>.</summary>
    public string Status { get; private set; } = ImportProjectStatuses.Preparing;

    public IReadOnlyList<ImportExclusionRule> ExclusionRules => _exclusionRules;

    private ImportProject() { } // EF Core materialization

    public static ImportProject Create(Guid jurisdictionId, Guid agencyId, string name, string legacySystem, string? description)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty)
            throw new DomainException("import.project.agency", "An import project belongs to an agency.");

        var project = new ImportProject
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Name = Required(name, NameMaxLength, "import.project.name", "Give the project a name."),
            LegacySystem = Required(legacySystem, LegacySystemMaxLength, "import.project.legacy-system", "Name the legacy system."),
            Description = Optional(description, DescriptionMaxLength, "import.project.description"),
        };
        project.AddDomainEvent(new ImportProjectCreatedDomainEvent(project.Id, project.Name, project.LegacySystem));
        return project;
    }

    /// <summary>Changes the name and notes. The legacy system's name does not change: keys are filed under it.</summary>
    public void UpdateDetails(string name, string? description)
    {
        var newName = Required(name, NameMaxLength, "import.project.name", "Give the project a name.");
        var newDescription = Optional(description, DescriptionMaxLength, "import.project.description");
        if (newName == Name && newDescription == Description)
            return;

        Name = newName;
        Description = newDescription;
        AddDomainEvent(new ImportProjectUpdatedDomainEvent(Id, Name));
    }

    /// <summary>
    /// Replaces the exclusion rules of <paramref name="sourceTable"/>. Returns false when they were already these.
    /// Rules only ever keep content out: removing a rule does not bring back what it emptied.
    /// </summary>
    public bool SetExclusionRules(string sourceTable, IReadOnlyList<ImportExclusionRuleSpec> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var table = Required(sourceTable, SourceTableMaxLength, "import.source-table", "Name the source table.");

        foreach (var rule in rules)
        {
            if (!string.Equals(rule.SourceTable?.Trim(), table, StringComparison.OrdinalIgnoreCase))
                throw new DomainException("import.exclusion.table", "Every rule belongs to the source table being set.");
            Required(rule.Column, ImportExclusionRule.ColumnMaxLength, "import.exclusion.column", "Name the column the rule reads.");
            if (!ImportExclusionMatches.All.Contains(rule.Match))
                throw new DomainException("import.exclusion.match", "Choose how the rule reads its column.");
            if (!ImportExclusionReasons.All.Contains(rule.Reason))
                throw new DomainException("import.exclusion.reason", "Choose why the rows are excluded.");

            var values = ImportExclusionRule.Normalize(rule.Values);
            if (rule.Match == ImportExclusionMatches.AnyOf && values.Count == 0)
                throw new DomainException("import.exclusion.values", "List at least one value that excludes a row.");
            if (rule.Match == ImportExclusionMatches.NotBlank && values.Count > 0)
                throw new DomainException("import.exclusion.values", "A rule for any value lists none.");
            if (values.Count > ImportExclusionRule.MaxValues || values.Any(v => v.Length > ImportExclusionRule.ValueMaxLength))
                throw new DomainException("import.exclusion.values",
                    $"A rule lists at most {ImportExclusionRule.MaxValues} values of at most {ImportExclusionRule.ValueMaxLength} characters.");
        }

        var existing = _exclusionRules.Where(r => IsTable(r, table)).ToList();
        if (Same(existing, rules))
            return false;

        if (_exclusionRules.Count - existing.Count + rules.Count > MaxExclusionRules)
            throw new DomainException("import.exclusion.count", $"A project has at most {MaxExclusionRules} exclusion rules.");

        _exclusionRules.RemoveAll(r => IsTable(r, table));
        _exclusionRules.AddRange(rules.Select(r => new ImportExclusionRule(Id, r with { SourceTable = table })));
        AddDomainEvent(new ImportExclusionRulesChangedDomainEvent(Id, table, rules.Count));
        return true;
    }

    /// <summary>The rules for <paramref name="sourceTable"/>.</summary>
    public IReadOnlyList<ImportExclusionRule> ExclusionRulesFor(string sourceTable)
        => _exclusionRules.Where(r => IsTable(r, sourceTable.Trim())).ToList();

    private static bool IsTable(ImportExclusionRule rule, string table)
        => string.Equals(rule.SourceTable, table, StringComparison.OrdinalIgnoreCase);

    private static bool Same(List<ImportExclusionRule> existing, IReadOnlyList<ImportExclusionRuleSpec> rules)
    {
        static string Key(string column, string match, string reason, IEnumerable<string> values)
            => string.Join('\u001f', new[] { column.Trim().ToUpperInvariant(), match, reason }
                .Concat(values.Select(v => v.ToUpperInvariant()).Order(StringComparer.Ordinal)));

        var before = existing.Select(r => Key(r.Column, r.Match, r.Reason, r.Values)).Order(StringComparer.Ordinal);
        var after = rules.Select(r => Key(r.Column, r.Match, r.Reason, ImportExclusionRule.Normalize(r.Values))).Order(StringComparer.Ordinal);
        return before.SequenceEqual(after, StringComparer.Ordinal);
    }

    internal static string Required(string? value, int maxLength, string code, string message)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0)
            throw new DomainException(code, message);
        if (text.Length > maxLength)
            throw new DomainException(code, $"Keep it to {maxLength} characters.");
        return text;
    }

    private static string? Optional(string? value, int maxLength, string code)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        if (text.Length > maxLength)
            throw new DomainException(code, $"Keep it to {maxLength} characters.");
        return text;
    }
}
