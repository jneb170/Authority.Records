using static Modules.Records.Domain.Common.Nibrs.Submission.NibrsSegmentLayouts;

namespace Modules.Records.Domain.Common.Nibrs.Submission;

/// <summary>
/// The Texas DPS flat file (roadmap 1.15, D7): the FBI's Levels 0 to 7 as <see cref="FbiFlatFileWriter"/> writes them,
/// with DPS's Segment 8 (the family violence indicator) and Segment 9 lines after each incident's FBI segments (D11),
/// for an agency whose state profile has the Texas NIBRS addendum. Segments 8 and 9 take the incident's action (D12,
/// <see cref="NibrsFileReadings.Level1DeleteRemovesTexasSegments"/>). Segment 8's drug fields are 1.15 PR 7's.
/// </summary>
public sealed class TexasDpsFlatFileWriter : FbiFlatFileWriter
{
    private const char IncidentReport = 'I';

    public override NibrsSubmissionFormat Format => NibrsSubmissionFormat.TexasDpsFlatFile;

    private protected override void WriteStateSegments(NibrsSubmissionHeader header, NibrsIncidentReport report, List<string> lines, List<NibrsWriteRefusal> refusals)
    {
        var administrative = report.Administrative;
        if (report.TexasDrugSeizure is not null)
        {
            // D10 and D25: Segment 8's drug part (1.10N PR 5's projection) is written by 1.15 PR 7, at 318 characters. Until
            // then a report that has it is held rather than sent without it.
            refusals.Add(new(null, "The file can't carry Texas Segment 8's drug seizure part yet, so a report with it is held until it can."));
        }

        if (report.TexasFamilyViolence is { } familyViolence)
        {
            // One Segment 8 per incident (T-810), its DE 2 as Level 1 writes it (T-815 to T-817).
            lines.Add(Line(TexasSegment8.Layout, IncidentReport, header, refusals)
                .Set(Header.IncidentNumber, administrative.IncidentNumber)
                .Set(TexasSegment8.IncidentDate, administrative.IncidentDate)
                .Set(TexasSegment8.FamilyViolence, familyViolence.FamilyViolence)
                .Build());
        }

        WriteSegment9Lines(header, report, lines, refusals);
    }

    private protected override void WriteStandaloneSegment9(NibrsSubmissionHeader header, NibrsIncidentReport report, List<string> lines, List<NibrsWriteRefusal> refusals)
    {
        // DPS: a standalone Segment 9 is sent "without any NIBRS segments levels (1-7)", and Segment 8 only "as part of a
        // complete incident".
        if (report.TexasFamilyViolence is not null || report.TexasDrugSeizure is not null)
            refusals.Add(new(null, "Texas Segment 8 is sent only with a complete incident, and a standalone Segment 9 has none."));
        if (report.TexasSexualAssault.Any(l => l.ArrestTransactionNumber is not null || l.ArresteeSequenceNumber is not null))
            refusals.Add(new("T-943", "A standalone Texas Segment 9 line carries no arrest transaction or arrestee sequence number."));

        WriteSegment9Lines(header, report, lines, refusals);
    }

    private protected override NibrsWriteRefusal? RefuseGroupADelete()
    {
        var removesTexasSegments = NibrsFileReadings.Level1DeleteRemovesTexasSegments;
        return removesTexasSegments
            ? null
            : new(null, "DPS publishes no delete for Segments 8 and 9, so a Texas incident's delete can't be written in this file.");
    }

    private static void WriteSegment9Lines(NibrsSubmissionHeader header, NibrsIncidentReport report, List<string> lines, List<NibrsWriteRefusal> refusals)
    {
        var administrative = report.Administrative;
        foreach (var segment in report.TexasSexualAssault)
        {
            if (segment.Codes.Count == 0)
                refusals.Add(new("T-932", "A Texas Segment 9 line needs at least one Texas sex offense code."));

            var line = Line(TexasSegment9.Layout, IncidentReport, header, refusals)
                .Set(Header.IncidentNumber, administrative.IncidentNumber)
                .Set(TexasSegment9.IncidentDate, administrative.IncidentDate)
                .Set(TexasSegment9.VictimSequenceNumber, segment.VictimSequenceNumber)
                .Set(TexasSegment9.OffenderSequenceNumber, segment.OffenderSequenceNumber)
                .SetEach(TexasSegment9.SexOffenses, segment.Codes);

            // T-935: positions 71 to 127 only on a line with 03, 06 or 08, and blank on every other line. That includes the
            // arrest numbers: 1.2 takes them from any 370 or 90C apprehension of the line's offender (T-936), which only
            // those codes concern, so a line with none of them leaves them out.
            if (!segment.Codes.Any(TexasNibrsCodes.ExtendedCodes.Contains))
            {
                if (segment.Extended is not null)
                    refusals.Add(new("T-935", "A Texas Segment 9 line without 03, 06 or 08 carries no extended fields (positions 71 to 127)."));
                lines.Add(line.Build());
                continue;
            }

            if (segment.ArrestTransactionNumber is not null && CheckNumber(segment.ArrestTransactionNumber, ArresteeNumberRules, refusals))
                line.Set(TexasSegment9.ArrestTransactionNumber, segment.ArrestTransactionNumber);
            line.Set(TexasSegment9.ArresteeSequenceNumber, segment.ArresteeSequenceNumber);

            // The extended block: the line's own demographics, the incident's hour (T-944) and the line's offense data.
            if (segment.Extended is { } extended)
            {
                line.Set(TexasSegment9.VictimAge, extended.VictimAge)
                    .Set(TexasSegment9.VictimSex, extended.VictimSex)
                    .Set(TexasSegment9.VictimRace, extended.VictimRace)
                    .Set(TexasSegment9.VictimEthnicity, extended.VictimEthnicity)
                    .Set(TexasSegment9.OffenderAge, extended.OffenderAge)
                    .Set(TexasSegment9.OffenderSex, extended.OffenderSex)
                    .Set(TexasSegment9.OffenderRace, extended.OffenderRace)
                    .Set(TexasSegment9.OffenderEthnicity, extended.OffenderEthnicity)
                    .Set(TexasSegment9.Relationship, extended.Relationship)
                    .SetEach(TexasSegment9.Weapons, extended.Weapons)
                    .SetEach(TexasSegment9.Injuries, extended.Injuries)
                    .Set(TexasSegment9.IncidentHour, administrative.IncidentHour)
                    .Set(TexasSegment9.LocationType, extended.LocationType)
                    .SetEach(TexasSegment9.OffenderSuspectedOfUsing, extended.OffenderSuspectedOfUsing)
                    .SetEach(TexasSegment9.BiasMotivations, extended.BiasMotivations);
            }

            lines.Add(line.Build());
        }
    }
}
