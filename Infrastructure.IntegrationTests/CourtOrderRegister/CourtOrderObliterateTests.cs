using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Involvements.Commands.UnlinkInvolvement;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.CourtOrderRegister;
using Shared.Infrastructure.Outbox;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// Taking one person out of a report that stays (roadmap 1.20 PR 5b, D14): what is theirs goes, with every copy made while they were on it,
/// and what is anybody else's stays as it was.
/// </summary>
public sealed class CourtOrderObliterateTests : CourtOrderSharedReportHarness
{
    private readonly TestFieldKeys _keys = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IFieldProtector>(_ => _keys.Protector);
    }

    public override void Dispose()
    {
        base.Dispose();
        _keys.Dispose();
    }

    private async Task<string> RefusedForAsync(Guid orderId)
    {
        var refused = await RefusedAsync(orderId);
        Assert.Equal(CarryOutCourtOrderHandler.CannotFinishCode, refused.Code);
        Assert.DoesNotContain("Quillfeather", refused.Message, StringComparison.OrdinalIgnoreCase);
        return refused.Message;
    }

    [Fact]
    public async Task The_person_is_out_of_the_report_and_everybody_else_is_on_it_as_they_were()
    {
        var r = await SharedReportAsync();
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);

        await CarryOutAsync(orderId);

        Assert.Empty(await PlacesOfPersonAsync(r));
        await using var db = CreateDb();
        var incident = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == r.IncidentId);
        // What the report tells the state: the other offender under their own number, and the victim, who knows only of that one.
        Assert.Equal([(2, (Guid?)r.OtherId)], incident.Offenders.Select(o => (o.SequenceNumber, o.NameId)));
        var victim = Assert.Single(incident.Victims);
        Assert.Equal((r.VictimId, "02ST"), (victim.NameId!.Value, string.Join('|', victim.Details.Relationships)));
        var lines = incident.TexasSexOffenses.OrderBy(l => l.OffenderSequenceNumber).ToList();
        Assert.Equal([(1, "55", null, null, null, ""), (2, "55", "47", "W", "ST", "")],
            lines.Select(l => (l.OffenderSequenceNumber, l.VictimAge, l.OffenderAge, l.OffenderRace, l.Relationship, l.OffenderSuspectedOfUsing)));
        Assert.Equal([r.OtherId, r.VictimId], await db.NameInvolvements.Where(x => x.OwnerId == r.IncidentId).Select(x => x.NameId).ToListAsync(),
            new SetComparer<Guid>());
        Assert.Equal("A.B.", await db.VictimPseudonyms.Where(p => p.InvolvementId == r.VictimEntry).Select(p => p.Pseudonym).SingleAsync());
        Assert.Equal(["Harbour"], await db.Set<NameAlias>().IgnoreQueryFilters().Select(a => a.LastOrBusinessName).ToListAsync());
        Assert.True(await db.Arrests.AnyAsync(a => a.Id == r.OtherArrestId));
        Assert.False(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == r.ArrestId));
        Assert.True(await db.Names.AnyAsync(n => n.Id == r.PersonId)); // their name record is another line's

        // The order says that it is done, and the journal names rows of the report and not the report as one that went.
        Assert.Equal(CourtOrders.CarriedOut, (await GetAsync(orderId)).Status);
        await using var accounts = CreateAccountsDb();
        var entry = await accounts.CourtOrderJournalEntries.SingleAsync(e => e.Disposition == CourtOrders.Obliterate);
        Assert.DoesNotContain(r.PersonId.ToString(), entry.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(r.Suspect.ToString(), entry.Content, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class SetComparer<T> : IEqualityComparer<IEnumerable<T>>
    {
        public bool Equals(IEnumerable<T>? x, IEnumerable<T>? y) => x is not null && y is not null && x.ToHashSet().SetEquals(y);
        public int GetHashCode(IEnumerable<T> obj) => 0;
    }

    [Fact]
    public async Task The_same_person_as_a_witness_stays_unless_somebody_said_that_entry_goes_too()
    {
        var r = await SharedReportAsync();
        var orderId = await OrderedAsync(r); // as an offender, which is what the server takes when no entry is named
        Assert.Equal([r.Suspect], (await GetAsync(orderId)).ScopeLines.Single(l => l.RecordType == CourtOrders.IncidentRecord).InvolvementIds!);

        await CarryOutAsync(orderId);

        await using var db = CreateDb();
        Assert.Equal([r.Witness], await EntriesOf(db, r.IncidentId, r.PersonId).ToListAsync());
        Assert.False(await db.NameInvolvements.IgnoreQueryFilters().AnyAsync(x => x.Id == r.Suspect));
        Assert.False(await db.Incidents.AnyAsync(i => i.Offenders.Any(o => o.NameId == r.PersonId)));
        // Who drove is said of a suspect; whose it is, of anybody. What the report told the index may be the witness's.
        var vehicle = await db.VehicleInvolvements.SingleAsync(v => v.OwnerId == r.IncidentId);
        Assert.Equal((null, r.PersonId), (vehicle.DriverNameId, vehicle.OwnerNameId));
        Assert.Equal(2, await db.Set<NameAlias>().CountAsync());
        var rows = await db.InvolvementReadModels.Where(x => x.OwnerId == r.IncidentId && x.IndexEntryId == r.PersonId).Select(x => x.RoleId).ToListAsync();
        Assert.Equal([await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")], rows);
    }

    [Fact]
    public async Task What_the_line_says_is_checked_against_the_report()
    {
        var r = await SharedReportAsync();
        var orderId = await LogAsync(Today.AddDays(-5));
        Task<DomainException> Refused(Guid person, params Guid[] entries) =>
            Assert.ThrowsAsync<DomainException>(() => TakeOutAsync(orderId, CourtOrders.IncidentRecord, r.IncidentId, person, entries));

        foreach (var refused in new[]
                 {
                     await Refused(r.PersonId, r.Witness), // the suspect's entry is left out
                     await Refused(r.PersonId, r.Suspect, r.VictimEntry), // somebody else's
                     await Refused(r.VictimId), // nobody said which, and the victim is no offender
                     await Refused(await CreateNameAsync("Nobody", "Nell", new DateTime(1960, 1, 1))), // not on it
                 })
            Assert.Equal(CourtOrders.InvolvementCode, refused.Code);

        // Somebody the order is not about needs the adviser's word.
        var other = await Assert.ThrowsAsync<DomainException>(() => Send(new AddCourtOrderScopeLineCommand(
            orderId, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.Obliterate, r.OtherId, "Shared.")));
        Assert.Equal(("court-order.instruction", CourtOrders.OtherPersonTakenOutNote), (other.Code, other.Message));
    }

    [Fact]
    public async Task A_person_put_on_the_report_as_an_offender_since_or_taken_off_it_since_is_decided_again()
    {
        var r = await SharedReportAsync();
        var orderId = await OrderedAsync(r);
        await PutOnReportAsync(r.IncidentId, r.PersonId, "Arrestee");
        Assert.Contains("in an offender's role since", await RefusedForAsync(orderId), StringComparison.Ordinal);

        await using (var db = CreateDb())
            foreach (var entry in await EntriesOf(db, r.IncidentId, r.PersonId, except: r.Witness).ToListAsync())
                await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, entry));
        Assert.Contains("is not the person's there any more", await RefusedForAsync(orderId), StringComparison.Ordinal);
    }

    /// <summary>A person who is on the report only in its history is taken out of that.</summary>
    [Fact]
    public async Task A_person_who_was_taken_off_the_report_before_is_taken_out_of_its_history()
    {
        var r = await SharedReportAsync();
        foreach (var entry in new[] { r.Suspect, r.Witness })
            await Send(new UnlinkInvolvementCommand(MasterIndexTypes.Name, entry));
        var orderId = await OrderedAsync(r);

        await CarryOutAsync(orderId);

        Assert.Empty(await PlacesOfPersonAsync(r));
    }

    /// <summary>Arrested on the report and entered on it nowhere: the line names no entry, and what else says that they were on it goes.</summary>
    [Fact]
    public async Task A_person_whom_only_their_arrest_puts_on_the_report_is_taken_out_of_it()
    {
        var r = await SharedReportAsync();
        await WithoutEntriesAsync(r);
        var orderId = await OrderedAsync(r);
        Assert.Empty((await GetAsync(orderId)).ScopeLines.Single(l => l.RecordType == CourtOrders.IncidentRecord).InvolvementIds!);
        await PutOnReportAsync(r.IncidentId, r.PersonId, "Witness");
        Assert.Contains("names none of the person's entries", await RefusedForAsync(orderId), StringComparison.Ordinal);
        await WithoutEntriesAsync(r);

        await CarryOutAsync(orderId);

        Assert.Empty(await PlacesOfPersonAsync(r));
    }

    [Fact]
    public async Task A_person_whose_arrest_or_filing_stays_cannot_be_taken_out_of_the_report()
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Report", "Taken from the till.");
        var caseId = await OpenCaseAsync(r.IncidentId);
        await FileAsync(caseId, r.PersonId, r.ArrestId);
        var orderId = await LogAsync(Today.AddDays(-5));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, r.IncidentId, r.PersonId, r.Suspect, r.Witness);
        await TakeOutAsync(orderId, CourtOrders.CaseRecord, caseId, r.PersonId);
        await ConfirmAsync(orderId); // the arrest is set aside

        var refused = await RefusedForAsync(orderId);

        Assert.Contains("An arrest or a citation of the person that stays is on this report", refused, StringComparison.Ordinal);
        Assert.Contains("for an arrest that this order leaves", refused, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Their_filings_and_the_packets_that_name_them_go_and_the_filing_of_another_stays()
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Report", "Taken from the till.");
        var caseId = await OpenCaseAsync(r.IncidentId);
        var own = await FileAsync(caseId, r.PersonId, r.ArrestId);
        var others = await FileAsync(caseId, r.OtherId, r.OtherArrestId);
        await Send(new ExportFilingPacketCommand(others, 1));
        await DeliverOutboxAsync();
        await using (var before = CreateDb())
            Assert.Equal(2, await before.CaseFilingPackets.CountAsync());
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await TakeOutAsync(orderId, CourtOrders.IncidentRecord, r.IncidentId, r.PersonId, r.Suspect, r.Witness);
        await TakeOutAsync(orderId, CourtOrders.CaseRecord, caseId, r.PersonId);
        await ConfirmAsync(orderId);
        await ReadTextsAsync(orderId);

        await CarryOutAsync(orderId);

        Assert.Empty(await PlacesOfPersonAsync(r));
        Assert.Empty(await TracesAsync([own], MayNameIt));
        await using var db = CreateDb();
        Assert.Equal(caseId, await db.Cases.Select(c => c.Id).SingleAsync());
        Assert.Equal(others, await db.CaseFilings.Select(f => f.Id).SingleAsync());
        Assert.Equal(1, await db.CaseFilingExports.CountAsync(e => e.FilingId == others)); // that it was sent, and when, stays
        Assert.Empty(await db.CaseFilingPackets.ToListAsync());
    }

    [Fact]
    public async Task A_case_somebody_set_aside_from_the_order_and_that_has_their_filing_is_put_on_it_first()
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Report", "Taken from the till.");
        var caseId = await OpenCaseAsync(r.IncidentId);
        await FileAsync(caseId, r.PersonId, r.ArrestId);
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);

        await ReadTextsAsync(orderId);
        Assert.Contains("Put the case on the order", await RefusedForAsync(orderId), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Copies_made_of_the_report_with_the_person_on_it_go_and_that_they_left_stays()
    {
        var r = await SharedReportAsync();
        var issued = await DraftReleaseCopyAsync(r.IncidentId);
        await IssueReleaseCopyAsync(issued);
        var draft = await DraftReleaseCopyAsync(r.IncidentId);
        await IssueBlotterAsync(r.IncidentId, AuditSubjects.Incident);
        await DeliverOutboxAsync();
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        await ReadTextsAsync(orderId);

        await CarryOutAsync(orderId);

        Assert.Empty(await PlacesOfPersonAsync(r));
        await using var db = CreateDb();
        Assert.Empty(await db.ReleaseCopyFiles.IgnoreQueryFilters().ToListAsync());
        Assert.Equal(ReleaseCopies.Issued, await db.ReleaseCopies.Where(c => c.Id == issued).Select(c => c.Status).SingleAsync());
        Assert.Equal((ReleaseCopies.Discarded, "The report changed. Start a new copy."),
            await db.ReleaseCopies.Where(c => c.Id == draft).Select(c => new ValueTuple<string, string?>(c.Status, c.DiscardReason)).SingleAsync());
        Assert.False(await db.IssuedPublicOutputs.AnyAsync(o => o.Records.Any(x => x.RecordId == r.IncidentId)));
        Assert.Equal((1, 0), (await db.IssuedPublicOutputs.CountAsync(), await db.IssuedPublicOutputFiles.CountAsync()));
        // The list of what left was stored before any of it went.
        Assert.Contains((await CopiesAsync(orderId)).Copies, c => c.Kind == CourtOrders.ReleasedCopy);
    }

    [Fact]
    public async Task What_the_report_says_of_them_is_read_and_taken_out_and_no_copy_of_it_is_left()
    {
        var r = await SharedReportAsync();
        await TellAsync(r.IncidentId, "Arrest of the heron man", "Marlowe Quillfeather, the heron man, hid in the shed. Orson Vexley ran.");
        await DeliverOutboxAsync();
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        var waits = await RefusedAsync(orderId);
        Assert.Equal(CourtOrderTexts.UnreviewedCode, waits.Code);

        await ReadTextsAsync(orderId, "Marlowe Quillfeather, the heron man,", "the heron man");
        await CarryOutAsync(orderId);

        Assert.Equal(["AuditTrailEntries.Payload"], await TracesAsync(["heron man"]));
        await using var db = CreateDb();
        Assert.Equal("[redacted] hid in the shed. Orson Vexley ran.", await db.Narratives.Select(n => n.Content).SingleAsync());
    }

    [Fact]
    public async Task Each_file_on_the_report_waits_for_somebody_who_opened_it_to_say_whether_it_goes()
    {
        var r = await SharedReportAsync();
        var (theirs, door) = (await AddFileAsync(AttachmentOwnerTypes.Incident, r.IncidentId), await AddFileAsync(AttachmentOwnerTypes.Incident, r.IncidentId));
        string key;
        await using (var db = CreateDb())
            key = await db.Attachments.Where(a => a.Id == theirs).Select(a => a.StorageKey).SingleAsync();
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        await ReadTextsAsync(orderId);
        Assert.Equal(CourtOrderTexts.UnreviewedCode, (await RefusedAsync(orderId)).Code);
        var files = (await TextsAsync(orderId)).Texts.Where(t => t.IsFile).ToList();
        Assert.Equal(2, files.Count);
        // A file is not a text: nothing in it is marked, and nobody passes over it as one that says nothing.
        var version = (await TextsAsync(orderId)).ScopeVersion;
        Assert.Equal("court-order.text", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ConfirmCourtOrderTextCommand(orderId, version, files[0].ItemId, files[0].Digest, null)))).Code);

        await DecideFilesAsync(orderId, theirs);
        await CarryOutAsync(orderId);

        await using var after = CreateDb();
        Assert.Equal(door, await after.Attachments.IgnoreQueryFilters().Select(a => a.Id).SingleAsync());
        Assert.False(RecordFiles.Files.ContainsKey(key));
        Assert.Single(RecordFiles.Files);
    }

    [Fact]
    public async Task An_entry_of_the_person_that_is_written_while_the_order_is_carried_out_stops_it()
    {
        var r = await SharedReportAsync();
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);
        Executor.BeforeCommit = async db =>
        {
            await db.NameInvolvements.Where(x => x.Id == r.VictimEntry).ExecuteUpdateAsync(s => s.SetProperty(x => x.NameId, r.PersonId));
        };

        Assert.Equal("court-order.busy", (await RefusedAsync(orderId)).Code);

        Executor.BeforeCommit = null;
        await CarryOutAsync(orderId);
    }

    [Fact]
    public async Task Nothing_that_was_said_of_the_report_with_the_person_on_it_waits_to_be_sent_again()
    {
        var r = await SharedReportAsync();
        await using (var db = CreateDb())
        {
            Assert.True(await db.OutboxMessages.CountAsync(m => m.AggregateId == r.IncidentId) > 0);
            db.DeadLetterMessages.Add(DeadLetterMessage.From(await db.OutboxMessages.FirstAsync(m => m.AggregateId == r.IncidentId)));
            await db.SaveChangesAsync();
        }
        var orderId = await OrderedAsync(r, r.Suspect, r.Witness);

        await CarryOutAsync(orderId);

        await using var after = CreateDb();
        Assert.Empty(await PlacesOfPersonAsync(r, r.Witness));
        Assert.Empty(await after.DeadLetterMessages.ToListAsync());
    }
}
