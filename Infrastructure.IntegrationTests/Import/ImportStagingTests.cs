using System.Security.Cryptography;
using System.Text;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Import;
using Modules.Records.Application.Import.Intake;
using Modules.Records.Application.Import.Staging;
using Modules.Records.Application.ModuleAccess.Commands.SetAgencyModule;
using Modules.Records.Application.ModuleAccess.Queries.GetAgencyModules;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Import;

namespace Infrastructure.IntegrationTests.Import;

/// <summary>
/// Legacy import, slice 1 (roadmap 3.2): staging the sample legacy extracts through the real pipeline on SQLite.
/// Staging is verbatim; excluded rows leave no content behind; nothing a file says reaches the audit trail or the
/// outbox; and only the right people, in an agency that switched the module on, can do any of it.
/// </summary>
public sealed class ImportStagingTests : MasterIndexHarness
{
    private static readonly IReadOnlySet<string> Everything = new HashSet<string>(Permissions.Agency);

    /// <summary>Things only the sample files say: if one shows up in an audit row or an event, staging leaked.</summary>
    private static readonly string[] StagedValues =
        ["QUILLFEATHER", "ZEPHYRINE", "OAKHOLLOW", "PENNYWHISTLE", "900-55-0101", "900-55-0104", "Marrow", "Gull Wharf", "10000001"];

    public ImportStagingTests()
    {
        ActWith(Everything);
        // The module is off until an agency switches it on.
        Send(new SetAgencyModuleCommand(ModuleCatalog.LegacyImport, Enabled: true, ExpectedVersion: 0)).GetAwaiter().GetResult();
    }

    private static byte[] Sample(string fileName)
        => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Import", "SampleLegacy", fileName));

    private async Task<ImportProjectDto> ProjectAsync(string legacySystem = "Sentinel RMS")
        => await Send(new CreateImportProjectCommand("Lakeview conversion", legacySystem, "Rehearsal extracts."));

    private readonly Dictionary<Guid, ImportExtractDto> _extracts = [];
    private int _extractsMade;

    /// <summary>A new extract of <paramref name="projectId"/>, read a day after the last one this test made.</summary>
    private async Task<ImportExtractDto> ExtractAsync(Guid projectId, string? label = null)
    {
        _extractsMade++;
        return await Send(new CreateImportExtractCommand(
            projectId, label ?? $"Extract {_extractsMade}", new DateTime(2026, 11, 1, 6, 0, 0, DateTimeKind.Utc).AddDays(_extractsMade)));
    }

    /// <summary>Stages a file into the project's first extract, made on first use; or into <paramref name="extractId"/>.</summary>
    private async Task<ImportFileDto> StageAsync(
        Guid projectId, string table, byte[] content, string? fileName = null, string kind = ImportTableKinds.Full,
        string encoding = ImportEncodings.Utf8, Guid? extractId = null)
    {
        if (extractId is null && !_extracts.ContainsKey(projectId))
            _extracts[projectId] = await ExtractAsync(projectId);
        return await Send(new StageImportFileCommand(
            extractId ?? _extracts[projectId].Id, table, fileName ?? $"{table}.csv", new MemoryStream(content), kind, ',', encoding));
    }

    private Task<ImportExclusionRulesResult> ExcludeExpungedAsync(ImportProjectDto project, string table, long? version = null)
        => Send(new SetImportExclusionRulesCommand(project.Id, version ?? project.Version, table,
            [new ImportExclusionRuleInput("Expunged", ImportExclusionMatches.AnyOf, ["Y"], ImportExclusionReasons.Expunged)]));

