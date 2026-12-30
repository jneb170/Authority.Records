using System.Text;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.Cases.Commands.FileCase;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Cases.Commands.StartCaseFiling;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Mugshots.Commands.UploadMugshot;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Application.Reports.Public;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Shared.Infrastructure.Attachments;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// An order as it stands on the day it is carried out (roadmap 1.20 PR 4), through the real requests: logged, its records put
/// in the scope, every other candidate set aside, declared complete by one person and confirmed by another.
/// </summary>
public abstract class CourtOrderCarryOutHarness : MasterIndexHarness
{
    protected const string SubjectName = "Marlowe Quillfeather";
    protected const string Court = "County Court at Law No. 9 of Example County";
    protected const string CauseNumber = "CR-2025-00417-EXP";

    /// <summary>What the court wrote and the clerk typed: never in the trail, the outbox or the output log (D21, D25).</summary>
    protected static readonly string[] Typed = [SubjectName, "Quillfeather", Court, CauseNumber, "Elm Street", "TRN-9911223344", "1990-04-12", "TX-EXPUNCTION"];

    protected static readonly IReadOnlySet<string> Clerk = new HashSet<string>(Permissions.Agency);
    protected static readonly Guid Supervisor = Guid.NewGuid();

    protected CourtOrderCarryOutHarness() => ActWith(Clerk);

