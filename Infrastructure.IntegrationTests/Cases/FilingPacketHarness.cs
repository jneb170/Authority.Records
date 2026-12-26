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
/// A case with a victim, a suspect and the suspect's arrest, that is filed with the prosecutor, and what its filing packet and ZIP then hold: for the
/// tests of the packet's files (<see cref="CaseFilingAttachmentTests"/>) and of what it carries of arrests (<see cref="CaseFilingArrestTests"/>).
/// </summary>
public abstract class FilingPacketHarness : MasterIndexHarness, IAsyncLifetime
{
    protected const string Photo = "ScenePhotograph";

    protected static readonly IReadOnlySet<string> Holder = new HashSet<string>(Permissions.Agency);
    protected static readonly IReadOnlySet<string> NonHolder = Without(Permissions.RecordsPseudonym);

    protected readonly MemoryRecordFileStore _store = new();
    protected readonly TestUploads _uploads = new();
    protected readonly CapturingAuditWriter _audit = new();
    protected readonly TestOutputBuffer _buffer = new();

    protected FilingPacketHarness()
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
    protected sealed class TestOutputBuffer : IOutputBuffer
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

    protected sealed record Setup(Guid IncidentId, Guid CaseId, Guid VictimInvolvement, Guid SuspectId, Guid ArrestId, Guid OfficeId, Guid ChargeId);

    protected static HashSet<string> Without(params string[] permissions) => Permissions.Agency.Except(permissions).ToHashSet();

    /// <summary>A case UserA works on, of an incident with a victim (with no pseudonym yet) and a suspect who was arrested.</summary>
    protected async Task<Setup> CaseAsync()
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
    protected async Task<AttachmentDto> AddAsync(string ownerType, Guid ownerId, string title, int length = 4_096) =>
        await Send(new AddAttachmentCommand(ownerType, ownerId, await _uploads.BufferAsync(TestUploads.Jpeg(length)), Photo, title));

    protected async Task RetitleAsync(Guid id, string title)
    {
        var file = await Send(new GetAttachmentQuery(id));
        await Send(new UpdateAttachmentDetailsCommand(id, file.TypeCode, title, file.Description, file.TakenAtUtc, file.Version));
    }

    protected Task<Guid> PseudonymAsync(Setup s) =>
        Send(new RecordVictimPseudonymCommand(s.VictimInvolvement, "A.B.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));

    /// <summary>Somebody who may open neither a sealed record nor one held for a court order.</summary>
    protected static readonly IReadOnlySet<string> NoCustodian = Without(Permissions.RestrictedSealed, Permissions.CourtOrderCarryOut);

    /// <summary>What every cover and every first statement leaves out.</summary>
    protected const string NeverSent =
        "other details of the report, the case, the arrests, the citations and the property, such as booking, family violence and offense coding; "
        + "what is recorded only on the warrants, protection orders, dispatch calls, field contacts, vehicles, people and places of the report, "
        + "its arrests, its citations and its property, their files and photos included; arrests, citations and property that are not on the report, and arrests and citations "
        + "of a juvenile other than the defendant, their narratives, files and photos included; anything that a court order closed; physical evidence; digital evidence kept in another system; "
        + "what was deleted, or removed from a record, and is still held";
    protected const string OnEveryCover = $"Not in this packet: {NeverSent}. Ask the agency for it.";
    protected const string Excepted = $" have been disclosed to the District Attorney with this filing, except the following, which is not in this packet: {NeverSent}";

    protected async Task<Guid> NarrativeAsync(Guid ownerId, string title, string content, string ownerType = NarrativeOwnerTypes.Arrest)
    {
        var number = await Send(new CreateNarrativeCommand(ownerType, ownerId, title, content));
        await using var db = CreateDb();
        return await db.Narratives.Where(n => n.RecordNumber == number).Select(n => n.Id).SingleAsync();
    }

    protected async Task<Guid> ArrestAsync(Guid nameId, string number, params Guid[] incidents)
    {
        await using var db = CreateDb();
        var recordNumbers = await db.Incidents.Where(i => incidents.Contains(i.Id)).Select(i => i.RecordNumber).ToListAsync();
        var arrest = await Send(new CreateArrestCommand(nameId, DateTime.UtcNow.Date.AddDays(-2).AddHours(10), recordNumbers, number));
        return await db.Arrests.Where(a => a.RecordNumber == arrest).Select(a => a.Id).SingleAsync();
    }

    protected Task<Guid> DraftWithoutArrestAsync(Setup s, Guid? defendant = null) =>
        Send(new StartCaseFilingCommand(s.CaseId, defendant ?? s.SuspectId, null, s.OfficeId, CaseFilings.InCustody, [new FilingChargeInput(s.ChargeId, 1)], null));

    protected Task FileAsync(Guid filingId) => Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true, "CR-26-0413"));

