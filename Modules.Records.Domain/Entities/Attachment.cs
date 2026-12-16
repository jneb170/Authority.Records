using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// A file kept on a record (roadmap 1.8, D3 and D4): a photo, a scan or a PDF on one owner, never on a second. Its own
/// aggregate, owned by the agency that added it and kept to it by the agency filter (D11). The file it describes never
/// changes, so its SHA-256 means something in court (D16); its type, title, description and taken-at may. An attachment
/// added in error is removed with a reason and restored by a holder of <c>records.delete</c> (D8): the row and the file
/// stay. Made by <see cref="Factories.AttachmentFactory"/>.
/// </summary>
/// <remarks>
/// The clearing columns (D13) and <see cref="PreviousReference"/> (D35) are in the table from the start, so the second half
/// of 1.8 adds no migration for them; the methods that set them come with PR 4c (amendment A1), and until then they are
/// always empty.
/// </remarks>
public sealed class Attachment : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int OwnerTypeMaxLength = 20;
    public const int TypeCodeMaxLength = 100;
    public const int TitleMaxLength = 120;
    public const int DescriptionMaxLength = 2000;
    public const int OriginalFileNameMaxLength = 255;
    public const int FileKindMaxLength = 20;
    public const int ContentTypeMaxLength = 100;
    public const int Sha256Length = 64;
    public const int StorageKeyMaxLength = 200;
    public const int ScanStatusMaxLength = 20;
    public const int PreviousReferenceMaxLength = 30;
    public const int RemovedReasonMinLength = 5;
    public const int RemovedReasonMaxLength = 500;

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>One of <see cref="AttachmentOwnerTypes"/>.</summary>
    public string OwnerType { get; private set; } = string.Empty;
    public Guid OwnerId { get; private set; }

    /// <summary>
    /// The attachment's number on its owner among the agency's attachments there, from 1 and never reused, removed ones
    /// included: the "3" of "INC-A3".
    /// </summary>
    public int Sequence { get; private set; }

    /// <summary>The agency's <c>AttachmentType</c> picklist value, or null where the agency does not require a type (D5).</summary>
    public string? TypeCode { get; private set; }

    /// <summary>Typed text, shown with the record as a narrative's title is.</summary>
    public string Title { get; private set; } = string.Empty;

    /// <summary>Typed text.</summary>
    public string? Description { get; private set; }

    /// <summary>
    /// The name the file had on the uploader's device, without its path and control characters. Kept for the people who
    /// work the record, never used to serve the file and never put in an event or a change row (D22): it is where a
    /// protected name is most likely typed.
    /// </summary>
    public string OriginalFileName { get; private set; } = string.Empty;

    /// <summary>One of <see cref="RecordFileKinds"/>, read from the file's bytes.</summary>
    public string FileKind { get; private set; } = string.Empty;

    /// <summary>The content type read from the file's bytes, never the client's word.</summary>
    public string ContentType { get; private set; } = string.Empty;

    public long SizeBytes { get; private set; }

    /// <summary>The file's SHA-256, 64 lower-case hex digits, taken while it was buffered (D16).</summary>
    public string Sha256 { get; private set; } = string.Empty;

    /// <summary>Where the store keeps the file (D14): <c>att/&lt;jurisdiction&gt;/&lt;agency&gt;/&lt;yyyy&gt;/&lt;MM&gt;/&lt;id&gt;</c>, no extension.</summary>
    public string StorageKey { get; private set; } = string.Empty;

    /// <summary>When the photo was taken or the paper signed, where the uploader gives it.</summary>
    public DateTime? TakenAtUtc { get; private set; }

    /// <summary>One of <see cref="AttachmentScanStatuses"/> (D18).</summary>
    public string ScanStatus { get; private set; } = AttachmentScanStatuses.NotScanned;

    /// <summary>Who confirmed the file names and shows no protected victim (D13). Set from PR 4c; empty until then.</summary>
    public Guid? ClearedOfProtectedNamesByUserId { get; private set; }

    /// <summary>When the file was cleared (D13). Set from PR 4c; empty until then.</summary>
    public DateTime? ClearedOfProtectedNamesAtUtc { get; private set; }

    /// <summary>The reference the attachment had before a name merge moved it to the survivor (D35). Set from PR 4c.</summary>
    public string? PreviousReference { get; private set; }

    public DateTime? RemovedAtUtc { get; private set; }
    public Guid? RemovedByUserId { get; private set; }

    /// <summary>Why it was removed: typed text, 5 to 500 characters.</summary>
    public string? RemovedReason { get; private set; }

    /// <summary>"INC-A3": how a print, a filing and a court refer to this attachment.</summary>
    public string Reference => AttachmentOwnerTypes.Reference(OwnerType, Sequence);

    private Attachment() { } // EF Core materialization: must not raise events.

    internal Attachment(
        Guid jurisdictionId,
        Guid agencyId,
        string ownerType,
        Guid ownerId,
        int sequence,
        AttachmentDetails details,
        AttachmentFile file,
        string scanStatus,
        Guid userId)
    {
        if (jurisdictionId == Guid.Empty)
            throw new ArgumentException("Jurisdiction is required.", nameof(jurisdictionId));
        if (agencyId == Guid.Empty)
            throw new ArgumentException("Agency is required.", nameof(agencyId));
        if (!AttachmentOwnerTypes.IsKnown(ownerType))
            throw new DomainException("attachment.owner", "Files can't be attached to this kind of record.");
        if (ownerId == Guid.Empty)
            throw new ArgumentException("Owner is required.", nameof(ownerId));
        if (sequence < 1)
            throw new ArgumentOutOfRangeException(nameof(sequence), sequence, "An attachment's sequence starts at 1.");
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(file);

        var kind = RecordFileKinds.KindOf(file.ContentType)
                   ?? throw new DomainException("attachment.kind", "This kind of file can't be attached.");
        if (file.SizeBytes <= 0)
            throw new DomainException("attachment.empty", "The file is empty.");
        if (!IsWellFormedSha256(file.Sha256))
            throw new ArgumentException("The file's SHA-256 must be 64 hex digits.", nameof(file));
        if (scanStatus is not (AttachmentScanStatuses.NotScanned or AttachmentScanStatuses.Clean or AttachmentScanStatuses.Pending))
            throw new ArgumentException($"Unknown scan status '{scanStatus}'.", nameof(scanStatus));

        var (typeCode, title, description) = Checked(details);

        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        OwnerType = ownerType;
        OwnerId = ownerId;
        Sequence = sequence;
        TypeCode = typeCode;
        Title = title;
        Description = description;
        TakenAtUtc = details.TakenAtUtc;
        OriginalFileName = CleanFileName(file.OriginalFileName);
        FileKind = kind;
        ContentType = file.ContentType;
        SizeBytes = file.SizeBytes;
        Sha256 = file.Sha256.ToLowerInvariant();
        ScanStatus = scanStatus;
        StorageKey = StorageKeyFor(jurisdictionId, agencyId, DateTime.UtcNow, Id);

        AddDomainEvent(new AttachmentAddedDomainEvent(
            Id, OwnerType, OwnerId, Sequence, TypeCode, Title, Description, TakenAtUtc, FileKind, SizeBytes, Sha256, userId));
    }

    public bool IsRemoved => RemovedAtUtc.HasValue;

    /// <summary>
    /// Changes the label of the file (D7): its type, title, description and taken-at. The file itself never changes. Refused
    /// on a removed attachment. Nothing is recorded when nothing changes.
    /// </summary>
    public void UpdateDetails(AttachmentDetails details, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(details);
        if (IsRemoved)
            throw new DomainException("attachment.removed", "This attachment has been removed. Restore it before changing it.");

        var (typeCode, title, description) = Checked(details);
        if (typeCode == TypeCode && title == Title && description == Description && details.TakenAtUtc == TakenAtUtc)
            return;

        TypeCode = typeCode;
        Title = title;
        Description = description;
        TakenAtUtc = details.TakenAtUtc;
        AddDomainEvent(new AttachmentDetailsChangedDomainEvent(
            Id, OwnerType, OwnerId, Sequence, TypeCode, Title, Description, TakenAtUtc, userId));
    }

    /// <summary>
    /// Takes an attachment added in error off its record (D8): a soft delete with a reason. The row and the file stay, seen
    /// only by a holder of <c>records.delete</c> who can read the owner, until it is restored.
    /// </summary>
    public void Remove(string reason, Guid userId)
    {
        if (IsRemoved)
            throw new DomainException("attachment.removed", "This attachment has already been removed.");
        var text = reason?.Trim() ?? string.Empty;
        if (text.Length < RemovedReasonMinLength)
            throw new DomainException("attachment.reason", $"Say why the attachment is being removed, in at least {RemovedReasonMinLength} characters.");
        if (text.Length > RemovedReasonMaxLength)
            throw new DomainException("attachment.reason", $"The reason cannot be longer than {RemovedReasonMaxLength} characters.");
        if (HasControlCharacter(text, multiLine: true))
            throw new DomainException("attachment.reason", "The reason cannot hold control characters or text-direction marks.");

        base.SoftDelete(userId);
        RemovedAtUtc = DateTime.UtcNow;
        RemovedByUserId = userId;
        RemovedReason = text;
        AddDomainEvent(new AttachmentRemovedDomainEvent(Id, OwnerType, OwnerId, Sequence, text, userId));
    }

    /// <summary>Puts a removed attachment back on its record.</summary>
    public override void Restore(Guid userId)
    {
        if (!IsRemoved)
            throw new DomainException("attachment.not-removed", "This attachment has not been removed.");

        base.Restore(userId);
        RemovedAtUtc = null;
        RemovedByUserId = null;
        RemovedReason = null;
        AddDomainEvent(new AttachmentRestoredDomainEvent(Id, OwnerType, OwnerId, Sequence, userId));
    }

    /// <summary>An attachment is removed with a reason, never deleted without one.</summary>
    public override void SoftDelete(Guid userId) =>
        throw new DomainException("attachment.delete", "An attachment is removed with a reason, not deleted.");

    /// <summary>
    /// The store key of an attachment (D14): <c>att/&lt;jurisdiction:N&gt;/&lt;agency:N&gt;/&lt;yyyy&gt;/&lt;MM&gt;/&lt;attachmentId:N&gt;</c>,
    /// with no extension, so nothing on the host takes the file for a page or a script.
    /// </summary>
    public static string StorageKeyFor(Guid jurisdictionId, Guid agencyId, DateTime addedAtUtc, Guid attachmentId) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"att/{jurisdictionId:N}/{agencyId:N}/{addedAtUtc:yyyy}/{addedAtUtc:MM}/{attachmentId:N}");

    /// <summary>
    /// The name the file had, without the folders before it, control and format characters (a right-to-left override,
    /// U+202E, makes "photo[U+202E]gpj.exe" read as "photoexe.jpg") or surrounding white space. Refused when nothing is left
    /// or it is longer than <see cref="OriginalFileNameMaxLength"/>.
    /// </summary>
    public static string CleanFileName(string? fileName)
    {
        var name = fileName ?? string.Empty;
        var slash = name.LastIndexOfAny(['/', '\\']);
        if (slash >= 0)
            name = name[(slash + 1)..];

        // By code point, not by UTF-16 unit, so a format character outside the basic plane (a tag character) goes too; a
        // lone half of a surrogate pair, which PostgreSQL cannot store, reads as U+FFFD.
        var kept = new System.Text.StringBuilder(name.Length);
        foreach (var rune in name.EnumerateRunes())
        {
            if (System.Text.Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format
                or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator)
                continue;
            kept.Append(rune.ToString());
        }

        var cleaned = kept.ToString().Trim();
        if (cleaned.Length == 0 || cleaned is "." or "..")
            throw new DomainException("attachment.file-name", "The file has no name. Rename it and upload it again.");
        if (cleaned.Length > OriginalFileNameMaxLength)
            throw new DomainException("attachment.file-name",
                $"The file's name cannot be longer than {OriginalFileNameMaxLength} characters. Rename it and upload it again.");
        return cleaned;
    }

    private static bool IsWellFormedSha256(string? sha256) =>
        sha256 is { Length: Sha256Length } && sha256.All(char.IsAsciiHexDigit);

    private static (string? TypeCode, string Title, string? Description) Checked(AttachmentDetails details)
    {
        var typeCode = string.IsNullOrWhiteSpace(details.TypeCode) ? null : details.TypeCode.Trim();
        if (typeCode?.Length > TypeCodeMaxLength)
            throw new DomainException("attachment.type", "Choose a type from the list.");

        var title = details.Title?.Trim() ?? string.Empty;
        if (title.Length == 0)
            throw new DomainException("attachment.title", "Give the attachment a title.");
        if (title.Length > TitleMaxLength)
            throw new DomainException("attachment.title", $"The title cannot be longer than {TitleMaxLength} characters.");
        if (HasControlCharacter(title, multiLine: false))
            throw new DomainException("attachment.title", "The title cannot hold tabs, line breaks, control characters or text-direction marks.");

        var description = string.IsNullOrWhiteSpace(details.Description) ? null : details.Description.Trim();
        if (description?.Length > DescriptionMaxLength)
            throw new DomainException("attachment.description", $"The description cannot be longer than {DescriptionMaxLength} characters.");
        if (description is not null && HasControlCharacter(description, multiLine: true))
            throw new DomainException("attachment.description", "The description cannot hold control characters or text-direction marks.");

        return (typeCode, title, description);
    }

    /// <summary>
    /// True when typed text holds what an attachment's title (<paramref name="multiLine"/> false), description or removal
    /// reason may not: what the uploader types is shown with the record and printed, so it holds no control character (a
    /// NUL, which PostgreSQL cannot store, or a terminal escape), no lone half of a surrogate pair (which it cannot store
    /// either) and no mark that turns text around to disguise it (U+202E, as <see cref="CleanFileName"/> strips from a
    /// name). A title is one line; a description or reason may hold tabs and line breaks. The validators ask the same.
    /// </summary>
    public static bool HasControlCharacter(string text, bool multiLine)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
                continue;
            }
            var refused = c switch
            {
                '\t' or '\r' or '\n' or '\u2028' or '\u2029' => !multiLine,
                '\u061C' or '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069') => true,
                _ => char.IsControl(c) || char.IsSurrogate(c),
            };
            if (refused)
                return true;
        }
        return false;
    }
}

/// <summary>What the uploader says about a file (D4, D7): its type, title, description and when it was taken.</summary>
public sealed record AttachmentDetails(string? TypeCode, string Title, string? Description, DateTime? TakenAtUtc);

/// <summary>
/// The facts of a stored file (D4): the name it had on the uploader's device, and the content type, size and SHA-256 read
/// from its bytes while it was buffered.
/// </summary>
public sealed record AttachmentFile(string OriginalFileName, string ContentType, long SizeBytes, string Sha256);
