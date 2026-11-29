using System.Text.Json;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities.Import;

/// <summary>Where a staged extract file stands (roadmap 3.2).</summary>
public static class ImportFileStatuses
{
    /// <summary>Its rows are being written.</summary>
    public const string Staging = "Staging";

    /// <summary>Every row is in staging and the file's hash is recorded.</summary>
    public const string Staged = "Staged";

    /// <summary>It could not be read; it holds no rows.</summary>
    public const string Failed = "Failed";

    /// <summary>A later file replaced it; runs no longer read it. Its rows stay until removed.</summary>
    public const string Superseded = "Superseded";

    /// <summary>Someone removed it; its rows are gone and its hash and counts remain.</summary>
    public const string Removed = "Removed";

    /// <summary>The statuses whose rows count as the project's current data.</summary>
    public static bool IsCurrent(string status) => status is Staging or Staged;
}

/// <summary>Whether a file is a source table's whole extract or only what changed (roadmap 3.2, "Full and delta files").</summary>
public static class ImportFileKinds
{
    /// <summary>The table's complete extract: it replaces the table's earlier files.</summary>
    public const string Full = "Full";

    /// <summary>Rows added or changed since the earlier files, which stay current beside it.</summary>
    public const string Delta = "Delta";

    public static readonly IReadOnlyList<string> All = [Full, Delta];
}

/// <summary>What the reader counted while a file was staged.</summary>
public sealed record ImportFileCounts(long Rows, long Excluded, long Malformed, long BlankLines);

