using System.Text;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Import;
using Modules.Records.Application.Import.Intake;
using Modules.Records.Application.Import.Staging;
using Modules.Records.Domain.Entities.Import;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// Legacy import staging (roadmap 3.2, slice 1) on PostgreSQL, where it will run: the staging tables build, rows come
/// back as they went in (text PostgreSQL is stricter about than SQLite: a NUL character, a long field), the set-based
/// deletes and the paged emptying work through the provider, and a file that fails leaves nothing behind.
/// </summary>
public sealed class PostgresImportStagingTests : IDisposable
{
    private readonly PostgresTestDatabase? _database;

    public PostgresImportStagingTests()
    {
        if (!PostgresTestServer.IsConfigured)
            return;

        _database = new PostgresTestDatabase();
        try
        {
            using var app = _database.CreateAppContext();
            app.Database.EnsureCreated();
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    private static byte[] Sample(string fileName)
        => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Import", "SampleLegacy", fileName));

    private static readonly ImportOptions SmallBatches = new() { StagingBatchSize = 4 };

    private async Task<(ImportProject Project, ImportExtract Extract)> ProjectAsync(IApplicationDbContext db)
    {
        var project = ImportProject.Create(_database!.TenantId, _database.AgencyId, "Lakeview conversion", "Sentinel RMS", null);
        var extract = ImportExtract.Create(project, "Rehearsal", DateTime.UtcNow.AddDays(-1), DateTime.UtcNow);
        db.ImportProjects.Add(project);
        db.ImportExtracts.Add(extract);
        await db.SaveChangesAsync(default);
        return (project, extract);
    }

    private static Task<ImportSourceFile> StageAsync(
        IApplicationDbContext db, ImportProject project, ImportExtract extract, string table, byte[] content, ImportOptions? options = null)
        => new ImportFileStager(db, options ?? SmallBatches, TimeProvider.System).StageAsync(
            project, extract,
            new StageFileRequest(table, $"{table}.csv", ImportTableKinds.Full, new MemoryStream(content), ',', ImportEncodings.Utf8),
            default);

    [PostgresFact]
    public async Task The_sample_extract_is_staged_and_read_back_as_the_file_had_it()
    {
        await using var db = _database!.CreateAppContext();
        var (project, extract) = await ProjectAsync(db);

        var names = await StageAsync(db, project, extract, "Names", Sample("names.csv"));
        var incidents = await StageAsync(db, project, extract, "Incidents", Sample("incidents.csv"));

        Assert.Equal(ImportFileStatuses.Staged, names.Status);
        Assert.Equal((13L, 1L, 1L), (names.RowCount, names.MalformedRowCount, names.BlankLineCount));

        await using var read = _database.CreateAppContext();
        var rows = await read.ImportStagedRows.AsNoTracking().Where(r => r.FileId == names.Id).OrderBy(r => r.RowNumber).ToListAsync();
        Assert.Equal(Enumerable.Range(1, 13).Select(i => (long)i), rows.Select(r => r.RowNumber));
        Assert.Equal("OAKHOLLOW, JR", rows[2].Values[1]);
        Assert.Equal("  THISTLEWICK  ", rows[4].Values[1]);
        Assert.Equal("NUÑEZ-ALDERGROVE", rows[7].Values[1]);
        Assert.All(rows, r => Assert.Equal(ImportFileStager.HashOf(r.Values), r.RowHash));

        var narrative = (await read.ImportStagedRows.AsNoTracking().SingleAsync(r => r.FileId == incidents.Id && r.RowNumber == 1)).Values[6];
        Assert.Contains("\r\nComplainant stated \"the back door was open\" on arrival.\r\n", narrative);

        var profiles = await read.ImportColumnProfiles.AsNoTracking().Where(p => p.FileId == names.Id).OrderBy(p => p.Ordinal).ToListAsync();
        Assert.Equal(14, profiles.Count);
        Assert.Equal(9, profiles.Single(p => p.Header == "SSN").SsnLikeCount);
    }

    [PostgresFact]
    public async Task Text_PostgreSQL_would_refuse_is_staged_without_losing_the_row()
    {
        await using var db = _database!.CreateAppContext();
        var (project, extract) = await ProjectAsync(db);
        // A NUL inside a field (PostgreSQL text cannot hold one) and a field far longer than any column limit.
        var longText = new string('x', 200_000);
        var content = Encoding.UTF8.GetBytes($"Id,Text\r\n1,ab\0cd\r\n2,\"{longText}\"\r\n3,plain\r\n");

        var file = await StageAsync(db, project, extract, "Notes", content);

        Assert.Equal(ImportFileStatuses.Staged, file.Status);
        await using var read = _database.CreateAppContext();
        var rows = await read.ImportStagedRows.AsNoTracking().Where(r => r.FileId == file.Id).OrderBy(r => r.RowNumber).ToListAsync();
        Assert.Equal("abcd", rows[0].Values[1]);
        Assert.True(rows[0].Flags.HasFlag(ImportRowFlags.ControlCharactersRemoved));
        Assert.Equal(longText, rows[1].Values[1]);
        Assert.Equal(ImportRowFlags.None, rows[2].Flags);
    }

    [PostgresFact]
    public async Task Excluded_rows_have_no_content_and_a_later_rule_empties_what_is_staged()
    {
        await using var db = _database!.CreateAppContext();
        var (project, extract) = await ProjectAsync(db);
        var expunged = new ImportExclusionRuleSpec("Names", "Expunged", ImportExclusionMatches.AnyOf, ["Y"], ImportExclusionReasons.Expunged);
        project.SetExclusionRules("Names", [expunged]);
        await db.SaveChangesAsync();

        var names = await StageAsync(db, project, extract, "Names", Sample("names.csv"));
        var arrests = await StageAsync(db, project, extract, "Arrests", Sample("arrests.csv"));

        Assert.Equal(1, names.ExcludedRowCount);
        // Straight from the table: the excluded row has neither content nor hash, and the person is in no column.
        Assert.Equal(["6"], _database.Query(
            $"""SELECT "RowNumber"::text FROM "ImportStagedRows" WHERE "FileId" = '{names.Id}' AND "ValuesJson" IS NULL AND "RowHash" IS NULL"""));
        Assert.Equal(["0"], _database.Query(
            """SELECT count(*)::text FROM "ImportStagedRows" WHERE "ValuesJson" LIKE '%PENNYWHISTLE%'"""));
        Assert.Equal(["0"], _database.Query(
            """SELECT count(*)::text FROM "ImportColumnProfiles" WHERE "ValueCountsJson" LIKE '%PENNYWHISTLE%'"""));

        // A rule for the arrests, added after they were staged.
        project.SetExclusionRules("Arrests", [expunged with { SourceTable = "Arrests" }]);
        await db.SaveChangesAsync();
        var emptied = await new StagedRowEmptier(db, SmallBatches).ApplyRulesAsync(arrests, project.ExclusionRulesFor("Arrests"), default);

        Assert.Equal(1, emptied);
        Assert.Equal(["0"], _database.Query(
            """SELECT count(*)::text FROM "ImportStagedRows" WHERE "ValuesJson" LIKE '%A-2016-0042%'"""));
        Assert.Equal(["2"], _database.Query(
            $"""SELECT "RowNumber"::text FROM "ImportStagedRows" WHERE "FileId" = '{arrests.Id}' AND "ValuesJson" IS NULL"""));
        await using var read = _database.CreateAppContext();
        Assert.Equal(1, (await read.ImportSourceFiles.AsNoTracking().SingleAsync(f => f.Id == arrests.Id)).ExcludedRowCount);
        Assert.Equal(4, (await read.ImportColumnProfiles.AsNoTracking().SingleAsync(p => p.FileId == arrests.Id && p.Header == "Expunged")).NonBlankCount);
    }

    [PostgresFact]
    public async Task A_file_that_fails_part_way_leaves_no_rows()
    {
        await using var db = _database!.CreateAppContext();
        var (project, extract) = await ProjectAsync(db);

        // Batches of four had been written when the tenth row broke the limit.
        var file = await StageAsync(db, project, extract, "Names", Sample("names.csv"), new ImportOptions { StagingBatchSize = 4, MaxRowsPerFile = 9 });

        Assert.Equal(ImportFileStatuses.Failed, file.Status);
        Assert.Equal(ImportFileStager.LimitCode, file.FailureCode);
        Assert.Equal(["0"], _database.Query($"""SELECT count(*)::text FROM "ImportStagedRows" WHERE "FileId" = '{file.Id}'"""));
        Assert.Equal(["0"], _database.Query($"""SELECT count(*)::text FROM "ImportColumnProfiles" WHERE "FileId" = '{file.Id}'"""));
    }

    public void Dispose() => _database?.Dispose();
}
