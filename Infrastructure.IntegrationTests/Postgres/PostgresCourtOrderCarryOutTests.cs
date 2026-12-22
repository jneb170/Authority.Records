using Infrastructure.IntegrationTests.CourtOrderRegister;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Attachments.Commands.DownloadAttachment;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The copies that left the agency and the return package (roadmap 1.20 PR 4) on PostgreSQL, which production runs: every
/// store the list is read from holds a copy, so every query translates and runs on the real server, through the same requests
/// as <c>CourtOrderCopiesThatLeftTests</c> and <c>CourtOrderReturnPackageTests</c>.
/// </summary>
public sealed class PostgresCourtOrderCarryOutTests : CourtOrderCarryOutHarness
{
    // Initialized before the harness builds its services.
    private readonly PostgresTestDatabase? _database = PostgresTestServer.IsConfigured ? new PostgresTestDatabase() : null;

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        if (_database is null)
            return;
        services.RemoveAll<AppDbContext>();
        services.AddScoped<AppDbContext>(sp => ActivatorUtilities.CreateInstance<AppDbContext>(sp,
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(_database.ConnectionString, npgsql => npgsql.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)) // as in production
                .AddInterceptors(new AuditInterceptor(sp.GetRequiredService<IModificationContext>())).Options));
    }

    public override void Dispose()
    {
        base.Dispose();
        _database?.Dispose();
    }

    [PostgresFact]
    public async Task Every_kind_of_copy_is_listed_and_the_package_printed_on_postgres()
    {
        var r = await ArrestAsync();
        var held = await ArrestAsync("AR-26-HELD", "Holder", "Hal", new DateTime(1960, 1, 1));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, r.IncidentId, "Report", "Taken from the till."));
        await Send(new PrintArrestReportCommand(Id: r.ArrestId, Recipient: "Harris County DA"));
        await Send(new PrintNameReportCommand(Id: r.NameId));
        await Send(new ExportArrestListCommand(new GetArrestsPageQuery()));
        await Send(new ExportFilingPacketCommand(await FileAsync(await OpenCaseAsync(r.IncidentId), r.NameId, r.ArrestId), 1));
        await IssueReleaseCopyAsync(await DraftReleaseCopyAsync(r.IncidentId));
        await IssueBlotterAsync(r.ArrestId);
        await PrepareStateReportAsync(r.ArrestId, (held.ArrestId, held.ArrestRecordNumber));
        await SendStateReportAsync();

        var citationId = await CitationAsync(r.NameId, "CT-26-CO1", r.IncidentNumber);
        await Send(new DownloadAttachmentCommand(await AddFileAsync(AttachmentOwnerTypes.Citation, citationId)));
        await AcceptByHandAsync(citationId);

        var orderId = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId),
            (CourtOrders.CitationRecord, citationId), (CourtOrders.NameRecord, r.NameId));
        var list = (await Send(new GetCourtOrderCopiesThatLeftQuery(orderId)))!;

        string[] expected =
        [
            CourtOrders.DownloadedFileCopy, CourtOrders.ExportedCopy, CourtOrders.FilingPacketCopy, CourtOrders.MediaBlotterCopy, CourtOrders.PrintedCopy, CourtOrders.PrintedCopy,
            CourtOrders.ProsecutorFilingCopy, CourtOrders.ReleasedCopy, CourtOrders.StateReportCopy, CourtOrders.StateReportCopy,
        ];
        Assert.Equal(expected.Order(StringComparer.Ordinal), list.Copies.Select(c => c.Kind).Order(StringComparer.Ordinal));

        var report = await Send(new PrintCourtOrderReturnPackageCommand(orderId));
        Assert.Equal(5, Assert.IsType<ReportTable>(Assert.Single(report.Sections[0].Blocks, b => b is ReportTable)).Rows.Count);
    }
}
