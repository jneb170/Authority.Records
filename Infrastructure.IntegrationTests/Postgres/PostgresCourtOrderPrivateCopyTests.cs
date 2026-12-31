using Infrastructure.IntegrationTests.CourtOrderRegister;
using Infrastructure.IntegrationTests.Printing;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The review of what a copy for a person who is not a criminal justice agency prints, and the copy (roadmap 1.20 PR 7c-2), on PostgreSQL, which production runs: one
/// record of each kind, so that every read of who is on them, of what is withheld, of the texts and of the paper translates and runs on the real server.
/// </summary>
public sealed class PostgresCourtOrderPrivateCopyTests : CourtOrderSealHarness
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
    public async Task The_texts_of_every_kind_of_record_are_read_answered_and_printed_on_postgres()
    {
        AsCustodian();
        var born = new DateTime(DateTime.UtcNow.Year - 15, 1, 4);
        var r = await ArrestAsync(born: born);
        await PlantAsync("IncidentOffenses", ("IncidentId", r.IncidentId), ("OffenseCode", "11A"));
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == r.IncidentId).ExecuteUpdateAsync(s => s
                .SetProperty(i => i.OccurredOn, DateTime.UtcNow.Date.AddDays(-31).AddHours(18)).SetProperty(i => i.Description, "Wrenna Hollowbrook told Odalys Harbinger of it."));
        await PutOnReportAsync(r.IncidentId, r.NameId, "Suspect");
        await PutOnReportAsync(r.IncidentId, await CreateNameAsync("Hollowbrook", "Wrenna", born.AddDays(90)), "Witness");
        await PutOnReportAsync(r.IncidentId, await CreateNameAsync("Vexley", "Orson", new DateTime(1979, 9, 1)), "Witness");
        var victim = await PutOnReportAsync(r.IncidentId, await CreateNameAsync("Harbinger", "Odalys", new DateTime(1981, 2, 5)), "Victim");
        await Send(new RecordVictimPseudonymCommand(victim, "Jordan Pine", VictimPseudonyms.SexOffense, null, Today.AddDays(-20)));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, r.ArrestId, "Custody", "Orson Vexley saw citation CT-26-7C2."));
        await TellAsync(r.IncidentId, "First report", "The window was open.");
        var citationId = await CitationAsync(r.NameId, "CT-26-7C2", r.IncidentNumber);
        await PlantAsync("CitationOffenseDetails", ("CitationId", citationId), ("OccurredAtText", "900 block of Larkspur"));
        var caseId = await OpenCaseAsync(r.IncidentId);
        await FileAsync(caseId, r.NameId, r.ArrestId);
        // What a record names beside its people, and the numbers of what goes with it.
        var item = await PlantAsync("EvidenceItems", ("OwnerType", InvolvementOwnerTypes.Incident), ("OwnerId", r.IncidentId), ("TagNumber", "E-26-551"));
        var request = await PlantAsync("EvidenceDispositionRequests", ("RecordNumber", 90771L), ("RecipientNameId", await CreateNameAsync("Larkmoor", "Percival", born)));
        await PlantAsync("EvidenceDispositionItems", ("EvidenceDispositionRequestId", request), ("EvidenceItemId", item));
        await PlantAsync("EvidenceCustodyEvents", ("EvidenceItemId", item), ("ReceivedByName", "Ines Ravensmoor (aunt)"), ("ExternalReference", "LAB-26-0093"));
        await using (var db = CreateDb())
        {
            db.NameProposedUpdates.Add(NameProposedUpdate.FromAutoLink(JurisdictionId, r.NameId, AgencyA, UserA, ["Driver's license"],
                new NameProposedValues { DriversLicenseNumber = "40718826" }, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        await TellAsync(r.IncidentId, "Property", "Item E-26-551 went to Percival Larkmoor, by Ines Ravensmoor, lab LAB-26-0093, licence 40718826 shown.");

        var orderId = (await Send(new LogCourtOrderCommand(
            CourtOrderKinds.TexasJuvenileInspection, Court, "JV-2026-0091", "Example", Today.AddDays(-10), null, SubjectName, null,
            ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail,
            Inspection: new CourtOrderInspectionInput(CourtOrderKinds.TexasNamedPerson, "Calloway Thistlewood, petitioner", "Personal review", Today.AddDays(30))))).Id;
        foreach (var (type, id) in new[]
                 {
                     (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.CitationRecord, citationId), (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CaseRecord, caseId),
                 })
        {
            if (type != CourtOrders.CaseRecord) // sealed with its report
                await SealAsync(type, id);
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, type, id, CourtOrders.Inspect));
        }

        var review = await Send(new GetInspectionCopyReviewQuery(orderId));
        Assert.Equal(CourtOrders.InspectionPersonCode, review.RefusalCode);
        foreach (var line in review.Lines)
        {
            Assert.Contains(line.Choices, p => p.NameId == r.NameId);
            await Send(new NameInspectionLinePersonCommand(orderId, null, line.LineId, r.NameId));
        }
        review = await Send(new GetInspectionCopyReviewQuery(orderId));
        Assert.Null(review.RefusalCode);
        foreach (var text in review.Texts)
            await Send(new DecideInspectionCopyTextCommand(
                orderId, review.ScopeVersion, r.NameId, text.ItemId, text.Digest, text.DecisionVersion, CourtOrderTexts.PrintWhole));

        var printed = (await Send(new GetInspectionCopyReviewQuery(orderId))).Texts.Select(t => t.AsPrinted).ToList();
        Assert.Contains($"{CourtOrderTexts.Mark} told [Jordan Pine] of it.", printed);
        Assert.Contains("Orson Vexley saw citation CT-26-7C2.", printed);
        Assert.Contains("Speeding on Larkspur", printed);
        const string mark = CourtOrderTexts.Mark;
        Assert.Equal($"Item {mark} went to {mark}, by {mark}, lab {mark}, licence {mark} shown.", printed.Single(t => t!.StartsWith("Item", StringComparison.Ordinal)));
        Assert.All((await GetAsync(orderId)).Inspection!.CopyLines, l => Assert.True(l.IsReady));

        await Send(new OpenCourtOrderInspectionCommand(orderId, Guid.Parse((await GetAsync(orderId)).ScopeVersion)));
        var words = new List<string>();
        foreach (var line in review.Lines)
            words.AddRange(RecordPrintFlowTests.AllText(await Send(new PrintSealedRecordForInspectionCommand(orderId, line.LineId))));
        Assert.All(new[] { $"{CourtOrderTexts.Mark} told [Jordan Pine] of it.", "Orson Vexley saw citation CT-26-7C2.", "900 block of Larkspur", "The window was open.", "District Attorney" },
            word => Assert.Contains(word, words));
        Assert.All(new[] { "Hollowbrook", "Harbinger" }, name => Assert.DoesNotContain(words, w => w.Contains(name, StringComparison.Ordinal)));
        Assert.Equal(4, (await GetAsync(orderId)).Inspection!.Prints.Count);
    }
}
