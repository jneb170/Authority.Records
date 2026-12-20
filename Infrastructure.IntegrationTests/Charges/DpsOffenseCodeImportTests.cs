using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Charges.Commands.CorrectChargeCodes;
using Modules.Records.Application.Charges.Commands.ImportDpsOffenseCodes;
using Modules.Records.Application.Charges.Commands.SeedCharges;
using Modules.Records.Application.Charges.Queries.SearchCharges;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Charges;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Charges;

/// <summary>
/// The DPS offense code importer, against the real Version 20 workbook in Documents/dps and against
/// synthetic later versions (the real file cannot be edited, so those use a fixed-row reader).
/// </summary>
public sealed class DpsOffenseCodeImportTests : IDisposable
{
    private static readonly DateOnly V20 = new(2025, 9, 1);
    private static readonly DateOnly V21 = new(2027, 9, 1);

    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();

    public DpsOffenseCodeImportTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext, SqliteTestAppDbContext>(o => o.UseSqlite(_connection));
        services.AddScoped<ITenantProvider>(_ => new TestTenantProvider(_jurisdictionId, _agencyId));
        services.AddScoped<IDomainEventDispatcher, TestDomainEventDispatcher>();
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    // ------------------------------------------------------------------ the real file

    [Fact]
    public void Reader_ReadsTheVersion20Workbook()
    {
        var file = ReadRealFile();

        Assert.Equal(20, file.Version);
        Assert.Equal(2704, file.Rows.Count);
        Assert.Equal(file.Rows.Count, file.Rows.Select(r => r.Code).Distinct().Count());
        Assert.All(file.Rows, r => Assert.Matches(@"^\d{8}$", r.Code));
        Assert.All(file.Rows, r => Assert.True(OffenseLevels.TryFromDpsCode(r.LevelDegree, out _), $"{r.Code}: L/D '{r.LevelDegree}'"));

        var burglary = Assert.Single(file.Rows, r => r.Code == "22990002");
        Assert.Equal(("BURGLARY OF HABITATION", "30.02(c)(2)", "PC", "F2"),
            (burglary.Literal, burglary.Citation, burglary.Statute, burglary.LevelDegree));

        // A leading-zero code survives (01050001 SEDITION).
        Assert.Contains(file.Rows, r => r.Code == "01050001" && r.Literal == "SEDITION");
    }

    [Theory]
    [InlineData("A1:XFD1048576", "XFD1048576", 1048576)] // a million declared rows, one cell, a few bytes
    [InlineData("A1:XFD1", "XFD1", 1)]               // 16,384 declared columns
    [InlineData("A1:B60000", "B60000", 60_000)]      // more rows than any DPS file
    public void Reader_RefusesAWorkbookFarLargerThanAnyDpsFile_BeforeReadingIt(string dimension, string lastCell, int lastRow)
    {
        // Put on the HTTP API by 1.25 PR 14: the declared size, not the upload's, is what the reader would fill in.
        var content = Workbook(dimension, $"<row r=\"{lastRow}\"><c r=\"{lastCell}\" t=\"inlineStr\"><is><t>x</t></is></c></row>");

        var refused = Assert.Throws<DpsOffenseCodeFileException>(() => new DpsOffenseCodeWorkbookReader().Read(new MemoryStream(content)));
        Assert.Contains("a DPS file can have", refused.Message);
        Assert.Throws<DpsOffenseCodeFileException>(() => new DpsNibrsMappingWorkbookReader().Read(new MemoryStream(content)));
    }

    [Fact]
    public void Reader_RefusesAnXlsxThatUnpacksToFarMoreThanAnyDpsFile()
    {
        // A shared strings part of 17 MB of one repeated string compresses to a few kilobytes; the library would read it whole.
        var strings = "<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">"
            + string.Concat(Enumerable.Repeat("<si><t>a</t></si>", 17 * 1024 * 1024 / 16)) + "</sst>";
        var content = Workbook("A1:A1", "<row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c></row>", strings);
        Assert.True(content.Length < 1024 * 1024);

        var refused = Assert.Throws<DpsOffenseCodeFileException>(() => new DpsOffenseCodeWorkbookReader().Read(new MemoryStream(content)));
        Assert.Contains("unpacks to more than", refused.Message);
        Assert.Throws<DpsOffenseCodeFileException>(() => new DpsNibrsMappingWorkbookReader().Read(new MemoryStream(content)));
    }

