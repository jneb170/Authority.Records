namespace Modules.Records.Domain.Common.Nibrs;

public enum NibrsArrestSourceKind
{
    Arrest,
    Citation,
}

/// <summary>
/// One arrest or citation as NIBRS reads it, built by the application layer from the record, its
/// person, its charges and its incident links (roadmap 1.2, specification section 2).
/// </summary>
/// <param name="Number">The arrest or citation number, from which DE 41 is derived.</param>
/// <param name="PersonNameId">The person, after merges; null when the record links no name.</param>
/// <param name="ArrestedAtUtc">When the arrest was made or the citation issued.</param>
/// <param name="ArrestDate">DE 42: that time's date in the record's own zone.</param>
/// <param name="IsReportable">An arrest past Draft, an issued citation; neither deleted.</param>
/// <param name="Details">The NIBRS arrestee fields; a citation's DE 43 is always S.</param>
/// <param name="ChargeCodes">The NIBRS codes the linked charges map to (reportable mappings only).</param>
/// <param name="ArresteeIncidentIds">Linked incidents whose link reports this record as their arrestee.</param>
/// <param name="PrimaryIncidentId">An arrest's primary incident, which receives DE 44 = C.</param>
/// <param name="NotReportableChargeCount">Linked charges whose mapping says they are not reported (999).</param>
/// <param name="UndecidedChargeCount">Linked charges the agency decides on, or with no NIBRS code at all: the officer chooses DE 45.</param>
public sealed record NibrsArrestRecord(
    NibrsArrestSourceKind Kind,
    Guid Id,
    long RecordNumber,
    string Number,
    Guid? PersonNameId,
    DateTime ArrestedAtUtc,
    DateOnly ArrestDate,
    bool IsReportable,
    NibrsArresteeDetails Details,
    IReadOnlyList<string> ChargeCodes,
    IReadOnlyList<Guid> ArresteeIncidentIds,
    Guid? PrimaryIncidentId,
    int NotReportableChargeCount = 0,
    int UndecidedChargeCount = 0)
{
    /// <summary>DE 43 as reported: a citation is always S.</summary>
    public string? TypeOfArrest => Kind == NibrsArrestSourceKind.Citation ? NibrsCodes.SummonedOrCited : Details.TypeOfArrest;

    public string Label => Kind == NibrsArrestSourceKind.Arrest ? $"Arrest {Number}" : $"Citation {Number}";
}

/// <summary>What the classification needs to know about an incident a record is linked to.</summary>
/// <param name="ReportsGroupA">Has a Group A offense and is neither voided nor deleted (a draft counts: its arrestees are reported with it).</param>
/// <param name="IncidentDate">DE 3, the incident's agency-local date, when known.</param>
public sealed record NibrsLinkedIncident(Guid Id, long RecordNumber, string IncidentNum, bool ReportsGroupA, DateOnly? IncidentDate);

/// <summary>
/// One apprehension of one person: the reportable arrests and citations of the same person on the
/// same agency-local day, reported once (one Arrestee Segment per incident, or one Group B Arrest
/// Report). A record with no linked person is an apprehension of its own.
/// </summary>
public sealed record NibrsApprehension(IReadOnlyList<NibrsArrestRecord> Records)
{
    /// <summary>
    /// The record that supplies DE 41 to 43 and 46 to 52: the earliest arrest, or the earliest
    /// citation when there is no arrest.
    /// </summary>
    public NibrsArrestRecord Primary { get; } = Records
        .OrderBy(r => r.Kind == NibrsArrestSourceKind.Arrest ? 0 : 1)
        .ThenBy(r => r.ArrestedAtUtc)
        .ThenBy(r => r.RecordNumber)
        .First();

    /// <summary>DE 45: the primary record's, which the agency is asked to make the most serious (RMS-005).</summary>
    public string? ArrestOffenseCode => Primary.Details.ArrestOffenseCode;

    /// <summary>DE 41, derived from the primary record's number.</summary>
    public NibrsTransactionNumber TransactionNumber => NibrsTransactionNumber.From(Primary.Number);

    /// <summary>The incidents the apprehension's links report it on, before the incidents themselves are checked.</summary>
    public IReadOnlyList<Guid> LinkedIncidentIds => Records.SelectMany(r => r.ArresteeIncidentIds).Distinct().ToList();

    /// <summary>The grouped records disagree on DE 45, so the primary's must be the most serious (RMS-005).</summary>
    public bool HasDifferentOffenseCodes =>
        Records.Select(r => r.Details.ArrestOffenseCode).OfType<string>().Distinct().Count() > 1;

    /// <summary>Another arrest or citation of the agency gives the same DE 41 (RMS-007). Set by the loader.</summary>
    public bool TransactionNumberUsedElsewhere { get; init; }

    /// <summary>DE 41 equals one of the agency's incident numbers (error 088, for a Group B report). Set by the loader.</summary>
    public bool TransactionNumberIsAnIncidentNumber { get; init; }

