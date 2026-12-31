using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Common.Locks.GetLockTakeoverNotice;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Mugshots.Commands.UploadMugshot;
using Modules.Records.Application.Mugshots.Queries.GetMugshotContent;
using Modules.Records.Application.Mugshots.Queries.GetMugshotsByOwner;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.TakeOverNameLock;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>How an order ends (roadmap 1.20 PR 10): its letters, its verification, and a later order that destroys what it was about.</summary>
public abstract class CourtOrderEndingHarness : CourtOrderRetainedLineHarness
{
    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<ICourtOrderHostFacts>(new CourtOrderHostFacts(Options.Create(new CourtOrderOptions())));
    }

    /// <summary>An arrest whose report says nothing for anybody to read.</summary>
    protected async Task<Record> QuietArrestAsync(string number, string last = "Quillfeather", string first = "Marlowe")
    {
        var arrest = await ArrestAsync(number, last, first);
        await WithoutTextAsync(arrest.IncidentId);
        return arrest;
    }

    /// <summary>An order to destroy the arrests, carried out by the custodian who is signed in.</summary>
    protected async Task<Guid> DestroyedAsync(params Guid[] arrests)
    {
        var orderId = await ConfirmedAsync([.. arrests.Select(a => (CourtOrders.ArrestRecord, a))]);
        await CarryOutAsync(orderId);
        return orderId;
    }

    /// <summary>
    /// The mark that keeps a destroyed record's name closed is no record's seal. Once a new record opens the name, what is done with it is done as with any
    /// other: a photograph put on it is shown, a list that names the person is no list of a sealed record, and whoever loses a lock on it is told to whom.
    /// </summary>
    protected async Task ReopenedNameIsAsAnyOtherAsync()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0, 0, 0, 0, 0];
        var order = await RetainedAsync();
        await DestroyedAsync(order.Kept.ArrestId);
        var name = order.Kept.NameId;
        await Send(new CreateArrestCommand(name, DateTime.UtcNow.Date.AddDays(-2).AddHours(10), [], "AR-26-NEW"));
        AsClerk();

        var photograph = await Send(new UploadMugshotCommand(MugshotOwnerTypes.Name, name, "new.png", "image/png", png, MakePrimary: true));

        Assert.Equal([photograph], (await Send(new GetMugshotsByOwnerQuery(MugshotOwnerTypes.Name, name))).Select(m => m.Id));
        Assert.NotNull(await Send(new GetMugshotContentQuery(photograph)));
        Assert.NotNull((await Send(new GetNamesPageQuery(PageSize: 100))).Items.Single(n => n.Id == name).PrimaryMugshotUrl);
        await using (var db = CreateDb())
            Assert.False(await db.Set<AuditEntrySubjectReadModel>().AnyAsync(x => x.RecordType == AuditSubjects.SealedRecord && x.RecordId == name));
        await TakenOverAsync(name);
        Assert.Equal("Shift change", (await Send(new GetLockTakeoverNoticeQuery(name)))?.Reason);
    }

    /// <summary>The clerk's lock on the name record is taken over by an administrator; the clerk is signed in after it.</summary>
    protected async Task TakenOverAsync(Guid nameId)
    {
        AsClerk();
        await Send(new AcquireNameLockCommand(nameId));
        ActAs(UserA, AgencyA);
        ActInRole(RoleNames.Admin, Clerk);
        await Send(new TakeOverNameLockCommand(nameId, "Shift change"));
        AsClerk();
    }

    /// <summary>An order on which nothing was found, closed by two people: the supervisor confirms it.</summary>
    protected async Task<Guid> ClosedAsync(string kind, string outcome)
    {
        var orderId = await LogAsync(Today.AddDays(-5), kind);
        await Send(new ProposeCourtOrderCloseCommand(orderId, null, outcome, "Searched by name and date of birth."));
        var asker = Acting;
        ActAs(Supervisor, AgencyA);
        await Send(new ConfirmCourtOrderCloseCommand(orderId, outcome, await VersionAsync(orderId)));
        ActAs(asker.UserId, asker.AgencyId);
        return orderId;
    }

    /// <summary>An order that destroyed the person's arrest and name record and took them out of the report, which stays, and has ended.</summary>
    protected async Task<Guid> ExpungedFromAsync(SharedReport r)
    {
        var orderId = await LogAsync(Today.AddDays(-5));
        foreach (var (type, id) in ((string, Guid)[])[(CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.NameRecord, r.PersonId)])
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, type, id, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, r.IncidentId, r.PersonId, r.Suspect, r.Witness);
        await ConfirmAsync(orderId);
        await CarryOutAsync(orderId);
        await EndAsync(orderId);
        return orderId;
    }

    protected async Task<Guid> VersionAsync(Guid orderId) => Guid.Parse((await GetAsync(orderId)).Version);

    protected async Task SentAsync(Guid orderId, string kind, DateOnly? on = null) =>
        await Send(new RecordCourtOrderLetterCommand(orderId, await VersionAsync(orderId), kind, on ?? Today, CourtOrders.CertifiedMail));

    protected async Task VerifyAsync(Guid orderId) => await Send(new VerifyCourtOrderCommand(orderId, await VersionAsync(orderId)));

    /// <summary>Every letter the law asks for goes, and somebody verifies the order.</summary>
    protected async Task EndAsync(Guid orderId)
    {
        foreach (var kind in (await GetAsync(orderId)).LettersOwed)
            await SentAsync(orderId, kind);
        await VerifyAsync(orderId);
    }

    /// <summary>An order that lets a prosecutor see sealed records, open for that.</summary>
    protected Task<Guid> InspectionAsync(params Guid[] arrests) => InspectionAsync(open: true, arrests);

    protected async Task<Guid> InspectionAsync(bool open, params Guid[] arrests)
    {
        var orderId = (await Send(new LogCourtOrderCommand(
            CourtOrderKinds.TexasJuvenileInspection, Court, "JV-2026-0091", "Example", Today.AddDays(-10), null, SubjectName, new DateOnly(1990, 4, 12),
            ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail,
            Inspection: new CourtOrderInspectionInput(CourtOrderKinds.TexasProsecutor, "Idris Vantongeren", "Review before the hearing", Today.AddDays(30), null)))).Id;
        foreach (var arrest in arrests)
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, arrest, CourtOrders.Inspect));
        if (open)
            await OpenInspectionAsync(orderId);
        return orderId;
    }

    protected async Task OpenInspectionAsync(Guid orderId) =>
        await Send(new OpenCourtOrderInspectionCommand(orderId, Guid.Parse((await GetAsync(orderId)).ScopeVersion)));

    /// <summary>The journal's entries that say that an order ended and was reduced (PR 10b).</summary>
    protected async Task<List<CourtOrderJournalEntry>> NotesAsync() =>
        (await JournalAsync()).Where(e => e.Disposition == CourtOrderJournalEntry.Reduced).ToList();

    protected async Task<CourtOrderJournalEntry> NoteOfAsync(Guid orderId) => (await NotesAsync()).Single(e => e.OrderId == orderId);

    protected static CourtOrderJournalReduction Said(CourtOrderJournalEntry note) =>
        JsonSerializer.Deserialize<CourtOrderJournalContent>(note.Content, CourtOrderJournalFileStore.Json)!.Reduction!;
}
