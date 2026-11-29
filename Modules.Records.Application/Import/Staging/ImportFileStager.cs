using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Import.Intake;
using Modules.Records.Domain.Entities.Import;

namespace Modules.Records.Application.Import.Staging;

/// <summary>What staging a file asks for.</summary>
internal sealed record StageFileRequest(
    string SourceTable, string FileName, string Kind, Stream Content, char Delimiter, string Encoding);

/// <summary>
/// Stages one extract file (roadmap 3.2, "Intake and staging"): reads it once, writes its rows verbatim in batches,
/// keeps the content of rows an exclusion rule matches out of the database altogether (decision D6), profiles the
/// columns in the same pass and records the file's hash. A file that cannot be read ends <c>Failed</c> with no rows.
/// </summary>
/// <remarks>
/// Nothing here writes a row's values anywhere but <see cref="ImportStagedRow"/>: failure messages come from the
/// reader, which names lines and columns, never content.
/// </remarks>
internal sealed class ImportFileStager(IApplicationDbContext db, ImportOptions options, TimeProvider time)
{
    public const string LimitCode = "limit";
    public const string DuplicateCode = "duplicate";
    public const string ExclusionColumnCode = "exclusion-column-missing";

    public async Task<ImportSourceFile> StageAsync(ImportProject project, StageFileRequest request, CancellationToken cancellationToken)
    {
        var file = ImportSourceFile.Begin(
            project, request.SourceTable, request.FileName, request.Kind, request.Delimiter, request.Encoding);
        db.ImportSourceFiles.Add(file);
        await db.SaveChangesAsync(cancellationToken);

        using var reader = new DelimitedTextReader(
            request.Content,
            new DelimitedTextFormat(request.Delimiter, request.Encoding),
            new DelimitedTextLimits(options.MaxColumns, options.MaxFieldLength));

        try
        {
            await reader.ReadHeaderAsync(cancellationToken);
            file.RecordHeader(reader.Header, reader.EncodingRead);

            var rules = ResolveRules(project.ExclusionRulesFor(file.SourceTable), reader.Header);
            var profiler = new ColumnProfiler(reader.Header);
            var batch = new List<ImportStagedRow>(options.StagingBatchSize);
            long rows = 0, excluded = 0, malformed = 0;

            while (await reader.ReadRowAsync(cancellationToken) is { } row)
            {
                if (++rows > options.MaxRowsPerFile)
                    throw new StagingRefusedException(LimitCode,
                        $"The file has more than {options.MaxRowsPerFile:N0} rows. Send the table as several files.");
                if (reader.BytesRead > options.MaxFileBytes)
                    throw TooLarge();

                var match = rules.FirstOrDefault(r => r.Rule.Excludes(r.Ordinal < row.Values.Count ? row.Values[r.Ordinal] : null));
                if (match.Rule is not null)
                {
                    // The content stops here: it is never written, hashed or profiled.
                    excluded++;
                    batch.Add(ImportStagedRow.Excluded(file, row.RowNumber, row.LineNumber, match.Rule));
                }
                else
                {
                    var flags = ImportRowFlags.None;
                    if (row.Values.Count != reader.Header.Count)
                    {
                        flags |= ImportRowFlags.Malformed;
                        malformed++;
                    }
                    else
                    {
                        profiler.Add(row.Values);
                    }
                    if (row.ControlCharactersRemoved)
                        flags |= ImportRowFlags.ControlCharactersRemoved;
                    if (row.IrregularQuoting)
                        flags |= ImportRowFlags.IrregularQuoting;

                    batch.Add(ImportStagedRow.Staged(file, row.RowNumber, row.LineNumber, row.Values, HashOf(row.Values), flags));
                }

                if (batch.Count >= options.StagingBatchSize)
                    await WriteAsync(file, batch, rows, cancellationToken);
            }

            var sha256 = await reader.CompleteHashAsync(cancellationToken);
            if (reader.BytesRead > options.MaxFileBytes)
                throw TooLarge();

            var duplicate = await db.ImportSourceFiles.AsNoTracking()
                .Where(f => f.ProjectId == project.Id && f.Sha256 == sha256 && f.Id != file.Id
                            && (f.Status == ImportFileStatuses.Staged || f.Status == ImportFileStatuses.Staging))
                .Select(f => f.FileName)
                .FirstOrDefaultAsync(cancellationToken);
            if (duplicate is not null)
                throw new StagingRefusedException(DuplicateCode,
                    "This exact file is already staged in the project. Remove the earlier copy first if it should be staged again.");

            await WriteAsync(file, batch, rows, cancellationToken);
            db.ImportColumnProfiles.AddRange(profiler.Build(file));
            file.CompleteStaging(sha256, reader.BytesRead, new ImportFileCounts(rows, excluded, malformed, reader.BlankLines), Now());
            if (file.Kind == ImportFileKinds.Full)
            {
                // A full extract replaces the table's earlier files: runs stop reading them. Their rows stay until
                // someone removes the files.
                var earlier = await db.ImportSourceFiles
                    .Where(f => f.ProjectId == project.Id && f.Id != file.Id && f.Status == ImportFileStatuses.Staged)
                    .ToListAsync(cancellationToken);
                foreach (var other in earlier.Where(f => SameTable(f.SourceTable, file.SourceTable)))
                    other.Supersede(file.Id);
            }
            await db.SaveChangesAsync(cancellationToken);
            return file;
        }
        catch (Exception ex) when (ex is DelimitedTextException or StagingRefusedException)
        {
            var code = ex is DelimitedTextException text ? text.Code : ((StagingRefusedException)ex).Code;
            await DiscardRowsAsync(file.Id, cancellationToken);
            file.Fail(code, ex.Message, reader.BytesRead);
            await db.SaveChangesAsync(cancellationToken);
            return file;
        }
        catch
        {
            // Anything else (the database, a cancelled request): leave no partial rows behind if that is still
            // possible, and let the failure surface. A file left in Staging with no progress can be removed.
            try
            {
                await DiscardRowsAsync(file.Id, CancellationToken.None);
                file.Fail("error", "The file could not be staged. Nothing of it was kept; send it again.", reader.BytesRead);
                await db.SaveChangesAsync(CancellationToken.None);
            }
            catch
            {
                // The original failure is the one to report.
            }
            throw;
        }
    }

