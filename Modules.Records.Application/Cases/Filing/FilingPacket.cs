using System.Text.Json;
using System.Text.Json.Serialization;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Cases.Filing;

/// <summary>
/// A prosecutor's filing packet: the cover sheet, the charges, the people in the report, the report
/// and supplements, the narratives of the defendant's arrests, the list of files, the activity log, the agency's checklist and the disclosure statement. Built
/// from the record, never typed by hand. When a case is filed (and at each later disclosure) the
/// packet is stored exactly as built (<see cref="Domain.Entities.CaseFilingPacket"/>) and every PDF
/// of it is drawn from that copy, so what the prosecutor received can always be shown.
/// <para>
/// Dates and times are already written out in the agency's time zone: the packet is a document,
/// and a document says what it said on the day.
/// </para>
/// </summary>
/// <param name="Title">e.g. "Filing 1 – Disclosure 2 (supplemental)" or "Filing 1 – Draft preview".</param>
/// <param name="IsPreview">A draft's preview: not sent, not certified, stamped as such.</param>
/// <param name="Narratives">The report and supplements in this disclosure, oldest first, then the narratives of each arrest it sends.</param>
/// <param name="Activities">The activity-log entries in this disclosure, struck ones included and marked.</param>
/// <param name="Notices">Handling notices printed on the cover: protected victim details, juveniles, items pending.</param>
public sealed record FilingPacket(
    int SchemaVersion,
    string Title,
    string AgencyName,
    string CaseNumber,
    long IncidentRecordNumber,
    int FilingNumber,
    int? DisclosureNumber,
    bool IsPreview,
    bool IsSupplemental,
    string GeneratedAt,
    string TimeZoneName,
    string ProsecutorOffice,
    string? ProsecutorCaseNumber,
    string? FiledAt,
    string? FiledBy,
    string? FilingMethod,
    int? RefilesFilingNumber,
    FilingPacketPerson Defendant,
    string CustodyStatus,
    FilingPacketArrest? Arrest,
    IReadOnlyList<FilingPacketCharge> Charges,
    FilingPacketOffense Offense,
    IReadOnlyList<FilingPacketOfficer> Officers,
    IReadOnlyList<FilingPacketPerson> Persons,
    IReadOnlyList<FilingPacketNarrative> Narratives,
    IReadOnlyList<FilingPacketActivity> Activities,
    IReadOnlyList<FilingPacketChecklistItem> Checklist,
    FilingPacketStatement? Statement,
    IReadOnlyList<string> Notices) : IAuditSubjects
{
    public const int CurrentSchemaVersion = 1;

    /// <summary>
    /// The files on the case, its incident and the arrests it sends, listed and not included (roadmap 1.8, D25 and D26): all of them, each with whether this
    /// disclosure sends it. The files themselves go along in the packet's ZIP. Null in a packet stored before files were
    /// part of one, whose PDF reads as it did.
    /// </summary>
    public IReadOnlyList<FilingPacketAttachment>? Attachments { get; init; }

    /// <summary>
    /// The arrests whose own files, or narratives, the packet says it leaves out (roadmap 1.8, D26), as <see cref="Notices"/> and the statement
    /// name them, so an export's audit row can. Null when there are none.
    /// </summary>
    public IReadOnlyList<FilingPacketArrestFiles>? ArrestFiles { get; init; }

    /// <summary>
    /// The records this packet sends out, for the export's audit row (roadmap 1.4 PR 4c): the case, its incident, the
    /// defendant, the arrest, and each narrative in the packet. Set by the export, never stored with the packet nor
    /// returned to a client: a stored packet is the record of what was disclosed, and stays as it was sent.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<AuditSubject> ExportedRecords { get; init; } = [];

    IEnumerable<AuditSubject> IAuditSubjects.GetAuditSubjects() => ExportedRecords;

    private static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    /// <summary>
    /// What the packet's files are named: the case number, the filing, and the disclosure or "draft-preview", without an extension.
    /// An agency types its case numbers, and the name is a path inside the prosecutor's ZIP too, so only letters, digits, dots,
    /// hyphens and underscores are kept of it.
    /// </summary>
    public string FileNameStem()
    {
        var suffix = DisclosureNumber is { } n ? $"-disclosure-{n}" : "-draft-preview";
        return $"{InFileName(CaseNumber, "case")}-filing-{FilingNumber}{suffix}";
    }

    /// <summary>A number the agency typed, as part of a file's name; <paramref name="otherwise"/> when nothing of it can be kept.</summary>
    internal static string InFileName(string number, string otherwise)
    {
        var kept = number.Trim().Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_').Take(MaxNumberInFileName);
        var cleaned = string.Concat(kept).Trim('.', '_');
        return cleaned.Length == 0 ? otherwise : cleaned;
    }

    private const int MaxNumberInFileName = 100;

    public string Serialize() => JsonSerializer.Serialize(this, Json);

    public static FilingPacket Deserialize(string content)
        => JsonSerializer.Deserialize<FilingPacket>(content, Json)
           ?? throw new InvalidOperationException("The stored filing packet could not be read.");
}

