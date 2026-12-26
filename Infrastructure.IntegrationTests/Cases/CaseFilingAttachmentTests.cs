using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Attachments.Commands.ClearAttachmentOfProtectedNames;
using Modules.Records.Application.Attachments.Commands.RemoveAttachment;
using Modules.Records.Application.Attachments.Commands.UpdateAttachmentDetails;
using Modules.Records.Application.Attachments.Queries.GetAttachment;
using Modules.Records.Application.Cases.Commands.DiscardCaseFiling;
using Modules.Records.Application.Cases.Commands.DiscloseToProsecutor;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.Cases.Commands.ExportFilingPacketBundle;
using Modules.Records.Application.Cases.Commands.FileCase;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Cases.Commands.StartCaseFiling;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Cases.Queries.GetCaseFilings;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Picklists.Commands.SeedDefaultPicklistItems;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Attachments;
using Permissions = Modules.Records.Application.Abstractions.Permissions;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>
/// The files of a filing packet (roadmap 1.8, D26): the case's and its incident's files are disclosed as narratives and log entries
/// are, the packet lists every one with whether it goes now or went before, and the ZIP holds the packet, the files this
/// disclosure sent and a manifest. A file that may name a protected victim (D12) goes only to a holder of
/// <c>records.pseudonym</c>, whose row says so; everybody else's copy says that it is withheld.
/// </summary>
public sealed class CaseFilingAttachmentTests : MasterIndexHarness, IAsyncLifetime
{
    private const string Photo = "ScenePhotograph";

    private static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    private static readonly IReadOnlySet<string> NonHolder = Without(Permissions.RecordsPseudonym);

    private readonly MemoryRecordFileStore _store = new();
    private readonly TestUploads _uploads = new();
    private readonly CapturingAuditWriter _audit = new();
    private readonly TestOutputBuffer _buffer = new();

