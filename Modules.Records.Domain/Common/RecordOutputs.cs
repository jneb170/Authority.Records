namespace Modules.Records.Domain.Common;

/// <summary>
/// The vocabulary of the output log (roadmap 1.7, <c>Documents/specs/1.7-prints-and-export.md</c>): what was
/// printed or exported, in what format, and how it ended. Each value is stored as written, so a log row reads the
/// same after the code changes.
/// </summary>
public static class RecordOutputs
{
    // ---- Kind ----

    /// <summary>One record, printed or opened for printing.</summary>
    public const string Print = "Print";

    /// <summary>A list, or a report's result (roadmap 1.21), exported as a file: a CSV, or a PDF of many records or figures.</summary>
    public const string Export = "Export";

    /// <summary>
    /// A public release: a copy of a record issued under a records request (roadmap 1.19), or an output issued for the public
    /// with no request and no one record, the media blotter and public statistics (roadmap 1.21, D40).
    /// </summary>
    public const string Release = "Release";

    /// <summary>The release copy of an incident report (1.19).</summary>
    public const string IncidentRelease = "IncidentRelease";

    /// <summary>The media blotter (roadmap 1.21, D38): one day's reportable incidents and arrests, as the public may read them.</summary>
    public const string MediaBlotter = "MediaBlotter";

    /// <summary>A table of public statistics (roadmap 1.21, D41): figures for a complete calendar period, under the small-number rules.</summary>
    public const string PublicStatistics = "PublicStatistics";

    /// <summary>The releases with no subject record and no request (D40): what <see cref="Entities.RecordOutput.PublicRelease"/> logs.</summary>
    public static readonly IReadOnlyList<string> PublicReleaseTypes = [MediaBlotter, PublicStatistics];

    public static readonly IReadOnlyList<string> Kinds = [Print, Export, Release];

    // ---- Outcome ----

    /// <summary>The output was handed to the user.</summary>
    public const string Completed = "Completed";

    /// <summary>
    /// The output was made and is being handed to the user. It becomes <see cref="Completed"/> in the same transaction as
    /// the access row that records the request (roadmap 1.4), so an output whose audit row could not be written, or
    /// whose request failed after it was saved, stays Prepared: it was not handed over.
    /// </summary>
    public const string Prepared = "Prepared";

    /// <summary>The output was asked for and refused (an export over the agency's row cap). Nothing was handed out.</summary>
    public const string Refused = "Refused";

    public static readonly IReadOnlyList<string> Outcomes = [Completed, Prepared, Refused];

    // ---- Output types: prints ----

    public const string IncidentReport = "IncidentReport";
    public const string ArrestReport = "ArrestReport";
    public const string CaseReport = "CaseReport";
    /// <summary>The probable cause affidavit of an arrest, printed to be signed (post-MVP item 12, PR 2). Each print keeps its PDF.</summary>
    public const string ProbableCauseAffidavit = "ProbableCauseAffidavit";
    /// <summary>The name record print: a PDF since classic retirement B10, a browser-printed page before it.</summary>
    public const string NamePrint = "NamePrint";
    /// <summary>A state citation form handed to the defendant (today the Texas Uniform Traffic Citation).</summary>
    public const string CitationForm = "CitationForm";

    /// <summary>Barcode labels for evidence items (roadmap 1.11, D20): one label an item, one print for all of them.</summary>
    public const string EvidenceLabels = "EvidenceLabels";
    /// <summary>Barcode labels for evidence storage locations (roadmap 1.11, D10 and D20).</summary>
    public const string EvidenceLocationLabels = "EvidenceLocationLabels";
    /// <summary>The receipt signed when evidence is handed over (roadmap 1.11, D7).</summary>
    public const string EvidenceReceipt = "EvidenceReceipt";
    /// <summary>One evidence item's chain of custody for court, checked against the audit trail as it is printed (roadmap 1.11, D21).</summary>
    public const string EvidenceChain = "EvidenceChain";
    /// <summary>The record of one evidence disposition request: what was asked for, decided and carried out (roadmap 1.11, D14).</summary>
    public const string EvidenceDisposition = "EvidenceDisposition";
    /// <summary>What a completed audit or inventory of evidence found that the system does not say (roadmap 1.11, D19).</summary>
    public const string EvidenceDiscrepancies = "EvidenceDiscrepancies";
    /// <summary>
    /// The records a court order removes, printed for the court before they are deleted (roadmap 1.20 PR 4, D14). Its subject
    /// is the order, never a record: the output log outlives both (D21).
    /// </summary>
    public const string CourtOrderReturnPackage = "CourtOrderReturnPackage";

