using System.Globalization;
using static Modules.Records.Domain.Common.Nibrs.Submission.NibrsSegmentLayouts;

namespace Modules.Records.Domain.Common.Nibrs.Submission;

/// <summary>
/// The FBI's flat file (roadmap 1.15, D7): Levels 0 to 7 as the position tables place them (<see cref="NibrsSegmentLayouts"/>),
/// in the order the FBI requires (D11), never a Texas segment. Level 3 is written from 1.10N's Property Segments (D25, PR 7).
/// <see cref="TexasDpsFlatFileWriter"/> adds DPS's Levels 8 and 9.
/// </summary>
public class FbiFlatFileWriter : INibrsSubmissionWriter
{
    /// <summary>
    /// The projection version the writer was written for. A report of another version is refused, so a change to the
    /// projection (<see cref="NibrsReportProjection.ProjectionVersion"/>) must update the writer in the same change.
    /// </summary>
    public const int WrittenForProjectionVersion = 1;

    private const char IncidentReport = 'I', Add = 'A', Delete = 'D';

    private static readonly DateOnly FirstNibrsDate = new(1991, 1, 1);

    private protected static readonly NumberRules IncidentNumberRules = new(NibrsSegments.Administrative, "DE 2 Incident Number", Missing: "101", TooLong: "RMS-001", Blank: "115", Characters: "117");
    private protected static readonly NumberRules ArresteeNumberRules = new(NibrsSegments.Arrestee, "DE 41 Arrest Transaction Number", Missing: "601", TooLong: "RMS-002", Blank: "615", Characters: "617");
    private protected static readonly NumberRules GroupBNumberRules = new(NibrsSegments.GroupB, "DE 41 Arrest Transaction Number", Missing: "701", TooLong: "RMS-002", Blank: "715", Characters: "717");

    public virtual NibrsSubmissionFormat Format => NibrsSubmissionFormat.FbiFlatFile;

    public NibrsWriteResult Write(NibrsSubmissionHeader header, NibrsFileEntry entry)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(entry);