    public string Label => Records.Count == 1 ? Primary.Label : $"{Primary.Label} (with {string.Join(", ", Records.Where(r => r != Primary).Select(r => r.Label))})";
}

/// <summary>DE 41, the Arrest Transaction Number, derived from an arrest or citation number.</summary>
/// <param name="Value">The number in capitals, without its hyphens when it would otherwise be longer than 12.</param>
/// <param name="TooLong">Still longer than 12 characters (RMS-002).</param>
/// <param name="HasInvalidCharacters">Contains a character other than A-Z, 0-9 and hyphens (errors 617, 717).</param>
public sealed record NibrsTransactionNumber(string Value, bool TooLong, bool HasInvalidCharacters)
{
    public const int MaxLength = 12;

    public static NibrsTransactionNumber From(string number)
    {
        var value = (number ?? string.Empty).Trim().ToUpperInvariant();
        var invalid = value.Any(c => c != '-' && !char.IsAsciiLetterOrDigit(c));
        if (value.Length > MaxLength)
            value = value.Replace("-", string.Empty, StringComparison.Ordinal);
        return new NibrsTransactionNumber(value, value.Length > MaxLength, invalid);
    }

    /// <summary>The comparable form for duplicate checks (RMS-007, error 088): capitals, no hyphens.</summary>
    public static string Key(string number) =>
        (number ?? string.Empty).Trim().ToUpperInvariant().Replace("-", string.Empty, StringComparison.Ordinal);
}

public enum NibrsArrestReportKind
{
    /// <summary>A draft arrest or an unissued citation: reported once it is opened or issued.</summary>
    NotReportedYet,

    /// <summary>Not reported: no NIBRS offense, or another agency reports the arrest.</summary>
    NotReportable,

    /// <summary>An Arrestee Segment on each Group A incident it is linked to as the arrestee.</summary>
    Arrestee,

    /// <summary>A Group B Arrest Report of its own.</summary>
    GroupB,

    /// <summary>The arrest offense is Group A, but no linked incident reports a Group A offense yet (RMS-003).</summary>
    WaitingForIncident,
}

/// <summary>How an apprehension is reported, and on which incidents.</summary>
/// <param name="Reason">Why it is not reported, for <see cref="NibrsArrestReportKind.NotReportable"/>.</param>
/// <param name="MultipleIndicators">DE 44 for each incident it is an arrestee on: C, M or N.</param>
public sealed record NibrsArrestReport(
    NibrsArrestReportKind Kind,
    string? Reason,
    IReadOnlyDictionary<Guid, string> MultipleIndicators)
{
    public IReadOnlyCollection<Guid> IncidentIds => MultipleIndicators.Keys.ToList();

    /// <summary>
    /// For a record not reported yet: how it will be reported once it is opened or issued, as its
    /// links stand now. Its findings are numbered by it. Null otherwise.
    /// </summary>
    public NibrsArrestReport? OnceReported { get; init; }

    /// <summary>The kind its findings are numbered by: this one, or <see cref="OnceReported"/>'s.</summary>
    public NibrsArrestReportKind EffectiveKind => OnceReported?.Kind ?? Kind;
}

/// <summary>
/// Groups arrests and citations into apprehensions and decides how each is reported (roadmap 1.2,
/// specification section 2).
/// </summary>
public static class NibrsApprehensions
{
    /// <summary>
    /// The FBI wants one Arrestee Segment per person arrested in an incident and one Group B Arrest
    /// Report per arrestee (User Manual 3.2), while one apprehension often produces an arrest and
    /// citations. Reportable records of the same person on the same agency-local day are one
    /// apprehension. A record that is not reportable yet, or links no person, stands alone.
    /// </summary>
    public static IReadOnlyList<NibrsApprehension> Group(IEnumerable<NibrsArrestRecord> records)
    {
        var all = records.DistinctBy(r => (r.Kind, r.Id)).ToList();
        var grouped = all
            .Where(r => r.IsReportable && r.PersonNameId is not null)
            .GroupBy(r => (r.PersonNameId, r.ArrestDate))
            .Select(g => new NibrsApprehension(g.ToList()));
        var alone = all
            .Where(r => !r.IsReportable || r.PersonNameId is null)
            .Select(r => new NibrsApprehension([r]));
        return grouped.Concat(alone).ToList();
    }

    /// <summary>
    /// How <paramref name="apprehension"/> is reported, given the incidents its records are linked to.
    /// <paramref name="incidents"/> holds every incident in <see cref="NibrsApprehension.LinkedIncidentIds"/>
    /// the loader could see; one missing from it does not count.
    /// </summary>
    public static NibrsArrestReport Classify(NibrsApprehension apprehension, IReadOnlyDictionary<Guid, NibrsLinkedIncident> incidents)
    {
        if (!apprehension.Primary.IsReportable)
        {
            return new NibrsArrestReport(NibrsArrestReportKind.NotReportedYet, null, new Dictionary<Guid, string>())
            {
                OnceReported = ClassifyReportable(apprehension, incidents),
            };
        }

        return ClassifyReportable(apprehension, incidents);
    }