    /// <summary>Writes a batch and forgets it, so memory stays flat however long the file is.</summary>
    private async Task WriteAsync(ImportSourceFile file, List<ImportStagedRow> batch, long rowsSoFar, CancellationToken cancellationToken)
    {
        if (batch.Count == 0)
            return;
        db.ImportStagedRows.AddRange(batch);
        file.RecordProgress(rowsSoFar, Now());
        await db.SaveChangesAsync(cancellationToken);
        foreach (var row in batch)
            db.Detach(row);
        batch.Clear();
    }

    private Task<int> DiscardRowsAsync(Guid fileId, CancellationToken cancellationToken)
    {
        // Rows of this save that were never written are simply dropped with the batch; the tracker holds none.
        foreach (var entry in db.ImportStagedRows.Local.ToList())
            db.Detach(entry);
        return db.ImportStagedRows.Where(r => r.FileId == fileId).ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>
    /// Ties each rule to its column's position. A rule on a column the file does not have fails the file: the rows
    /// the rule exists to keep out could not be recognised, and staging them anyway would defeat it.
    /// </summary>
    internal static IReadOnlyList<(ImportExclusionRule Rule, int Ordinal)> ResolveRules(
        IReadOnlyList<ImportExclusionRule> rules, IReadOnlyList<string> headers)
    {
        var resolved = new List<(ImportExclusionRule, int)>(rules.Count);
        foreach (var rule in rules)
        {
            var ordinal = IndexOf(headers, rule.Column);
            if (ordinal < 0)
                throw new StagingRefusedException(ExclusionColumnCode,
                    $"This source table has an exclusion rule on the column \"{rule.Column}\", which the file does not have. " +
                    "Send an extract that includes the column, or change the rule.");
            resolved.Add((rule, ordinal));
        }
        return resolved;
    }

    /// <summary>Source table names are compared without case: "Arrests" and "ARRESTS" are one table.</summary>
    internal static bool SameTable(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    internal static int IndexOf(IReadOnlyList<string> headers, string column)
    {
        for (var i = 0; i < headers.Count; i++)
        {
            if (string.Equals(headers[i], column, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    /// <summary>
    /// SHA-256 over the row's fields, each prefixed with its length, so that ("ab","c") and ("a","bc") differ and the
    /// same row hashes the same wherever it sits in a later extract.
    /// </summary>
    internal static string HashOf(IReadOnlyList<string> values)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[4];
        foreach (var value in values)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
            hash.AppendData(length);
            hash.AppendData(bytes);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private StagingRefusedException TooLarge()
        => new(LimitCode, $"The file is larger than {options.MaxFileBytes:N0} bytes. Send the table as several files.");

    private DateTime Now() => time.GetUtcNow().UtcDateTime;
}

/// <summary>A file refused while staging, for a reason that is not the reader's: a limit, a duplicate, a rule's missing column.</summary>
internal sealed class StagingRefusedException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
