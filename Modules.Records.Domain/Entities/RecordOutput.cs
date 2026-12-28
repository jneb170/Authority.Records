using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities;

/// <summary>
/// One print or export of police records: the output log (roadmap 1.7). A print or an export hands criminal
/// justice information out of the system, so each one is recorded before it is handed out, with who, when, what
/// and, for a print, the number printed on every page so a paper copy can be traced back to this row. Its event
/// writes the audit entry, as <see cref="CaseFilingExport"/> does for filing packets. Never changed or deleted by
/// the application.
/// </summary>
public sealed class RecordOutput : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The year the number belongs to, in the agency's time zone.</summary>
    public int Year { get; private set; }

    /// <summary>The number within the agency and year, from 1. Shown as <see cref="DisplayNumber"/>.</summary>
    public long Number { get; private set; }

    /// <summary>One of <see cref="RecordOutputs.Kinds"/>.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>One of <see cref="RecordOutputs.Outcomes"/>.</summary>
    public string Outcome { get; private set; } = string.Empty;

    /// <summary>
    /// One of <see cref="RecordOutputs.PrintTypes"/> or <see cref="RecordOutputs.ExportTypes"/>; for a release,
    /// <see cref="RecordOutputs.IncidentRelease"/> or one of <see cref="RecordOutputs.PublicReleaseTypes"/>; for a file
    /// downloaded as stored, <see cref="RecordOutputs.Attachment"/>.
    /// </summary>
    public string OutputType { get; private set; } = string.Empty;

    /// <summary>One of <see cref="RecordOutputs.Formats"/>.</summary>
    public string Format { get; private set; } = string.Empty;

    /// <summary>
    /// For a print, a release copy or a downloaded file: the record printed, released or whose file it is, e.g. "Incident".
    /// Null for a list export and a public release.
    /// </summary>
    public string? SubjectRecordType { get; private set; }

    /// <summary>The record's id; null as well for a print of several records, which <see cref="Subjects"/> names.</summary>
    public Guid? SubjectId { get; private set; }
    public long? SubjectRecordNumber { get; private set; }

    /// <summary>For a print: the section codes printed, comma-separated, e.g. "front,persons,narratives".</summary>
    public string? Sections { get; private set; }

    /// <summary>Who the copy was prepared for, when the user named someone (e.g. "Harris County DA").</summary>
    public string? Recipient { get; private set; }

    /// <summary>
    /// For a sealed record printed under an inspection order (<see cref="RecordOutputs.InspectionCopy"/>): the line of the order whose record was printed.
    /// The row's subject is the order; the line is read by the order's own page, which only a custodian of records opens. Null for every other output.
    /// </summary>
    public Guid? InspectionLineId { get; private set; }

    /// <summary>Says which line of the inspection order this print is of. Only for such a print, and once.</summary>
    public void OfInspectionLine(Guid lineId)
    {
        if (OutputType != RecordOutputs.InspectionCopy || InspectionLineId is not null || lineId == Guid.Empty)
            throw new InvalidOperationException("Only a print under an inspection order names the order's line, once.");
        InspectionLineId = lineId;
    }

    /// <summary>
    /// For an export: the list's filter in words, built by the application; for a public release, which output it is (the
    /// blotter's date, or the table and its period); for a downloaded file, its reference and kind ("INC-A3, Image").
    /// Never an identifier.
    /// </summary>
    public string? FilterDescription { get; private set; }

    /// <summary>
    /// For an export: the rows in the file, or for a refused export the rows the filter matched. For a print of several records
    /// (<see cref="PrintOfSeveral"/>): how many.
    /// </summary>
    public int? RowCount { get; private set; }

    /// <summary>For an export: rows matched but left out of the file (juvenile rows).</summary>
    public int? WithheldCount { get; private set; }

    public Guid ByUserId { get; private set; }
    public DateTime AtUtc { get; private set; }

    private readonly List<RecordOutputSubject> _subjects = [];

    /// <summary>
    /// The records a print of several covers (<see cref="PrintOfSeveral"/>), so each is found from the record: the items or
    /// locations labelled, the custody events a receipt was printed for. Empty for every other output, whose one record is
    /// <see cref="SubjectId"/>.
    /// </summary>
    public IReadOnlyCollection<RecordOutputSubject> Subjects => _subjects;

    public string DisplayNumber => RecordOutputs.FormatNumber(Year, Number);

    private RecordOutput() { } // EF Core materialization: must not raise events.

    private RecordOutput(
        Guid jurisdictionId, Guid agencyId, int year, long number, string kind, string outcome, string outputType,
        string format, Guid byUserId, DateTime atUtc)
    {
        if (jurisdictionId == Guid.Empty) throw new ArgumentException("An output belongs to a jurisdiction.", nameof(jurisdictionId));
        if (agencyId == Guid.Empty) throw new ArgumentException("An output belongs to an agency.", nameof(agencyId));
        if (number < 1) throw new ArgumentOutOfRangeException(nameof(number), "Output numbers start at 1.");
        if (year is < 2000 or > 9999) throw new ArgumentOutOfRangeException(nameof(year));
        if (!RecordOutputs.Formats.Contains(format)) throw new ArgumentException($"Unknown output format '{format}'.", nameof(format));

        Id = Guid.NewGuid();
        JurisdictionId = jurisdictionId;
        AgencyId = agencyId;
        Year = year;
        Number = number;
        Kind = kind;
        Outcome = outcome;
        OutputType = outputType;
        Format = format;
        ByUserId = byUserId;
        AtUtc = atUtc;
    }

    /// <summary>Records a print of one record.</summary>
    /// <param name="subjectRecordType">The record printed, e.g. "Incident".</param>
    /// <param name="sections">The section codes printed; empty for a print without sections (the name print, a citation form).</param>
    /// <param name="prepared">True when the audit row that records the request confirms it (<see cref="RecordOutputs.Prepared"/>).</param>
    public static RecordOutput Print(
        Guid jurisdictionId, Guid agencyId, int year, long number, string outputType, string format,
        string subjectRecordType, Guid subjectId, long? subjectRecordNumber, IReadOnlyCollection<string> sections,
        string? recipient, Guid byUserId, DateTime atUtc, bool prepared = false)
    {
        if (!RecordOutputs.PrintTypes.Contains(outputType))
            throw new ArgumentException($"'{outputType}' is not a print.", nameof(outputType));
        if (format == RecordOutputs.File)
            throw new ArgumentException("A print is not a file handed out as stored.", nameof(format));
        if (string.IsNullOrWhiteSpace(subjectRecordType) || subjectRecordType.Length > RecordOutputs.SubjectRecordTypeMaxLength)
            throw new ArgumentException("A print names the type of record printed.", nameof(subjectRecordType));
        if (subjectId == Guid.Empty)
            throw new ArgumentException("A print names the record printed.", nameof(subjectId));
        ArgumentNullException.ThrowIfNull(sections);

        var joined = sections.Count == 0 ? null : string.Join(",", sections);
        if (joined is { Length: > RecordOutputs.SectionsMaxLength })
            throw new ArgumentException("Too many sections.", nameof(sections));

        var trimmedRecipient = string.IsNullOrWhiteSpace(recipient) ? null : recipient.Trim();
        if (trimmedRecipient is { Length: > RecordOutputs.RecipientMaxLength })
            throw new ArgumentException($"The recipient is at most {RecordOutputs.RecipientMaxLength} characters.", nameof(recipient));

        var output = new RecordOutput(jurisdictionId, agencyId, year, number, RecordOutputs.Print,
            prepared ? RecordOutputs.Prepared : RecordOutputs.Completed, outputType, format, byUserId, atUtc)
        {
            SubjectRecordType = subjectRecordType,
            SubjectId = subjectId,
            SubjectRecordNumber = subjectRecordNumber,
            Sections = joined,
            Recipient = trimmedRecipient,
        };
        output.Raise();
        return output;
    }

    /// <summary>
    /// Records one print of several records at once (roadmap 1.11, D20 and D7): the labels of a batch of evidence items or storage
    /// locations, or the receipt of a hand-off. One output and one number for the whole print, however many records it covers;
    /// <paramref name="covers"/> names each, in <see cref="Subjects"/>.
    /// </summary>
    /// <param name="subjectRecordType">What was printed, e.g. "EvidenceItem".</param>
    /// <param name="subjectIds">The records printed. When there is one, it is <see cref="SubjectId"/> as well, so its own history shows the print.</param>
    /// <param name="covers">The rows to find the print by: the records printed themselves, or for a receipt the custody events it is for.</param>
    /// <param name="prepared">True when the audit row that records the request confirms it (<see cref="RecordOutputs.Prepared"/>).</param>
    public static RecordOutput PrintOfSeveral(
        Guid jurisdictionId, Guid agencyId, int year, long number, string outputType, string format,
        string subjectRecordType, IReadOnlyCollection<Guid> subjectIds, IReadOnlyCollection<(string RecordType, Guid RecordId)> covers,
        Guid byUserId, DateTime atUtc, bool prepared = false)
    {
        if (!RecordOutputs.SeveralPrintTypes.Contains(outputType))
            throw new ArgumentException($"'{outputType}' is not a print of several records.", nameof(outputType));
        if (format == RecordOutputs.File)
            throw new ArgumentException("A print is not a file handed out as stored.", nameof(format));
        if (string.IsNullOrWhiteSpace(subjectRecordType) || subjectRecordType.Length > RecordOutputs.SubjectRecordTypeMaxLength)
            throw new ArgumentException("A print names the type of record printed.", nameof(subjectRecordType));
        CheckNamed(subjectIds, id => id, nameof(subjectIds));
        CheckNamed(covers, c => c.RecordId, nameof(covers));

        var output = new RecordOutput(jurisdictionId, agencyId, year, number, RecordOutputs.Print,
            prepared ? RecordOutputs.Prepared : RecordOutputs.Completed, outputType, format, byUserId, atUtc)
        {
            SubjectRecordType = subjectRecordType,
            SubjectId = subjectIds.Count == 1 ? subjectIds.Single() : null,
            RowCount = subjectIds.Count,
        };
        output._subjects.AddRange(covers.Select(c => new RecordOutputSubject(output, c.RecordType, c.RecordId)));
        output.Raise();
        return output;
    }

    private static void CheckNamed<T>(IReadOnlyCollection<T> records, Func<T, Guid> idOf, string parameter)
    {
        ArgumentNullException.ThrowIfNull(records, parameter);
        if (records.Count is 0 or > RecordOutputs.MaxSubjects)
            throw new ArgumentException($"A print of several records names 1 to {RecordOutputs.MaxSubjects} of them.", parameter);
        if (records.Any(r => idOf(r) == Guid.Empty) || records.Distinct().Count() != records.Count)
            throw new ArgumentException("A print of several records names each of them once.", parameter);
    }

    /// <summary>
    /// Records a public release copy of one record (roadmap 1.19): the record released, the request it answers as the
    /// recipient (never the requester's name), and how many elements were included and withheld.
    /// </summary>
    /// <param name="prepared">True when the audit row that records the request confirms it (<see cref="RecordOutputs.Prepared"/>).</param>
    public static RecordOutput Release(
        Guid jurisdictionId, Guid agencyId, int year, long number, string subjectRecordType, Guid subjectId,
        long? subjectRecordNumber, IReadOnlyCollection<string> sections, string requestNumber, int included, int withheld,
        Guid byUserId, DateTime atUtc, bool prepared = false)
    {
        // Incident reports are the only records released so far (1.19, D22); another type gets its own output type.
        if (subjectRecordType != "Incident")
            throw new ArgumentException("Only incident reports are released.", nameof(subjectRecordType));
        if (subjectId == Guid.Empty)
            throw new ArgumentException("A release names the record released.", nameof(subjectId));
        if (string.IsNullOrWhiteSpace(requestNumber))
            throw new ArgumentException("A release names the request it answers.", nameof(requestNumber));
        if (included < 0) throw new ArgumentOutOfRangeException(nameof(included));
        if (withheld < 0) throw new ArgumentOutOfRangeException(nameof(withheld));
        ArgumentNullException.ThrowIfNull(sections);
        var joined = sections.Count == 0 ? null : string.Join(",", sections);
        if (joined is { Length: > RecordOutputs.SectionsMaxLength })
            throw new ArgumentException("Too many sections.", nameof(sections));

        var output = new RecordOutput(jurisdictionId, agencyId, year, number, RecordOutputs.Release,
            prepared ? RecordOutputs.Prepared : RecordOutputs.Completed, RecordOutputs.IncidentRelease, RecordOutputs.Pdf, byUserId, atUtc)
        {
            SubjectRecordType = subjectRecordType,
            SubjectId = subjectId,
            SubjectRecordNumber = subjectRecordNumber,
            Sections = joined,
            Recipient = $"Request {requestNumber.Trim()}",
            RowCount = included,
            WithheldCount = withheld,
        };
        output.Raise();
        return output;
    }

    /// <summary>
    /// Records an output issued for the public with no subject record and no records request (roadmap 1.21, D40): the media
    /// blotter or a table of public statistics. <paramref name="description"/> says which, in words the application builds
    /// (the date, or the table and its period), never an identifier; <paramref name="rowCount"/> is the blotter's rows or the
    /// table's figures. What was left out for the preparer is not counted here: it is counted only in the prepared output.
    /// <see cref="Release"/> stays the release copy of one incident.
    /// </summary>
    /// <param name="prepared">True when the audit row that records the request confirms it (<see cref="RecordOutputs.Prepared"/>).</param>
    public static RecordOutput PublicRelease(
        Guid jurisdictionId, Guid agencyId, int year, long number, string outputType, string description, int rowCount,
        Guid byUserId, DateTime atUtc, bool prepared = false)
    {
        if (!RecordOutputs.PublicReleaseTypes.Contains(outputType))
            throw new ArgumentException($"'{outputType}' is not an output issued for the public.", nameof(outputType));
        if (rowCount < 0) throw new ArgumentOutOfRangeException(nameof(rowCount));
        if (string.IsNullOrWhiteSpace(description))
            throw new ArgumentException("A public release says what it is.", nameof(description));

        var trimmed = description.Trim();
        if (trimmed.Length > RecordOutputs.FilterDescriptionMaxLength)
            trimmed = trimmed[..(RecordOutputs.FilterDescriptionMaxLength - 1)] + "…";

        var output = new RecordOutput(jurisdictionId, agencyId, year, number, RecordOutputs.Release,
            prepared ? RecordOutputs.Prepared : RecordOutputs.Completed, outputType, RecordOutputs.Pdf, byUserId, atUtc)
        {
            FilterDescription = trimmed,
            RowCount = rowCount,
        };
        output.Raise();
        return output;
    }

    /// <summary>
    /// Records a file kept on a record handed to the user as it was stored (roadmap 1.8, D23): an <see cref="RecordOutputs.Export"/>
    /// of output type <see cref="RecordOutputs.Attachment"/> in the <see cref="RecordOutputs.File"/> format, whose subject is the
    /// record the file is on, numbered as a print is. <paramref name="description"/> names the file by its reference and kind,
    /// never by its title or original name (typed text, where a protected name is most likely written).
    /// </summary>
    /// <param name="subjectRecordType">The record the file is on: "Incident", "Arrest", "Citation" or "Case".</param>
    /// <param name="subjectRecordNumber">Its record number; a case's is its incident's, as the case print's.</param>
    /// <param name="prepared">True when the audit row that records the request confirms it (<see cref="RecordOutputs.Prepared"/>).</param>
    public static RecordOutput Download(
        Guid jurisdictionId, Guid agencyId, int year, long number, string subjectRecordType, Guid subjectId,
        long? subjectRecordNumber, string description, Guid byUserId, DateTime atUtc, bool prepared = false)
    {
        if (string.IsNullOrWhiteSpace(subjectRecordType) || subjectRecordType.Length > RecordOutputs.SubjectRecordTypeMaxLength)
            throw new ArgumentException("A download names the type of record the file is on.", nameof(subjectRecordType));
        if (subjectId == Guid.Empty)
            throw new ArgumentException("A download names the record the file is on.", nameof(subjectId));
        if (string.IsNullOrWhiteSpace(description))
            throw new ArgumentException("A download says which file it is.", nameof(description));
        var trimmed = description.Trim();
        if (trimmed.Length > RecordOutputs.FilterDescriptionMaxLength)
            throw new ArgumentException($"The description is at most {RecordOutputs.FilterDescriptionMaxLength} characters.", nameof(description));

        var output = new RecordOutput(jurisdictionId, agencyId, year, number, RecordOutputs.Export,
            prepared ? RecordOutputs.Prepared : RecordOutputs.Completed, RecordOutputs.Attachment, RecordOutputs.File, byUserId, atUtc)
        {
            SubjectRecordType = subjectRecordType,
            SubjectId = subjectId,
            SubjectRecordNumber = subjectRecordNumber,
            FilterDescription = trimmed,
            RowCount = 1,
            WithheldCount = 0,
        };
        output.Raise();
        return output;
    }

    /// <summary>Records an export of a list that was handed to the user.</summary>
    /// <param name="prepared">True when the audit row that records the request confirms it (<see cref="RecordOutputs.Prepared"/>).</param>
    public static RecordOutput Export(
        Guid jurisdictionId, Guid agencyId, int year, long number, string outputType, string format,
        string filterDescription, int rowCount, int withheldCount, Guid byUserId, DateTime atUtc, bool prepared = false)
        => NewExport(jurisdictionId, agencyId, year, number, prepared ? RecordOutputs.Prepared : RecordOutputs.Completed,
            outputType, format, filterDescription, rowCount, withheldCount, byUserId, atUtc);

    /// <summary>Records an export that was asked for and refused; <paramref name="matchedCount"/> is what the filter matched.</summary>
    public static RecordOutput RefusedExport(
        Guid jurisdictionId, Guid agencyId, int year, long number, string outputType, string format,
        string filterDescription, int matchedCount, Guid byUserId, DateTime atUtc)
        => NewExport(jurisdictionId, agencyId, year, number, RecordOutputs.Refused, outputType, format,
            filterDescription, matchedCount, withheldCount: 0, byUserId, atUtc);

    private static RecordOutput NewExport(
        Guid jurisdictionId, Guid agencyId, int year, long number, string outcome, string outputType, string format,
        string filterDescription, int rowCount, int withheldCount, Guid byUserId, DateTime atUtc)
    {
        if (!RecordOutputs.ExportTypes.Contains(outputType))
            throw new ArgumentException($"'{outputType}' is not an export.", nameof(outputType));
        if (format == RecordOutputs.File)
            throw new ArgumentException("A list export is not a file handed out as stored.", nameof(format));
        if (rowCount < 0) throw new ArgumentOutOfRangeException(nameof(rowCount));
        if (withheldCount < 0) throw new ArgumentOutOfRangeException(nameof(withheldCount));
        ArgumentNullException.ThrowIfNull(filterDescription);

        var description = filterDescription.Trim();
        if (description.Length > RecordOutputs.FilterDescriptionMaxLength)
            description = description[..(RecordOutputs.FilterDescriptionMaxLength - 1)] + "…";

        var output = new RecordOutput(jurisdictionId, agencyId, year, number, RecordOutputs.Export, outcome,
            outputType, format, byUserId, atUtc)
        {
            FilterDescription = description,
            RowCount = rowCount,
            WithheldCount = withheldCount,
        };
        output.Raise();
        return output;
    }

    /// <summary>
    /// Marks a <see cref="RecordOutputs.Prepared"/> output as handed over, in the same save as the access row that
    /// records the request (roadmap 1.4). Raises no event: that row is the record of it. Any other outcome is kept.
    /// </summary>
    public void ConfirmHandedOver()
    {
        if (Outcome == RecordOutputs.Prepared)
            Outcome = RecordOutputs.Completed;
    }

    private void Raise() => AddDomainEvent(new RecordOutputRecordedDomainEvent(
        Id, Year, Number, Kind, Outcome, OutputType, Format, SubjectRecordType, SubjectId, SubjectRecordNumber,
        Sections, Recipient, FilterDescription, RowCount, WithheldCount, ByUserId));
}

