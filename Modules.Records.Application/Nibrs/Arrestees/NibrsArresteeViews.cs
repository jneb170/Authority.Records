using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Application.Nibrs.Arrestees;

/// <summary>
/// One Arrestee Segment as the incident's NIBRS view shows it. A reader who may not open every
/// record of the apprehension (<see cref="Permissions.ArrestRead"/>, <see cref="Permissions.CitationRead"/>)
/// sees only the sequence number and indicator: <see cref="CanOpen"/> is false and the rest is null
/// (specification, "What each view shows to whom").
/// </summary>
/// <param name="MultipleArresteeIndicator">DE 44: C, M or N.</param>
/// <param name="Records">Every record of the apprehension, the primary first.</param>
public sealed record IncidentArresteeDto(
    int SequenceNumber,
    string SequenceLabel,
    string MultipleArresteeIndicator,
    bool CanOpen,
    NibrsArrestSourceKind? Kind,
    Guid? RecordId,
    string? TransactionNumber,
    DateOnly? ArrestDate,
    string? TypeOfArrest,
    NibrsArresteeDetails? Details,
    IReadOnlyList<NibrsArrestRecordDto>? Records)
{
    public string Label => CanOpen ? $"Arrestee {SequenceLabel}" : $"Arrestee {SequenceLabel}: a record you cannot open";

    /// <summary>DE 44's meaning ("Count Arrestee"), shown whether or not the reader may open the records.</summary>
    public string? MultipleArresteeMeaning => NibrsCodes.MultipleArresteeSegments.MeaningOf(MultipleArresteeIndicator);

    /// <summary>DE 43's meaning ("Summoned/Cited ..."); null with <see cref="TypeOfArrest"/>, so for a reader who may not open the records.</summary>
    public string? TypeOfArrestMeaning => NibrsCodes.TypeOfArrest.MeaningOf(TypeOfArrest);

    /// <summary>DE 45 as "120 Robbery", Group B offenses included; null with the details, so for a reader who may not open the records.</summary>
    public string? ArrestOffenseLabel =>
        Details?.ArrestOffenseCode is { } code ? (NibrsOffenses.Find(code) is { } offense ? $"{offense.Code} {offense.Name}" : code) : null;
}

/// <summary>An arrest or citation in an apprehension, as a link the reader can follow.</summary>
/// <param name="RecordNumber">The record's number in its own index, which its page is addressed by.</param>
/// <param name="IsPrimary">
/// This record supplies DE 41 to 52; null when the reader may not open every record of the
/// apprehension, since "not the primary" would say a record they cannot open supplies them.
/// </param>
public sealed record NibrsArrestRecordDto(NibrsArrestSourceKind Kind, Guid Id, string Number, bool IsReportable, bool? IsPrimary, long RecordNumber);

/// <summary>
/// A linked incident as an arrest's or citation's NIBRS view shows it. The incident's id and
/// number are shown only to a reader with <see cref="Permissions.IncidentRead"/>; DE 40 and DE 44
/// are shown either way, as they describe this record's report.
/// </summary>
/// <param name="ReportAsArrestee">The link's flag: this record is reported as the incident's arrestee.</param>
/// <param name="ReportsGroupA">The incident reports a Group A offense, so it can take the arrestee.</param>
/// <param name="SequenceLabel">DE 40 on that incident, when this record is its arrestee.</param>
/// <param name="MultipleArresteeIndicator">DE 44 on that incident, when this record is its arrestee.</param>
/// <param name="IncidentRecordNumber">The number the incident's page is addressed by; shown with its id and number.</param>
public sealed record NibrsLinkedIncidentDto(
    bool CanOpen,
    Guid? IncidentId,
    string? IncidentNum,
    bool ReportAsArrestee,
    bool ReportsGroupA,
    string? SequenceLabel,
    string? MultipleArresteeIndicator,
    long? IncidentRecordNumber = null);