    /// <summary>
    /// A letter to the court about an order (roadmap 1.20 PR 10a, D10). Its subject is the order, and which letter it was is not in the log: it would say what
    /// the order did.
    /// </summary>
    public const string CourtOrderLetter = "CourtOrderLetter";

    /// <summary>The certificate of what carrying out an order did and did not reach (D27). Its subject is the order.</summary>
    public const string CourtOrderCertificate = "CourtOrderCertificate";

    /// <summary>
    /// What was sent to other systems and what was held back (roadmap 1G.0, D33). Its subject is the agency: the log tells neither how
    /// many lines were printed nor which were asked for, since either can say that a court order is on a record.
    /// </summary>
    public const string InterfaceLedger = "InterfaceLedger";

    /// <summary>The log of state and national lookups (roadmap 1G.1, D18): who asked, when and why. Its subject is the agency.</summary>
    public const string LookupLog = "LookupLog";

    /// <summary>
    /// A letter to the requester of a public records request, made final (roadmap 3.4). Its subject is the request, never a
    /// report: the letter names none.
    /// </summary>
    public const string ReleaseLetter = "ReleaseLetter";

    /// <summary>
    /// A sealed record printed for the person an inspection order names (roadmap 1.20 PR 7c, D19). Its subject is the order, never the record, as a return
    /// package's is: the output log outlives the seal, and a row that named the record would say for good that it was once sealed. Which of the order's
    /// lines was printed, and for whom, is on the order (<see cref="Entities.CourtOrderInspectionPrint"/>).
    /// </summary>
    public const string InspectionCopy = "InspectionCopy";

    public static readonly IReadOnlyList<string> PrintTypes =
    [
        IncidentReport, ArrestReport, CaseReport, NamePrint, CitationForm, EvidenceLabels, EvidenceLocationLabels, EvidenceReceipt,
        EvidenceChain, EvidenceDisposition, EvidenceDiscrepancies, CourtOrderReturnPackage, InterfaceLedger, ReleaseLetter,
        ProbableCauseAffidavit, InspectionCopy, CourtOrderLetter, CourtOrderCertificate, LookupLog,
    ];

    /// <summary>The prints of several records at once, which name each in <see cref="Entities.RecordOutputSubject"/> rows: what <see cref="Entities.RecordOutput.PrintOfSeveral"/> logs.</summary>
    public static readonly IReadOnlyList<string> SeveralPrintTypes = [EvidenceLabels, EvidenceLocationLabels, EvidenceReceipt];

    // ---- Output types: exports ----

    public const string IncidentList = "IncidentList";
    public const string ArrestList = "ArrestList";
    public const string CitationList = "CitationList";
    public const string NameList = "NameList";
    public const string LocationList = "LocationList";
    public const string CaseList = "CaseList";
    /// <summary>The evidence list (roadmap 1.11): one row an item, in the columns of the list's page.</summary>
    public const string EvidenceList = "EvidenceList";
    /// <summary>The field contact list (roadmap 1.17): one row a contact, naming one person on it.</summary>
    public const string FieldContactList = "FieldContactList";

    /// <summary>
    /// A report's result (roadmap 1.21, D32): a standard or custom report's figures as a PDF or CSV. An aggregate file,
    /// which names no record.
    /// </summary>
    public const string ReportResult = "ReportResult";

    /// <summary>
    /// A custom report's list of records (roadmap 1.28, D12, D32): its row-level output as a PDF or CSV, a file of records
    /// in bulk, which names every record it holds and withholds a juvenile's rows.
    /// </summary>
    public const string ReportRecords = "ReportRecords";

    /// <summary>The daily activity report (roadmap 1.21, D15, D32): one day's or one shift's records, as a PDF or CSV.</summary>
    public const string DailyActivity = "DailyActivity";

    /// <summary>
    /// A month's payments on public records requests, for the finance office (roadmap 3.4): one row an entry, naming the
    /// request and never the requester or who paid.
    /// </summary>
    public const string ReleasePaymentList = "ReleasePaymentList";