/// <summary>
/// One extract file of an import project (roadmap 3.2, decisions D4 and D5): which source table it is, how it was
/// read, its size, its SHA-256 and its counts. The file's bytes are not kept; its rows are, verbatim, as
/// <see cref="ImportStagedRow"/>. The hash proves which file was loaded.
/// </summary>
public sealed class ImportSourceFile : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int FileNameMaxLength = 260;
    public const int EncodingMaxLength = 32;
    public const int FailureCodeMaxLength = 40;
    public const int FailureMessageMaxLength = 1000;
    public const int Sha256Length = 64;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid ProjectId { get; private set; }

    /// <summary>The legacy table (or view) the file is an extract of, as the conversion team names it.</summary>
    public string SourceTable { get; private set; } = string.Empty;

    /// <summary>The name the file arrived under, without a path.</summary>
    public string FileName { get; private set; } = string.Empty;

    /// <summary>See <see cref="ImportFileKinds"/>.</summary>
    public string Kind { get; private set; } = ImportFileKinds.Full;

    /// <summary>The delimiter the file was read with, one character.</summary>
    public string Delimiter { get; private set; } = ",";

    /// <summary>The encoding the sender declared.</summary>
    public string DeclaredEncoding { get; private set; } = string.Empty;

    /// <summary>The encoding the text was read in: the declared one, or the one a byte-order mark named.</summary>
    public string? EncodingRead { get; private set; }

    /// <summary>The header names, in file order, as a JSON array. Empty until the header was read.</summary>
    public string HeadersJson { get; private set; } = "[]";

    public long SizeBytes { get; private set; }

    /// <summary>The SHA-256 of the file's bytes as received, hex; null until the file is staged.</summary>
    public string? Sha256 { get; private set; }

    /// <summary>Rows after the header, excluded ones included; blank lines are not rows.</summary>
    public long RowCount { get; private set; }

    /// <summary>Rows an exclusion rule kept out of staging: their position is recorded, their content is not.</summary>
    public long ExcludedRowCount { get; private set; }

    /// <summary>Rows whose field count differs from the header's. Staged as they are; they never load.</summary>
    public long MalformedRowCount { get; private set; }

    public long BlankLineCount { get; private set; }

    /// <summary>See <see cref="ImportFileStatuses"/>.</summary>
    public string Status { get; private set; } = ImportFileStatuses.Staging;

    /// <summary>Why the file failed: a <c>DelimitedTextException</c> code or <c>limit</c>, <c>duplicate</c>, <c>error</c>.</summary>
    public string? FailureCode { get; private set; }

    /// <summary>The reason in words. Never holds a row's content.</summary>
    public string? FailureMessage { get; private set; }

    public DateTime? StagedAtUtc { get; private set; }

    /// <summary>When rows were last written while staging: a file in <c>Staging</c> with no recent progress was abandoned.</summary>
    public DateTime? LastProgressAtUtc { get; private set; }

    public DateTime? RemovedAtUtc { get; private set; }
    public Guid? RemovedByUserId { get; private set; }

    private ImportSourceFile() { } // EF Core materialization

    /// <summary>The header names, in file order.</summary>
    public IReadOnlyList<string> Headers => JsonSerializer.Deserialize<List<string>>(HeadersJson) ?? [];

    /// <summary>A file whose rows are about to be staged.</summary>
    public static ImportSourceFile Begin(
        ImportProject project, string sourceTable, string fileName, string kind, char delimiter, string declaredEncoding)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (!ImportFileKinds.All.Contains(kind))
            throw new DomainException("import.file.kind", "Say whether the file is the table's full extract or a delta.");
        return new ImportSourceFile
        {
            Id = Guid.NewGuid(),
            JurisdictionId = project.JurisdictionId,
            AgencyId = project.AgencyId,
            ProjectId = project.Id,
            SourceTable = ImportProject.Required(sourceTable, ImportProject.SourceTableMaxLength, "import.source-table", "Name the source table."),
            FileName = ImportProject.Required(WithoutPath(fileName), FileNameMaxLength, "import.file.name", "The file needs a name."),
            Delimiter = delimiter.ToString(),
            DeclaredEncoding = ImportProject.Required(declaredEncoding, EncodingMaxLength, "import.file.encoding", "Say which encoding the file is in."),
            Kind = kind,
        };
    }

    /// <summary>The name after the last slash of either kind: a browser on Windows may send a whole path, and a path is nobody's business.</summary>
    private static string WithoutPath(string? fileName)
    {
        var name = fileName ?? string.Empty;
        return name[(name.LastIndexOfAny(['/', '\\']) + 1)..];
    }

    /// <summary>Records the header once it is read, before any row is staged.</summary>
    public void RecordHeader(IReadOnlyList<string> headers, string encodingRead)
    {
        EnsureStaging();
        HeadersJson = JsonSerializer.Serialize(headers);
        EncodingRead = encodingRead;
    }

    /// <summary>Rows were written; <paramref name="rowsSoFar"/> is how many the reader has passed.</summary>
    public void RecordProgress(long rowsSoFar, DateTime nowUtc)
    {
        EnsureStaging();
        RowCount = rowsSoFar;
        LastProgressAtUtc = nowUtc;
    }

    /// <summary>True for a file still marked as staging whose last progress (or start) is older than <paramref name="after"/>.</summary>
    public bool IsAbandoned(DateTime nowUtc, TimeSpan after)
        => Status == ImportFileStatuses.Staging && nowUtc - (LastProgressAtUtc ?? CreatedAt) > after;

    /// <summary>Every row is in staging.</summary>
    public void CompleteStaging(string sha256, long sizeBytes, ImportFileCounts counts, DateTime nowUtc)
    {
        EnsureStaging();
        if (sha256 is not { Length: Sha256Length })
            throw new DomainException("import.file.hash", "A staged file records its SHA-256.");

        Sha256 = sha256;
        SizeBytes = sizeBytes;
        RowCount = counts.Rows;
        ExcludedRowCount = counts.Excluded;
        MalformedRowCount = counts.Malformed;
        BlankLineCount = counts.BlankLines;
        Status = ImportFileStatuses.Staged;
        StagedAtUtc = nowUtc;
        AddDomainEvent(new ImportFileStagedDomainEvent(
            Id, ProjectId, SourceTable, FileName, Sha256, SizeBytes, RowCount, ExcludedRowCount, MalformedRowCount));
    }

    /// <summary>The file could not be read. The caller removes whatever rows were written.</summary>
    public void Fail(string code, string message, long sizeBytes)
    {
        EnsureStaging();
        Status = ImportFileStatuses.Failed;
        FailureCode = Truncate(code, FailureCodeMaxLength);
        FailureMessage = Truncate(message, FailureMessageMaxLength);
        SizeBytes = sizeBytes;
        RowCount = ExcludedRowCount = MalformedRowCount = BlankLineCount = 0;
        AddDomainEvent(new ImportFileStagingFailedDomainEvent(Id, ProjectId, SourceTable, FileName, FailureCode));
    }

    /// <summary>A later file replaced this one.</summary>
    public void Supersede(Guid byFileId)
    {
        if (Status != ImportFileStatuses.Staged)
            throw new DomainException("import.file.status", "Only a staged file can be replaced.");
        Status = ImportFileStatuses.Superseded;
        AddDomainEvent(new ImportFileSupersededDomainEvent(Id, ProjectId, SourceTable, byFileId));
    }

    /// <summary>
    /// The file is taken out of the project. The caller deletes its rows and profile, and refuses a file that is
    /// still being staged unless it was abandoned (<see cref="IsAbandoned"/>).
    /// </summary>
    public void Remove(Guid userId, DateTime nowUtc)
    {
        if (Status == ImportFileStatuses.Removed)
            return;
        Status = ImportFileStatuses.Removed;
        RemovedAtUtc = nowUtc;
        RemovedByUserId = userId;
        AddDomainEvent(new ImportFileRemovedDomainEvent(Id, ProjectId, SourceTable, FileName));
    }

    /// <summary>Rows were emptied after staging, by a rule added later or by hand.</summary>
    public void RecordEmptiedRows(long count, string reason)
    {
        if (count <= 0)
            return;
        ExcludedRowCount += count;
        AddDomainEvent(new ImportStagedRowsEmptiedDomainEvent(Id, ProjectId, SourceTable, count, reason));
    }

    private void EnsureStaging()
    {
        if (Status != ImportFileStatuses.Staging)
            throw new DomainException("import.file.status", "The file is no longer being staged.");
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];
}

