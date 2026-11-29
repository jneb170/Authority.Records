using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities.Import;

/// <summary>Where an extract stands (roadmap 3.2, "Extracts").</summary>
public static class ImportExtractStatuses
{
    /// <summary>Its files are still arriving.</summary>
    public const string Open = "Open";

    /// <summary>Its last file is in; it takes no more, and runs may read it.</summary>
    public const string Complete = "Complete";
}

/// <summary>How an extract holds a source table.</summary>
public static class ImportTableKinds
{
    /// <summary>The whole table as the source had it: it supersedes the table's rows from earlier extracts.</summary>
    public const string Full = "Full";

    /// <summary>Rows added or changed since the last extract; the earlier rows stay current beside them.</summary>
    public const string Delta = "Delta";

    public static readonly IReadOnlyList<string> All = [Full, Delta];
}

/// <summary>One source table as an extract holds it.</summary>
public sealed class ImportExtractTable
{
    public Guid Id { get; private set; }
    public Guid ExtractId { get; private set; }
    public string SourceTable { get; private set; } = string.Empty;

    /// <summary>See <see cref="ImportTableKinds"/>.</summary>
    public string Kind { get; private set; } = ImportTableKinds.Full;

    /// <summary>The row count the source system reported for the table (its control total), once known.</summary>
    public long? ReportedRowCount { get; private set; }

    private ImportExtractTable() { }

    internal ImportExtractTable(Guid extractId, string sourceTable, string kind)
    {
        Id = Guid.NewGuid();
        ExtractId = extractId;
        SourceTable = sourceTable;
        Kind = kind;
    }

    internal void Report(long? rowCount) => ReportedRowCount = rowCount;
}

/// <summary>
/// What was read from the legacy system at one time (roadmap 3.2, "Extracts"): the rehearsal's extract, the
/// cutover's. It records when the source was read, which orders extracts whatever order their files are uploaded in,
/// and for each source table whether it holds the table in full or as a delta. A table's part of an extract may be
/// several files. Runs read complete extracts only.
/// </summary>
public sealed class ImportExtract : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int LabelMaxLength = 100;

    private readonly List<ImportExtractTable> _tables = [];

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid ProjectId { get; private set; }

    /// <summary>What the conversion team calls it ("Rehearsal 2", "Cutover").</summary>
    public string Label { get; private set; } = string.Empty;

    /// <summary>When the source was read. Later extracts supersede or add to earlier ones in this order.</summary>
    public DateTime AsOfUtc { get; private set; }

    /// <summary>See <see cref="ImportExtractStatuses"/>.</summary>
    public string Status { get; private set; } = ImportExtractStatuses.Open;

    public DateTime? CompletedAtUtc { get; private set; }

    public IReadOnlyList<ImportExtractTable> Tables => _tables;

    private ImportExtract() { } // EF Core materialization

    public static ImportExtract Create(ImportProject project, string label, DateTime asOfUtc, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(project);
        // A day's grace for clocks and time zones; an extract read "next month" is a typing mistake.
        if (asOfUtc > nowUtc.AddDays(1))
            throw new DomainException("import.extract.as-of", "An extract cannot have been read in the future.");

        var extract = new ImportExtract
        {
            Id = Guid.NewGuid(),
            JurisdictionId = project.JurisdictionId,
            AgencyId = project.AgencyId,
            ProjectId = project.Id,
            Label = ImportProject.Required(label, LabelMaxLength, "import.extract.label", "Give the extract a label."),
            AsOfUtc = DateTime.SpecifyKind(asOfUtc, DateTimeKind.Utc),
        };
        extract.AddDomainEvent(new ImportExtractCreatedDomainEvent(extract.Id, extract.ProjectId, extract.Label, extract.AsOfUtc));
        return extract;
    }

    /// <summary>The table as this extract holds it, or null when it holds none of it yet.</summary>
    public ImportExtractTable? Table(string sourceTable)
        => _tables.FirstOrDefault(t => string.Equals(t.SourceTable, sourceTable.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Says how the extract holds <paramref name="sourceTable"/>, when its first file is staged. Every later file of
    /// the table must say the same: one extract cannot hold a table both in full and as a delta.
    /// </summary>
    public void DeclareTable(string sourceTable, string kind)
    {
        EnsureOpen();
        var table = ImportProject.Required(sourceTable, ImportProject.SourceTableMaxLength, "import.source-table", "Name the source table.");
        if (!ImportTableKinds.All.Contains(kind))
            throw new DomainException("import.extract.kind", "Say whether the extract holds the table in full or as a delta.");

        var existing = Table(table);
        if (existing is null)
            _tables.Add(new ImportExtractTable(Id, table, kind));
        else if (existing.Kind != kind)
            throw new DomainException("import.extract.kind",
                $"This extract already holds \"{existing.SourceTable}\" as {(existing.Kind == ImportTableKinds.Full ? "a full table" : "a delta")}. An extract holds a table one way.");
    }

    /// <summary>
    /// The last file is in. <paramref name="reportedRowCounts"/> are the counts the source reported per table, where
    /// known, to compare with what was staged.
    /// </summary>
    /// <param name="stagedTables">The tables that have at least one staged file; a table whose files all failed or were removed is dropped.</param>
    public void Complete(IReadOnlyCollection<string> stagedTables, IReadOnlyDictionary<string, long>? reportedRowCounts, DateTime nowUtc)
    {
        EnsureOpen();
        _tables.RemoveAll(t => !stagedTables.Contains(t.SourceTable, StringComparer.OrdinalIgnoreCase));
        if (_tables.Count == 0)
            throw new DomainException("import.extract.empty", "An extract with no staged file cannot be completed.");

        foreach (var (name, count) in reportedRowCounts ?? new Dictionary<string, long>())
        {
            var table = Table(name) ?? throw new DomainException("import.extract.table",
                $"This extract holds no table \"{name}\" to report a row count for.");
            if (count < 0)
                throw new DomainException("import.extract.row-count", "A row count is not negative.");
            table.Report(count);
        }

        Status = ImportExtractStatuses.Complete;
        CompletedAtUtc = nowUtc;
        AddDomainEvent(new ImportExtractCompletedDomainEvent(Id, ProjectId, Label, _tables.Count));
    }

    /// <summary>Opens a completed extract again, to add or remove a file. Runs stop reading it until it is complete again.</summary>
    public void Reopen()
    {
        if (Status == ImportExtractStatuses.Open)
            return;
        Status = ImportExtractStatuses.Open;
        CompletedAtUtc = null;
        AddDomainEvent(new ImportExtractReopenedDomainEvent(Id, ProjectId, Label));
    }

    public void EnsureOpen()
    {
        if (Status != ImportExtractStatuses.Open)
            throw new DomainException("import.extract.complete", "This extract is complete. Reopen it to change its files.");
    }
}