    private static NibrsArrestReport ClassifyReportable(NibrsApprehension apprehension, IReadOnlyDictionary<Guid, NibrsLinkedIncident> incidents)
    {
        var empty = new Dictionary<Guid, string>();
        var primary = apprehension.Primary;

        if (primary.TypeOfArrest == NibrsArrestTypes.OtherAgency)
            return new NibrsArrestReport(NibrsArrestReportKind.NotReportable, "Another agency reports this arrest (DE 43).", empty);

        // Nothing to report: DE 45 is blank and every charge of the apprehension is one the state's
        // mapping does not report, such as a speeding citation. Checked before the incident, so such a
        // record linked to a Group A incident does not clear it. A record with no charge yet, or with a
        // charge the agency decides on, stays on the path that asks the officer for DE 45.
        if (apprehension.ArrestOffenseCode is null
            && apprehension.Records.All(r => r.ChargeCodes.Count == 0 && r.UndecidedChargeCount == 0)
            && apprehension.Records.Any(r => r.NotReportableChargeCount > 0))
        {
            return new NibrsArrestReport(NibrsArrestReportKind.NotReportable,
                "Not reported: its charges are not reportable to NIBRS and no arrest offense (DE 45) is entered.", empty);
        }

        var groupA = apprehension.LinkedIncidentIds
            .Select(id => incidents.GetValueOrDefault(id))
            .OfType<NibrsLinkedIncident>()
            .Where(i => i.ReportsGroupA)
            .ToList();

        if (groupA.Count > 0)
            return new NibrsArrestReport(NibrsArrestReportKind.Arrestee, null, MultipleIndicators(primary, groupA));

        var code = apprehension.ArrestOffenseCode;
        var candidates = code is not null ? [code] : apprehension.Records.SelectMany(r => r.ChargeCodes).Distinct().ToList();
        var offenses = candidates.Select(NibrsOffenses.Find).OfType<NibrsOffense>().ToList();

        if (offenses.Count == 0)
            return new NibrsArrestReport(NibrsArrestReportKind.NotReportable, "No NIBRS offense: no arrest offense (DE 45) and no reportable charge.", empty);

        return offenses.Any(o => o.Group == NibrsOffenseGroup.GroupA)
            ? new NibrsArrestReport(NibrsArrestReportKind.WaitingForIncident, null, empty)
            : new NibrsArrestReport(NibrsArrestReportKind.GroupB, null, empty);
    }

    /// <summary>
    /// DE 44: N on a single incident; on several, C on one and M on the rest. C goes to the primary
    /// arrest's primary incident when it is among them, otherwise to the earliest incident by date,
    /// then record number.
    /// </summary>
    private static Dictionary<Guid, string> MultipleIndicators(NibrsArrestRecord primary, IReadOnlyList<NibrsLinkedIncident> incidents)
    {
        if (incidents.Count == 1)
            return new Dictionary<Guid, string> { [incidents[0].Id] = "N" };

        var counted = incidents.FirstOrDefault(i => i.Id == primary.PrimaryIncidentId)
            ?? incidents.OrderBy(i => i.IncidentDate ?? DateOnly.MaxValue).ThenBy(i => i.RecordNumber).First();
        return incidents.ToDictionary(i => i.Id, i => i.Id == counted.Id ? "C" : "M");
    }

    /// <summary>
    /// The apprehensions reported as arrestees on <paramref name="incidentId"/>, numbered DE 40 from 01
    /// in order of the primary record's arrest time, then arrests before citations, then record number.
    /// </summary>
    public static IReadOnlyList<NibrsArrestee> ArresteesOn(
        Guid incidentId,
        IEnumerable<(NibrsApprehension Apprehension, NibrsArrestReport Report)> classified)
    {
        return classified
            .Where(x => x.Report.Kind == NibrsArrestReportKind.Arrestee && x.Report.MultipleIndicators.ContainsKey(incidentId))
            .OrderBy(x => x.Apprehension.Primary.ArrestedAtUtc)
            .ThenBy(x => x.Apprehension.Primary.Kind == NibrsArrestSourceKind.Arrest ? 0 : 1)
            .ThenBy(x => x.Apprehension.Primary.RecordNumber)
            .Select((x, i) => new NibrsArrestee(i + 1, x.Apprehension, x.Report.MultipleIndicators[incidentId]))
            .ToList();
    }
}

/// <summary>An apprehension as one incident's Arrestee Segment: DE 40 and DE 44 for that incident.</summary>
public sealed record NibrsArrestee(int SequenceNumber, NibrsApprehension Apprehension, string MultipleArresteeIndicator)
{
    public string SequenceLabel => SequenceNumber.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
    public NibrsArrestRecord Primary => Apprehension.Primary;
}