/// <summary>What a staged row was flagged with as it was read.</summary>
[Flags]
public enum ImportRowFlags
{
    None = 0,

    /// <summary>Its field count differs from the header's.</summary>
    Malformed = 1,

    /// <summary>A NUL character was removed from one of its fields.</summary>
    ControlCharactersRemoved = 2,

    /// <summary>Text followed a closing quote inside a field.</summary>
    IrregularQuoting = 4
}

/// <summary>
/// One row of an extract, exactly as the file had it (roadmap 3.2, decision D5): written once and never changed. The
/// only thing that can happen to it afterwards is that its content is emptied, by an exclusion rule or by hand
/// (decision D6). An excluded row never had content here. Not an aggregate: a row raises no events and has no audit
/// row of its own.
/// </summary>
public sealed class ImportStagedRow : IMultiTenant, IAgencyOwned
{
    public const int RowHashLength = 64;

    public Guid FileId { get; private set; }

    /// <summary>1 for the first row after the header.</summary>
    public long RowNumber { get; private set; }

    /// <summary>The line of the file the row starts on, 1 being the header's.</summary>
    public long LineNumber { get; private set; }

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The fields as text, in file order, as a JSON array. Null when the row is excluded or emptied.</summary>
    public string? ValuesJson { get; private set; }

    /// <summary>
    /// SHA-256 over the fields, hex: the same row in a later extract has the same hash wherever it sits. Null with
    /// the content, since a hash would let someone confirm a guess at what an expunged row said.
    /// </summary>
    public string? RowHash { get; private set; }

    public ImportRowFlags Flags { get; private set; }

    /// <summary>The rule that kept the content out, when one did.</summary>
    public Guid? ExclusionRuleId { get; private set; }

    /// <summary>See <see cref="ImportExclusionReasons"/>; set when the row has no content.</summary>
    public string? ExclusionReason { get; private set; }

    /// <summary>When the content was emptied after staging; null for a row excluded at intake.</summary>
    public DateTime? EmptiedAtUtc { get; private set; }

    private ImportStagedRow() { } // EF Core materialization

    /// <summary>True when the row has no content: excluded at intake or emptied since.</summary>
    public bool IsExcluded => ValuesJson is null;

    /// <summary>The fields, in file order; empty for an excluded row.</summary>
    public IReadOnlyList<string> Values
        => ValuesJson is null ? [] : JsonSerializer.Deserialize<List<string>>(ValuesJson) ?? [];

    public static ImportStagedRow Staged(
        ImportSourceFile file, long rowNumber, long lineNumber, IReadOnlyList<string> values, string rowHash, ImportRowFlags flags)
        => new()
        {
            FileId = file.Id,
            JurisdictionId = file.JurisdictionId,
            AgencyId = file.AgencyId,
            RowNumber = rowNumber,
            LineNumber = lineNumber,
            ValuesJson = JsonSerializer.Serialize(values),
            RowHash = rowHash,
            Flags = flags,
        };