/// <summary>An arrest's or citation's NIBRS report (roadmap 1.2): its fields, suggestions, apprehension, how it is reported, and the findings.</summary>
/// <param name="Suggestions">What the record suggests for blank fields (DE 43 from the arrest type, DE 45 candidates, descriptors).</param>
/// <param name="ReportKind">How the apprehension is reported now.</param>
/// <param name="OnceReportedKind">For a record not reported yet, how it will be once opened or issued.</param>
/// <param name="NotReportedReason">Why it is not reported, when it is not.</param>
/// <param name="TransactionNumber">DE 41, derived from the primary record's number; null when the reader may not open every record of the apprehension.</param>
/// <param name="ArrestDate">DE 42, the primary record's date in its own zone; null likewise.</param>
/// <param name="IsPrimary">This record supplies DE 41 to 52; null likewise.</param>
/// <param name="ReportStatus">The apprehension's Group B report status, recomputed live with its current fingerprint (roadmap 1.2, section 5); null likewise, and for an apprehension with no Group B report.</param>
public sealed record NibrsArrestReportDto(
    NibrsArrestSourceKind Kind,
    Guid RecordId,
    NibrsArresteeDetails Details,
    NibrsArresteeSource Suggestions,
    NibrsArrestReportKind ReportKind,
    NibrsArrestReportKind? OnceReportedKind,
    string? NotReportedReason,
    string? TransactionNumber,
    DateOnly? ArrestDate,
    bool? IsPrimary,
    IReadOnlyList<NibrsArrestRecordDto> Records,
    IReadOnlyList<NibrsLinkedIncidentDto> Incidents,
    IReadOnlyList<NibrsFinding> Findings,
    Reports.NibrsReportStatusDto? ReportStatus = null)
{
    public int ErrorCount => Findings.Count(f => f.Severity == NibrsFindingSeverity.Error);
    public int WarningCount => Findings.Count(f => f.Severity == NibrsFindingSeverity.Warning);
}

/// <summary>Builds the arrestee parts of the NIBRS views, applying what each reader may see.</summary>
public static class NibrsArresteeViews
{
    /// <summary>The reader may open every record of the apprehension.</summary>
    public static bool CanOpen(NibrsApprehension apprehension, ICurrentUserContext reader) =>
        apprehension.Records.All(r => reader.HasPermission(r.Kind == NibrsArrestSourceKind.Arrest ? Permissions.ArrestRead : Permissions.CitationRead));

    /// <summary>
    /// The records of the apprehension the reader may open. Which one is the primary, and the order
    /// that puts it first, are shown only to a reader who may open them all.
    /// </summary>
    public static IReadOnlyList<NibrsArrestRecordDto> Records(NibrsApprehension apprehension, ICurrentUserContext reader)
    {
        var canOpen = CanOpen(apprehension, reader);
        return apprehension.Records
            .OrderBy(r => canOpen && r == apprehension.Primary ? 0 : 1)
            .ThenBy(r => r.ArrestedAtUtc)
            .Where(r => reader.HasPermission(r.Kind == NibrsArrestSourceKind.Arrest ? Permissions.ArrestRead : Permissions.CitationRead))
            .Select(r => new NibrsArrestRecordDto(r.Kind, r.Id, r.Number, r.IsReportable, canOpen ? r == apprehension.Primary : null, r.RecordNumber))
            .ToList();
    }

    /// <summary>The incident's Arrestee Segments for this reader.</summary>
    public static IReadOnlyList<IncidentArresteeDto> ForIncident(IReadOnlyList<NibrsArrestee> arrestees, ICurrentUserContext reader) =>
        arrestees.Select(a => CanOpen(a.Apprehension, reader)
                ? new IncidentArresteeDto(a.SequenceNumber, a.SequenceLabel, a.MultipleArresteeIndicator, true,
                    a.Primary.Kind, a.Primary.Id, a.Apprehension.TransactionNumber.Value, a.Primary.ArrestDate, a.Primary.TypeOfArrest,
                    a.Primary.Details, Records(a.Apprehension, reader))
                : new IncidentArresteeDto(a.SequenceNumber, a.SequenceLabel, a.MultipleArresteeIndicator, false,
                    null, null, null, null, null, null, null))
            .ToList();