    /// <summary>The log of state and national lookups as a file (roadmap 1G.1, D18): one row a lookup.</summary>
    public const string LookupLogList = "LookupLogList";

    public static readonly IReadOnlyList<string> ExportTypes =
    [
        IncidentList, ArrestList, CitationList, NameList, LocationList, CaseList, EvidenceList, FieldContactList, ReportResult, ReportRecords,
        DailyActivity, ReleasePaymentList, LookupLogList,
    ];

    // ---- Output types: files handed out ----

    /// <summary>
    /// A file kept on a record, downloaded as it was stored (roadmap 1.8, D23): an <see cref="Export"/> of its record, in the
    /// <see cref="File"/> format, logged only by <see cref="Entities.RecordOutput.Download"/>.
    /// </summary>
    public const string Attachment = "Attachment";

    // ---- Formats ----

    public const string Pdf = "Pdf";
    /// <summary>An HTML page the browser printed: the name print before classic retirement B10, kept for the rows logged then.</summary>
    public const string BrowserPrint = "BrowserPrint";
    public const string Csv = "Csv";

    /// <summary>A file handed out as it was stored, byte for byte (roadmap 1.8, D23): an attachment's download.</summary>
    public const string File = "File";

    public static readonly IReadOnlyList<string> Formats = [Pdf, BrowserPrint, Csv, File];

    // ---- Limits ----

    public const int RecipientMaxLength = 120;
    public const int FilterDescriptionMaxLength = 300;
    public const int SectionsMaxLength = 200;
    public const int SubjectRecordTypeMaxLength = 40;

    /// <summary>The most records one print of several covers: a batch of custody acts' limit (roadmap 1.11, D9).</summary>
    public const int MaxSubjects = 200;

    /// <summary>The counter key the output numbers are drawn from, per agency and year.</summary>
    public const string SequenceKey = "RecordOutput";

    /// <summary>The number printed on the paper and shown in the log, e.g. <c>P-2026-000045</c>.</summary>
    public static string FormatNumber(int year, long number) => $"P-{year:D4}-{number:D6}";

    /// <summary>How the log and the audit entry name an output type, e.g. "Incident report", "Name list".</summary>
    public static string Label(string outputType) => outputType switch
    {
        IncidentReport => "Incident report",
        IncidentRelease => "Incident release copy",
        MediaBlotter => "Media blotter",
        PublicStatistics => "Public statistics",
        ArrestReport => "Arrest report",
        ProbableCauseAffidavit => "Arrest affidavit",
        CaseReport => "Case report",
        NamePrint => "Name record print",
        CitationForm => "Citation form",
        EvidenceLabels => "Evidence labels",
        EvidenceLocationLabels => "Storage location labels",
        EvidenceReceipt => "Evidence hand-off receipt",
        EvidenceChain => "Evidence chain of custody",
        EvidenceDisposition => "Evidence disposition record",
        EvidenceDiscrepancies => "Evidence discrepancy report",
        CourtOrderReturnPackage => "Court order return package",
        CourtOrderLetter => "Letter to a court about its order",
        CourtOrderCertificate => "Court order certificate",
        InterfaceLedger => "List of what was sent to other systems",
        ReleaseLetter => "Letter to a requester",
        InspectionCopy => "Sealed record printed under an inspection order",
        IncidentList => "Incident list",
        ArrestList => "Arrest list",
        CitationList => "Citation list",
        NameList => "Name list",
        LocationList => "Location list",
        CaseList => "Case list",
        EvidenceList => "Evidence list",
        FieldContactList => "Field contact list",
        ReportResult => "Report result",
        ReportRecords => "Report list of records",
        DailyActivity => "Daily activity report",
        ReleasePaymentList => "Records request payments",
        LookupLog => "Log of state and national lookups",
        LookupLogList => "List of state and national lookups",
        Attachment => "Attachment",
        _ => outputType,
    };

    /// <summary>The format as the audit message names it.</summary>
    public static string FormatLabel(string format) => format switch
    {
        Pdf => "PDF",
        BrowserPrint => "browser print",
        Csv => "CSV",
        File => "file as stored",
        _ => format,
    };
}
