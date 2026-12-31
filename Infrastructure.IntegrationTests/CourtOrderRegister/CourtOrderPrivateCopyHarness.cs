using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// An inspection order whose copy goes to a person who is not a criminal justice agency (roadmap 1.20 PR 7c-2): a juvenile arrested on a report, the order on their
/// records, and a custodian who says whose they are and answers the texts.
/// </summary>
public abstract class CourtOrderPrivateCopyHarness : CourtOrderSealHarness
{
    protected const string Inspector = "Calloway Thistlewood, petitioner";

    /// <summary>The person whose record it is was fifteen.</summary>
    protected static readonly DateTime Born = new(DateTime.UtcNow.Year - 15, 1, 4);

    protected static DateTime Occurred => DateTime.UtcNow.Date.AddDays(-31).AddHours(18);

    protected CourtOrderPrivateCopyHarness() => AsCustodian();

    // ---- The scene ----

    /// <summary>A juvenile arrested on a report of the offense, whose texts say nothing of anybody.</summary>
    protected async Task<Record> SceneAsync(string offense = "220")
    {
        var r = await ArrestAsync(born: Born);
        await OfAsync(r.IncidentId, offense);
        return r;
    }

    protected async Task OfAsync(Guid incidentId, string offense, string description = "Entry through the back window.")
    {
        await PlantAsync("IncidentOffenses", ("IncidentId", incidentId), ("OffenseCode", offense));
        await using var db = CreateDb();
        await db.Incidents.Where(i => i.Id == incidentId)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.OccurredOn, Occurred).SetProperty(i => i.Description, description));
    }

    protected Task<long> TellArrestAsync(Guid arrestId, string content, string title = "Custody") =>
        Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrestId, title, content));

    // ---- The order ----

    protected async Task<Guid> OrderAsync(CourtOrderInspectionInput inspection, params (string Type, Guid Id)[] records)
    {
        var orderId = (await Send(new LogCourtOrderCommand(
            CourtOrderKinds.TexasJuvenileInspection, Court, "JV-2026-0091", "Example", Today.AddDays(-10), null, SubjectName, null,
            ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail, Inspection: inspection))).Id;
        foreach (var (type, id) in records)
        {
            await SealAsync(type == CourtOrders.CaseRecord ? CourtOrders.IncidentRecord : type, type == CourtOrders.CaseRecord ? await ReportOfAsync(id) : id);
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, type, id, CourtOrders.Inspect));
        }
        return orderId;
    }

    protected new Task<Guid> OrderAsync(params (string Type, Guid Id)[] records) =>
        OrderAsync(new CourtOrderInspectionInput(CourtOrderKinds.TexasNamedPerson, Inspector, "Personal review", Today.AddDays(30)), records);

    protected async Task<Guid> ReportOfAsync(Guid caseId)
    {
        await using var db = CreateDb();
        return await db.Cases.IgnoreQueryFilters().Where(c => c.Id == caseId).Select(c => c.IncidentId).SingleAsync();
    }

    protected Task<InspectionCopyReviewDto> ReviewAsync(Guid orderId) => Send(new GetInspectionCopyReviewQuery(orderId));

    protected async Task SayAsync(Guid orderId, Guid nameId)
    {
        foreach (var line in (await ReviewAsync(orderId)).Lines)
            await Send(new NameInspectionLinePersonCommand(orderId, null, line.LineId, nameId));
    }

    /// <summary>An order on these records, all of them said to be this person's.</summary>
    protected async Task<Guid> SaidAsync(Guid nameId, params (string Type, Guid Id)[] records)
    {
        var orderId = await OrderAsync(records);
        await SayAsync(orderId, nameId);
        return orderId;
    }

    protected static DecideInspectionCopyTextCommand Answer(
        Guid orderId, InspectionCopyReviewDto review, InspectionCopyTextDto text, string decision, params CourtOrderTextSpan[] marks) =>
        new(orderId, review.ScopeVersion, review.PersonNameId!.Value, text.ItemId, text.Digest, text.DecisionVersion, decision, marks);

    /// <summary>Answers that every text which waits is printed whole, and gives the copy's texts as it prints them.</summary>
    protected async Task<IReadOnlyList<InspectionCopyTextDto>> AllWholeAsync(Guid orderId)
    {
        var review = await ReviewAsync(orderId);
        Assert.Equal((null, null), (review.RefusalCode, review.Refusal));
        foreach (var text in review.Texts.Where(t => t.Decision is null))
            await Send(Answer(orderId, review, text, CourtOrderTexts.PrintWhole));
        return (await ReviewAsync(orderId)).Texts;
    }

    protected async Task OpenAsync(Guid orderId) => await Send(new OpenCourtOrderInspectionCommand(orderId, Guid.Parse((await GetAsync(orderId)).ScopeVersion)));

    /// <summary>An opened order on these records, all of them said to be this person's and every text of them printed whole.</summary>
    protected async Task<Guid> ReadyAsync(Guid nameId, params (string Type, Guid Id)[] records)
    {
        var orderId = await SaidAsync(nameId, records);
        await AllWholeAsync(orderId);
        await OpenAsync(orderId);
        return orderId;
    }

    protected async Task<RecordReport> PaperAsync(Guid orderId, Guid recordId) =>
        await Send(new PrintSealedRecordForInspectionCommand(orderId, (await GetAsync(orderId)).ScopeLines.Single(l => l.RecordId == recordId).Id));

    /// <summary>The copy of one record, whose texts are printed whole, as the lines of it.</summary>
    protected async Task<string> PrintedAsync(Guid nameId, string type, Guid recordId) =>
        string.Join('\n', Lines(await PaperAsync(await ReadyAsync(nameId, (type, recordId)), recordId)));

    /// <summary>Everything a paper says, header and headings included, in the order it says it: fields as "label: value", rows as "| cell | cell".</summary>
    protected static List<string> Lines(RecordReport report) =>
    [
        report.Title, report.RecordLabel, report.Watermark ?? "No watermark", report.FileName, report.Header.Marking, .. report.NotIncluded, .. report.Sections.SelectMany(LinesOf),
    ];

    protected static IEnumerable<string> LinesOf(ReportSection section) =>
    [
        $"# {section.Title}",
        .. section.Blocks.SelectMany(b => b switch
        {
            ReportFields f => f.Fields.Select(x => $"{x.Label}: {x.Value}"),
            ReportTable t => [$"|| {string.Join(" | ", t.Headers)}", .. t.Rows.Select(r => $"| {string.Join(" | ", r)}")],
            ReportText x => [$"## {x.Heading}{(x.Meta is null ? "" : $" ({x.Meta})")}", x.Body],
            ReportNote n => (string[])[n.Text],
            _ => throw new InvalidOperationException($"{b.GetType().Name} is not on such a copy."),
        }),
    ];

    protected static async Task<string> CodeAsync(Func<Task> act) => (await Assert.ThrowsAsync<DomainException>(act)).Code;

    protected Task<Guid> AdultAsync(string last, string first, string? phone = null) => CreateNameAsync(last, first, new DateTime(1979, 9, 1), phone: phone);

    protected Task<Guid> ChildAsync(string last, string first, string? phone = null) => CreateNameAsync(last, first, Born.AddDays(90), phone: phone);
}