    public CaseFilingAttachmentTests()
    {
        ActWith(Holder);
        UserNames[UserA] = "Pat Uploader";
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IRecordFileStore>(_store);
        services.AddSingleton<IAttachmentScanner, NoAttachmentScanner>();
        services.AddSingleton<IAuditWriter>(_audit);
        services.AddSingleton<IOutputBuffer>(_buffer);
        services.AddSingleton<IFilingPacketRenderer, JsonPacketRenderer>();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _uploads.DisposeAsync();

    /// <summary>The packet as the renderer was given it, so a test reads what the PDF in a ZIP would say.</summary>
    private sealed class JsonPacketRenderer : IFilingPacketRenderer
    {
        public byte[] Render(FilingPacket packet) => Encoding.UTF8.GetBytes(packet.Serialize());
    }

    /// <summary>Puts outputs together in memory, and says whether each was let go of.</summary>
    private sealed class TestOutputBuffer : IOutputBuffer
    {
        public List<MemoryStream> Created { get; } = [];
        public bool IsFull { get; set; }

        public Stream? TryCreate(long expectedBytes)
        {
            if (IsFull)
                return null;
            var stream = new MemoryStream();
            Created.Add(stream);
            return stream;
        }
    }

    private sealed record Setup(Guid IncidentId, Guid CaseId, Guid VictimInvolvement, Guid SuspectId, Guid ArrestId, Guid OfficeId, Guid ChargeId);

    private static HashSet<string> Without(params string[] permissions) => Permissions.Agency.Except(permissions).ToHashSet();

    /// <summary>A case UserA works on, of an incident with a victim (with no pseudonym yet) and a suspect who was arrested.</summary>
    private async Task<Setup> CaseAsync()
    {
        var incidentId = await CreateIncidentAsync(number: NextIncidentNumber("26-CFA"));
        var victim = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1983, 2, 17));
        var suspect = await CreateNameAsync("Suspectson", "Dale", new DateTime(1980, 6, 1));
        var involvement = await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, suspect,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incidentId, "Original report", "Rear door pried."));
        foreach (var type in new[] { PicklistTypes.ProsecutorOffice, PicklistTypes.FilingChecklistItem, PicklistTypes.CaseActivityType })
            await Send(new SeedDefaultPicklistItemsCommand(type));

        await using var db = CreateDb();
        var recordNumber = await db.Incidents.Where(i => i.Id == incidentId).Select(i => i.RecordNumber).SingleAsync();
        await Send(new CreateArrestCommand(suspect, DateTime.UtcNow.Date.AddDays(-3).AddHours(10), [recordNumber], "AR-26-CFA1"));
        var caseId = await Send(new OpenCaseCommand(incidentId));
        (await db.Cases.SingleAsync(c => c.Id == caseId)).Assign(UserA, null, null, UserA, DateTime.UtcNow);
        var charge = new Charge(JurisdictionId, AgencyA, UsStates.Texas, "BURGLARY OF BUILDING", "Burglary", "A", "Property", "220",
            OffenseLevel.StateJailFelony, false, "PC", "30.02(c)(1)", "22990004");
        db.Charges.Add(charge);
        await db.SaveChangesAsync();
        return new Setup(incidentId, caseId, involvement, suspect,
            await db.Arrests.Select(a => a.Id).SingleAsync(),
            await db.PicklistItems.Where(p => p.AgencyId == AgencyA && p.PicklistType == PicklistTypes.ProsecutorOffice && p.Value == "DistrictAttorney").Select(p => p.Id).SingleAsync(),
            charge.Id);
    }

    /// <param name="length">Files of different lengths have different hashes.</param>
    private async Task<AttachmentDto> AddAsync(string ownerType, Guid ownerId, string title, int length = 4_096) =>
        await Send(new AddAttachmentCommand(ownerType, ownerId, await _uploads.BufferAsync(TestUploads.Jpeg(length)), Photo, title));

    private async Task RetitleAsync(Guid id, string title)
    {
        var file = await Send(new GetAttachmentQuery(id));
        await Send(new UpdateAttachmentDetailsCommand(id, file.TypeCode, title, file.Description, file.TakenAtUtc, file.Version));
    }

    private Task<Guid> PseudonymAsync(Setup s) =>
        Send(new RecordVictimPseudonymCommand(s.VictimInvolvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));

    /// <summary>Files the case on the suspect: disclosure 1.</summary>
    private async Task<Guid> FileAsync(Setup s)
    {
        var filingId = await DraftAsync(s);
        await Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true, "CR-26-0413"));
        return filingId;
    }

    private Task<Guid> DraftAsync(Setup s) =>
        Send(new StartCaseFilingCommand(s.CaseId, s.SuspectId, s.ArrestId, s.OfficeId, CaseFilings.InCustody, [new FilingChargeInput(s.ChargeId, 1)], null));

    private sealed record Unzipped(string Name, FilingPacket Packet, string PacketName, IReadOnlyList<string[]> Manifest, IReadOnlyDictionary<string, byte[]> Files);

    private async Task<Unzipped> DownloadAsync(Guid filingId, int disclosure = 1)
    {
        await using var bundle = await Send(new ExportFilingPacketBundleCommand(filingId, disclosure));
        Assert.Equal(0, bundle.Content.Position);
        using var zip = new ZipArchive(bundle.Content, ZipArchiveMode.Read, leaveOpen: true);
        var entries = new Dictionary<string, byte[]>();
        foreach (var entry in zip.Entries)
        {
            await using var from = await entry.OpenAsync();
            using var to = new MemoryStream();
            await from.CopyToAsync(to);
            entries.Add(entry.FullName, to.ToArray()); // two entries of one name would throw
        }
        var pdf = Assert.Single(entries.Keys, k => k.EndsWith(".pdf", StringComparison.Ordinal));
        var manifest = new StreamReader(new MemoryStream(entries[ExportFilingPacketBundleHandler.ManifestName])).ReadToEnd()
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(',')).ToList();
        Assert.Equal(["Reference", "File", "Type", "Title", "Size (bytes)", "SHA-256", "Note"], manifest[0]);
        return new Unzipped(bundle.FileName, FilingPacket.Deserialize(Encoding.UTF8.GetString(entries[pdf])), pdf, manifest.Skip(1).ToList(),
            entries.Where(e => e.Key != pdf && e.Key != ExportFilingPacketBundleHandler.ManifestName).ToDictionary(e => e.Key, e => e.Value));
    }

    private static string[] Row(AttachmentDto file, string? title = null) =>
        [file.Reference, $"{file.Reference}.jpg", "Scene photograph", title ?? file.Title!, $"{file.SizeBytes}", file.Sha256!, ""];

    private async Task<CaseFilingsDto> FilingsAsync(Setup s) => (await Send(new GetCaseFilingsQuery(s.CaseId)))!;

    private static string Json(object value) => JsonSerializer.Serialize(value);

    private AuditAccessEntry Exported() =>
        Assert.Single(_audit.Entries, e => e.RequestName == nameof(ExportFilingPacketBundleCommand));

    private static IEnumerable<Guid?> Ids(AuditAccessEntry row, string type) => row.Subjects.Where(x => x.RecordType == type).Select(x => x.RecordId);

    [Fact]
    public async Task Filing_sends_the_files_of_the_case_and_of_its_report_and_the_ZIP_holds_them_as_they_were_stored()
    {
        var s = await CaseAsync();
        var onReport = await AddAsync(AttachmentOwnerTypes.Incident, s.IncidentId, "Front door");
        var onCase = await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Canvass notes", 5_000);
        var removed = await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Wrong house entirely", 6_000);
        await Send(new RemoveAttachmentCommand(removed.Id, "Wrong record."));

        var filingId = await FileAsync(s);
        _audit.Clear();
        var zip = await DownloadAsync(filingId);

        // Each record counts its own files, so the report's first and the case's first are both there.
        Assert.Equal(("INC-A1", "CASE-A1"), (onReport.Reference, onCase.Reference));
        Assert.Equal(["CASE-A1.jpg", "INC-A1.jpg"], zip.Files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(TestUploads.Jpeg(), zip.Files["INC-A1.jpg"]);
        Assert.Equal(TestUploads.Jpeg(5_000), zip.Files["CASE-A1.jpg"]);
        Assert.Equal([Row(onReport), Row(onCase)], zip.Manifest);
        Assert.All(zip.Manifest, row => Assert.Equal(row[5], Convert.ToHexStringLower(SHA256.HashData(zip.Files[row[1]]))));
        Assert.EndsWith("-filing-1-disclosure-1.zip", zip.Name);
        Assert.Equal(Path.ChangeExtension(zip.Name, ".pdf"), zip.PacketName);

        // The packet lists the same two, and not the one that was taken off the case before it was filed.
        Assert.Equal([("INC-A1", "New", true), ("CASE-A1", "New", true)], zip.Packet.Attachments!.Select(a => (a.Reference, a.Status, a.IsSent)));
        Assert.Equal(["Pat Uploader", "Pat Uploader"], zip.Packet.Attachments!.Select(a => a.AddedBy));
        Assert.DoesNotContain("Wrong house", zip.Packet.Serialize());
        Assert.DoesNotContain(zip.Packet.Notices, n => n.Contains("withheld", StringComparison.Ordinal) || n.Contains("not in this", StringComparison.Ordinal));

        // The row names the filing, the case, and each file that left, and how much left; the filing's own log says how many.
        var row = Exported();
        Assert.True(row.ResponseBytes > onReport.SizeBytes + onCase.SizeBytes);
        Assert.Equal([onReport.Id, onCase.Id], Ids(row, AuditSubjects.Attachment));
        Assert.Contains(filingId, Ids(row, AuditSubjects.CaseFiling));
        Assert.Contains(s.CaseId, Ids(row, AuditSubjects.Case));
        await DeliverOutboxAsync();
        await using var db = CreateDb();
        Assert.Equal((1, (int?)1), (await db.CaseFilingExports.CountAsync(), await db.CaseFilingExports.Select(x => x.DisclosureNumber).SingleAsync()));
        Assert.Equal("Filing packet downloaded with 2 file(s) (filing 1, disclosure 1).",
            await db.AuditLogReadModels.Where(a => a.ActionType == "FilingPacketExported").Select(a => a.Message).SingleAsync());
        Assert.All(_buffer.Created, b => Assert.False(b.CanRead)); // let go of with the answer
        Assert.All(_store.Opened, o => Assert.False(o.CanRead));
    }

    [Fact]
    public async Task What_changed_or_was_added_since_goes_with_the_next_disclosure_and_the_rest_is_listed_as_sent()
    {
        var s = await CaseAsync();
        var kept = await AddAsync(AttachmentOwnerTypes.Incident, s.IncidentId, "Front door");
        var renamed = await AddAsync(AttachmentOwnerTypes.Incident, s.IncidentId, "Back door", 5_000);
        var filingId = await FileAsync(s);
        Assert.Empty(Assert.Single((await FilingsAsync(s)).Filings).Undisclosed);

        await RetitleAsync(renamed.Id, "Garage door");
        var added = await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Canvass notes", 6_000);
        var pending = Assert.Single((await FilingsAsync(s)).Filings).Undisclosed;
        Assert.Equal([("File INC-A2: Garage door", (int?)1), ("File CASE-A1: Canvass notes", null)],
            pending.OrderByDescending(i => i.LastDisclosureNumber).Select(i => (i.Label, i.LastDisclosureNumber)));
        Assert.All(pending, i => Assert.Equal(CaseFilings.AttachmentItem, i.ItemType));
        await Send(new DiscloseToProsecutorCommand(filingId, Certified: true));

        var second = await DownloadAsync(filingId, 2);
        Assert.Equal([("INC-A1", "Sent with disclosure 1", false), ("INC-A2", "Changed since disclosure 1", true), ("CASE-A1", "New", true)],
            second.Packet.Attachments!.Select(a => (a.Reference, a.Status, a.IsSent)));
        Assert.Equal([Row(renamed, "Garage door"), Row(added)], second.Manifest);
        Assert.Equal(2, second.Files.Count);

        // The agency held one of them when it filed, so the officer does not certify that it was acquired since.
        Assert.Contains("were discovered, acquired or changed by Agency after filing 1 of case ", second.Packet.Statement!.Text);
        Assert.Contains(", or were not in an earlier disclosure, and are being disclosed to the District Attorney.", second.Packet.Statement.Text);

        // The first disclosure is what it was: the packet keeps the title the file was sent under.
        var first = await DownloadAsync(filingId);
        Assert.Equal([Row(kept), Row(renamed)], first.Manifest);
        Assert.Equal([2, 2], Assert.Single((await FilingsAsync(s)).Filings).Disclosures.Select(d => d.FileCount));
        Assert.Empty(Assert.Single((await FilingsAsync(s)).Filings).Undisclosed);
    }

    [Fact]
    public async Task A_supplement_certifies_that_its_files_came_after_the_filing_only_when_they_did()
    {
        var s = await CaseAsync();
        await AddAsync(AttachmentOwnerTypes.Incident, s.IncidentId, "Front door");
        var filingId = await FileAsync(s);
        await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Lab report", 5_000);
        await Send(new DiscloseToProsecutorCommand(filingId, Certified: true));
        var acquired = (await Send(new ExportFilingPacketCommand(filingId, 2))).Statement!.Text;
        Assert.Contains("sent with this supplemental disclosure were discovered or acquired by Agency after filing 1 of case ", acquired);
        Assert.DoesNotContain("earlier disclosure", acquired);
        // The packet lists the photo too, which it does not send: the statement is of what it sends.
        Assert.Equal(["Sent with disclosure 1", "New"], (await Send(new ExportFilingPacketCommand(filingId, 2))).Attachments!.Select(a => a.Status));

        // A case filed before files were disclosed: the agency held the photo then, and no disclosure had it.
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlRawAsync("DELETE FROM CaseFilingDisclosedItems WHERE ItemType = 'Attachment' AND DisclosureNumber = 1");
        await Send(new DiscloseToProsecutorCommand(filingId, Certified: true));
        var third = await Send(new ExportFilingPacketCommand(filingId, 3));
        Assert.Equal(["New", "Sent with disclosure 2"], third.Attachments!.Select(a => a.Status));
        Assert.Contains(", or were not in an earlier disclosure, and are being disclosed to the District Attorney.", third.Statement!.Text);

        // Nor of a photo taken before the filing and put on the case after it.
        var late = await _uploads.BufferAsync(TestUploads.Jpeg(6_000));
        await Send(new AddAttachmentCommand(AttachmentOwnerTypes.Case, s.CaseId, late, Photo, "Side gate", null, DateTime.UtcNow.AddDays(-2)));
        await Send(new DiscloseToProsecutorCommand(filingId, Certified: true));
        Assert.Contains("were discovered, acquired or changed by ", (await Send(new ExportFilingPacketCommand(filingId, 4))).Statement!.Text);
    }

    [Theory]
    [InlineData(AttachmentOwnerTypes.Incident)]
    [InlineData(AttachmentOwnerTypes.Arrest)]
    public async Task A_file_removed_and_added_again_since_the_filing_was_held_when_it_was_made(string heldOn)
    {
        var s = await CaseAsync();
        var held = await AddAsync(heldOn, heldOn == AttachmentOwnerTypes.Arrest ? s.ArrestId : s.IncidentId, "Front door");
        var filingId = await FileAsync(s);
        await Send(new RemoveAttachmentCommand(held.Id, "Belongs on the case."));
        await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Front door");
        await Send(new DiscloseToProsecutorCommand(filingId, Certified: true));

        var packet = await Send(new ExportFilingPacketCommand(filingId, 2));
        Assert.Equal(["New"], packet.Attachments!.Select(a => a.Status));
        Assert.Contains(", or were not in an earlier disclosure, and are being disclosed to ", packet.Statement!.Text);
    }

    [Fact]
    public async Task A_file_that_may_name_a_protected_victim_goes_only_to_somebody_who_may_see_their_name()
    {
        var s = await CaseAsync();
        var withheld = await AddAsync(AttachmentOwnerTypes.Incident, s.IncidentId, "Pseudovictim by the heron pond");
        var onCase = await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Pseudovictim at the lantern", 5_000);
        var pseudonym = await PseudonymAsync(s);

        // Somebody who may not see the name can file the case: the files are recorded as sent, and are not named to them.
        ActWith(NonHolder);
        var filingId = await DraftAsync(s);
        var draft = await FilingsAsync(s);
        Assert.Equal(2, draft.WithheldFileCount);
        Assert.DoesNotContain("Pseudovictim", Json(draft));
        await Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true, "CR-26-0413"));
        Assert.Equal(2, Assert.Single(Assert.Single((await FilingsAsync(s)).Filings).Disclosures).FileCount);
        _audit.Clear();
        var copy = await DownloadAsync(filingId);

        Assert.Empty(copy.Files);
        Assert.Equal([["INC-A1", ""], ["CASE-A1", ""]], copy.Manifest.Select(r => r.Take(2).ToArray()));
        Assert.All(copy.Manifest, r => Assert.StartsWith("Not in this download. Somebody who may see protected victims' names", r[^1]));
        Assert.All(copy.Packet.Attachments!, a => Assert.Equal((true, null, null, AttachmentIndex.WithheldTitle), (a.IsWithheld, a.Sha256, a.FileName, a.Title)));
        Assert.Contains(FilingPacketFiles.WithheldNotice(2), copy.Packet.Notices);
        foreach (var secret in new[] { "heron pond", "lantern", withheld.Sha256!, onCase.Sha256! })
        {
            Assert.DoesNotContain(secret, copy.Packet.Serialize());
            Assert.DoesNotContain(secret, Json(copy.Manifest));
        }
        Assert.DoesNotContain(pseudonym, Ids(Exported(), AuditSubjects.VictimPseudonym).OfType<Guid>());
        Assert.Empty(Ids(Exported(), AuditSubjects.Attachment));
        var alone = await Send(new ExportFilingPacketCommand(filingId, 1));
        Assert.DoesNotContain("heron pond", Json(alone));
        Assert.All(_store.Opened, o => Assert.False(o.CanRead));

        // Nor does the list of what was changed since say when a withheld file was.
        ActWith(Holder);
        await RetitleAsync(withheld.Id, "Door");
        ActWith(NonHolder);
        var changed = Assert.Single(Assert.Single((await FilingsAsync(s)).Filings).Undisclosed);
        Assert.Equal((1, "File INC-A1: withheld: may name a protected victim", withheld.AddedAtUtc), (changed.LastDisclosureNumber, changed.Label, changed.AtUtc));

        // A holder's copy is the one for the prosecutor, and their row says whose name they were shown.
        ActWith(Holder);
        Assert.Equal(0, (await FilingsAsync(s)).WithheldFileCount);
        _audit.Clear();
        var whole = await DownloadAsync(filingId);
        Assert.Equal([Row(withheld), Row(onCase)], whole.Manifest);
        Assert.Equal(TestUploads.Jpeg(5_000), whole.Files["CASE-A1.jpg"]);
        Assert.DoesNotContain(whole.Packet.Notices, n => n.Contains("withheld from this copy", StringComparison.Ordinal));
        Assert.Contains(pseudonym, Ids(Exported(), AuditSubjects.VictimPseudonym).OfType<Guid>());
        await Send(new ExportFilingPacketCommand(filingId, 1));
        Assert.Contains(pseudonym, Ids(Assert.Single(_audit.Entries, e => e.RequestName == nameof(ExportFilingPacketCommand)), AuditSubjects.VictimPseudonym).OfType<Guid>());
    }

    [Fact]
    public async Task A_file_whose_title_names_a_duplicate_of_the_victims_name_record_is_withheld_like_the_rest()
    {
        var s = await CaseAsync();
        var duplicate = await CreateNameAsync("Pseudovictim", "Alma", new DateTime(1983, 2, 17));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, s.IncidentId, duplicate,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness")));
        await AddAsync(AttachmentOwnerTypes.Incident, s.IncidentId, "Statement of Alma Pseudovictim");
        await PseudonymAsync(s);

        ActWith(NonHolder);
        var filingId = await DraftAsync(s);
        Assert.DoesNotContain("Pseudovictim", Json(await FilingsAsync(s)));
        await Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true, "CR-26-0413"));
        Assert.DoesNotContain("Pseudovictim", Json(await FilingsAsync(s)));
        var copy = await DownloadAsync(filingId);
        Assert.Empty(copy.Files);
        Assert.Equal((AttachmentIndex.WithheldTitle, true), Assert.Single(copy.Packet.Attachments!.Select(a => (a.Title, a.IsWithheld))));
        Assert.DoesNotContain("Pseudovictim", Json(copy.Manifest));

        ActWith(Holder);
        Assert.Equal(["Statement of Alma Pseudovictim"], (await DownloadAsync(filingId)).Manifest.Select(r => r[3]));
    }

    [Fact]
    public async Task A_pseudonym_recorded_after_a_disclosure_withholds_its_files_and_a_clearance_counts_for_the_title_it_was_given_to()
    {
        var s = await CaseAsync();
        var file = await AddAsync(AttachmentOwnerTypes.Incident, s.IncidentId, "Pseudovictim by the heron pond");
        var filingId = await FileAsync(s);
        await PseudonymAsync(s);

        ActWith(NonHolder);
        Assert.Empty((await DownloadAsync(filingId)).Files);

        // Retitled and cleared: it names nobody now, but the packet that was sent holds what it was called then.
        ActWith(Holder);
        await RetitleAsync(file.Id, "Front door");
        var open = await Send(new GetAttachmentQuery(file.Id));
        await Send(new ClearAttachmentOfProtectedNamesCommand(file.Id, open.PseudonymsRecordedUpToUtc!.Value, open.Version));
        await Send(new DiscloseToProsecutorCommand(filingId, Certified: true));

        ActWith(NonHolder);
        var first = await DownloadAsync(filingId);
        Assert.Empty(first.Files);
        Assert.DoesNotContain("heron pond", first.Packet.Serialize());
        Assert.DoesNotContain("Pseudovictim", Json(first.Packet.Attachments!));
        var second = await DownloadAsync(filingId, 2);
        Assert.Equal(["Front door"], second.Manifest.Select(r => r[3]));
        Assert.Equal(["INC-A1.jpg"], second.Files.Keys);
        Assert.Equal(0, (await FilingsAsync(s)).WithheldFileCount);
    }

    [Fact]
    public async Task A_file_removed_since_it_was_sent_is_in_the_ZIP_only_for_somebody_who_may_open_removed_files()
    {
        var s = await CaseAsync();
        var gone = await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Canvass notes");
        var kept = await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Door", 5_000);
        var filingId = await FileAsync(s);
        await Send(new RemoveAttachmentCommand(gone.Id, "Superseded."));

        ActWith(Without(Permissions.RecordsDelete));
        var without = await DownloadAsync(filingId);
        Assert.Equal(["CASE-A2.jpg"], without.Files.Keys);
        Assert.Equal(["Not in this download. Removed from the record since it was sent.", ""], without.Manifest.Select(r => r[^1]));
        Assert.Contains("1 file is listed and not in this download: manifest.csv says why.", without.Packet.Notices);

        ActWith(Holder);
        Assert.Equal([Row(gone), Row(kept)], (await DownloadAsync(filingId)).Manifest);

        // It is not on the case any more, so the next disclosure does not list it.
        await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Window", 6_000);
        await Send(new DiscloseToProsecutorCommand(filingId, Certified: true));
        Assert.Equal(["CASE-A2", "CASE-A3"], (await DownloadAsync(filingId, 2)).Packet.Attachments!.Select(a => a.Reference));
    }

    [Fact]
    public async Task A_file_the_agency_no_longer_holds_is_not_named_and_one_not_scanned_yet_is_left_out()
    {
        var s = await CaseAsync();
        var gone = await AddAsync(AttachmentOwnerTypes.Incident, s.IncidentId, "Statement of the heron man");
        var waiting = await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Canvass notes", 5_000);
        var filingId = await FileAsync(s);
        await using (var db = CreateDb())
        {
            await db.Attachments.Where(a => a.Id == gone.Id).ExecuteDeleteAsync();
            await db.Attachments.Where(a => a.Id == waiting.Id).ExecuteUpdateAsync(a => a.SetProperty(x => x.ScanStatus, AttachmentScanStatuses.Pending));
        }

        var zip = await DownloadAsync(filingId);
        Assert.Empty(zip.Files);
        Assert.Equal(["Not in this download. The agency no longer holds this file.", "Not in this download. Not passed by the malware scan."],
            zip.Manifest.Select(r => r[^1]));
        Assert.Equal(["No longer held", "Canvass notes"], zip.Packet.Attachments!.Select(a => a.Title));
        Assert.DoesNotContain("heron man", zip.Packet.Serialize());
        Assert.Contains("2 files are listed and not in this download: manifest.csv says why.", zip.Packet.Notices);
        // Nobody is told that a holder could get it: nothing is withheld from this reader.
        Assert.DoesNotContain(zip.Packet.Notices, n => n.Contains("withheld from this copy", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("missing")]
    public async Task A_stored_file_that_is_not_the_one_recorded_refuses_the_whole_ZIP_and_raises_the_alarm(string how)
    {
        var s = await CaseAsync();
        await AddAsync(AttachmentOwnerTypes.Incident, s.IncidentId, "Front door");
        var file = await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Canvass notes", 5_000);
        var filingId = await FileAsync(s);
        await using (var db = CreateDb())
        {
            var key = await db.Attachments.Where(a => a.Id == file.Id).Select(a => a.StorageKey).SingleAsync();
            if (how == "missing")
                await _store.DeleteAsync(key, CancellationToken.None);
            else
                await _store.PutAsync(key, new MemoryStream(TestUploads.Jpeg(5_001)), CancellationToken.None);
        }

        await Assert.ThrowsAsync<AttachmentIntegrityException>(() => Send(new ExportFilingPacketBundleCommand(filingId, 1)));

        Assert.Single(_audit.Entries, e => e.EventType == AttachmentIntegrityAlarm.Writer);
        Assert.All(_buffer.Created, b => Assert.False(b.CanRead));
        await using var after = CreateDb();
        Assert.Equal(0, await after.CaseFilingExports.CountAsync());
    }

    [Theory]
    [InlineData("a pseudonym recorded")]
    [InlineData("a file removed")]
    [InlineData("a court order carried out")]
    public async Task What_changes_while_the_ZIP_is_put_together_refuses_it(string what)
    {
        var s = await CaseAsync();
        await AddAsync(AttachmentOwnerTypes.Incident, s.IncidentId, "Front door");
        var second = await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Pseudovictim by the heron pond", 5_000);
        var filingId = await FileAsync(s);
        IReadOnlySet<string> reader = Without(Permissions.RecordsPseudonym, Permissions.RecordsDelete);
        _store.BeforeOpen = async _ => // the first file, before the second is looked at
        {
            _store.BeforeOpen = null;
            ActWith(Holder);
            if (what == "a pseudonym recorded")
                await PseudonymAsync(s);
            else if (what == "a file removed")
                await Send(new RemoveAttachmentCommand(second.Id, "Wrong record."));
            else
            {
                await using var db = CreateDb();
                await _store.DeleteAsync(await db.Attachments.Where(a => a.Id == second.Id).Select(a => a.StorageKey).SingleAsync(), CancellationToken.None);
                await db.Attachments.Where(a => a.Id == second.Id).ExecuteDeleteAsync();
            }
            ActWith(reader);
        };
        ActWith(reader);

        Assert.Equal("The files changed while they were being put together. Download them again.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ExportFilingPacketBundleCommand(filingId, 1)))).Message);

        // Nothing went out, so nothing is logged as handed out; and a file taken away on purpose is no fault of the store's.
        Assert.DoesNotContain(_audit.Entries, e => e.EventType == AttachmentIntegrityAlarm.Writer);
        Assert.All(_buffer.Created, b => Assert.False(b.CanRead));
        await using (var after = CreateDb())
            Assert.Equal(0, await after.CaseFilingExports.CountAsync());
        // Asked again, it holds what is theirs now.
        Assert.Equal(what == "a pseudonym recorded" ? [] : ["INC-A1.jpg"], (await DownloadAsync(filingId)).Files.Keys);
    }

    [Fact]
    public async Task A_file_the_packet_only_lists_is_decided_again_too_before_the_ZIP_is_handed_over()
    {
        var s = await CaseAsync();
        var first = await AddAsync(AttachmentOwnerTypes.Incident, s.IncidentId, "Pseudovictim by the heron pond");
        var filingId = await FileAsync(s);
        var second = await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Canvass notes", 5_000);
        await Send(new DiscloseToProsecutorCommand(filingId, Certified: true));
        await PseudonymAsync(s);
        foreach (var id in new[] { first.Id, second.Id })
        {
            var open = await Send(new GetAttachmentQuery(id));
            await Send(new ClearAttachmentOfProtectedNamesCommand(id, open.PseudonymsRecordedUpToUtc!.Value, open.Version));
        }
        _store.BeforeOpen = async _ => // the packet is made by now, and lists the file disclosure 1 sent by its title
        {
            _store.BeforeOpen = null;
            ActWith(Holder);
            await RetitleAsync(first.Id, "Front door");
            ActWith(NonHolder);
        };
        ActWith(NonHolder);

        Assert.Equal("The files changed while they were being put together. Download them again.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ExportFilingPacketBundleCommand(filingId, 2)))).Message);

        Assert.All(_buffer.Created, b => Assert.False(b.CanRead));
        var again = await DownloadAsync(filingId, 2);
        Assert.Equal(["CASE-A1.jpg"], again.Files.Keys);
        Assert.DoesNotContain("heron pond", again.Packet.Serialize());
    }

    [Fact]
    public async Task The_ZIP_is_refused_without_files_to_send_the_permission_to_open_them_or_the_room_to_make_it()
    {
        var s = await CaseAsync();
        var filingId = await FileAsync(s);
        Assert.Equal("That disclosure sent no files. Print its packet instead.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ExportFilingPacketBundleCommand(filingId, 1)))).Message);
        await Send(new ExportFilingPacketCommand(filingId, 1));

        await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Canvass notes");
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new ExportFilingPacketBundleCommand(filingId, 0)));
        Assert.Equal("The packet for that disclosure is no longer held.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ExportFilingPacketBundleCommand(filingId, 2)))).Message);
        await Send(new DiscloseToProsecutorCommand(filingId, Certified: true));

        ActWith(Without(Permissions.RecordsRead));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ExportFilingPacketBundleCommand(filingId, 2)));
        // Nor are the files spoken of on the screen, as nowhere else they are not read.
        var filing = Assert.Single((await FilingsAsync(s)).Filings);
        Assert.Equal([0, 0], filing.Disclosures.Select(d => d.FileCount));

        ActWith(Holder);
        // The second disclosure sent the one file: without files to speak of, it sent nothing they can count.
        Assert.Equal([(filing.Disclosures[0].ItemCount, 0), (1, 1)],
            Assert.Single((await FilingsAsync(s)).Filings).Disclosures.Select(d => (d.ItemCount, d.FileCount)));
        Assert.Equal(0, filing.Disclosures[1].ItemCount);
        _buffer.IsFull = true;
        Assert.Contains("does not have the room", (await Assert.ThrowsAsync<InvalidOperationException>(
            () => Send(new ExportFilingPacketBundleCommand(filingId, 2)))).Message, StringComparison.Ordinal);
        await using var db = CreateDb();
        Assert.Equal(1, await db.CaseFilingExports.CountAsync()); // the packet alone, printed above
    }

    [Fact]
    public async Task The_arrests_own_files_are_not_sent_and_the_packet_says_there_are_some()
    {
        var s = await CaseAsync();
        await AddAsync(AttachmentOwnerTypes.Arrest, s.ArrestId, "Booking sheet");
        await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Canvass notes", 5_000);
        var zip = await DownloadAsync(await FileAsync(s));

        Assert.Equal(["CASE-A1"], zip.Packet.Attachments!.Select(a => a.Reference));
        Assert.DoesNotContain("Booking sheet", zip.Packet.Serialize());
        Assert.Contains("Arrest AR-26-CFA1 has 1 file of its own, which is not in this packet. Ask the agency for it.", zip.Packet.Notices);
        // The officer does not certify what the cover denies.
        Assert.EndsWith(" have been disclosed to the District Attorney with this filing, except 1 file of arrest AR-26-CFA1, which is not in this packet.",
            zip.Packet.Statement!.Text);
    }

    [Fact]
    public async Task A_filing_that_names_no_arrest_speaks_of_the_files_on_its_defendants_arrests_and_of_nobody_elses()
    {
        var s = await CaseAsync();
        var other = await CreateNameAsync("Bystander", "Lee", new DateTime(1991, 3, 4));
        await using var db = CreateDb();
        var recordNumber = await db.Incidents.Where(i => i.Id == s.IncidentId).Select(i => i.RecordNumber).SingleAsync();
        await Send(new CreateArrestCommand(s.SuspectId, DateTime.UtcNow.Date.AddDays(-2).AddHours(10), [recordNumber], "AR-26-CFA2"));
        await Send(new CreateArrestCommand(other, DateTime.UtcNow.Date.AddDays(-2).AddHours(11), [recordNumber], "AR-26-CFA3"));
        var second = await db.Arrests.Where(a => a.ArrestNum == "AR-26-CFA2").Select(a => a.Id).SingleAsync();
        var somebodyElses = await db.Arrests.Where(a => a.ArrestNum == "AR-26-CFA3").Select(a => a.Id).SingleAsync();
        await AddAsync(AttachmentOwnerTypes.Arrest, s.ArrestId, "Booking sheet");
        await AddAsync(AttachmentOwnerTypes.Arrest, second, "Property sheet", 5_000);
        await AddAsync(AttachmentOwnerTypes.Arrest, second, "Waiver", 6_000);
        await AddAsync(AttachmentOwnerTypes.Arrest, somebodyElses, "Mug sheet", 7_000);

        var filingId = await Send(new StartCaseFilingCommand(s.CaseId, s.SuspectId, null, s.OfficeId, CaseFilings.InCustody, [new FilingChargeInput(s.ChargeId, 1)], null));
        Assert.Equal(3, Assert.Single((await FilingsAsync(s)).Filings).ArrestFileCount);
        ActWith(Without(Permissions.RecordsRead));
        Assert.Equal(0, Assert.Single((await FilingsAsync(s)).Filings).ArrestFileCount);
        ActWith(Holder);
        await Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true, "CR-26-0413"));

        var packet = await Send(new ExportFilingPacketCommand(filingId, 1));
        Assert.Contains("Arrest AR-26-CFA2 has 2 files of its own, which are not in this packet. Ask the agency for them.", packet.Notices);
        Assert.EndsWith(", except 1 file of arrest AR-26-CFA1 and 2 files of arrest AR-26-CFA2, which are not in this packet.", packet.Statement!.Text);
        Assert.DoesNotContain("AR-26-CFA3", packet.Serialize());

        // The rows of both downloads name the arrests the packet names, though the filing names none.
        await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Canvass notes", 8_000);
        await Send(new DiscloseToProsecutorCommand(filingId, Certified: true));
        _audit.Clear();
        await Send(new ExportFilingPacketCommand(filingId, 1));
        await DownloadAsync(filingId, 2);
        Assert.Equal(2, _audit.Entries.Count);
        Assert.All(_audit.Entries, row => Assert.Equal(new Guid?[] { s.ArrestId, second }.Order(), Ids(row, AuditSubjects.Arrest).Order()));
    }

    [Theory]
    [InlineData("arrest.read")]
    [InlineData("restricted")]
    public async Task Files_on_an_arrest_the_officer_cannot_read_are_excepted_without_saying_what_they_are_on(string why)
    {
        var s = await CaseAsync();
        await AddAsync(AttachmentOwnerTypes.Arrest, s.ArrestId, "Booking sheet");
        if (why == "restricted")
            await Send(new RestrictRecordCommand(RestrictableRecordTypes.Arrest, s.ArrestId, RestrictionCategories.Sensitive, "Informant."));
        // A supervisor who neither marked the arrest nor may see marked ones, and one who reads no arrests.
        string[] lacks = why == "restricted" ? [Permissions.RestrictedSensitive, Permissions.RecordRestrict] : [Permissions.ArrestRead];
        ActAs(UserB, AgencyA);
        ActWith(Without(lacks));

        var filingId = await Send(new StartCaseFilingCommand(s.CaseId, s.SuspectId, null, s.OfficeId, CaseFilings.InCustody, [new FilingChargeInput(s.ChargeId, 1)], null));
        var shown = Assert.Single((await FilingsAsync(s)).Filings);
        Assert.Equal((0, true), (shown.ArrestFileCount, shown.HasUnreadFiles));
        await Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true, "CR-26-0413"));

        var packet = await Send(new ExportFilingPacketCommand(filingId, 1));
        Assert.EndsWith(" with this filing, except files on a record that I cannot read, which are not in this packet.", packet.Statement!.Text);
        Assert.Contains("Files on a record that the officer who made this packet cannot read are not in it. Ask the agency for them.", packet.Notices);
        Assert.DoesNotContain("AR-26-CFA1", packet.Serialize());
        Assert.DoesNotContain("arrest", packet.Statement.Text, StringComparison.OrdinalIgnoreCase);

        // Whoever may not work cases certifies nothing, and is not told.
        ActWith(Without([.. lacks, Permissions.CaseWork]));
        Assert.False(Assert.Single((await FilingsAsync(s)).Filings).HasUnreadFiles);
    }

    [Fact]
    public async Task A_sealed_arrests_files_are_told_of_to_nobody_and_nor_are_those_of_an_arrest_that_was_unlinked()
    {
        var s = await CaseAsync();
        await using var db = CreateDb();
        var recordNumber = await db.Incidents.Where(i => i.Id == s.IncidentId).Select(i => i.RecordNumber).SingleAsync();
        await Send(new CreateArrestCommand(s.SuspectId, DateTime.UtcNow.Date.AddDays(-2).AddHours(10), [recordNumber], "AR-26-CFA2"));
        var second = await db.Arrests.Where(a => a.ArrestNum == "AR-26-CFA2").Select(a => a.Id).SingleAsync();
        await AddAsync(AttachmentOwnerTypes.Arrest, second, "Property sheet", 5_000);
        var discarded = await Send(new StartCaseFilingCommand(s.CaseId, s.SuspectId, second, s.OfficeId, CaseFilings.InCustody, [new FilingChargeInput(s.ChargeId, 1)], null));
        await Send(new DiscardCaseFilingCommand(discarded));
        var filingId = await Send(new StartCaseFilingCommand(s.CaseId, s.SuspectId, null, s.OfficeId, CaseFilings.InCustody, [new FilingChargeInput(s.ChargeId, 1)], null));
        async Task<(int, bool)> ToldAsync() => (await FilingsAsync(s)).Filings.Where(f => f.Id == filingId).Select(f => (f.ArrestFileCount, f.HasUnreadFiles)).Single();
        Assert.Equal((1, false), await ToldAsync());

        await SealAsync(RestrictableRecordTypes.Arrest, second);
        Assert.Equal((0, false), await ToldAsync());
        await SealAsync(RestrictableRecordTypes.Arrest, second, sealedNow: false);

        // Off the report, it bears on the filing that names it, not on the defendant's others.
        await db.IncidentArrestLinks.Where(l => l.ArrestId == second).ExecuteDeleteAsync();
        Assert.Equal((0, false), await ToldAsync());
        await Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true, "CR-26-0413"));
        Assert.EndsWith(" have been disclosed to the District Attorney with this filing.", (await Send(new ExportFilingPacketCommand(filingId, 1))).Statement!.Text);
    }

    [Fact]
    public async Task A_drafts_preview_lists_what_would_be_sent_and_a_packet_from_before_files_is_as_it_was()
    {
        var s = await CaseAsync();
        await AddAsync(AttachmentOwnerTypes.Case, s.CaseId, "Canvass notes");
        var filingId = await DraftAsync(s);
        var preview = await Send(new ExportFilingPacketCommand(filingId, null));
        Assert.Equal(("CASE-A1", "New", true), Assert.Single(preview.Attachments!.Select(a => (a.Reference, a.Status, a.IsSent))));

        await Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true, "CR-26-0413"));
        await using (var db = CreateDb())
        {
            var stored = await db.CaseFilingPackets.AsNoTracking().SingleAsync();
            var old = System.Text.Json.Nodes.JsonNode.Parse(stored.Content)!.AsObject();
            Assert.True(old.Remove(old.Single(p => p.Key.Equals("attachments", StringComparison.OrdinalIgnoreCase)).Key));
            await db.Database.ExecuteSqlAsync($"UPDATE \"CaseFilingPackets\" SET \"Content\" = {old.ToJsonString()} WHERE \"Id\" = {stored.Id}");
        }

        Assert.Null((await Send(new ExportFilingPacketCommand(filingId, 1))).Attachments);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ExportFilingPacketBundleCommand(filingId, 1)));
    }
}