    /// <summary>A minimal .xlsx with one sheet of the given dimension and row XML, and a shared strings part if given.</summary>
    private static byte[] Workbook(string dimension, string rows, string? sharedStrings = null)
    {
        using var buffer = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string xml)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(xml);
            }

            Add("[Content_Types].xml", """
                <?xml version="1.0" encoding="UTF-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/></Types>
                """);
            Add("_rels/.rels", """
                <?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>
                """);
            Add("xl/workbook.xml", """
                <?xml version="1.0" encoding="UTF-8"?><workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="Version 20 Code Order" sheetId="1" r:id="rId1"/></sheets></workbook>
                """);
            Add("xl/_rels/workbook.xml.rels", """
                <?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/></Relationships>
                """);
            if (sharedStrings is not null)
                Add("xl/sharedStrings.xml", sharedStrings);
            Add("xl/worksheets/sheet1.xml",
                $"""<?xml version="1.0" encoding="UTF-8"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><dimension ref="{dimension}"/><sheetData>{rows}</sheetData></worksheet>""");
        }
        return buffer.ToArray();
    }

    [Fact]
    public void Reader_RejectsAFileThatIsNotAWorkbook()
    {
        var reader = new DpsOffenseCodeWorkbookReader();
        using var stream = new MemoryStream("Code,Literal\n12345678,THING\n"u8.ToArray());

        Assert.Throws<DpsOffenseCodeFileException>(() => reader.Read(stream));
    }

    [Fact]
    public async Task Import_RealFile_LoadsEveryCode_ThenIsIdempotent()
    {
        var first = await ImportAsync(File.ReadAllBytes(RealFilePath()), new DpsOffenseCodeWorkbookReader());

        Assert.Equal((20, V20, 2704, 2704, 0), (first.Version, first.EffectiveFrom, first.RowsRead, first.Added, first.Unchanged));
        Assert.Empty(first.Conflicts);

        await using (var db = NewDb())
        {
            var burglary = await db.Charges.SingleAsync(c => c.DpsOffenseCode == "22990002");
            Assert.Equal(OffenseLevel.SecondDegreeFelony, burglary.OffenseLevel);
            Assert.Equal(("PC", "30.02(c)(2)"), (burglary.StatuteCode, burglary.StatuteCitation));
            Assert.Equal(("Felony", (string?)null), (burglary.ChargeLevel, burglary.StateClass));
            Assert.Equal(V20, burglary.EffectiveFrom);

            var classCTheft = await db.Charges.SingleAsync(c => c.DpsOffenseCode == "23999999");
            Assert.True(classCTheft.IsCitationEligible);
            Assert.Equal(43, await db.Charges.CountAsync(c => c.OffenseLevel == OffenseLevel.ClassCMisdemeanor));
        }

        var again = await ImportAsync(File.ReadAllBytes(RealFilePath()), new DpsOffenseCodeWorkbookReader());
        Assert.Equal((0, 2704, 0, 0), (again.Added, again.Unchanged, again.Superseded, again.Retired));

        await using var check = NewDb();
        Assert.Equal(2704, await check.Charges.CountAsync());
    }

    [Fact]
    public async Task Import_RealFile_CoexistsWithTheGenericSeed()
    {
        await SeedGenericAsync();
        await ImportAsync(File.ReadAllBytes(RealFilePath()), new DpsOffenseCodeWorkbookReader());

        // Re-running the generic seed and its corrections leaves the DPS rows alone, even where
        // literals look alike ("Robbery" / "ROBBERY").
        var seeded = await SeedGenericAsync();
        Assert.Equal(0, seeded.Inserted);
        await using (var db = NewDb())
        {
            var corrected = await new CorrectChargeCodesHandler(db, Tenant())
                .Handle(new CorrectChargeCodesCommand(File.ReadAllText(GenericSeedPath())), CancellationToken.None);
            Assert.Equal(0, corrected);
        }

        await using var check = NewDb();
        var robbery = await check.Charges.SingleAsync(c => c.DpsOffenseCode == "12990003");
        Assert.Equal(("ROBBERY", "", OffenseLevel.SecondDegreeFelony), (robbery.OffenseName, robbery.UcrCode, robbery.OffenseLevel));
        // Every seed row, the retired generic Fraud row, the two refusal rows and the 22 Class C rows of post-MVP item 8
        // (none with a DPS code) included.
        Assert.Equal(55, await check.Charges.CountAsync(c => c.DpsListVersion == null));
        Assert.True(await check.Charges.AllAsync(c => c.DpsListVersion != null || c.OffenseLevel != null));
    }

    [Theory]
    [InlineData("PC 30.02", "22990002")]
    [InlineData("burglary habitation", "22990002")]
    [InlineData("22990002", "22990002")]
    [InlineData("theft <$100", "23990192")]
    public async Task Search_FindsDpsRows_ByStatuteWordsOrCode(string term, string expectedCode)
    {
        await ImportAsync(File.ReadAllBytes(RealFilePath()), new DpsOffenseCodeWorkbookReader());

        var results = await SearchAsync(new SearchChargesQuery(term));

        Assert.Contains(results, r => r.DpsOffenseCode == expectedCode);
        Assert.InRange(results.Count, 1, SearchChargesHandler.MaxResults);
    }

    // ------------------------------------------------------------------ versioning

    [Fact]
    public async Task Import_IsRefused_ForAnAgencyOutsideTexas()
    {
        await using (var db = NewDb())
        {
            db.AgencyConfigurations.Add(new AgencyConfiguration(_jurisdictionId, _agencyId, ConfigurationKeys.AgencyState, "OK"));
            await db.SaveChangesAsync();
        }

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ImportAsync(v: 20, Row("22990001", "BURGLARY OF BUILDING", "30.02(c)(1)", "PC", "FS")));
        Assert.Contains("Oklahoma", ex.Message);

        await using (var db = NewDb())
            Assert.False(await db.Charges.AnyAsync());
    }

    [Fact]
    public async Task NewerList_ClosesChangedAndDroppedCodes_AndAddsNewRows()
    {
        await ImportAsync(v: 20, Row("22990001", "BURGLARY OF BUILDING", "30.02(c)(1)", "PC", "FS"),
                                 Row("13160012", "HARASSMENT", "42.07(c)", "PC", "MB"),
                                 Row("48010017", "EVADING ARREST DETENTION", "38.04(b)", "PC", "MA"));
        Guid oldHarassmentId, oldEvadingId, burglaryId;
        await using (var db = NewDb())
        {
            oldHarassmentId = (await db.Charges.SingleAsync(c => c.DpsOffenseCode == "13160012")).Id;
            oldEvadingId = (await db.Charges.SingleAsync(c => c.DpsOffenseCode == "48010017")).Id;
            burglaryId = (await db.Charges.SingleAsync(c => c.DpsOffenseCode == "22990001")).Id;
        }

        // Version 21: harassment re-levelled, evading dropped, a new code added, burglary unchanged.
        var result = await ImportAsync(v: 21, effectiveFrom: V21,
            Row("22990001", "BURGLARY OF BUILDING", "30.02(c)(1)", "PC", "FS"),
            Row("13160012", "HARASSMENT", "42.07(c)", "PC", "MA"),
            Row("73990999", "NEW OFFENSE", "1.01", "PC", "MB"));

        Assert.Equal((1, 1, 1, 1), (result.Added, result.Unchanged, result.Superseded, result.Retired));
        Assert.Empty(result.Conflicts);

        await using (var db = NewDb())
        {
            var oldHarassment = await db.Charges.SingleAsync(c => c.Id == oldHarassmentId);
            Assert.Equal(new DateOnly(2027, 8, 31), oldHarassment.EffectiveTo);
            Assert.Equal(OffenseLevel.ClassBMisdemeanor, oldHarassment.OffenseLevel); // never edited
            Assert.Equal(20, oldHarassment.DpsListVersion);

            var newHarassment = await db.Charges.SingleAsync(c => c.DpsOffenseCode == "13160012" && c.EffectiveTo == null);
            Assert.NotEqual(oldHarassmentId, newHarassment.Id);
            Assert.Equal((OffenseLevel.ClassAMisdemeanor, 21, V21), (newHarassment.OffenseLevel!.Value, newHarassment.DpsListVersion!.Value, newHarassment.EffectiveFrom!.Value));

            Assert.Equal(new DateOnly(2027, 8, 31), (await db.Charges.SingleAsync(c => c.Id == oldEvadingId)).EffectiveTo);
            var burglary = await db.Charges.SingleAsync(c => c.Id == burglaryId);
            Assert.Equal((20, V20, (DateOnly?)null), (burglary.DpsListVersion!.Value, burglary.EffectiveFrom!.Value, burglary.EffectiveTo));
        }

        // An offense date decides which row a picker offers.
        var before = await SearchAsync(new SearchChargesQuery("HARASSMENT", EffectiveOn: new DateOnly(2026, 3, 1)));
        Assert.Equal(oldHarassmentId, Assert.Single(before).Id);
        var after = await SearchAsync(new SearchChargesQuery("HARASSMENT", EffectiveOn: new DateOnly(2027, 10, 1)));
        Assert.Equal(OffenseLevel.ClassAMisdemeanor, Assert.Single(after).OffenseLevel);
        Assert.Empty(await SearchAsync(new SearchChargesQuery("EVADING", EffectiveOn: new DateOnly(2027, 10, 1))));
        Assert.Single(await SearchAsync(new SearchChargesQuery("EVADING", EffectiveOn: new DateOnly(2027, 8, 31))));

        // Without a date: current rows only, unless history is asked for.
        Assert.Single(await SearchAsync(new SearchChargesQuery("HARASSMENT")));
        Assert.Equal(2, (await SearchAsync(new SearchChargesQuery("HARASSMENT", IncludeHistorical: true))).Count);

        // An offense date before the oldest loaded list is served from that list.
        Assert.Equal(oldHarassmentId, Assert.Single(await SearchAsync(new SearchChargesQuery("HARASSMENT", EffectiveOn: new DateOnly(2024, 1, 1)))).Id);

        // Re-importing version 21 changes nothing.
        var again = await ImportAsync(v: 21, effectiveFrom: V21,
            Row("22990001", "BURGLARY OF BUILDING", "30.02(c)(1)", "PC", "FS"),
            Row("13160012", "HARASSMENT", "42.07(c)", "PC", "MA"),
            Row("73990999", "NEW OFFENSE", "1.01", "PC", "MB"));
        Assert.False(again.ChangedCatalog);
    }

    [Fact]
    public async Task SameDateRevision_ReportsConflicts_AndChangesNothing()
    {
        await ImportAsync(v: 20, Row("12990003", "ROBBERY", "29.02", "PC", "F2"), Row("53990002", "DISRUPTING MEETING", "42.05", "PC", "MB"));

        var result = await ImportAsync(v: 20, Row("12990003", "ROBBERY", "29.02(b)", "PC", "F2"));

        Assert.False(result.ChangedCatalog);
        Assert.Equal(2, result.Conflicts.Count);
        await using var db = NewDb();
        Assert.Equal("29.02", (await db.Charges.SingleAsync(c => c.DpsOffenseCode == "12990003")).StatuteCitation);
        Assert.True(await db.Charges.AllAsync(c => c.EffectiveTo == null));
    }

    [Fact]
    public async Task OlderList_AfterANewerOne_IsRefused()
    {
        await ImportAsync(v: 21, effectiveFrom: V21, Row("12990003", "ROBBERY", "29.02(b)", "PC", "F2"));

        await Assert.ThrowsAsync<DpsOffenseCodeFileException>(() =>
            ImportAsync(v: 20, Row("12990003", "ROBBERY", "29.02", "PC", "F2")));
    }

    [Fact]
    public async Task UnreadableRows_RejectTheWholeFile()
    {
        var ex = await Assert.ThrowsAsync<DpsOffenseCodeFileException>(() =>
            ImportAsync(v: 20,
                Row("12990003", "ROBBERY", "29.02(b)", "PC", "F2"),
                Row("1299000", "SHORT CODE", "1.01", "PC", "MA"),
                Row("12990004", "AGG ROBBERY", "29.03(b)", "PC", "Z9"),
                Row("12990003", "DUPLICATE", "1.01", "PC", "MA")));

        Assert.Equal(3, ex.Problems.Count);
        await using var db = NewDb();
        Assert.Equal(0, await db.Charges.CountAsync());
    }

    [Fact]
    public async Task UnknownVersion_NeedsAnEffectiveDate()
    {
        await Assert.ThrowsAsync<DpsOffenseCodeFileException>(() =>
            ImportAsync(v: 99, Row("12990003", "ROBBERY", "29.02(b)", "PC", "F2")));

        var result = await ImportAsync(v: 99, effectiveFrom: new DateOnly(2041, 9, 1), Row("12990003", "ROBBERY", "29.02(b)", "PC", "F2"));
        Assert.Equal(1, result.Added);
    }

    // ------------------------------------------------------------------ helpers

    private static DpsOffenseCodeRow Row(string code, string literal, string citation, string statute, string ld) =>
        new(0, code, literal, citation, statute, ld);

    private Task<DpsOffenseCodeImportResult> ImportAsync(int v, params DpsOffenseCodeRow[] rows) =>
        ImportAsync(v, null, rows);

    private Task<DpsOffenseCodeImportResult> ImportAsync(int v, DateOnly? effectiveFrom, params DpsOffenseCodeRow[] rows) =>
        ImportAsync([1], new FixedReader(new DpsOffenseCodeFile(v, rows)), effectiveFrom);

    private async Task<DpsOffenseCodeImportResult> ImportAsync(byte[] content, IDpsOffenseCodeFileReader reader, DateOnly? effectiveFrom = null)
    {
        await using var db = NewDb();
        var handler = new ImportDpsOffenseCodesHandler(db, Tenant(), reader);
        return await handler.Handle(new ImportDpsOffenseCodesCommand(content, effectiveFrom), CancellationToken.None);
    }

    private async Task<IReadOnlyList<Modules.Records.Application.DTOs.ChargeDto>> SearchAsync(SearchChargesQuery query)
    {
        await using var db = NewDb();
        return await new SearchChargesHandler(db, Tenant()).Handle(query, CancellationToken.None);
    }

    private async Task<ChargeSeedResult> SeedGenericAsync()
    {
        await using var db = NewDb();
        return await new SeedChargesHandler(db, Tenant())
            .Handle(new SeedChargesCommand(File.ReadAllText(GenericSeedPath())), CancellationToken.None);
    }

    private TestTenantProvider Tenant() => new(_jurisdictionId, _agencyId);

    private AppDbContext NewDb() => _provider.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>();

    private static DpsOffenseCodeFile ReadRealFile()
    {
        using var stream = File.OpenRead(RealFilePath());
        return new DpsOffenseCodeWorkbookReader().Read(stream);
    }

    private static string RealFilePath() => FindAbove(Path.Combine("Documents", "dps", "v20offensecodes.xls"));

    private static string GenericSeedPath() => FindAbove(Path.Combine("Documents", "charges.tx.json"));

    private static string FindAbove(string relative)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, relative);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException($"{relative} not found above the test output directory.");
    }

    private sealed class FixedReader(DpsOffenseCodeFile file) : IDpsOffenseCodeFileReader
    {
        public DpsOffenseCodeFile Read(Stream content) => file;
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }
}