    private async Task<List<ImportStagedRow>> RowsAsync(Guid fileId)
    {
        await using var db = CreateDb();
        return await db.ImportStagedRows.IgnoreQueryFilters().Where(r => r.FileId == fileId).OrderBy(r => r.RowNumber).ToListAsync();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Staging
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_file_is_staged_verbatim_with_its_hash_and_counts()
    {
        var project = await ProjectAsync();
        var bytes = Sample("names.csv");

        var file = await StageAsync(project.Id, "Names", bytes, fileName: @"C:\exports\names.csv");

        Assert.Equal(ImportFileStatuses.Staged, file.Status);
        Assert.Equal("names.csv", file.FileName); // a path is never kept
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), file.Sha256);
        Assert.Equal(bytes.Length, file.SizeBytes);
        Assert.Equal(13, file.RowCount);
        Assert.Equal(0, file.ExcludedRowCount);
        Assert.Equal(1, file.MalformedRowCount);
        Assert.Equal(1, file.BlankLineCount);
        Assert.Equal("utf-8", file.EncodingRead);
        Assert.Equal(14, file.Headers.Count);
        Assert.Equal("NameId", file.Headers[0]);

        var rows = await RowsAsync(file.Id);
        Assert.Equal(13, rows.Count);
        Assert.Equal(Enumerable.Range(1, 13).Select(i => (long)i), rows.Select(r => r.RowNumber));

