using static Modules.Records.Domain.Common.Nibrs.Submission.NibrsSegmentLayouts;

namespace Modules.Records.Domain.Common.Nibrs.Submission;

/// <summary>
/// The Texas DPS flat file (roadmap 1.15, D7): the FBI's Levels 0 to 7 as <see cref="FbiFlatFileWriter"/> writes them,
/// with DPS's Segment 8 (the family violence indicator and the drug seizure part) and Segment 9 lines after each
/// incident's FBI segments (D11), for an agency whose state profile has the Texas NIBRS addendum. Segments 8 and 9 take
/// the incident's action (D12, <see cref="NibrsFileReadings.Level1DeleteRemovesTexasSegments"/>).
/// </summary>
public sealed class TexasDpsFlatFileWriter : FbiFlatFileWriter
{
    private const char IncidentReport = 'I';

    public override NibrsSubmissionFormat Format => NibrsSubmissionFormat.TexasDpsFlatFile;

    private protected override void WriteStateSegments(NibrsSubmissionHeader header, NibrsIncidentReport report, List<string> lines, List<NibrsWriteRefusal> refusals)
    {
        var administrative = report.Administrative;
        var familyViolence = report.TexasFamilyViolence;
        var drugSeizure = report.TexasDrugSeizure;

        // T-840 and T-841: X in Level 3 exactly when Segment 8 carries the drug overflow. The projection builds them together
        // for seized drugs (1.10N D19); X among a 35A's drug types not seized has no overflow to go with it, which the check
        // reports as T-841. A report that breaks the rule would be rejected, so it is held instead.
        var overThreeTypes = report.Property.Any(p => p.Drugs.Any(d => d.DrugType == NibrsCodes.DrugOverThreeTypes));
        var overflow = drugSeizure is { Drugs.Count: > 0 };
        if (overThreeTypes && !overflow)
            refusals.Add(new(NibrsSegments.Property, "T-841", "Level 3 reports X (over 3 drug types), but Texas Segment 8 carries no drug overflow."));
        if (overflow && !overThreeTypes)
            refusals.Add(new(NibrsSegments.Property, "T-840", "Texas Segment 8 carries a drug overflow, but Level 3 does not report X (over 3 drug types)."));

        if (familyViolence is not null || drugSeizure is not null)
        {
            // One Segment 8 per incident (T-810), its DE 2 as Level 1 writes it (T-815 to T-817), with both parts. T2 is
            // blank on a Segment 8 sent only for a drug seizure (1.10N, owner decision 5 of 6 December 2026).
            var line = Line(TexasSegment8.Layout, IncidentReport, header, refusals)
                .Set(Header.IncidentNumber, administrative.IncidentNumber)
                .Set(TexasSegment8.IncidentDate, administrative.IncidentDate)
                .Set(TexasSegment8.FamilyViolence, familyViolence?.FamilyViolence);
            if (drugSeizure is not null)
                SetDrugSeizure(line, drugSeizure, refusals);
            lines.Add(line.Build());
        }

        WriteSegment9Lines(header, report, lines, refusals);
    }