/// <summary>
/// One record a print of several covers (<see cref="RecordOutput.PrintOfSeveral"/>, roadmap 1.11): an evidence item or a storage
/// location whose label was printed, or the custody event a receipt was printed for, so the receipt's output number is found from the
/// hand-off (owner, 9 December 2026: the event itself carries none). Inserted with its output and never changed or deleted by the
/// application. That a storage location's label was printed is also what fixes the location's code.
/// </summary>
public sealed class RecordOutputSubject : IMultiTenant, IAgencyOwned
{
    public const string EvidenceItem = "EvidenceItem";
    public const string EvidenceLocation = "EvidenceLocation";
    public const string EvidenceCustodyEvent = "EvidenceCustodyEvent";

    public static readonly IReadOnlyList<string> RecordTypes = [EvidenceItem, EvidenceLocation, EvidenceCustodyEvent];

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid RecordOutputId { get; private set; }

    /// <summary>One of <see cref="RecordTypes"/>.</summary>
    public string RecordType { get; private set; } = string.Empty;
    public Guid RecordId { get; private set; }

    private RecordOutputSubject() { } // EF Core materialization

    internal RecordOutputSubject(RecordOutput output, string recordType, Guid recordId)
    {
        if (!RecordTypes.Contains(recordType))
            throw new ArgumentException($"'{recordType}' is not a record a print of several names.", nameof(recordType));
        Id = Guid.NewGuid();
        JurisdictionId = output.JurisdictionId;
        AgencyId = output.AgencyId;
        RecordOutputId = output.Id;
        RecordType = recordType;
        RecordId = recordId;
    }
}