    /// <summary>Files are kept in memory.</summary>
    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IRecordFileStore>(new MemoryRecordFileStore());
        services.AddSingleton<IAttachmentScanner, NoAttachmentScanner>();
    }

    protected static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1));

    protected sealed record Record(Guid IncidentId, long IncidentNumber, Guid ArrestId, long ArrestRecordNumber, Guid NameId);

    /// <summary>An open incident with one person arrested on it.</summary>
    protected async Task<Record> ArrestAsync(string number = "AR-26-CO1", string last = "Quillfeather", string first = "Marlowe", DateTime? born = null)
    {
        var incidentId = await CreateIncidentAsync();
        long incidentNumber;
        await using (var db = CreateDb())
            incidentNumber = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        var nameId = await CreateNameAsync(last, first, born ?? new DateTime(1990, 4, 12));
        await Send(new CreateArrestCommand(nameId, DateTime.UtcNow.Date.AddDays(-30).AddHours(10), [incidentNumber], number));
        await using var read = CreateDb();
        var arrest = await read.Arrests.Where(a => a.NameId == nameId).Select(a => new { a.Id, a.RecordNumber }).SingleAsync();
        return new Record(incidentId, incidentNumber, arrest.Id, arrest.RecordNumber, nameId);
    }

    /// <summary>A citation of the person, on the incidents given.</summary>
    protected async Task<Guid> CitationAsync(Guid nameId, string number, params long[] incidents)
    {
        var record = await Send(new CreateCitationCommand(
            "Speeding on Larkspur", DateTime.UtcNow.Date.AddDays(-30).AddHours(12), incidents, number, DefendantNameId: nameId));
        await using var db = CreateDb();
        return await db.Citations.Where(c => c.RecordNumber == record).Select(c => c.Id).SingleAsync();
    }

    /// <summary>A photo kept on a record.</summary>
    protected async Task<Guid> AddFileAsync(string ownerType, Guid ownerId)
    {
        await using var uploads = new TestUploads();
        return (await Send(new AddAttachmentCommand(ownerType, ownerId, await uploads.BufferAsync(TestUploads.Jpeg()), "ScenePhotograph", "Front door"))).Id;
    }

    /// <summary>What a filing packet can have of an arrest that its filing does not name (roadmap 1.8; the owner's ruling of 26 December 2026).</summary>
    public enum OfArrest
    {
        Narrative,
        File,

        /// <summary>That a file of it is not in the packet: the arrest is on another report with a protected victim too, whom the file can name.</summary>
        WordOfFile,

        Photo,

        /// <summary>Nothing is on it: the packet lists it, as it lists every one of the report.</summary>
        Listed,
    }

    /// <summary>Files the report's case on the arrest's person, naming no arrest, and takes the arrest off its reports: what was sent alone leads to it.</summary>
    protected async Task<Guid> FileAndTakeOffReportAsync(Record r, OfArrest sent)
    {
        if (sent == OfArrest.Narrative)
            await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, r.ArrestId, "Arrest", "Found behind the shed."));
        else if (sent == OfArrest.Photo)
            await Send(new UploadMugshotCommand(MugshotOwnerTypes.Arrest, r.ArrestId, "booking.jpg", "image/jpeg", TestUploads.Jpeg(), MakePrimary: true));
        else if (sent != OfArrest.Listed)
            await AddFileAsync(AttachmentOwnerTypes.Arrest, r.ArrestId);
        if (sent == OfArrest.WordOfFile)
        {
            var other = await CreateIncidentAsync();
            var victim = await CreateNameAsync("Hiddenvale", "Vera", new DateTime(1995, 8, 9));
            var involvement = await Send(new LinkNameInvolvementCommand(
                InvolvementOwnerTypes.Incident, other, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
            await Send(new RecordVictimPseudonymCommand(involvement, "V.H.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));
            await using var linking = CreateDb();
            linking.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, other, r.ArrestId, UserA));
            await linking.SaveChangesAsync();
        }
        var filingId = await FileAsync(await OpenCaseAsync(r.IncidentId), r.NameId, null);
        await using var db = CreateDb();
        Assert.Equal(sent == OfArrest.WordOfFile, (await db.CaseFilingPackets.SingleAsync(p => p.FilingId == filingId)).Content.Contains("\"LeftOut\":", StringComparison.Ordinal));
        await db.IncidentArrestLinks.Where(l => l.ArrestId == r.ArrestId).ExecuteDeleteAsync();
        return filingId;
    }

    /// <summary>As <see cref="FileAndTakeOffReportAsync"/>, for a citation of somebody else who is not named on the report: the citation, off it again.</summary>
    protected async Task<Guid> FileWithCitationTakenOffReportAsync(Record r, OfArrest sent)
    {
        var driver = await CreateNameAsync("Harbinger", "Odalys", new DateTime(1971, 2, 3));
        var citationId = await CitationAsync(driver, "CT-26-SENT", r.IncidentNumber);
        if (sent == OfArrest.Narrative)
            await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Citation, citationId, "Stop", "Drove off from the shed."));
        else if (sent != OfArrest.Listed)
            await AddFileAsync(AttachmentOwnerTypes.Citation, citationId);
        await Send(new ExportFilingPacketCommand(await FileAsync(await OpenCaseAsync(r.IncidentId), r.NameId, null), 1));
        await using var db = CreateDb();
        Assert.Contains(citationId.ToString(), (await db.CaseFilingPackets.SingleAsync()).Content, StringComparison.Ordinal);
        await db.IncidentCitationLinks.Where(l => l.CitationId == citationId).ExecuteDeleteAsync();
        return citationId;
    }

    /// <summary>Opens the incident's case and gives it an investigator, without whom nothing is filed; the incident is open.</summary>
    protected async Task<Guid> OpenCaseAsync(Guid incidentId)
    {
        var caseId = await Send(new OpenCaseCommand(incidentId));
        await using var db = CreateDb();
        var opened = await db.Cases.SingleAsync(c => c.Id == caseId);
        opened.Assign(Supervisor, unitId: null, reason: null, UserA, DateTime.UtcNow);
        await db.SaveChangesAsync();
        return caseId;
    }

    /// <summary>What an access row names: its one record is on the row itself, several are listed.</summary>
    protected static IReadOnlyList<Guid?> Named(AuditLogReadModel row) =>
        row.Subjects.Count > 0 ? [.. row.Subjects.Select(s => s.RecordId)] : [row.AggregateId];

    protected async Task<Guid> LogAsync(DateOnly? finalOn, string kind = CourtOrderKinds.TexasExpunction, string? authority = null) =>
        (await Send(new LogCourtOrderCommand(
            kind, Court, CauseNumber, "Example", Today.AddDays(-40), finalOn, SubjectName, new DateOnly(1990, 4, 12),
            ReceivedOn: Today.AddDays(-3), ReceivedFrom: CourtOrders.FromCourt, ReceivedBy: CourtOrders.SecureEmail,
            Matters: [new CourtOrderMatterInput("Theft of property, Elm Street", new DateOnly(2025, 3, 9), null, CauseNumber, "Example Police Department", "TRN-9911223344")],
            Authority: authority))).Id;

    protected async Task<CourtOrderDto> GetAsync(Guid id) => (await Send(new GetCourtOrderQuery(id)))!;

    /// <summary>Sets aside what the search proposes and the order does not name, then takes the scope through its two people.</summary>
    protected async Task ConfirmAsync(Guid orderId)
    {
        var candidates = (await Send(new GetCourtOrderCandidatesQuery(orderId)))!;
        var undecided = candidates.Candidates.Where(c => c.Decision == GetCourtOrderCandidatesHandler.Undecided)
            .Select(c => new CourtOrderCandidateRef(c.RecordType, c.RecordId)).ToList();
        if (undecided.Count > 0)
            await Send(new SetAsideCourtOrderCandidatesCommand(orderId, null, undecided, CourtOrders.DifferentPerson));
        await Send(new DeclareCourtOrderScopeCompleteCommand(orderId, null));
        var clerk = Acting;
        ActAs(Supervisor, clerk.AgencyId);
        await Send(new ConfirmCourtOrderScopeCommand(orderId, Guid.Parse((await GetAsync(orderId)).ScopeVersion)));
        ActAs(clerk.UserId, clerk.AgencyId);
    }

    /// <summary>A final order, confirmed, that removes <paramref name="records"/>.</summary>
    protected async Task<Guid> ConfirmedAsync(params (string Type, Guid Id)[] records)
    {
        var orderId = await LogAsync(Today.AddDays(-5));
        foreach (var (type, id) in records)
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, type, id, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await ConfirmAsync(orderId);
        return orderId;
    }

    protected async Task<CourtOrderCopiesThatLeftDto> CopiesAsync(Guid orderId) => (await Send(new GetCourtOrderCopiesThatLeftQuery(orderId)))!;

    /// <summary>An order that names these records, still being worked: the list is read at any time before it is carried out.</summary>
    protected async Task<Guid> OrderAsync(params (string Type, Guid Id)[] records)
    {
        var orderId = await LogAsync(finalOn: null);
        foreach (var (type, id) in records)
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, type, id, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        return orderId;
    }

    /// <summary>Files the case on the defendant with one charge and sends it: disclosure 1, with its packet.</summary>
    protected async Task<Guid> FileAsync(Guid caseId, Guid defendantId, Guid? arrestId)
    {
        var filingId = await DraftFilingAsync(caseId, defendantId, arrestId);
        await Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true, "CR-26-0413"));
        return filingId;
    }

    /// <summary>A filing on the defendant with one charge, not sent.</summary>
    protected async Task<Guid> DraftFilingAsync(Guid caseId, Guid defendantId, Guid? arrestId)
    {
        await Send(new SeedDefaultPicklistItemsCommand(PicklistTypes.ProsecutorOffice));
        Guid officeId;
        await using (var db = CreateDb())
            officeId = await db.PicklistItems.Where(p => p.AgencyId == AgencyA && p.PicklistType == PicklistTypes.ProsecutorOffice && p.Value == "DistrictAttorney")
                .Select(p => p.Id).SingleAsync();
        var chargeId = await ChargeAsync();
        return await Send(new StartCaseFilingCommand(caseId, defendantId, arrestId, officeId, CaseFilings.InCustody, [new FilingChargeInput(chargeId, 1)]));
    }

    /// <summary>Agency A's burglary charge, entered the first time it is asked for.</summary>
    protected async Task<Guid> ChargeAsync()
    {
        await using var db = CreateDb();
        var charge = await db.Charges.SingleOrDefaultAsync(c => c.AgencyId == AgencyA && c.DpsOffenseCode == "22990004");
        if (charge is null)
        {
            db.Charges.Add(charge = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "BURGLARY OF BUILDING", "Burglary", "A", "Property", "220",
                OffenseLevel.StateJailFelony, false, "PC", "30.02(c)(1)", "22990004"));
            await db.SaveChangesAsync();
        }
        return charge.Id;
    }

    /// <summary>A draft copy of the incident's report for a newspaper, everything not protected left in, or only what <paramref name="included"/> says.</summary>
    protected async Task<Guid> DraftReleaseCopyAsync(
        Guid incidentId, Func<string, bool>? included = null, string requester = "Quentin Requesterly")
    {
        var request = await Send(new LogReleaseRequestCommand(requester, "The Daily Example", null, ReleaseRequests.Media,
            ReleaseRequests.Email, "The offense report.", DateTime.UtcNow.AddMinutes(-5), IncidentIds: [incidentId]));
        var copyId = await Send(new CreateReleaseCopyCommand(request.Id, incidentId, ReleaseCopies.Report));
        var copy = (await Send(new GetReleaseCopyQuery(copyId)))!;
        await Send(new SetReleaseCopyDecisionsCommand(copyId, null, copy.Sections.SelectMany(s => s.Elements)
            .Select(e => e.Protection is not (nameof(ReleaseProtection.None) or nameof(ReleaseProtection.Pseudonym))
                ? new ReleaseDecisionEntry(e.Key, ReleaseCopies.Withheld, e.Protection == nameof(ReleaseProtection.Withheld) ? ReleaseReasons.Protected : "Privacy", null, false, null)
                : included?.Invoke(e.Key) ?? true
                ? new ReleaseDecisionEntry(e.Key, ReleaseCopies.Included, null, null, e.IsFreeText, null)
                : new ReleaseDecisionEntry(e.Key, ReleaseCopies.Withheld, "Privacy", null, false, null)).ToList(),
            copy.RequiredConfirmations.Select(c => new ReleaseConfirmationEntry(ReleaseCopies.AgeConfirmation, c.Key)).ToList()));
        return copyId;
    }

    /// <summary>Issues the copy as a second person, as the agency requires.</summary>
    protected async Task IssueReleaseCopyAsync(Guid copyId)
    {
        var preparer = Acting;
        ActAs(UserB, AgencyA);
        await Send(new IssueReleaseCopyCommand(copyId, Guid.Parse((await Send(new GetReleaseCopyQuery(copyId)))!.Version)));
        ActAs(preparer.UserId, preparer.AgencyId);
    }

    /// <summary>An issued media blotter with the arrest, or another record, on it.</summary>
    protected async Task IssueBlotterAsync(Guid recordId, string recordType = AuditSubjects.Arrest)
    {
        var now = DateTime.UtcNow;
        await using var db = CreateDb();
        var prepared = PreparedPublicOutput.PrepareBlotter(JurisdictionId, AgencyA, Today, "{}", new string('a', PublicOutputs.Sha256Length), 1, 0, [], UserA, now);
        db.PreparedPublicOutputs.Add(prepared);
        db.IssuedPublicOutputs.Add(IssuedPublicOutput.Issue(prepared, Guid.NewGuid(), "P-2026-000777", new string('a', PublicOutputs.Sha256Length),
            [(recordType, recordId)], [], null, UserB, now));
        await db.SaveChangesAsync();
    }

    /// <summary>A media blotter as it was prepared and issued, with its file: a row of the arrest and one of <paramref name="other"/>, an incident.</summary>
    protected async Task PublishBlotterAsync(Guid arrestId, string arrestNumber, Guid other)
    {
        var now = DateTime.UtcNow;
        BlotterRowContent Row(string type, Guid id, string number) => new($"{type.ToLowerInvariant()}.{id:D}", type, id, number, BlotterTreatment.Full, [], false,
            new BlotterPrintedRow(type, number, "Monday", "Theft", null, null, null));
        var file = Encoding.UTF8.GetBytes("the blotter as published");
        var sha = IssuedPublicOutputFile.HashOf(file);
        await using var db = CreateDb();
        var prepared = PreparedPublicOutput.PrepareBlotter(JurisdictionId, AgencyA, Today,
            PublicOutputContent.Serialize(new BlotterContent(Today, [Row(AuditSubjects.Arrest, arrestId, arrestNumber), Row(AuditSubjects.Incident, other, "26-OTHER")], "", [])),
            new string('a', PublicOutputs.Sha256Length), 2, 0, [], UserA, now);
        var issued = IssuedPublicOutput.Issue(prepared, Guid.NewGuid(), "P-2026-000777", sha,
            [(AuditSubjects.Arrest, arrestId), (AuditSubjects.Incident, other)], [], null, UserB, now);
        prepared.MarkIssued(issued.Id);
        db.PreparedPublicOutputs.Add(prepared);
        db.IssuedPublicOutputs.Add(issued);
        db.IssuedPublicOutputFiles.Add(IssuedPublicOutputFile.For(issued, file, now));
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// A prepared submission to the state: an incident's report that carries <paramref name="arrestee"/>, and an arrest's
    /// report held back from the file.
    /// </summary>
    protected async Task PrepareStateReportAsync(Guid arrestee, (Guid Id, long Number) heldBack, Guid? incident = null)
    {
        var submission = new NibrsSubmissionFactory().Prepare(JurisdictionId, AgencyA, Today.Year, Today.Month, 1, NibrsSubmissionFormat.TexasDpsFlatFile,
            "TX0000000", false, false, Today, UserA);
        submission.AddItem(new NibrsSubmissionEntry
        {
            Action = NibrsSubmissionAction.Delete, SourceKind = NibrsReportSourceKind.Incident, SourceId = incident ?? Guid.NewGuid(), SourceRecordNumber = 77,
            DeleteKeys = new NibrsReportKeys("TX0000000", "26-000077", Today), DeleteLine = 1,
            ContributingRecords = [new(NibrsReportSourceKind.Arrest, arrestee)],
        });
        submission.AddItem(new NibrsSubmissionEntry
        {
            Action = NibrsSubmissionAction.Report, SourceKind = NibrsReportSourceKind.Arrest, SourceId = heldBack.Id,
            SourceRecordNumber = heldBack.Number, HoldReasons = ["CheckFailed"],
        });
        await using var db = CreateDb();
        db.NibrsSubmissionFiles.Add(submission.MarkPrepared(new NibrsSubmissionFileContent("file.txt", "line"u8.ToArray(), 1), DateTime.UtcNow)!);
        db.NibrsSubmissions.Add(submission);
        await db.SaveChangesAsync();
    }

    /// <summary>A citation's (or an incident's) report the state accepted, recorded by hand: no submission here holds it.</summary>
    protected async Task AcceptByHandAsync(Guid sourceId, NibrsReportSourceKind kind = NibrsReportSourceKind.Citation)
    {
        await using var db = CreateDb();
        var accepted = (NibrsReportState)Activator.CreateInstance(typeof(NibrsReportState), nonPublic: true)!;
        var entry = db.Entry(accepted);
        entry.CurrentValues.SetValues(new Dictionary<string, object>
        {
            [nameof(NibrsReportState.JurisdictionId)] = JurisdictionId, [nameof(NibrsReportState.AgencyId)] = AgencyA,
            [nameof(NibrsReportState.SourceKind)] = kind, [nameof(NibrsReportState.SourceId)] = sourceId,
            [nameof(NibrsReportState.AcceptedOn)] = Today, [nameof(NibrsReportState.AcceptedAtUtc)] = DateTime.UtcNow,
            [nameof(NibrsReportState.AcceptedByUserId)] = UserB, [nameof(NibrsReportState.AcceptedReference)] = "DPS-5512",
        });
        entry.State = EntityState.Added;
        await db.SaveChangesAsync();
    }

    /// <summary>Records the submission as sent, and the day.</summary>
    protected async Task<DateOnly> SendStateReportAsync()
    {
        var now = DateTime.UtcNow;
        var sentOn = DateOnly.FromDateTime(now);
        await using var db = CreateDb();
        (await db.NibrsSubmissions.SingleAsync()).RecordSent(sentOn, sentOn, null, UserB, now);
        await db.SaveChangesAsync();
        return sentOn;
    }
}