    /// <summary>
    /// The incident's findings for this reader. The findings about an arrestee the reader may not
    /// open become one finding with no rule number, the worst severity and a neutral message: a
    /// rule's own number and summary can say the arrestee is a juvenile (652, 1640) or how old (1601,
    /// 1608), which the arrest itself would not show this reader (Family Code sec. 58.008 keeps
    /// juvenile records apart). RMS-004 about a record the reader may not open is withheld the same way.
    /// </summary>
    public static IReadOnlyList<NibrsFinding> Redact(
        IReadOnlyList<NibrsFinding> findings, IReadOnlyList<NibrsArrestee> arrestees, IReadOnlyList<NibrsClassifiedApprehension> waiting,
        ICurrentUserContext reader)
    {
        var hidden = arrestees.Where(a => !CanOpen(a.Apprehension, reader)).ToDictionary(a => a.Primary.Id);
        var waitingHidden = waiting.Any(w => !CanOpen(w.Apprehension, reader));
        if (hidden.Count == 0 && !waitingHidden)
            return findings;

        var shown = findings
            .Where(f => !(f.ItemId is { } id && hidden.ContainsKey(id)) && !(waitingHidden && f.ErrorNumber == "RMS-004"))
            .ToList();

        foreach (var arrestee in hidden.Values)
        {
            var own = findings.Where(f => f.ItemId == arrestee.Primary.Id).ToList();
            if (own.Count > 0)
                shown.Add(Neutral(own, $"Arrestee {arrestee.SequenceLabel}: a record you cannot open", "Arrestee"));
        }

        if (waitingHidden && findings.Where(f => f.ErrorNumber == "RMS-004").ToList() is { Count: > 0 } waitingFindings)
        {
            shown.Add(waitingFindings[0] with
            {
                ItemLabel = "Incident",
                Message = "A linked arrest or citation is not reported yet. Someone who may open it can see which.",
            });
        }

        return shown;
    }

    /// <summary>One finding standing for <paramref name="findings"/> about a record the reader may not open.</summary>
    public static NibrsFinding Neutral(IReadOnlyList<NibrsFinding> findings, string label, string segment)
    {
        var errors = findings.Count(f => f.Severity == NibrsFindingSeverity.Error);
        var warnings = findings.Count - errors;
        var what = string.Join(" and ", new[] { Count(errors, "error"), Count(warnings, "warning") }.Where(s => s.Length > 0));
        return new NibrsFinding(string.Empty, errors > 0 ? NibrsFindingSeverity.Error : NibrsFindingSeverity.Warning, segment, null, label,
            $"This arrestee's report has {what}. Someone who may open the arrest or citation can see and correct them.");
    }

    private static string Count(int n, string word) => n switch { 0 => string.Empty, 1 => $"1 {word}", _ => $"{n} {word}s" };

    /// <summary>
    /// The linked incidents of the apprehension's records, for this reader. One they cannot open is a row without its number where the arrest
    /// is reported as its arrestee, and is left out where it is linked for context only: the report says nothing of it, and an arrest kept on
    /// an incident hidden from whoever saved it (roadmap 1.27) would tell them so here.
    /// </summary>
    /// <param name="sequenceOf">DE 40 of this apprehension on an incident, read from that incident's own arrestees.</param>
    public static IReadOnlyList<NibrsLinkedIncidentDto> Incidents(
        NibrsArrestSet set, NibrsClassifiedApprehension classified, NibrsArrestSourceKind kind, Guid recordId, ICurrentUserContext reader,
        IReadOnlyDictionary<Guid, string> sequenceOf)
    {
        // An incident the reader cannot read (no incident.read, or the module switched off) is absent (roadmap 1.3).
        if (!reader.HasPermission(Permissions.IncidentRead))
            return [];
        var report = classified.Report.OnceReported ?? classified.Report;
        return set.Links
            .Where(l => l.Kind == kind && l.RecordId == recordId && (l.ReportAsArrestee || set.Incidents.ContainsKey(l.IncidentId)))
            .Select(l =>
            {
                var incident = set.Incidents.GetValueOrDefault(l.IncidentId);
                string? sequence = null;
                string? indicator = null;
                if (report.Kind == NibrsArrestReportKind.Arrestee && report.MultipleIndicators.TryGetValue(l.IncidentId, out var de44))
                {
                    indicator = de44;
                    sequence = sequenceOf.GetValueOrDefault(l.IncidentId);
                }

                var canOpen = incident is not null;
                return new NibrsLinkedIncidentDto(canOpen, canOpen ? l.IncidentId : null, canOpen ? incident!.IncidentNum : null,
                    l.ReportAsArrestee, incident?.ReportsGroupA ?? false, sequence, indicator, canOpen ? incident!.RecordNumber : null);
            })
            .ToList();
    }
}