    /// <summary>A row an exclusion rule matched at intake: its position, the rule, and nothing of what it said.</summary>
    public static ImportStagedRow Excluded(ImportSourceFile file, long rowNumber, long lineNumber, ImportExclusionRule rule)
        => new()
        {
            FileId = file.Id,
            JurisdictionId = file.JurisdictionId,
            AgencyId = file.AgencyId,
            RowNumber = rowNumber,
            LineNumber = lineNumber,
            ExclusionRuleId = rule.Id,
            ExclusionReason = rule.Reason,
        };

    /// <summary>Empties the content. Returns false when it was already empty.</summary>
    public bool Empty(Guid? ruleId, string reason, DateTime nowUtc)
    {
        if (ValuesJson is null)
            return false;
        ValuesJson = null;
        RowHash = null;
        Flags = ImportRowFlags.None;
        ExclusionRuleId = ruleId;
        ExclusionReason = reason;
        EmptiedAtUtc = nowUtc;
        return true;
    }
}

/// <summary>
/// What one column of a staged file looks like (roadmap 3.2, "Profile"), computed as the file is read. Values are
/// listed with their counts only when the column has few distinct values, which is what a code column looks like; a
/// column of names or numbers lists none. It describes the rows staged at intake: rows emptied later still count.
/// </summary>
public sealed class ImportColumnProfile : IMultiTenant, IAgencyOwned
{
    /// <summary>A column with more distinct values than this lists none of them.</summary>
    public const int ListedValuesLimit = 200;

    /// <summary>Distinct values are counted exactly up to this many.</summary>
    public const int DistinctCountLimit = 1000;

    public const int HeaderMaxLength = 400;

    public Guid FileId { get; private set; }

    /// <summary>The column's position in the file, from 0.</summary>
    public int Ordinal { get; private set; }

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public string Header { get; private set; } = string.Empty;

    /// <summary>Rows where the column holds something other than spaces.</summary>
    public long NonBlankCount { get; private set; }

    /// <summary>Distinct non-blank values (trimmed, without case), exact unless <see cref="DistinctCountCapped"/>.</summary>
    public int DistinctCount { get; private set; }

    /// <summary>True when there are more distinct values than <see cref="DistinctCountLimit"/>.</summary>
    public bool DistinctCountCapped { get; private set; }

    public int MinLength { get; private set; }
    public int MaxLength { get; private set; }

    /// <summary>Values shaped like a date (<c>2009-04-12</c>, <c>4/12/2009</c>, <c>20090412</c>).</summary>
    public long DateLikeCount { get; private set; }

    /// <summary>Values that hold something shaped like a Social Security number.</summary>
    public long SsnLikeCount { get; private set; }

    /// <summary>The values and how many rows hold each, as a JSON array, for a column with few distinct values; else null.</summary>
    public string? ValueCountsJson { get; private set; }

    private ImportColumnProfile() { } // EF Core materialization

    public static ImportColumnProfile For(
        ImportSourceFile file,
        int ordinal,
        string header,
        long nonBlankCount,
        int distinctCount,
        bool distinctCountCapped,
        int minLength,
        int maxLength,
        long dateLikeCount,
        long ssnLikeCount,
        IReadOnlyList<ImportValueCount>? valueCounts)
        => new()
        {
            FileId = file.Id,
            JurisdictionId = file.JurisdictionId,
            AgencyId = file.AgencyId,
            Ordinal = ordinal,
            Header = header.Length <= HeaderMaxLength ? header : header[..HeaderMaxLength],
            NonBlankCount = nonBlankCount,
            DistinctCount = distinctCount,
            DistinctCountCapped = distinctCountCapped,
            MinLength = minLength,
            MaxLength = maxLength,
            DateLikeCount = dateLikeCount,
            SsnLikeCount = ssnLikeCount,
            ValueCountsJson = valueCounts is null ? null : JsonSerializer.Serialize(valueCounts),
        };

    /// <summary>The listed values, most frequent first; empty when the column lists none.</summary>
    public IReadOnlyList<ImportValueCount> ValueCounts
        => ValueCountsJson is null ? [] : JsonSerializer.Deserialize<List<ImportValueCount>>(ValueCountsJson) ?? [];
}

/// <summary>A value of a code-like column and how many rows hold it.</summary>
public sealed record ImportValueCount(string Value, long Count);
