using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>An earlier order on a shared report, and a later one that takes somebody out of it (roadmap 1.20 PR 10c).</summary>
public abstract class CourtOrderPersonForgottenHarness : CourtOrderEndingHarness
{
    protected static readonly DateOnly Born = new(1990, 4, 12);
    protected const string Other = "Orson Vexley";
    protected static readonly DateOnly OtherBorn = new(1979, 9, 1);

    protected CourtOrderPersonForgottenHarness() => AsCustodian();

    /// <summary>An order about whoever the court named, to seal or to restrict, with nothing on its scope.</summary>
    protected async Task<Guid> LogForAsync(string kind, string subject, DateOnly? born) =>
        (await Send(new LogCourtOrderCommand(
            kind, Court, CauseNumber, "Example", Today.AddDays(-40), Today.AddDays(-5), subject, born,
            ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail,
            Matters: [new CourtOrderMatterInput("Theft of property, Elm Street", new DateOnly(2025, 3, 9), null, CauseNumber, "Example Police Department", "TRN-9911223344")]))).Id;

    /// <summary>An order to seal, about whoever the court named, confirmed. What its scope holds names nobody: only the paper says whom it is about.</summary>
    protected async Task<Guid> SealingForAsync(string subject, DateOnly? born, params (string Type, Guid Id)[] records)
    {
        var orderId = await LogForAsync(CourtOrderKinds.TexasJuvenileSealing, subject, born);
        foreach (var (type, id) in records)
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, type, id, CourtOrders.Seal, Instruction: "Adviser: as the order says."));
        await DecideEveryNameFieldAsync(orderId, clear: false);
        await ConfirmAsync(orderId);
        return orderId;
    }

    protected async Task<Guid> SealedForAsync(string subject, DateOnly? born, params (string Type, Guid Id)[] records)
    {
        var orderId = await SealingForAsync(subject, born, records);
        await CarryOutAsync(orderId);
        await EndAsync(orderId);
        return orderId;
    }

    /// <summary>An order to restrict or to seal, about the person, carried out and verified.</summary>
    protected Task<Guid> EarlierAsync(string effect, SharedReport r, params (string Type, Guid Id)[] records) => EarlierAsync(effect, r.PersonId, records);

    protected async Task<Guid> EarlierAsync(string effect, Guid personId, params (string Type, Guid Id)[] records)
    {
        if (effect == CourtOrders.Seal)
            return await SealedForAsync(SubjectName, Born, records);
        var orderId = await NondisclosureAsync(personId, records);
        await CarryOutAsync(orderId);
        await EndAsync(orderId);
        return orderId;
    }

    /// <summary>A report on which somebody else was arrested and the person is a suspect: an order that takes them out of it removes no record.</summary>
    protected async Task<(Guid IncidentId, Guid PersonId, Guid OtherId)> SuspectOnlyAsync()
    {
        var other = await QuietArrestAsync("AR-26-PF0", "Vexley", "Orson");
        var person = await ArrestedPersonAsync();
        await PutOnReportAsync(other.IncidentId, person, "Suspect");
        await DeliverOutboxAsync();
        return (other.IncidentId, person, other.NameId);
    }

    /// <summary>A later order, confirmed, that takes the person out of the report and leaves their name record: so the report alone says that they are gone.</summary>
    protected async Task<Guid> TakingOutAsync(Guid incidentId, Guid personId, Guid? arrestId = null)
    {
        var orderId = await LogAsync(Today.AddDays(-5));
        if (arrestId is { } arrest)
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, arrest, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await using (var db = CreateDb())
            await TakeOutAsync(orderId, CourtOrders.IncidentRecord, incidentId, personId, await EntriesOf(db, incidentId, personId).ToArrayAsync());
        await ConfirmAsync(orderId);
        return orderId;
    }

    protected async Task<Guid> TakenOutAsync(SharedReport r) => await TakenOutAsync(r.IncidentId, r.PersonId, r.ArrestId);

    protected async Task<Guid> TakenOutAsync(Guid incidentId, Guid personId, Guid? arrestId = null)
    {
        var orderId = await TakingOutAsync(incidentId, personId, arrestId);
        await CarryOutAsync(orderId);
        return orderId;
    }

    protected async Task<bool> IsWaitedForAsync(Guid orderId) => (await Send(new GetCourtOrdersQuery())).Items.Any(o => o.Id == orderId);

    protected async Task AnswerAsync(Guid orderId, bool stillOnRecord)
    {
        var page = await GetAsync(orderId);
        await Send(new AnswerCourtOrderCheckCommand(orderId, Guid.Parse(page.Version), Assert.Single(page.ScopeLines, l => l.PersonToCheck).Id, stillOnRecord));
    }

    /// <summary>What the register has of an order, with nothing of whom it was about.</summary>
    protected async Task AssertForgottenAsync(Guid orderId, Guid report, bool isLifted = false)
    {
        var order = await OrderInDbAsync(orderId);
        Assert.Equal((CourtOrders.Verified, true, false, isLifted), (order.Status, order.IsPersonForgotten, order.IsReduced, order.IsLifted));
        Assert.True(order.ScopeLines.Single(l => l.RecordId == report).IsPersonOut);
        Assert.NotNull(order.PersonJournalEntryId);
        var row = await RowAsync("CourtOrders", orderId);
        foreach (var text in Typed)
            Assert.DoesNotContain(text, row, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What the trail has of the order, but for who looked at it.</summary>
    protected async Task<List<string>> TrailOfAsync(Guid orderId)
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => (a.AggregateId == orderId || a.Subjects.Any(s => s.RecordId == orderId)) && !a.EventType.StartsWith("GetCourtOrder"))
            .OrderBy(a => a.OccurredOnUtc).Select(a => a.EventType + " " + a.ActionType + " " + a.Message + " " + a.Payload).ToListAsync();
    }

    /// <summary>The journal's entries that say what became of the person of an order in force, oldest first.</summary>
    protected async Task<List<CourtOrderJournalEntry>> SaidOfPersonAsync(Guid orderId) =>
        (await JournalAsync()).Where(e => e.Disposition == CourtOrderJournalEntry.PersonOut && e.OrderId == orderId).ToList();

    protected static CourtOrderJournalPerson PersonOf(CourtOrderJournalEntry entry) =>
        JsonSerializer.Deserialize<CourtOrderJournalContent>(entry.Content, CourtOrderJournalFileStore.Json)!.Person!;
}
