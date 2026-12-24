using Infrastructure.IntegrationTests.CourtOrderRegister;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Attachments.Commands.DownloadAttachment;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Commands.SaveNameAdditionalDateOfBirth;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Application.Reports.Public;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Application.Vehicles.Queries;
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
    /// <summary>
    /// What stands beside a sealed record (3.3 D25), as <c>ReleaseCopyFlowTests</c>, <c>VehicleOwnersAndStatusFlowTests</c> and <c>PublicOutputTests</c> check it rule by rule:
    /// the reads that leave out an issued copy, an issued blotter and a vehicle's status entry ask the server in SQL that SQLite takes too, and here in PostgreSQL's.
    /// </summary>
    [PostgresFact]
    public async Task What_left_and_was_learned_before_a_seal_is_the_custodians_alone_on_postgres()
    {
        var r = await ArrestAsync();
        var copyId = await DraftReleaseCopyAsync(r.IncidentId);
        await IssueReleaseCopyAsync(copyId);
        await IssueBlotterAsync(r.ArrestId);
        var vehicle = (await Send(new CreateVehicleCommand(new VehicleDetailsInput
        {
            VinState = VehicleVinStates.Known, Vin = "1HGCM82633A004352", ModelYear = 2003, MakeCode = "HOND", Model = "Accord",
        }))).Id;
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.VehicleStatus));
        Guid impounded, requestId;
        await using (var db = CreateDb())
        {
            impounded = await db.PicklistItems.Where(p => p.AgencyId == AgencyA && p.PicklistType == PicklistTypes.VehicleStatus && p.Value == VehicleStatusValues.Impounded)
                .Select(p => p.Id).SingleAsync();
            requestId = await db.ReleaseCopies.Where(c => c.Id == copyId).Select(c => c.RequestId).SingleAsync();
        }
        await Send(new RecordVehicleStatusCommand(vehicle, impounded, DateTime.UtcNow.Date.AddDays(-1), InvolvementOwnerTypes.Incident, r.IncidentId));

        async Task<(bool Copy, int Listed, int Blotters, int Entries)> ToldAsync() =>
        (
            await Send(new GetReleaseCopyQuery(copyId)) is not null,
            (await Send(new GetReleaseRequestQuery(requestId)))!.Copies!.Count,
            (await Send(new GetIssuedPublicOutputsQuery())).Count,
            (await Send(new GetVehicleStatusHistoryQuery(vehicle)))!.Entries.Count
        );
        var others = Permissions.All.Except([Permissions.RestrictedSealed]).ToHashSet();
        ActAs(Supervisor, AgencyA);
        ActWith(others);
        Assert.Equal((true, 1, 1, 1), await ToldAsync());

        await SealAsync(RestrictableRecordTypes.Arrest, r.ArrestId);
        Assert.Equal((false, 0, 0, 1), await ToldAsync());
        Assert.Equal("Copy record not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetReleaseCopyFileQuery(copyId)))).Message);
        await SealAsync(RestrictableRecordTypes.Incident, r.IncidentId);
        ActWith(Permissions.All.ToHashSet()); // the custodian of records
        Assert.Equal((true, 1, 1, 1), await ToldAsync());
        Assert.NotEmpty((await Send(new GetReleaseCopyFileQuery(copyId))).Content);
        ActWith(others);
        Assert.Empty((await Send(new GetVehicleStatusHistoryQuery(vehicle)))!.Entries);
    }

    /// <summary>
    /// The register's side of an order to seal (1.20 PR 7b-1a), as <c>CourtOrderSealRegisterTests</c> checks it rule by rule: the custodian's search and a clerk's beside a
    /// record sealed before, what closes with a report, and the confirmation, each in PostgreSQL's SQL.
    /// </summary>
    [PostgresFact]
    public async Task An_order_to_seal_is_searched_looked_through_and_confirmed_on_postgres()
    {
        var r = await ArrestAsync();
        var filing = await DraftFilingAsync(await OpenCaseAsync(r.IncidentId), r.NameId, r.ArrestId);
        Guid contactId;
        await using (var db = CreateDb())
        {
            var contact = TestFieldContacts.New(JurisdictionId, AgencyA, await CreateLocationAsync(), UserA,
                TestFieldContacts.Named(await db.Names.AsNoTracking().SingleAsync(n => n.Id == r.NameId), UserA));
            db.FieldContacts.Add(contact);
            await db.SaveChangesAsync();
            contactId = contact.Id;
        }
        // Somebody the index knows by the order's name and date of birth only from an arrest sealed since.
        var known = await ArrestAsync("AR-26-CO2", "Ottoline", "Brack", new DateTime(1971, 1, 1));
        await Send(new SaveNameAliasCommand(known.NameId, null, null, "Quillfeather", "Marlowe", null, InvolvementOwnerTypes.Arrest, known.ArrestId));
        await Send(new SaveNameAdditionalDateOfBirthCommand(known.NameId, null, new DateTime(1990, 4, 12), InvolvementOwnerTypes.Arrest, known.ArrestId));
        await SealAsync(RestrictableRecordTypes.Arrest, known.ArrestId);
        var orderId = await LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasJuvenileSealing);

        var others = Permissions.All.Except([Permissions.RestrictedSealed]).ToHashSet();
        async Task<(Guid[] Shown, int Hidden)> FoundAsync()
        {
            var found = (await Send(new GetCourtOrderCandidatesQuery(orderId)))!;
            return ([.. found.Candidates.Select(c => c.RecordId).Where(id => id != r.IncidentId && id != known.IncidentId).Order()], found.HiddenCount);
        }
        ActWith(others);
        var clerks = await FoundAsync();
        Assert.Contains(r.ArrestId, clerks.Shown);
        Assert.Contains(contactId, clerks.Shown);
        Assert.DoesNotContain(known.ArrestId, clerks.Shown);
        Assert.Equal(0, clerks.Hidden);

        ActWith(Permissions.All.ToHashSet()); // the custodian of records
        Assert.Contains(known.ArrestId, (await FoundAsync()).Shown);
        foreach (var (type, id) in new[]
                 {
                     (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.FieldContactRecord, contactId), (CourtOrders.ArrestRecord, known.ArrestId),
                 })
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, type, id, CourtOrders.Seal));
        var report = Assert.Single((await Send(new GetCourtOrderClosesWithQuery(orderId)))!.Reports);
        Assert.Equal(filing, Assert.Single(report.Case!.Filings).FilingId);

        ActWith(others);
        Assert.Equal(1, (await FoundAsync()).Hidden);
        ActWith(Permissions.All.ToHashSet());
        await ConfirmAsync(orderId);
        Assert.Equal(CourtOrders.Confirmed, (await GetAsync(orderId)).Status);
    }
}