/// <summary>The defendant, or a person listed on the report.</summary>
/// <param name="Role">"Defendant", or the involvement role with its number, e.g. "Victim 1".</param>
/// <param name="IsProtected">Victim contact details: for the prosecutor, not for release onward.</param>
/// <param name="IsJuvenile">Under the agency's adult criminal age on the offense date (17 in Texas): juvenile information, handled under its own rules.</param>
public sealed record FilingPacketPerson(
    string Role,
    string Name,
    string? DateOfBirth,
    string? Sex,
    string? Race,
    string? Height,
    string? Weight,
    string? DriversLicense,
    string? Identifiers,
    string? Address,
    string? Phone,
    bool IsProtected,
    bool IsJuvenile)
{
    /// <summary>What <see cref="Identifiers"/> ends with: the person's name record number, "MNI 1234".</summary>
    public const string NameRecordPrefix = "MNI ";

    /// <summary>
    /// The person's name record number, read from the end of <see cref="Identifiers"/>, where the builder always puts
    /// it; null for a person the packet could not find. A stored packet holds no other id for the people on the report,
    /// so this is how its export names them (roadmap 1.4 PR 4c).
    /// </summary>
    public long? NameRecordNumber()
    {
        if (Identifiers is not { Length: > 0 } identifiers)
            return null;
        var last = identifiers[(identifiers.LastIndexOf("; ", StringComparison.Ordinal) + 1)..].Trim();
        return last.StartsWith(NameRecordPrefix, StringComparison.Ordinal)
               && long.TryParse(last[NameRecordPrefix.Length..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
            ? number
            : null;
    }
}

/// <param name="ArrestingOfficer">The arrest's arresting officer of record; null when it names none.</param>
/// <param name="Numbers">The arrest's booking and state numbers that are recorded, each with its state's name for it, "Tracking number
/// (TRN)" (post-MVP item 5). Null in a packet stored before they existed.</param>
public sealed record FilingPacketArrest(
    string ArrestNumber, string ArrestedAt, string? Location, string? ArrestingOfficer, IReadOnlyList<FilingPacketNumber>? Numbers = null);

public sealed record FilingPacketNumber(string Label, string Value);

/// <param name="Stage">"As filed" or "As accepted".</param>
/// <param name="ArrestLines">What the filing's arrest says of the charge, a line for each it stands on (post-MVP item 5); null when it says
/// nothing more, and in a packet stored before this existed.</param>
public sealed record FilingPacketCharge(
    int Sequence, string Stage, string Offense, string? Statute, string? Level, string? DpsOffenseCode, int Counts,
    IReadOnlyList<string>? ArrestLines = null);

/// <param name="OccurredOn">When it occurred, or the start when an end was entered; null when not recorded.</param>
/// <param name="OccurredTo">When it ended, where an end was entered (post-MVP item 2).</param>
/// <param name="ReportedOn">When the agency was told, where it was entered (post-MVP item 2).</param>
public sealed record FilingPacketOffense(string? OccurredOn, string? Location, string Summary, string? OccurredTo = null, string? ReportedOn = null);

/// <param name="Role">"Reporting officer", "Investigator", "Filing officer".</param>
public sealed record FilingPacketOfficer(string Role, string Name);

/// <param name="ChangeNote">For a supplemental disclosure, "Changed since disclosure 1" when an earlier version was sent.</param>
/// <param name="Arrest">The arrest it is on (the owner's ruling of 26 December 2026); null for the report's, and in a packet stored before arrests' were sent.</param>
/// <param name="Id">The narrative; null in a packet stored before it was kept.</param>
public sealed record FilingPacketNarrative(
    long RecordNumber,
    string Title,
    string Author,
    string WrittenAt,
    string? LastChangedAt,
    string Content,
    string? ChangeNote,
    FilingPacketArrestRef? Arrest = null,
    Guid? Id = null);

/// <summary>The arrest that a narrative or a file of the packet is on.</summary>
public sealed record FilingPacketArrestRef(Guid Id, string Number);

public sealed record FilingPacketActivity(
    string PerformedAt,
    string Type,
    string PerformedBy,
    string Summary,
    string? Struck,
    string? ChangeNote);

/// <summary>
/// A file on the case, its incident or an arrest the packet sends, as the packet lists it (roadmap 1.8, D26). A stored packet holds every value, whoever sent
/// it; a copy for a reader the file is withheld from holds its reference, type, date and status only
/// (<c>FilingPacketFiles.ForReaderAsync</c>).
/// </summary>
/// <param name="OwnerType">"Incident", "Case" or "Arrest": the record it is on.</param>
/// <param name="Reference">"INC-A3" or "CASE-A1": the prefix keeps the incident's files apart from the case's own. An arrest's says which arrest: "26-000123 ARR-A1".</param>
/// <param name="Type">The agency's label for its type.</param>
/// <param name="Title">Its title; for a file withheld from the reader, why it is not said.</param>
/// <param name="Kind">What the file is, from its bytes ("PDF"); null when withheld.</param>
/// <param name="Size">Its size as printed ("2.4 MB"); null when withheld.</param>
/// <param name="Sha256">Its SHA-256, taken when it was added; null when withheld.</param>
/// <param name="Status">"New", "Changed since disclosure 1" or "Sent with disclosure 1".</param>
/// <param name="IsSent">This disclosure sends it: it is new, or changed since it was sent. Its file is in the packet's ZIP.</param>
/// <param name="FileName">What it is named in the ZIP ("INC-A3.pdf", "26-000123-ARR-A1.pdf"); null when withheld.</param>
/// <param name="IsWithheld">The reader of this copy may not see the file, or the agency no longer holds it.</param>
/// <param name="Arrest">The arrest it is on; null for the case's and the report's.</param>
public sealed record FilingPacketAttachment(
    Guid Id,
    string OwnerType,
    string Reference,
    string Type,
    string Title,
    string? Kind,
    string? Size,
    long? SizeBytes,
    string? Sha256,
    string? AddedBy,
    string AddedAt,
    string Status,
    bool IsSent,
    string? FileName,
    bool IsWithheld = false,
    FilingPacketArrestRef? Arrest = null)
{
    /// <summary>The row for a reader who may not see the file: <paramref name="why"/> in place of its title, and nothing else of it.</summary>
    public FilingPacketAttachment Without(string why) => this with
    {
        Title = why, Kind = null, Size = null, SizeBytes = null, Sha256 = null, AddedBy = null, FileName = null, IsWithheld = true,
    };
}

/// <summary>An arrest with files of its own (<paramref name="Count"/>), or narratives, which the packet does not send.</summary>
public sealed record FilingPacketArrestFiles(Guid ArrestId, string ArrestNumber, int Count, int Narratives = 0);

public sealed record FilingPacketChecklistItem(string Item, string Answer, string? Note);

/// <summary>The disclosure statement, as certified.</summary>
public sealed record FilingPacketStatement(string Text, string CertifiedBy, string CertifiedAt, string? Authority);
