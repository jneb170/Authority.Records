using Infrastructure.IntegrationTests.Common;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Charges.Commands.ImportDpsNibrsMapping;
using Modules.Records.Application.Charges.Commands.ImportDpsOffenseCodes;
using Modules.Records.Application.Charges.Queries.SearchCharges;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Shared.Infrastructure.Charges;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Charges;

/// <summary>
/// The Texas UCR Offense Code Table importer, against the real table and offense code list in Documents/dps.
/// </summary>
public sealed class DpsNibrsMappingImportTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _provider;
    private readonly Guid _jurisdictionId = Guid.NewGuid();
    private readonly Guid _agencyId = Guid.NewGuid();

    public DpsNibrsMappingImportTests()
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

    [Fact]
    public void Reader_ReadsTheTxCodeTableSheet_AndEveryCellParses()
    {
        var file = ReadRealTable();

        Assert.StartsWith("TX Code Table", file.SheetName);
        Assert.Equal(2704, file.Rows.Count);
        Assert.All(file.Rows, r => Assert.Matches(@"^\d{8}$", r.Code));
        Assert.All(file.Rows, r => Assert.True(DpsNibrsMappingText.TryParse(r.NibrsText, out _, out var problem), $"{r.Code}: {problem}"));

        // Codes are numbers in this workbook; the leading zero of 01050001 SEDITION is restored.
        Assert.Contains(file.Rows, r => r.Code == "01050001" && r.Literal == "SEDITION" && r.NibrsText == "90Z");
        // Numeric NIBRS cells (220) read as text.
        Assert.Contains(file.Rows, r => r.Code == "22990002" && r.NibrsText == "220");
    }

    [Fact]
    public void Reader_RejectsTheOffenseCodeList()
    {
        using var stream = File.OpenRead(FindAbove(Path.Combine("Documents", "dps", "v20offensecodes.xls")));

        Assert.Throws<DpsOffenseCodeFileException>(() => new DpsNibrsMappingWorkbookReader().Read(stream));
    }

    [Fact]
    public async Task Import_MapsEveryVersion20Code_ThenIsIdempotent()
    {
        await ImportOffenseCodesAsync();

        var first = await ImportTableAsync();

        Assert.Equal(2704, first.RowsRead);
        Assert.Equal(2704, first.Mapped + first.Conflicts.Count);
        Assert.Equal(0, first.NotInCatalog);
        Assert.Equal(0, first.CatalogRowsWithoutMapping);
        Assert.True(first.Conflicts.Count == 0, string.Join("\n", first.Conflicts));

        // The two DPS files disagree on five rows; those are mapped and noted. Citations Excel stored as
        // numbers (TC 154.52 for 154.520) and spacing differences are not reported.
        Assert.Equal(
            [
                "22990014",   // 30.04(d)(3)(A) / (B): the two files swap the subsections of 22990014 and 64110043
                "26070337",   // PROCEEDS / PROCEEEDS: a typo the table fixed
                "36190007",   // PC 21.17(d) / 31.17(d)
                "64110043",
                "73990759",   // CCP 2B.0110(b) / 2B.0770(b)
            ],
            first.Notes.Select(n => n[..8]).ToArray());

        await using (var db = NewDb())
        {
            var burglary = await db.Charges.SingleAsync(c => c.DpsOffenseCode == "22990002");
            Assert.Equal((NibrsMappingKind.Reportable, "220", "220", "Group A", "Property"),
                (burglary.NibrsMappingKind!.Value, burglary.NibrsCandidateCodes, burglary.UcrCode, burglary.NibrsGroup, burglary.CrimeAgainst));

            var assault = await db.Charges.SingleAsync(c => c.DpsOffenseCode == "13990001");
            Assert.Equal("13B", assault.UcrCode);

            var classCTheft = await db.Charges.SingleAsync(c => c.DpsOffenseCode == "23999999");
            Assert.Equal(NibrsMappingKind.LocalAgencyDecision, classCTheft.NibrsMappingKind);
            Assert.Equal(string.Empty, classCTheft.UcrCode);
            Assert.Null(classCTheft.NibrsCandidateCodes);

            Assert.Equal(43, await db.Charges.CountAsync(c => c.NibrsMappingKind == NibrsMappingKind.LocalAgencyDecision));
            Assert.Equal(100, await db.Charges.CountAsync(c => c.NibrsMappingKind == NibrsMappingKind.NotReportable));
            Assert.Equal(0, await db.Charges.CountAsync(c => c.DpsListVersion != null && c.NibrsMappingKind == null));

            // Several candidates: no single NIBRS code, but the candidates are kept and share a group.
            var multi = await db.Charges.FirstAsync(c => c.NibrsCandidateCodes == "13A,13B");
            Assert.Equal((string.Empty, "Group A", "Person"), (multi.UcrCode, multi.NibrsGroup, multi.CrimeAgainst));

            // DPS literal, statute and level are untouched.
            Assert.Equal(("BURGLARY OF HABITATION", "PC", "30.02(c)(2)", OffenseLevel.SecondDegreeFelony),
                (burglary.OffenseName, burglary.StatuteCode, burglary.StatuteCitation, burglary.OffenseLevel!.Value));
        }

        var again = await ImportTableAsync();
        Assert.Equal((0, 2704), (again.Mapped, again.Unchanged));
    }

    [Theory]
    [InlineData("13B", "13990001")]       // a single NIBRS code
    [InlineData("13A", "13990001")]       // a candidate among several (13A, 13B rows) does not hide single-code rows
    public async Task Search_FindsDpsRows_ByNibrsCode(string term, string expectedCode)
    {
        await ImportOffenseCodesAsync();
        await ImportTableAsync();

        await using var db = NewDb();
        var results = await new SearchChargesHandler(db, Tenant())
            .Handle(new SearchChargesQuery($"assault {term}", IncludeInactive: false, CitationEligibleOnly: false), CancellationToken.None);

        if (term == "13B")
            Assert.Contains(results, r => r.DpsOffenseCode == expectedCode && r.NibrsLabel == "13B");
        else
            Assert.Contains(results, r => r.NibrsCandidateCodes != null && r.NibrsCandidateCodes.Split(',').Contains("13A"));
    }

    [Fact]
    public async Task Import_BeforeTheOffenseCodeList_MapsNothing()
    {
        var result = await ImportTableAsync();

        Assert.Equal((0, 2704), (result.Mapped, result.NotInCatalog));
    }

    [Fact]
    public async Task StatuteOrLevelMismatch_IsReported_AndNotApplied()
    {
        await ImportOffenseCodesAsync();

        var result = await ImportTableAsync(new FixedReader(new DpsNibrsMappingFile("TX Code Table test",
        [
            new(2, "22990002", "BURGLARY OF HABITATION", "30.02(c)(2)", "PC", "F2", "220"),
            new(3, "22990001", "BURGLARY OF BUILDING", "30.02(c)(1)", "PC", "F2", "220"),
        ])));

        Assert.Equal(1, result.Mapped);
        var conflict = Assert.Single(result.Conflicts);
        Assert.Contains("22990001", conflict);
        Assert.Equal(2702, result.CatalogRowsWithoutMapping);

        await using var db = NewDb();
        Assert.Null((await db.Charges.SingleAsync(c => c.DpsOffenseCode == "22990001")).NibrsMappingKind);
    }

    [Fact]
    public async Task UnreadableCell_RejectsTheWholeFile()
    {
        await ImportOffenseCodesAsync();

        var ex = await Assert.ThrowsAsync<DpsOffenseCodeFileException>(() => ImportTableAsync(new FixedReader(new DpsNibrsMappingFile("TX Code Table test",
        [
            new(2, "22990002", "BURGLARY OF HABITATION", "30.02(c)(2)", "PC", "F2", "220"),
            new(3, "22990001", "BURGLARY OF BUILDING", "30.02(c)(1)", "PC", "FS", "90A"),   // retired code
            new(4, "1234", "SHORT", "1.01", "PC", "MA", "90Z"),
        ]))));

        Assert.Equal(2, ex.Problems.Count);
        await using var db = NewDb();
        Assert.Equal(0, await db.Charges.CountAsync(c => c.NibrsMappingKind != null));
    }

    private async Task ImportOffenseCodesAsync()
    {
        await using var db = NewDb();
        await new ImportDpsOffenseCodesHandler(db, Tenant(), new DpsOffenseCodeWorkbookReader())
            .Handle(new ImportDpsOffenseCodesCommand(File.ReadAllBytes(FindAbove(Path.Combine("Documents", "dps", "v20offensecodes.xls")))), CancellationToken.None);
    }

    private async Task<DpsNibrsMappingImportResult> ImportTableAsync(IDpsNibrsMappingFileReader? reader = null)
    {
        await using var db = NewDb();
        var handler = new ImportDpsNibrsMappingHandler(db, Tenant(), reader ?? new DpsNibrsMappingWorkbookReader());
        return await handler.Handle(new ImportDpsNibrsMappingCommand(File.ReadAllBytes(RealTablePath())), CancellationToken.None);
    }

    private TestTenantProvider Tenant() => new(_jurisdictionId, _agencyId);

    private AppDbContext NewDb() => _provider.CreateScope().ServiceProvider.GetRequiredService<AppDbContext>();

    private static DpsNibrsMappingFile ReadRealTable()
    {
        using var stream = File.OpenRead(RealTablePath());
        return new DpsNibrsMappingWorkbookReader().Read(stream);
    }

    private static string RealTablePath() => FindAbove(Path.Combine("Documents", "dps", "txucroffensecodetable.xlsx"));

    private static string FindAbove(string relative)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, relative);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException($"{relative} not found above the test output directory.");
    }

    private sealed class FixedReader(DpsNibrsMappingFile file) : IDpsNibrsMappingFileReader
    {
        public DpsNibrsMappingFile Read(Stream content) => file;
    }

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }
}
