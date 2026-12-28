using System.IO.Compression;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Cases.Commands.ExportFilingPacket;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Common;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.Commands.ExportFilingPacketBundle;

/// <summary>
/// Hands out a filing packet with the files its disclosure sent (roadmap 1.8, D26), as one ZIP: the packet's PDF, each file
/// named by its reference ("INC-A3.pdf", "26-000123-ARR-A1.pdf"), and <c>manifest.csv</c> with each file's reference, type, title, size and SHA-256.
/// For the same people as the packet alone (<see cref="ExportFilingPacketCommand"/>), who must also hold <c>records.read</c>, as for a
/// file's own download.
/// </summary>
/// <remarks>
/// <para>
/// It holds exactly the files its reader could open one by one: one on a record they may not open is not even listed (<see cref="FilingPacketRecords"/>); one that may name a protected victim (D12), or a booking photo of one, is in it only
/// for a holder of <c>records.pseudonym</c> over the report, whose row names each pseudonym in force; one removed since, only for a
/// holder of <c>records.delete</c> (D8), and a photo taken off its arrest, for nobody; one a scan has not passed, for nobody (D18). The manifest says of each file left out that it
/// is, and why. A draft has sent nothing, so it has no files to hand out.
/// </para>
/// <para>
/// The ZIP is put together in a temporary file (<see cref="IOutputBuffer"/>), never in memory, and each file is checked against its
/// SHA-256 before it is copied and as it is (D16): one that fails raises the alarm and refuses the whole ZIP, with nothing sent or
/// logged. That can take minutes, so what its reader may have is decided again before the ZIP is handed over: a pseudonym recorded, a
/// file removed or a court order carried out meanwhile refuses it. An <see cref="AuditKind.Export"/>: the row names the filing, every record in the packet and every file in the ZIP, and the
/// ZIP is not handed over when that row cannot be written. The caller disposes the answer, which deletes the temporary file.
/// </para>
/// </remarks>
/// <param name="DisclosureNumber">Which disclosure's packet and files.</param>
[RequiresPermission(Permissions.CaseWork)]
[Audited(AuditKind.Export, Subject = AuditSubjects.CaseFiling, SubjectKey = nameof(FilingId))]
public sealed record ExportFilingPacketBundleCommand(Guid FilingId, int DisclosureNumber) : IRequest<FilingPacketBundle>, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.CaseFiling(FilingId)];
}

public sealed class ExportFilingPacketBundleValidator : AbstractValidator<ExportFilingPacketBundleCommand>
{
    public ExportFilingPacketBundleValidator()
    {
        RuleFor(x => x.FilingId).NotEmpty();
        RuleFor(x => x.DisclosureNumber).GreaterThan(0).WithMessage("Choose which disclosure's files to download.");
    }
}

/// <summary>A filing packet and its files, as a ZIP ready to send. Disposing it deletes the temporary file behind it.</summary>
/// <param name="Content">The ZIP, from its start.</param>
/// <param name="Length">Its size in bytes, for the export's audit row.</param>
/// <param name="FileName">"26-000123-filing-1-disclosure-1.zip".</param>
/// <param name="ExportedRecords">The records the packet sends out and each file in the ZIP, for the export's audit row.</param>
public sealed record FilingPacketBundle(Stream Content, long Length, string FileName, IReadOnlyList<AuditSubject> ExportedRecords)
    : IAuditSubjects, IDisposable, IAsyncDisposable
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => ExportedRecords;

    public void Dispose() => Content.Dispose();

    public ValueTask DisposeAsync() => Content.DisposeAsync();
}

public sealed class ExportFilingPacketBundleHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser,
    IRecordFileStore store,
    IMugshotStorageService images,
    AttachmentIntegrityAlarm alarm,
    IOutputBuffer buffer,
    IFilingPacketRenderer renderer) : IRequestHandler<ExportFilingPacketBundleCommand, FilingPacketBundle>
{
    internal const string ManifestName = "manifest.csv";

    private static readonly string[] ManifestHeaders = ["Reference", "File", "Type", "Title", "Size (bytes)", "SHA-256", "Note"];
    private static readonly HashSet<int> ManifestNumbers = [4];

    /// <summary>For the ZIP's own headers, a few hundred bytes a file.</summary>
    private const int OverheadBytesPerFile = 1024;

    public async Task<FilingPacketBundle> Handle(ExportFilingPacketBundleCommand request, CancellationToken cancellationToken)
    {
        var (caseRecord, filing) = await CaseFilingSupport.LoadAsync(db, request.FilingId, cancellationToken);
        var userId = tenantProvider.GetUserId();
        await CaseFilingSupport.EnsureCanFileAsync(db, caseRecord, userId, currentUser, "download the filing packet of", cancellationToken);
        // A packet carries the report's narratives and people to the prosecutor: not made of a report a court sealed, a copy of one that
        // went before the seal neither (3.3 B9). Of an arrest a court closed a packet holds nothing already (FilingPacketRecords), and what
        // was sent before stays for whoever may open the arrest.
        await SealedMarking.RefuseOutwardAsync(db, [caseRecord.IncidentId], cancellationToken);
        if (!currentUser.HasPermission(Permissions.RecordsRead))
            throw new UnauthorizedAccessException("You don't have permission to open the files on this case. Ask someone who has to download them.");

        var (packet, listed, leftOut) = await DecideAsync(caseRecord, filing, request.DisclosureNumber, cancellationToken);
        var decided = packet.Serialize();
        var sent = listed.Where(f => f.Row.IsSent).ToList();
        if (sent.Count == 0)
            throw new InvalidOperationException("That disclosure has no files for you to download. Print its packet instead.");

        var included = sent.Where(f => !leftOut.ContainsKey(f.Row.Id)).ToList();
        // The packet says of itself which files may name a protected victim; the rest of what the ZIP lacks, here.
        if (sent.Count(f => !IsVictims(f) && leftOut.ContainsKey(f.Row.Id)) is > 0 and var missing)
            packet = packet with
            {
                Notices = [.. packet.Notices, $"{(missing == 1 ? "1 file is" : $"{missing} files are")} listed and not in this download: {ManifestName} says why."],
            };

        var stem = packet.FileNameStem();
        var pdf = renderer.Render(packet);
        var manifest = Csv.Write(ManifestHeaders, sent.Select(f => Line(f, leftOut.GetValueOrDefault(f.Row.Id))), numericColumns: ManifestNumbers);
        var expected = included.Sum(f => (f.File?.SizeBytes ?? f.Row.SizeBytes ?? 0) + OverheadBytesPerFile) + pdf.Length + manifest.Length + (2 * OverheadBytesPerFile);
        var output = buffer.TryCreate(expected)
            ?? throw new InvalidOperationException(
                $"The server does not have the room to put {AttachmentIndex.Size(expected)} of files together. Download them one at a time from "
                + "the report and the case, and tell your administrator that the server's disk is nearly full.");
        try
        {
            await using (var zip = await ZipArchive.CreateAsync(output, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, cancellationToken))
            {
                await WriteAsync(zip, $"{stem}.pdf", pdf, cancellationToken);
                await WriteAsync(zip, ManifestName, manifest, cancellationToken);
                foreach (var file in included)
                {
                    // One whose row went meanwhile has lost its bytes to whatever took it: no fault of the store's, and no alarm.
                    if (!await IsHeldAsync(file, cancellationToken))
                        throw ChangedMeanwhile();
                    // As they are stored: photos, PDFs, office files, sound and video are compressed already.
                    await using var entry = await zip.CreateEntry(file.Row.FileName!, CompressionLevel.NoCompression).OpenAsync(cancellationToken);
                    if (file.Photo is { } photo)
                        await AttachmentServing.CopyPhotoIntoAsync(
                            entry, images, alarm, photo, file.Row.Record!.Id, DisclosablePhoto.ReferenceOf(photo.Id), file.Row.Sha256!, file.Row.SizeBytes!.Value,
                            nameof(ExportFilingPacketBundleCommand), cancellationToken);
                    else
                        await AttachmentServing.CopyIntoAsync(
                            entry, store, alarm, file.File!, file.Row.Sha256, nameof(ExportFilingPacketBundleCommand), cancellationToken);
                }
            }
            output.Position = 0;

            // All that the packet says, not only the files in the ZIP: its PDF was made before the copying.
            var now = await DecideAsync(caseRecord, filing, request.DisclosureNumber, cancellationToken);
            if (decided != now.Packet.Serialize()
                || !listed.Select(f => (f.Row, leftOut.GetValueOrDefault(f.Row.Id)))
                    .SequenceEqual(now.Listed.Select(f => (f.Row, now.LeftOut.GetValueOrDefault(f.Row.Id)))))
                throw ChangedMeanwhile();

            // Logged once there is something to hand over: a ZIP refused for a file that fails its check went to nobody.
            db.CaseFilingExports.Add(filing.RecordExport(request.DisclosureNumber, userId, DateTime.UtcNow, included.Count));
            await db.SaveChangesAsync(cancellationToken);
            return new FilingPacketBundle(output, output.Length, $"{stem}.zip",
            [
                .. FilingPacketExports.RecordsIn(caseRecord, filing, packet),
                .. included.Select(f => AuditSubject.ById(f.Row.IsPhoto ? AuditSubjects.Mugshot : AuditSubjects.Attachment, f.Row.Id)),
            ]);
        }
        catch
        {
            await output.DisposeAsync();
            throw;
        }
    }

    /// <summary>Withheld as one that may name a protected victim, which the packet says of itself.</summary>
    private static bool IsVictims(FilingPacketFile file) => file.Withheld && (file.File is not null || file.Photo is not null);

    private Task<bool> IsHeldAsync(FilingPacketFile file, CancellationToken cancellationToken) => file.Row.IsPhoto
        ? db.MugshotLinks.AnyAsync(l => l.MugshotId == file.Row.Id && l.OwnerId == file.Row.Record!.Id, cancellationToken)
        : db.Attachments.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AnyAsync(a => a.Id == file.Row.Id, cancellationToken);

    private static InvalidOperationException ChangedMeanwhile() =>
        new("The files changed while they were being put together. Download them again.");

    /// <summary>The packet as its reader may have it now, every file it lists, and why each its disclosure sent that is left out is.</summary>
    private async Task<(FilingPacket Packet, IReadOnlyList<FilingPacketFile> Listed, IReadOnlyDictionary<Guid, string> LeftOut)> DecideAsync(
        Case caseRecord, CaseFiling filing, int disclosureNumber, CancellationToken cancellationToken)
    {
        await CaseVisibility.EnsureIncidentSeenAsync(db, caseRecord.IncidentId, "Exporting the filing packet", cancellationToken);
        var stored = await FilingPacketExports.StoredAsync(db, filing, disclosureNumber, cancellationToken);
        var (packet, listed) = await FilingPacketFiles.ForReaderAsync(db, currentUser, caseRecord, filing, stored, cancellationToken);
        return (packet, listed, await LeftOutAsync(caseRecord, listed.Where(f => f.Row.IsSent), cancellationToken));
    }

    /// <summary>
    /// The files of the disclosure its reader could not download from the record itself (<c>DownloadAttachmentCommand</c>), each with
    /// why, by the attachment's id.
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, string>> LeftOutAsync(
        Case caseRecord, IEnumerable<FilingPacketFile> sent, CancellationToken cancellationToken)
    {
        var seesIncident = await AgencyRecordAccess.CanAccessOwnerAsync(
            db, AttachmentOwnerTypes.Incident, caseRecord.IncidentId, cancellationToken);
        var seesCase = await AgencyRecordAccess.CanAccessOwnerAsync(db, AttachmentOwnerTypes.Case, caseRecord.Id, cancellationToken);
        var result = new Dictionary<Guid, string>();
        foreach (var file in sent)
        {
            string? why = file switch
            {
                // Taking a photo off its arrest destroys the image.
                { Row.IsPhoto: true, Photo: null, Withheld: false } => "Removed from the record since it was sent.",
                { File: null, Photo: null } => "The agency no longer holds this file.",
                { Withheld: true } => "Somebody who may see protected victims' names must download the packet to include it.",
                { File.OwnerType: AttachmentOwnerTypes.Incident } when !seesIncident => "The report it is on cannot be opened.",
                { File.OwnerType: AttachmentOwnerTypes.Case } when !seesCase => "The case it is on cannot be opened.",
                { File.IsRemoved: true } when !db.Access.CanSeeDeletedAttachments => "Removed from the record since it was sent.",
                { File: { } held } when !AttachmentServing.IsServable(held) => "Not passed by the malware scan.",
                _ => null,
            };
            if (why is not null)
                result[file.Row.Id] = why;
        }
        return result;
    }

    private static IReadOnlyList<string?> Line(FilingPacketFile file, string? leftOut) =>
    [
        file.Row.Reference,
        leftOut is null ? file.Row.FileName : null,
        file.Row.Type,
        file.Row.Title,
        file.Row.SizeBytes?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        file.Row.Sha256,
        leftOut is null ? null : $"Not in this download. {leftOut}",
    ];

    private static async Task WriteAsync(ZipArchive zip, string name, byte[] content, CancellationToken cancellationToken)
    {
        await using var entry = await zip.CreateEntry(name, CompressionLevel.Fastest).OpenAsync(cancellationToken);
        await entry.WriteAsync(content, cancellationToken);
    }
}