        // As the file had it: the quoted surname keeps its comma, padding is not trimmed, accents survive.
        Assert.Equal("OAKHOLLOW, JR", rows[2].Values[1]);
        Assert.Equal("  THISTLEWICK  ", rows[4].Values[1]);
        Assert.Equal("NUÑEZ-ALDERGROVE", rows[7].Values[1]);
        // The blank line before row 6 is not a row, and the row after it says where it is in the file.
        Assert.Equal(8, rows[5].LineNumber);
        // The row with fields missing is kept as it is and flagged.
        Assert.Equal(["1009", "STARLINGMOOR", "TOBIAS"], rows[8].Values);
        Assert.True(rows[8].Flags.HasFlag(ImportRowFlags.Malformed));
        Assert.All(rows, r => Assert.Equal(ImportFileStager.HashOf(r.Values), r.RowHash));
        // The same row hashes the same wherever it sits; a different split of the same text does not.
        Assert.NotEqual(ImportFileStager.HashOf(["ab", "c"]), ImportFileStager.HashOf(["a", "bc"]));
    }

    [Fact]
    public async Task Line_breaks_and_quotes_inside_a_narrative_are_kept()
    {
        var project = await ProjectAsync();

        var file = await StageAsync(project.Id, "Incidents", Sample("incidents.csv"));

        Assert.Equal(6, file.RowCount);
        var narrative = (await RowsAsync(file.Id))[0].Values[6];
        Assert.Equal(
            "R/O responded to a report of a break-in.\r\nComplainant stated \"the back door was open\" on arrival.\r\nSuspect OAKHOLLOW gave SSN 900-55-0102.",
            narrative);
    }

    [Fact]
    public async Task Nothing_a_file_says_reaches_the_audit_trail_or_the_outbox()
    {
        var project = await ProjectAsync();
        var file = await StageAsync(project.Id, "Names", Sample("names.csv"));
        await StageAsync(project.Id, "Incidents", Sample("incidents.csv"));
        await ExcludeExpungedAsync(project, "Names");
        await Send(new GetImportStagedRowsQuery(file.Id));

        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters().ToListAsync();
        var outbox = await db.OutboxMessages.IgnoreQueryFilters().Select(o => o.Content).ToListAsync();

        // What happened is recorded: the file, its counts and its hash.
        Assert.True(audit.Any(a => a.Message.Contains("Names.csv") && a.Message.Contains(file.Sha256!) && a.Message.Contains("13 row(s)")),
            "Audit messages:\n" + string.Join("\n", audit.Select(a => a.Message)));
        Assert.Contains(audit, a => a.Message.Contains("Exclusion rules") && a.Message.Contains("Names"));
        Assert.Contains(audit, a => a.Message.Contains("1 staged row(s)") && a.Message.Contains("emptied"));

        var everything = string.Join("\n", audit.Select(a => a.Message + a.Payload)) + string.Join("\n", outbox);
        Assert.All(StagedValues, value => Assert.DoesNotContain(value, everything, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_file_in_the_wrong_encoding_fails_and_leaves_no_rows()
    {
        var project = await ProjectAsync();
        var bytes = Sample("names-windows-1252.csv");

        var asUtf8 = await StageAsync(project.Id, "Names", bytes);

        Assert.Equal(ImportFileStatuses.Failed, asUtf8.Status);
        Assert.Equal(DelimitedTextException.Encoding, asUtf8.FailureCode);
        Assert.DoesNotContain("ALDERGROVE", asUtf8.FailureMessage);
        Assert.Null(asUtf8.Sha256);
        Assert.Empty(await RowsAsync(asUtf8.Id));

        var declared = await StageAsync(project.Id, "Names", bytes, encoding: ImportEncodings.Windows1252);

        Assert.Equal(ImportFileStatuses.Staged, declared.Status);
        var rows = await RowsAsync(declared.Id);
        Assert.Equal("NUÑEZ-ALDERGROVE", rows[0].Values[1]);
        Assert.Equal("D’ARCY-FENN", rows[1].Values[1]);
    }

    [Fact]
    public async Task The_same_file_is_not_staged_twice_until_the_first_copy_is_removed()
    {
        var project = await ProjectAsync();
        var first = await StageAsync(project.Id, "Arrests", Sample("arrests.csv"));

        var second = await StageAsync(project.Id, "Arrests", Sample("arrests.csv"), fileName: "arrests-again.csv");

        Assert.Equal(ImportFileStatuses.Failed, second.Status);
        Assert.Equal(ImportFileStager.DuplicateCode, second.FailureCode);
        Assert.Empty(await RowsAsync(second.Id));
        Assert.Equal(5, (await RowsAsync(first.Id)).Count);

        await Send(new RemoveImportFileCommand(first.Id));
        var third = await StageAsync(project.Id, "Arrests", Sample("arrests.csv"));
        Assert.Equal(ImportFileStatuses.Staged, third.Status);
    }

    [Fact]
    public async Task An_extract_holds_a_table_in_several_files_one_way_and_takes_no_more_once_complete()
    {
        var project = await ProjectAsync();
        var rehearsal = await ExtractAsync(project.Id, "Rehearsal");

        // A table too large for one file is still one full extract: its parts add up.
        var part1 = await StageAsync(project.Id, "Arrests", Sample("arrests.csv"), "arrests-1.csv", extractId: rehearsal.Id);
        var part2 = await StageAsync(project.Id, "arrests", "ArrestNo,NameId\r\nA-2024-0001,1001\r\n"u8.ToArray(), "arrests-2.csv", extractId: rehearsal.Id);
        Assert.Equal(ImportFileStatuses.Staged, part1.Status);
        Assert.Equal(ImportFileStatuses.Staged, part2.Status);

        // An extract holds a table one way: a delta file cannot join a table it holds in full.
        var mixed = await Assert.ThrowsAsync<DomainException>(() =>
            StageAsync(project.Id, "Arrests", "ArrestNo\r\nA-2024-0002\r\n"u8.ToArray(), "arrests-delta.csv", ImportTableKinds.Delta, extractId: rehearsal.Id));
        Assert.Equal("import.extract.kind", mixed.Code);

        // A file that failed leaves its table out of the completed extract.
        var failed = await StageAsync(project.Id, "Names", Sample("names-windows-1252.csv"), extractId: rehearsal.Id);
        Assert.Equal(ImportFileStatuses.Failed, failed.Status);

        var stale = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new CompleteImportExtractCommand(rehearsal.Id, rehearsal.Version + 99)));
        Assert.Equal(ImportRules.ChangedMeanwhile, stale.Message);
        var version = await ExtractVersionAsync(project.Id, rehearsal.Id);
        var unknown = await Assert.ThrowsAsync<DomainException>(() => Send(new CompleteImportExtractCommand(
            rehearsal.Id, version, new Dictionary<string, long> { ["Citations"] = 4 })));
        Assert.Equal("import.extract.table", unknown.Code);

        var complete = await Send(new CompleteImportExtractCommand(
            rehearsal.Id, await ExtractVersionAsync(project.Id, rehearsal.Id), new Dictionary<string, long> { ["ARRESTS"] = 7 }));
        Assert.Equal(ImportExtractStatuses.Complete, complete.Status);
        var arrests = Assert.Single(complete.Tables);
        Assert.Equal(("Arrests", ImportTableKinds.Full, 7L, 6L), (arrests.SourceTable, arrests.Kind, arrests.ReportedRowCount, arrests.StagedRowCount));

        // Complete: no more files, and none taken away, until it is reopened.
        var closed = await Assert.ThrowsAsync<DomainException>(() =>
            StageAsync(project.Id, "Incidents", Sample("incidents.csv"), extractId: rehearsal.Id));
        Assert.Equal("import.extract.complete", closed.Code);
        Assert.Equal("import.extract.complete",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new RemoveImportFileCommand(part2.Id)))).Code);
        await Send(new RemoveImportFileCommand(failed.Id)); // a failed file holds nothing and can always go

        var reopened = await Send(new ReopenImportExtractCommand(rehearsal.Id, complete.Version));
        Assert.Equal(ImportExtractStatuses.Open, reopened.Status);
        await Send(new RemoveImportFileCommand(part2.Id));

        // The cutover's extract is its own, read later, holding the table as a delta.
        var cutover = await ExtractAsync(project.Id, "Cutover");
        Assert.True(cutover.AsOfUtc > rehearsal.AsOfUtc);
        var delta = await StageAsync(project.Id, "Arrests", "ArrestNo,NameId\r\nA-2024-0003,1002\r\n"u8.ToArray(), "arrests-delta.csv", ImportTableKinds.Delta, extractId: cutover.Id);
        Assert.Equal(ImportFileStatuses.Staged, delta.Status);
        Assert.Equal(5, (await RowsAsync(part1.Id)).Count); // the earlier extract's rows are untouched

        var detail = await Send(new GetImportProjectQuery(project.Id));
        Assert.Equal(["Rehearsal", "Cutover"], detail.Extracts.Select(e => e.Label));
        Assert.Equal(ImportTableKinds.Delta, detail.Extracts[1].Tables.Single().Kind);
    }

    [Fact]
    public async Task Extracts_are_ordered_by_when_the_source_was_read_and_named_once()
    {
        var project = await ProjectAsync();
        var first = await Send(new CreateImportExtractCommand(project.Id, "Rehearsal", new DateTime(2026, 10, 1, 6, 0, 0, DateTimeKind.Utc)));

        Assert.Equal("import.extract.label-taken", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CreateImportExtractCommand(project.Id, "rehearsal", new DateTime(2026, 10, 2, 6, 0, 0, DateTimeKind.Utc))))).Code);
        Assert.Equal("import.extract.as-of-taken", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CreateImportExtractCommand(project.Id, "Second", first.AsOfUtc)))).Code);
        Assert.Equal("import.extract.as-of", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CreateImportExtractCommand(project.Id, "Next year", DateTime.UtcNow.AddDays(30))))).Code);
        Assert.Equal("import.extract.empty", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CompleteImportExtractCommand(first.Id, first.Version)))).Code);

        // Uploaded second, read first: the order is the source's, not the upload's.
        await Send(new CreateImportExtractCommand(project.Id, "Earlier", new DateTime(2026, 9, 1, 6, 0, 0, DateTimeKind.Utc)));
        Assert.Equal(["Earlier", "Rehearsal"], (await Send(new GetImportProjectQuery(project.Id))).Extracts.Select(e => e.Label));
    }

    private async Task<long> ExtractVersionAsync(Guid projectId, Guid extractId)
        => (await Send(new GetImportProjectQuery(projectId))).Extracts.Single(e => e.Id == extractId).Version;

    [Fact]
    public async Task A_file_over_a_limit_fails_and_names_the_limit()
    {
        var project = await ProjectAsync();
        var made = await ExtractAsync(project.Id);
        using var scope = Provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
        var tracked = await db.ImportProjects.FirstAsync(p => p.Id == project.Id);

        var extract = await db.ImportExtracts.FirstAsync(e => e.Id == made.Id);

        var tooManyRows = await new ImportFileStager(db, new ImportOptions { MaxRowsPerFile = 3, StagingBatchSize = 2 }, TimeProvider.System)
            .StageAsync(tracked, extract, new StageFileRequest("Arrests", "arrests.csv", ImportTableKinds.Full, new MemoryStream(Sample("arrests.csv")), ',', ImportEncodings.Utf8), default);

        Assert.Equal(ImportFileStatuses.Failed, tooManyRows.Status);
        Assert.Equal(ImportFileStager.LimitCode, tooManyRows.FailureCode);
        Assert.Contains("3 rows", tooManyRows.FailureMessage);
        // Two rows had already been written when the limit was met; none is left.
        Assert.Empty(await RowsAsync(tooManyRows.Id));

        var tooLarge = await new ImportFileStager(db, new ImportOptions { MaxFileBytes = 100 }, TimeProvider.System)
            .StageAsync(tracked, extract, new StageFileRequest("Arrests", "arrests-2.csv", ImportTableKinds.Full, new MemoryStream(Sample("arrests.csv")), ',', ImportEncodings.Utf8), default);

        Assert.Equal(ImportFileStager.LimitCode, tooLarge.FailureCode);
        Assert.Empty(await RowsAsync(tooLarge.Id));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Exclusion (decision D6)
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_row_an_exclusion_rule_matches_is_staged_without_its_content()
    {
        var project = await ProjectAsync();
        var rules = await ExcludeExpungedAsync(project, "Names");
        Assert.Equal(0, rules.RowsEmptied);

        var file = await StageAsync(project.Id, "Names", Sample("names.csv"));

        Assert.Equal(13, file.RowCount);
        Assert.Equal(1, file.ExcludedRowCount);
        var rows = await RowsAsync(file.Id);
        var excluded = Assert.Single(rows, r => r.IsExcluded);
        Assert.Equal(6, excluded.RowNumber);
        Assert.Null(excluded.ValuesJson);
        Assert.Null(excluded.RowHash);
        Assert.Equal(ImportExclusionReasons.Expunged, excluded.ExclusionReason);
        Assert.NotNull(excluded.ExclusionRuleId);
        Assert.Null(excluded.EmptiedAtUtc); // it never had content here

        // The expunged person is nowhere: not in any row, not in the profile.
        await using var db = CreateDb();
        var staged = string.Join("\n", rows.Select(r => r.ValuesJson));
        var profiles = string.Join("\n", await db.ImportColumnProfiles.IgnoreQueryFilters().Select(p => p.ValueCountsJson).ToListAsync());
        Assert.DoesNotContain("PENNYWHISTLE", staged + profiles);
        Assert.DoesNotContain("900-55-0104", staged + profiles);

        // The page of rows shows the gap and why, with no values.
        var page = await Send(new GetImportStagedRowsQuery(file.Id, FromRow: 6, PageSize: 1));
        var shown = Assert.Single(page.Rows);
        Assert.Null(shown.Values);
        Assert.Equal(ImportExclusionReasons.Expunged, shown.ExclusionReason);
    }

    [Fact]
    public async Task A_file_without_a_rules_column_fails_rather_than_staging_what_the_rule_keeps_out()
    {
        var project = await ProjectAsync();
        await ExcludeExpungedAsync(project, "Incidents");

        var file = await StageAsync(project.Id, "Incidents", Sample("incidents.csv"));

        Assert.Equal(ImportFileStatuses.Failed, file.Status);
        Assert.Equal(ImportFileStager.ExclusionColumnCode, file.FailureCode);
        Assert.Contains("\"Expunged\"", file.FailureMessage);
        Assert.Empty(await RowsAsync(file.Id));
    }

    [Fact]
    public async Task A_rule_added_after_staging_empties_the_rows_it_matches_and_the_profile_forgets_them()
    {
        var project = await ProjectAsync();
        var file = await StageAsync(project.Id, "Arrests", Sample("arrests.csv"));
        var before = await Send(new GetImportFileProfileQuery(file.Id));
        var expungedBefore = before.Columns.Single(c => c.Header == "Expunged");
        Assert.Equal(5, expungedBefore.NonBlankCount);
        Assert.Contains(expungedBefore.ValueCounts!, v => v is { Value: "Y", Count: 1 });

        var result = await ExcludeExpungedAsync(project, "arrests");

        Assert.Equal(1, result.RowsEmptied);
        var rows = await RowsAsync(file.Id);
        var emptied = Assert.Single(rows, r => r.IsExcluded);
        Assert.Equal(2, emptied.RowNumber);
        Assert.Null(emptied.RowHash);
        Assert.NotNull(emptied.EmptiedAtUtc);
        Assert.DoesNotContain("A-2016-0042", string.Join("\n", rows.Select(r => r.ValuesJson)));

        var after = await Send(new GetImportFileProfileQuery(file.Id));
        Assert.Equal(1, after.File.ExcludedRowCount);
        var expungedAfter = after.Columns.Single(c => c.Header == "Expunged");
        Assert.Equal(4, expungedAfter.NonBlankCount);
        Assert.DoesNotContain(expungedAfter.ValueCounts!, v => v.Value == "Y");

        // Setting the same rules again changes nothing more.
        var again = await ExcludeExpungedAsync(project, "Arrests", result.Version);
        Assert.Equal(0, again.RowsEmptied);
    }

    [Fact]
    public async Task A_rule_that_a_staged_file_cannot_take_is_refused_before_anything_changes()
    {
        var project = await ProjectAsync();
        var file = await StageAsync(project.Id, "Incidents", Sample("incidents.csv"));

        var error = await Assert.ThrowsAsync<DomainException>(() => ExcludeExpungedAsync(project, "Incidents"));

        Assert.Equal("import.exclusion.column", error.Code);
        Assert.Empty((await Send(new GetImportProjectQuery(project.Id))).ExclusionRules);
        Assert.DoesNotContain(await RowsAsync(file.Id), r => r.IsExcluded);
    }

    [Fact]
    public async Task Removing_a_file_deletes_its_rows_and_profile_and_keeps_its_hash()
    {
        var project = await ProjectAsync();
        var file = await StageAsync(project.Id, "Names", Sample("names.csv"));

        await Send(new RemoveImportFileCommand(file.Id));
        await Send(new RemoveImportFileCommand(file.Id)); // twice is once

        Assert.Empty(await RowsAsync(file.Id));
        await using var db = CreateDb();
        Assert.False(await db.ImportColumnProfiles.IgnoreQueryFilters().AnyAsync(p => p.FileId == file.Id));
        var removed = (await Send(new GetImportProjectQuery(project.Id))).Files.Single();
        Assert.Equal(ImportFileStatuses.Removed, removed.Status);
        Assert.Equal(file.Sha256, removed.Sha256);
        Assert.Equal(13, removed.RowCount);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Profile
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_profile_lists_values_only_for_code_columns_and_flags_what_looks_like_an_ssn()
    {
        var project = await ProjectAsync();
        var file = await StageAsync(project.Id, "Names", Sample("names.csv"));

        var profile = await Send(new GetImportFileProfileQuery(file.Id));

        // Twelve well-formed rows are profiled; the malformed one is not, since its fields cannot be placed.
        var sex = profile.Columns.Single(c => c.Header == "Sex");
        Assert.Equal(11, sex.NonBlankCount);
        Assert.Equal(2, sex.DistinctCount);
        Assert.Equal([new ImportValueCount("F", 6), new ImportValueCount("M", 5)], sex.ValueCounts);

        // Names are not codes, however few rows the table has: nothing is listed.
        var last = profile.Columns.Single(c => c.Header == "Last");
        Assert.Equal(12, last.NonBlankCount);
        Assert.Empty(last.ValueCounts!);
        Assert.Empty(profile.Columns.Single(c => c.Header == "First").ValueCounts!);

        // The SSN column is flagged and lists nothing, though one value repeats.
        var ssn = profile.Columns.Single(c => c.Header == "SSN");
        Assert.Equal(9, ssn.SsnLikeCount);
        Assert.Empty(ssn.ValueCounts!);

        var dob = profile.Columns.Single(c => c.Header == "DOB");
        Assert.Equal(11, dob.DateLikeCount);
        Assert.Equal((8, 10), (dob.MinLength, dob.MaxLength));

        // Free text that holds an SSN is flagged too.
        var incidents = await StageAsync(project.Id, "Incidents", Sample("incidents.csv"));
        var narrative = (await Send(new GetImportFileProfileQuery(incidents.Id))).Columns.Single(c => c.Header == "Narrative");
        Assert.Equal(1, narrative.SsnLikeCount);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Projects
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_agency_has_one_project_per_legacy_system_and_a_stale_change_is_refused()
    {
        var project = await ProjectAsync("Sentinel RMS");

        var taken = await Assert.ThrowsAsync<DomainException>(() => ProjectAsync("sentinel rms"));
        Assert.Equal("import.project.legacy-system-taken", taken.Code);
        await ProjectAsync("Sentinel Citations"); // a second system of the same agency is its own project

        var updated = await Send(new UpdateImportProjectCommand(project.Id, project.Version, "Lakeview conversion, round 2", null));
        Assert.Equal("Sentinel RMS", updated.LegacySystem);
        Assert.Null(updated.Description);
        var stale = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new UpdateImportProjectCommand(project.Id, project.Version, "Overwrites round 2", null)));
        Assert.Equal(ImportRules.ChangedMeanwhile, stale.Message);

        Assert.Equal(2, (await Send(new GetImportProjectsQuery())).Count);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Who may
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Staged_rows_need_the_restricted_permission_and_everything_else_needs_prepare()
    {
        var project = await ProjectAsync();
        var file = await StageAsync(project.Id, "Names", Sample("names.csv"));

        // Preparing a conversion does not open the raw rows.
        ActWith(new HashSet<string>(Everything.Except([Permissions.ImportStagedData])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetImportStagedRowsQuery(file.Id)));
        // The profile's counts are theirs to see; what the values are is not.
        var counts = (await Send(new GetImportFileProfileQuery(file.Id))).Columns;
        Assert.Equal(11, counts.Single(c => c.Header == "Sex").NonBlankCount);
        Assert.All(counts, c => Assert.Null(c.ValueCounts));

        // Reading the raw rows does not let someone run the conversion.
        ActWith(new HashSet<string>(Everything.Except([Permissions.ImportPrepare])));
        Assert.Equal(13, (await Send(new GetImportStagedRowsQuery(file.Id, PageSize: 200))).Rows.Count);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetImportProjectsQuery()));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => StageAsync(project.Id, "Arrests", Sample("arrests.csv")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new RemoveImportFileCommand(file.Id)));

        // The administrator's default role prepares and loads but does not hold the restricted permission; the
        // records unit's does.
        Assert.Contains(Permissions.ImportPrepare, RolePermissions.For(RoleNames.Admin));
        Assert.Contains(Permissions.ImportLoad, RolePermissions.For(RoleNames.Admin));
        Assert.DoesNotContain(Permissions.ImportStagedData, RolePermissions.For(RoleNames.Admin));
        Assert.Contains(Permissions.ImportStagedData, RolePermissions.For(RoleNames.Records));
        Assert.Contains(Permissions.ImportStagedData, RolePermissions.RestrictedAccess);
    }

    [Fact]
    public async Task Another_agency_sees_none_of_it()
    {
        var project = await ProjectAsync();
        var file = await StageAsync(project.Id, "Names", Sample("names.csv"));

        ActAs(UserB, AgencyB);
        await Send(new SetAgencyModuleCommand(ModuleCatalog.LegacyImport, Enabled: true, ExpectedVersion: 0));

        Assert.Empty(await Send(new GetImportProjectsQuery()));
        Assert.Equal(ImportRules.ProjectNotFound,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetImportProjectQuery(project.Id)))).Message);
        Assert.Equal(ImportRules.FileNotFound,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetImportStagedRowsQuery(file.Id)))).Message);
        Assert.Equal(ImportRules.FileNotFound,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetImportFileProfileQuery(file.Id)))).Message);
        Assert.Equal(ImportRules.FileNotFound,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RemoveImportFileCommand(file.Id)))).Message);
        Assert.Equal(ImportRules.ExtractNotFound,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => StageAsync(project.Id, "Arrests", Sample("arrests.csv")))).Message);
        Assert.Equal(ImportRules.ProjectNotFound,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => ExtractAsync(project.Id))).Message);
        // The same legacy system name is free in the other agency.
        await ProjectAsync();

        ActAs(UserA, AgencyA);
        Assert.Equal(13, (await RowsAsync(file.Id)).Count);
    }

    [Fact]
    public async Task The_module_is_off_until_the_agency_switches_it_on()
    {
        // This harness's user holds a fixed set of permissions and does not ask the modules, as the host's does; so
        // the switch is checked where it lives: the catalogue, the stored choice and the resolver every host asks.
        var modules = Provider.GetRequiredService<IAgencyModules>();
        Assert.False(ModuleCatalog.Find(ModuleCatalog.LegacyImport)!.OnByDefault);
        Assert.All(ModuleCatalog.All.Where(m => m.Key != ModuleCatalog.LegacyImport), m => Assert.True(m.OnByDefault));

        // Agency B never chose: every other module is on, this one is off, and its permissions are held by nobody.
        Assert.False(modules.IsSwitchedOn(AgencyB, ModuleCatalog.LegacyImport));
        Assert.False(modules.IsEnabled(AgencyB, ModuleCatalog.LegacyImport));
        Assert.False(modules.Allows(AgencyB, Permissions.ImportPrepare));
        Assert.False(modules.Allows(AgencyB, Permissions.ImportStagedData));
        Assert.False(modules.Allows(AgencyB, Permissions.ImportLoad));
        Assert.True(modules.IsEnabled(AgencyB, ModuleCatalog.Release));
        Assert.True(modules.Allows(AgencyB, Permissions.IncidentRead));

        ActAs(UserB, AgencyB);
        var listed = (await Send(new GetAgencyModulesQuery())).Single(m => m.Key == ModuleCatalog.LegacyImport);
        Assert.False(listed.IsSwitchedOn);
        Assert.False(listed.IsEnabled);
        Assert.Equal(0, listed.Version);
        // Switching off what is already off needs no row; switching it on stores the choice.
        Assert.Equal(0, await Send(new SetAgencyModuleCommand(ModuleCatalog.LegacyImport, Enabled: false, ExpectedVersion: 0)));
        Assert.True(await Send(new SetAgencyModuleCommand(ModuleCatalog.LegacyImport, Enabled: true, ExpectedVersion: 0)) > 0);
        Assert.True(modules.Allows(AgencyB, Permissions.ImportPrepare));
        // Switching it on is a change like any other: it is in the audit trail.
        await using (var db = CreateDb())
            Assert.Equal(2, await db.AuditLogReadModels.IgnoreQueryFilters().CountAsync(a => a.Message.Contains("Legacy import")));

        // Agency A switched it on in this test's setup, and switches it off again: the area closes for it alone.
        ActAs(UserA, AgencyA);
        Assert.True(modules.Allows(AgencyA, Permissions.ImportPrepare));
        var mine = (await Send(new GetAgencyModulesQuery())).Single(m => m.Key == ModuleCatalog.LegacyImport);
        Assert.True(mine.IsSwitchedOn);
        await Send(new SetAgencyModuleCommand(ModuleCatalog.LegacyImport, Enabled: false, mine.Version));
        Assert.False(modules.Allows(AgencyA, Permissions.ImportPrepare));
        Assert.True(modules.Allows(AgencyB, Permissions.ImportPrepare));
    }
}