    protected Task DiscloseAsync(Guid filingId) => Send(new DiscloseToProsecutorCommand(filingId, Certified: true));

    protected Task<FilingPacket> PacketAsync(Guid filingId, int? disclosure = 1) => Send(new ExportFilingPacketCommand(filingId, disclosure));

    protected async Task<CaseFilingDto> FilingAsync(Setup s, Guid filingId) => (await FilingsAsync(s)).Filings.Single(f => f.Id == filingId);

    protected async Task<(Guid IncidentId, Guid Involvement)> ReportWithVictimAsync(string last)
    {
        var incidentId = await CreateIncidentAsync(number: NextIncidentNumber("26-CFB"));
        var victim = await CreateNameAsync(last, "Vera", new DateTime(1995, 8, 9));
        return (incidentId, await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incidentId, victim,
            await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim"))));
    }

    protected Task<Guid> PseudonymOnAsync(Guid involvement) =>
        Send(new RecordVictimPseudonymCommand(involvement, "V.H.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 11, 20)));

    protected async Task WithdrawAsync(Guid pseudonym)
    {
        await using var db = CreateDb();
        var version = await db.VictimPseudonyms.Where(p => p.Id == pseudonym).Select(p => p.ContentVersion).SingleAsync();
        await Send(new WithdrawVictimPseudonymCommand(pseudonym, version, "Recorded on the wrong report."));
    }

    /// <summary>Files the case on the suspect: disclosure 1.</summary>
    protected async Task<Guid> FileAsync(Setup s)
    {
        var filingId = await DraftAsync(s);
        await Send(new FileCaseCommand(filingId, CaseFilings.Email, Certified: true, "CR-26-0413"));
        return filingId;
    }

    protected Task<Guid> DraftAsync(Setup s) =>
        Send(new StartCaseFilingCommand(s.CaseId, s.SuspectId, s.ArrestId, s.OfficeId, CaseFilings.InCustody, [new FilingChargeInput(s.ChargeId, 1)], null));

    protected sealed record Unzipped(string Name, FilingPacket Packet, string PacketName, IReadOnlyList<string[]> Manifest, IReadOnlyDictionary<string, byte[]> Files);

    protected async Task<Unzipped> DownloadAsync(Guid filingId, int disclosure = 1)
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

    protected static string[] Row(AttachmentDto file, string? title = null) =>
        [file.Reference, $"{file.Reference}.jpg", "Scene photograph", title ?? file.Title!, $"{file.SizeBytes}", file.Sha256!, ""];

    protected async Task<CaseFilingsDto> FilingsAsync(Setup s) => (await Send(new GetCaseFilingsQuery(s.CaseId)))!;

    protected static string Json(object value) => JsonSerializer.Serialize(value);

    protected AuditAccessEntry Exported() =>
        Assert.Single(_audit.Entries, e => e.RequestName == nameof(ExportFilingPacketBundleCommand));

    protected static IEnumerable<Guid?> Ids(AuditAccessEntry row, string type) => row.Subjects.Where(x => x.RecordType == type).Select(x => x.RecordId);
}