        var lines = new List<string>();
        var refusals = new List<NibrsWriteRefusal>();
        switch (entry.Action)
        {
            case NibrsFileAction.First:
                WriteReport(header, entry.Report!, lines, refusals);
                break;

            case NibrsFileAction.Replacement:
                // D4: the delete, then the whole report, in one file; both or neither.
                var inOneFile = NibrsFileReadings.ReplacementInOneFile;
                if (!inOneFile)
                {
                    refusals.Add(new(NibrsSegments.Report, null, "A changed report is sent as its delete in one file and the report in the next; this file can't carry both."));
                    break;
                }

                WriteDelete(header, entry.Accepted!, lines, refusals);
                WriteReport(header, entry.Report!, lines, refusals);
                break;

            case NibrsFileAction.Deletion:
                WriteDelete(header, entry.Accepted!, lines, refusals);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(entry), entry.Action, "Unknown file action.");
        }

        return NibrsWriteResult.From(lines, refusals);
    }

    public NibrsWriteResult WriteZeroReport(NibrsSubmissionHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);
        var refusals = new List<NibrsWriteRefusal>();
        var line = Line(ZeroReport.Layout, Add, header, refusals)
            .Set(Header.IncidentNumber, ZeroReport.IncidentNumber)
            .Set(ZeroReport.Month, header.ReportingMonth)
            .Set(ZeroReport.Year, header.ReportingYear)
            .Build();
        return NibrsWriteResult.From([line], refusals);
    }

    public NibrsSubmissionFile WriteFile(NibrsSubmissionHeader header, IReadOnlyList<NibrsFileEntry> entries, bool zeroReport, int fileNumber)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(entries);
        var fileName = NibrsFileReadings.FileName(header.Ori, header.ReportingYear, header.ReportingMonth, fileNumber);

        var results = entries.Select(e => Write(header, e ?? throw new ArgumentException("An entry is null.", nameof(entries)))).ToArray();

        // D11: Group A reports in incident number order, then Group B reports; the order given breaks a tie.
        var order = Enumerable.Range(0, entries.Count)
            .OrderBy(i => entries[i].ReportType == NibrsReportType.GroupAIncident ? 0 : 1)
            .ThenBy(i => entries[i].OrderNumber, StringComparer.Ordinal)
            .ThenBy(i => i)
            .ToList();

        // Rules no single report can see. A number is named by one entry only, or one entry would undo another: two adds
        // of one number (056), two deletes of it, or an add the state refuses while it still holds the number. When a
        // delete and an add name the same number, the entry carrying the delete is written and the other waits for the
        // next file, when the state no longer holds the number, whatever order the entries were given in. Between two of
        // the same kind (two adds, or two that both carry a delete) the first in file order is written, and for one number
        // that is the order given.
        var touched = new Dictionary<NibrsReportType, HashSet<string>>
        {
            [NibrsReportType.GroupAIncident] = new(StringComparer.Ordinal),
            [NibrsReportType.GroupBArrest] = new(StringComparer.Ordinal),
        };
        foreach (var i in order.OrderBy(i => entries[i].Accepted is null ? 1 : 0))
        {
            if (!results[i].IsWritten)
                continue;

            var entry = entries[i];
            if (entry.Numbers.Any(touched[entry.ReportType].Contains))
            {
                results[i] = NibrsWriteResult.Refused(entry.ReportType == NibrsReportType.GroupAIncident
                    ? new NibrsWriteRefusal(NibrsSegments.Administrative, null, "Another report in this file names the same incident number (DE 2).")
                    : new NibrsWriteRefusal(NibrsSegments.GroupB, null, "Another report in this file names the same arrest transaction number (DE 41)."));
                continue;
            }

            touched[entry.ReportType].UnionWith(entry.Numbers);
        }

        // Error 088: a Group B arrest transaction number equal to an incident number the file adds.
        var incidentNumbersAdded = order
            .Where(i => results[i].IsWritten && entries[i] is { ReportType: NibrsReportType.GroupAIncident, Report: not null })
            .Select(i => NibrsFileEntry.NumberOf(entries[i].Report!))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var i in order)
        {
            if (results[i].IsWritten && entries[i] is { ReportType: NibrsReportType.GroupBArrest, Report: { } groupB }
                && incidentNumbersAdded.Contains(NibrsFileEntry.NumberOf(groupB)))
            {
                results[i] = NibrsWriteResult.Refused(new NibrsWriteRefusal(NibrsSegments.GroupB, "088",
                    "The Group B arrest transaction number (DE 41) is an incident number (DE 2) in this file."));
            }
        }

        var lines = new List<string>();
        var items = new NibrsFileItem[entries.Count];
        foreach (var i in order)
        {
            int? first = results[i].IsWritten && results[i].Lines.Count > 0 ? lines.Count + 1 : null;
            lines.AddRange(results[i].Lines);
            items[i] = new NibrsFileItem(entries[i], results[i], first);
        }

        NibrsFileItem? zero = null;
        if (zeroReport)
        {
            var result = ZeroReportConflict(header, entries) is { } conflict
                ? NibrsWriteResult.Refused(conflict)
                : WriteZeroReport(header);
            int? first = result.IsWritten ? lines.Count + 1 : null;
            lines.AddRange(result.Lines);
            zero = new NibrsFileItem(null, result, first);
        }

        return new NibrsSubmissionFile(fileName, lines, items, zero);
    }

    /// <summary>
    /// Writes Texas Segments 8 and 9 after a complete incident's FBI segments. The FBI's file carries none, so a report
    /// that has them is refused (D7, "State differences").
    /// </summary>
    private protected virtual void WriteStateSegments(NibrsSubmissionHeader header, NibrsIncidentReport report, List<string> lines, List<NibrsWriteRefusal> refusals)
    {
        if (report.TexasFamilyViolence is not null || report.TexasDrugSeizure is not null || report.TexasSexualAssault.Count > 0)
            refusals.Add(TexasSegmentsNotInFormat);
    }

    /// <summary>A Texas Segment 9 sent with no FBI segment. The FBI's file carries none.</summary>
    private protected virtual void WriteStandaloneSegment9(NibrsSubmissionHeader header, NibrsIncidentReport report, List<string> lines, List<NibrsWriteRefusal> refusals) =>
        refusals.Add(TexasSegmentsNotInFormat);

    /// <summary>Why a Group A delete or replacement cannot be written in this format, or null when it can.</summary>
    private protected virtual NibrsWriteRefusal? RefuseGroupADelete() => null;

    private protected static readonly NibrsWriteRefusal TexasSegmentsNotInFormat =
        new(NibrsSegments.Report, null, "The report carries Texas DPS Segments 8 or 9, which this agency's file format does not write.");

    private void WriteReport(NibrsSubmissionHeader header, INibrsReport report, List<string> lines, List<NibrsWriteRefusal> refusals)
    {
        if (report.Version != WrittenForProjectionVersion)
        {
            refusals.Add(new(NibrsSegments.Report, null, $"The report was built with projection version {report.Version}; the file writer writes version {WrittenForProjectionVersion}."));
            return;
        }

        switch (report)
        {
            case NibrsIncidentReport incident:
                WriteIncident(header, incident, lines, refusals);
                break;
            case NibrsGroupBArrestReport groupB:
                WriteGroupB(header, groupB, lines, refusals);
                break;
        }
    }

    private void WriteIncident(NibrsSubmissionHeader header, NibrsIncidentReport report, List<string> lines, List<NibrsWriteRefusal> refusals)
    {
        CheckOri(report.Ori, header, NibrsSegments.Administrative, "101", refusals);
        var administrative = report.Administrative;
        var number = administrative.IncidentNumber;
        var numberIsValid = CheckNumber(number, IncidentNumberRules, refusals);

        if (administrative.IncidentDate is not { } date)
            refusals.Add(new(NibrsSegments.Administrative, "101", "DE 3 Incident Date is required."));
        else if (date > header.SubmissionMonthEnd)
            refusals.Add(new(NibrsSegments.Administrative, "170", "DE 3 Incident Date is after the month this submission reports."));
        else if (date < FirstNibrsDate)
            refusals.Add(new(NibrsSegments.Administrative, "172", "DE 3 Incident Date is before 1 January 1991."));
        if (administrative.IncidentHour is { } hour && !(hour.Length == 2 && hour.All(char.IsAsciiDigit) && string.CompareOrdinal(hour, "23") <= 0))
            refusals.Add(new(NibrsSegments.Administrative, "152", "DE 3 Incident Hour is not 00 to 23."));

        if (!numberIsValid)
            return;

        if (NibrsAcceptedReport.IsStandaloneSegment9(report))
        {
            WriteStandaloneSegment9(header, report, lines, refusals);
            return;
        }

        if (report.Offenses.Count == 0 || report.Victims.Count == 0 || report.Offenders.Count == 0)
            refusals.Add(new(NibrsSegments.Incident, "075", "A Group A incident needs an Offense, a Victim and an Offender Segment."));

        var level1 = Line(Administrative.For(header.ReportsCargoTheft), IncidentReport, header, refusals)
            .Set(Header.IncidentNumber, number)
            .Set(Administrative.IncidentDate, administrative.IncidentDate)
            .Set(Administrative.ReportDateIndicator, administrative.ReportDateIndicator)
            .Set(Administrative.IncidentHour, administrative.IncidentHour)
            .Set(Administrative.ClearedExceptionally, administrative.ExceptionalClearance)
            .Set(Administrative.ExceptionalClearanceDate, administrative.ExceptionalClearanceDate);
        if (header.ReportsCargoTheft)
            level1.Set(Administrative.CargoTheft, administrative.CargoTheft);
        else if (administrative.CargoTheft is not null)
            refusals.Add(new(NibrsSegments.Administrative, null, "DE 2A Cargo Theft is entered, but the agency does not report cargo theft, so its Level 1 has no place for it."));
        lines.Add(level1.Build());

        foreach (var offense in report.Offenses)
        {
            var line = Line(Offense.Layout, IncidentReport, header, refusals)
                .Set(Header.IncidentNumber, number)
                .Set(Offense.OffenseCode, offense.OffenseCode)
                .Set(Offense.AttemptedCompleted, offense.AttemptedCompleted)
                .SetEach(Offense.OffenderSuspectedOfUsing, offense.OffenderSuspectedOfUsing)
                .Set(Offense.LocationType, offense.LocationType)
                .Set(Offense.PremisesEntered, offense.PremisesEntered)
                .Set(Offense.MethodOfEntry, offense.MethodOfEntry)
                .SetEach(Offense.CriminalActivity, offense.CriminalActivities);
            SetWeapons(line, Offense.Weapons, Offense.AutomaticWeapons, offense.Weapons);
            lines.Add(line.SetEach(Offense.BiasMotivations, offense.BiasMotivations).Build());
        }

        // Level 3 (D25): one per loss type, in the order the projection builds them.
        foreach (var property in report.Property)
            lines.Add(PropertyLine(header, number, property, refusals));

        foreach (var victim in report.Victims)
        {
            var line = Line(Victim.Layout, IncidentReport, header, refusals)
                .Set(Header.IncidentNumber, number)
                .Set(Victim.SequenceNumber, victim.SequenceNumber)
                .SetEach(Victim.OffenseCodes, victim.OffenseCodes)
                .Set(Victim.VictimType, victim.VictimType)
                .Set(Victim.Age, victim.Age)
                .Set(Victim.Sex, victim.Sex)
                .Set(Victim.Race, victim.Race)
                .Set(Victim.Ethnicity, victim.Ethnicity)
                .Set(Victim.ResidentStatus, victim.ResidentStatus)
                .SetEach(Victim.Circumstances, victim.Circumstances)
                .Set(Victim.JustifiableHomicideCircumstance, victim.JustifiableHomicideCircumstance)
                .SetEach(Victim.Injuries, victim.Injuries)
                .Set(Victim.OfficerActivity, victim.OfficerActivity)
                .Set(Victim.OfficerAssignment, victim.OfficerAssignment)
                .Set(Victim.OfficerOtherOri, victim.OfficerOtherOri);

            // DE 34 and DE 35 as pairs, so an offender number always sits beside its own relationship.
            if (victim.Relationships.Count > Victim.Relationships.Count)
            {
                refusals.Add(new(NibrsSegments.Victim, null, $"{Victim.Layout.Name}: the victim is related to {victim.Relationships.Count} offenders; the segment holds {Victim.Relationships.Count}."));
            }
            else
            {
                for (var i = 0; i < victim.Relationships.Count; i++)
                {
                    line.Set(Victim.RelatedOffenders[i], victim.Relationships[i].OffenderSequenceNumber)
                        .Set(Victim.Relationships[i], victim.Relationships[i].Code);
                }
            }

            lines.Add(line.Build());
        }

        foreach (var offender in report.Offenders)
        {
            lines.Add(Line(Offender.Layout, IncidentReport, header, refusals)
                .Set(Header.IncidentNumber, number)
                .Set(Offender.SequenceNumber, offender.SequenceNumber)
                .Set(Offender.Age, offender.Age)
                .Set(Offender.Sex, offender.Sex)
                .Set(Offender.Race, offender.Race)
                .Set(Offender.Ethnicity, offender.Ethnicity)
                .Build());
        }

        foreach (var arrestee in report.Arrestees)
        {
            if (!CheckNumber(arrestee.TransactionNumber, ArresteeNumberRules, refusals))
                continue;
            if (arrestee.ArrestDate > header.SubmissionMonthEnd)
                refusals.Add(new(NibrsSegments.Arrestee, "605", "DE 42 Arrest Date on an Arrestee Segment is after the month this submission reports."));

            var line = Line(Arrestee.Layout, IncidentReport, header, refusals)
                .Set(Header.IncidentNumber, number)
                .Set(Arrestee.SequenceNumber, arrestee.SequenceNumber)
                .Set(Arrestee.TransactionNumber, arrestee.TransactionNumber)
                .Set(Arrestee.ArrestDate, arrestee.ArrestDate)
                .Set(Arrestee.TypeOfArrest, arrestee.TypeOfArrest)
                .Set(Arrestee.MultipleArresteeIndicator, arrestee.MultipleArresteeIndicator)
                .Set(Arrestee.ArrestOffenseCode, arrestee.ArrestOffenseCode);
            SetWeapons(line, Arrestee.ArmedWith, Arrestee.AutomaticWeapons, arrestee.ArmedWith);
            lines.Add(line
                .Set(Arrestee.Age, arrestee.Age)
                .Set(Arrestee.Sex, arrestee.Sex)
                .Set(Arrestee.Race, arrestee.Race)
                .Set(Arrestee.Ethnicity, arrestee.Ethnicity)
                .Set(Arrestee.ResidentStatus, arrestee.ResidentStatus)
                .Set(Arrestee.JuvenileDisposition, arrestee.JuvenileDisposition)
                .Build());
        }

        WriteStateSegments(header, report, lines, refusals);
    }

    /// <summary>
    /// A Property Segment (Level 3): DE 14; DE 15 to DE 17 in description order, each value beside its own code; DE 18 and
    /// DE 19; and DE 20 to DE 22 in entry order, X with its quantity and measurement blank as the projection gives it.
    /// </summary>
    private static string PropertyLine(NibrsSubmissionHeader header, string number, NibrsPropertySegment property, List<NibrsWriteRefusal> refusals)
    {
        var line = Line(Property.Layout, IncidentReport, header, refusals)
            .Set(Header.IncidentNumber, number)
            .Set(Property.LossType, property.LossType);

        // Error 305: no recovery dated after the month the submission reports (as 170 for DE 3 and 605 for DE 42).
        if (property.Descriptions.Any(d => d.DateRecovered > header.SubmissionMonthEnd))
            refusals.Add(new(NibrsSegments.Property, "305", "DE 17 Date Recovered is after the month this submission reports."));

        if (property.Descriptions.Count > Property.Descriptions.Count)
        {
            refusals.Add(new(NibrsSegments.Property, null, $"{Property.Layout.Name}: the segment has {property.Descriptions.Count} property descriptions; it holds {Property.Descriptions.Count}."));
        }
        else
        {
            for (var i = 0; i < property.Descriptions.Count; i++)
            {
                var description = property.Descriptions[i];
                line.Set(Property.Descriptions[i], description.Code)
                    .Set(Property.Values[i], description.Value)
                    .Set(Property.DatesRecovered[i], description.DateRecovered);
            }
        }

        line.Set(Property.StolenVehicles, property.StolenVehicles)
            .Set(Property.RecoveredVehicles, property.RecoveredVehicles);

        if (property.Drugs.Count > Property.DrugTypes.Count)
        {
            refusals.Add(new(NibrsSegments.Property, null, $"{Property.Layout.Name}: the segment has {property.Drugs.Count} drug entries; it holds {Property.DrugTypes.Count}."));
        }
        else
        {
            for (var i = 0; i < property.Drugs.Count; i++)
            {
                var drug = property.Drugs[i];
                line.Set(Property.DrugTypes[i], drug.DrugType)
                    .Set(Property.DrugQuantities[i], DrugQuantity(drug.Quantity, Property.Layout, refusals))
                    .Set(Property.DrugMeasurements[i], drug.Measurement);
            }
        }

        return line.Build();
    }

    /// <summary>
    /// DE 21 as the file holds it (T-827, error 384): twelve digits, nine of whole units and three of thousandths, so 1 is
    /// <c>000000001000</c>; null when there is no quantity. A quantity the twelve digits cannot hold exactly (negative, more
    /// than three decimals, or a billion or more) is refused rather than rounded.
    /// </summary>
    private protected static string? DrugQuantity(decimal? quantity, NibrsSegmentLayout layout, List<NibrsWriteRefusal> refusals)
    {
        if (quantity is not { } value)
            return null;

        var thousandths = value * 1000m;
        if (value < 0 || thousandths != decimal.Truncate(thousandths) || thousandths > 999_999_999_999m)
        {
            refusals.Add(new(NibrsSegments.Property, null, $"{layout.Name}: an Estimated Drug Quantity is not 0 to 999,999,999.999 in thousandths."));
            return null;
        }

        return ((long)thousandths).ToString("000000000000", CultureInfo.InvariantCulture);
    }

    private static void WriteGroupB(NibrsSubmissionHeader header, NibrsGroupBArrestReport report, List<string> lines, List<NibrsWriteRefusal> refusals)
    {
        CheckOri(report.Ori, header, NibrsSegments.GroupB, "701", refusals);
        var arrestee = report.Arrestee;
        if (!CheckNumber(arrestee.TransactionNumber, GroupBNumberRules, refusals))
            return;
        if (arrestee.ArrestDate > header.SubmissionMonthEnd)
            refusals.Add(new(NibrsSegments.GroupB, "705", "DE 42 Arrest Date is after the month this submission reports."));

        var line = Line(GroupBArrest.Layout, Add, header, refusals)
            .Set(GroupBArrest.TransactionNumber, arrestee.TransactionNumber)
            .Set(GroupBArrest.SequenceNumber, arrestee.SequenceNumber)
            .Set(GroupBArrest.ArrestDate, arrestee.ArrestDate)
            .Set(GroupBArrest.TypeOfArrest, arrestee.TypeOfArrest)
            .Set(GroupBArrest.ArrestOffenseCode, arrestee.ArrestOffenseCode);
        SetWeapons(line, GroupBArrest.ArmedWith, GroupBArrest.AutomaticWeapons, arrestee.ArmedWith);
        lines.Add(line
            .Set(GroupBArrest.Age, arrestee.Age)
            .Set(GroupBArrest.Sex, arrestee.Sex)
            .Set(GroupBArrest.Race, arrestee.Race)
            .Set(GroupBArrest.Ethnicity, arrestee.Ethnicity)
            .Set(GroupBArrest.ResidentStatus, arrestee.ResidentStatus)
            .Set(GroupBArrest.JuvenileDisposition, arrestee.JuvenileDisposition)
            .Build());
    }

    /// <summary>
    /// A delete names the report as the state accepted it (D4, 4.6.3): a Level 1 D with the accepted ORI, DE 2 and DE 3, or
    /// a Level 7 D with the accepted ORI, DE 41 and DE 42 and DE 40 blank, so every arrestee of the transaction goes.
    /// Every other field is blank: the state ignores it.
    /// </summary>
    private void WriteDelete(NibrsSubmissionHeader header, NibrsAcceptedReport accepted, List<string> lines, List<NibrsWriteRefusal> refusals)
    {
        if (accepted.StandaloneSegment9)
        {
            // D12: a standalone Segment 9 has no Level 1 to delete, and DPS has not published how to change one.
            refusals.Add(new(NibrsSegments.Report, null, "The state holds this report as a standalone Texas Segment 9, which has no Level 1 to delete: key the change in DPS's portal and record it here."));
            return;
        }

        var keys = accepted.Keys;
        var segment = accepted.ReportType == NibrsReportType.GroupAIncident ? NibrsSegments.Administrative : NibrsSegments.GroupB;
        if (NibrsSettings.NormalizeOri(keys.Ori) is not { } acceptedOri)
        {
            refusals.Add(new(segment, null, "The state's acceptance of this report was recorded with no ORI, so a delete can't name it: "
                + "check with the state program, then record the acceptance or the deletion again by hand."));
        }
        else if (!string.Equals(acceptedOri, header.Ori, StringComparison.Ordinal))
        {
            refusals.Add(new(segment, null, "The ORI changed since the state accepted this report: resolve it with the state program."));
        }

        if (accepted.ReportType == NibrsReportType.GroupAIncident)
        {
            if (RefuseGroupADelete() is { } refusal)
                refusals.Add(refusal);
            var numberIsValid = CheckNumber(keys.Number, IncidentNumberRules, refusals);
            if (keys.Date is null)
                refusals.Add(new(NibrsSegments.Administrative, "197", "The accepted DE 3 Incident Date is not known, and a delete needs it."));
            if (!numberIsValid)
                return;

            lines.Add(Line(Administrative.For(header.ReportsCargoTheft), Delete, header, refusals)
                .Set(Header.IncidentNumber, keys.Number)
                .Set(Administrative.IncidentDate, keys.Date)
                .Build());
        }
        else
        {
            var numberIsValid = CheckNumber(keys.Number, GroupBNumberRules, refusals);
            if (keys.Date is null)
                refusals.Add(new(NibrsSegments.GroupB, "797", "The accepted DE 42 Arrest Date is not known, and a delete needs it."));
            if (!numberIsValid)
                return;

            lines.Add(Line(GroupBArrest.Layout, Delete, header, refusals)
                .Set(GroupBArrest.TransactionNumber, keys.Number)
                .Set(GroupBArrest.ArrestDate, keys.Date)
                .Build());
        }
    }

    /// <summary>
    /// The zero report says nothing happened in the reporting month, so it is refused beside any report the file was given
    /// that is dated in that month, written or refused (errors 028 and 029; D20: nothing due with a DE 3 or DE 42 in the
    /// month), and beside one that recovered property in that month (D20: no DE 17 in the month), whatever its DE 3. A
    /// report the writer refused is still due, so the month is not empty. A delete does not count.
    /// </summary>
    private static NibrsWriteRefusal? ZeroReportConflict(NibrsSubmissionHeader header, IReadOnlyList<NibrsFileEntry> entries)
    {
        bool InMonth(DateOnly? date) => date is { } d && d >= header.ReportingMonthStart && d <= header.ReportingMonthEnd;

        var reports = entries.Select(e => e.Report).OfType<INibrsReport>().ToList();
        if (reports.OfType<NibrsIncidentReport>().Any(r => InMonth(r.Administrative.IncidentDate)))
            return new(NibrsSegments.Report, "028", "A zero report can't go with a Group A incident dated in the same month.");
        if (reports.OfType<NibrsGroupBArrestReport>().Any(r => InMonth(r.Arrestee.ArrestDate)))
            return new(NibrsSegments.Report, "029", "A zero report can't go with a Group B arrest dated in the same month.");
        if (reports.OfType<NibrsIncidentReport>().Any(r => r.Property.Any(p => p.Descriptions.Any(d => InMonth(d.DateRecovered)))))
            return new(NibrsSegments.Report, null, "A zero report can't go with property recovered in the same month (DE 17): it says nothing was recovered.");
        return null;
    }

    /// <summary>A line of <paramref name="layout"/> with its header: the action, the submission's month and year (D2) and the ORI.</summary>
    private protected static NibrsLineBuilder Line(NibrsSegmentLayout layout, char action, NibrsSubmissionHeader header, List<NibrsWriteRefusal> refusals) =>
        new NibrsLineBuilder(layout, refusals)
            .Set(Header.ActionType, action.ToString())
            .Set(Header.SubmissionMonth, header.SubmissionMonth)
            .Set(Header.SubmissionYear, header.SubmissionYear)
            .Set(Header.Ori, header.Ori);

    /// <summary>The report's DE 1 must be the file's: one ORI per file (D11).</summary>
    private static void CheckOri(string? ori, NibrsSubmissionHeader header, string segment, string missingRule, List<NibrsWriteRefusal> refusals)
    {
        if (string.IsNullOrWhiteSpace(ori))
            refusals.Add(new(segment, missingRule, "DE 1 ORI is required."));
        else if (!string.Equals(NibrsSettings.NormalizeOri(ori), header.Ori, StringComparison.Ordinal))
            refusals.Add(new(segment, null, "The report was built under another ORI than the file's; a file carries one ORI."));
    }

    /// <summary>DE 2 or DE 41: present, at most 12 characters, A to Z, 0 to 9 and hyphens with no blank inside (D10).</summary>
    private protected static bool CheckNumber(string? number, NumberRules rules, List<NibrsWriteRefusal> refusals)
    {
        NibrsWriteRefusal? refusal = number switch
        {
            null or "" => new(rules.Segment, rules.Missing, $"{rules.Name} is required."),
            { Length: > 12 } => new(rules.Segment, rules.TooLong, $"{rules.Name} is longer than 12 characters."),
            _ when number.Contains(' ', StringComparison.Ordinal) => new(rules.Segment, rules.Blank, $"{rules.Name} has a blank inside it."),
            _ when number.Any(c => c != '-' && !char.IsAsciiDigit(c) && !char.IsAsciiLetterUpper(c)) =>
                new(rules.Segment, rules.Characters, $"{rules.Name} uses a character other than A to Z, 0 to 9 and hyphens."),
            _ => null,
        };
        if (refusal is not null)
            refusals.Add(refusal);
        return refusal is null;
    }

    /// <summary>DE 13 or DE 46: each weapon's two-digit code, and A in its automatic indicator when the code carries one.</summary>
    private static void SetWeapons(NibrsLineBuilder line, IReadOnlyList<NibrsField> codes, IReadOnlyList<NibrsField> automatic, IReadOnlyList<string> weapons)
    {
        // Only weapons with a code, so each automatic indicator sits beside its own code once SetEach packs them.
        var parsed = weapons.Where(w => !string.IsNullOrEmpty(w)).Select(NibrsWeapon.Parse).Where(w => w.Code.Length > 0).ToList();
        line.SetEach(codes, parsed.Select(w => w.Code).ToList());
        if (parsed.Count > automatic.Count)
            return;
        for (var i = 0; i < parsed.Count; i++)
            line.Set(automatic[i], parsed[i].Automatic ? "A" : null);
    }

    private protected sealed record NumberRules(string Segment, string Name, string Missing, string TooLong, string Blank, string Characters);
}