    /// <summary>
    /// Segment 8's drug part (1.10N, D17 and D19): the overflow entries as drugs #4 onwards, each quantity as nine digits and
    /// a three-digit fraction (T-827); T4 and T5; each lab count at its drug type's position; and the precursors in order.
    /// </summary>
    private static void SetDrugSeizure(NibrsLineBuilder line, TexasDrugSeizureSegment seizure, List<NibrsWriteRefusal> refusals)
    {
        var layout = TexasSegment8.Layout;
        if (seizure.Drugs.Count > TexasSegment8.DrugTypes.Count)
        {
            refusals.Add(new(NibrsSegments.Property, null, $"{layout.Name}: the drug overflow has {seizure.Drugs.Count} entries; the segment holds {TexasSegment8.DrugTypes.Count}."));
        }
        else
        {
            for (var i = 0; i < seizure.Drugs.Count; i++)
            {
                var drug = seizure.Drugs[i];
                var quantity = DrugQuantity(drug.Quantity, layout, refusals);
                line.Set(TexasSegment8.DrugTypes[i], drug.DrugType)
                    .Set(TexasSegment8.DrugQuantities[i], quantity?[..9])
                    .Set(TexasSegment8.DrugQuantityFractions[i], quantity?[9..])
                    .Set(TexasSegment8.DrugMeasurements[i], drug.Measurement);
            }
        }

        line.Set(TexasSegment8.MarijuanaFieldType, seizure.MarijuanaFieldType)
            .Set(TexasSegment8.MarijuanaFieldCount, seizure.MarijuanaFieldCount);

        if (seizure.Labs.Count > TexasSegment8.Labs.Count)
        {
            refusals.Add(new(NibrsSegments.Property, null, $"{layout.Name}: the seizure has {seizure.Labs.Count} lab counts; the segment holds {TexasSegment8.Labs.Count}."));
        }
        else
        {
            for (var i = 0; i < seizure.Labs.Count; i++)
                line.Set(TexasSegment8.Labs[i], seizure.Labs[i]);
        }

        if (seizure.Precursors.Count > TexasSegment8.PrecursorQuantities.Count)
        {
            refusals.Add(new(NibrsSegments.Property, null, $"{layout.Name}: the seizure has {seizure.Precursors.Count} precursor chemicals; the segment holds {TexasSegment8.PrecursorQuantities.Count}."));
        }
        else
        {
            for (var i = 0; i < seizure.Precursors.Count; i++)
            {
                line.Set(TexasSegment8.PrecursorQuantities[i], seizure.Precursors[i].Quantity)
                    .Set(TexasSegment8.PrecursorMeasurements[i], seizure.Precursors[i].Measurement);
            }
        }
    }

    private protected override void WriteStandaloneSegment9(NibrsSubmissionHeader header, NibrsIncidentReport report, List<string> lines, List<NibrsWriteRefusal> refusals)
    {
        // DPS: a standalone Segment 9 is sent "without any NIBRS segments levels (1-7)", and Segment 8 only "as part of a
        // complete incident".
        // One refusal for each part of Segment 8 present, filed under what it is about: the drug seizure is property.
        if (report.TexasFamilyViolence is not null)
            refusals.Add(new(NibrsSegments.FamilyViolence, null, "Texas Segment 8's family violence indicator is sent only with a complete incident, and a standalone Segment 9 has none."));
        if (report.TexasDrugSeizure is not null)
            refusals.Add(new(NibrsSegments.Property, null, "Texas Segment 8's drug seizure is sent only with a complete incident, and a standalone Segment 9 has none."));
        if (report.TexasSexualAssault.Any(l => l.ArrestTransactionNumber is not null || l.ArresteeSequenceNumber is not null))
            refusals.Add(new(NibrsSegments.Arrestee, "T-943", "A standalone Texas Segment 9 line carries no arrest transaction or arrestee sequence number."));

        WriteSegment9Lines(header, report, lines, refusals);
    }

    private protected override NibrsWriteRefusal? RefuseGroupADelete()
    {
        var removesTexasSegments = NibrsFileReadings.Level1DeleteRemovesTexasSegments;
        return removesTexasSegments
            ? null
            : new(NibrsSegments.Report, null, "DPS publishes no delete for Segments 8 and 9, so a Texas incident's delete can't be written in this file.");
    }

    private static void WriteSegment9Lines(NibrsSubmissionHeader header, NibrsIncidentReport report, List<string> lines, List<NibrsWriteRefusal> refusals)
    {
        var administrative = report.Administrative;
        foreach (var segment in report.TexasSexualAssault)
        {
            if (segment.Codes.Count == 0)
                refusals.Add(new(NibrsSegments.SexualAssault, "T-932", "A Texas Segment 9 line needs at least one Texas sex offense code."));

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
                    refusals.Add(new(NibrsSegments.SexualAssault, "T-935", "A Texas Segment 9 line without 03, 06 or 08 carries no extended fields (positions 71 to 127)."));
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
