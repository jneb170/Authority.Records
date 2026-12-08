using static Modules.Records.Domain.Common.Nibrs.Submission.NibrsFieldFill;

namespace Modules.Records.Domain.Common.Nibrs.Submission;

/// <summary>
/// The position table of every segment the writer writes (roadmap 1.15, D6): the FBI's Levels 0, 1, 2, 4, 5, 6 and 7
/// (FBI 2025.0 NIBRS Technical Specification, section 6, figures 6-1 to 6-10) and Texas DPS's Levels 8 and 9 (Texas
/// NIBRS User Manual, the Segment Level 8 and 9 layouts), as the <c>nibrs-ucr-reporting</c> skill transcribes them in
/// <c>references/record-layouts.md</c> and <c>references/texas-reporting.md</c>. Positions are 1-based and inclusive.
/// Level 3 and Segment 8's drug fields (positions 47 to 318) are 1.15 PR 7's, from 1.10N's records. The Time-Window
/// fields (Level 1 positions 58 to 87, Level 6 80 to 110) are declared so the tests can prove they stay blank (error 159).
/// </summary>
public static class NibrsSegmentLayouts
{
    /// <summary>The header every segment starts with (positions 1 to 25), and DE 2 at 26 to 37 on Levels 0 to 6, 8 and 9.</summary>
    public static class Header
    {
        public static readonly NibrsField SegmentLength = new("Segment Length", 1, 4, Zero);
        public static readonly NibrsField SegmentLevel = new("Segment Level", 5, 1);
        public static readonly NibrsField ActionType = new("Segment Action Type", 6, 1);
        public static readonly NibrsField SubmissionMonth = new("Month of Submission", 7, 2, Zero);
        public static readonly NibrsField SubmissionYear = new("Year of Submission", 9, 4, Zero);

        /// <summary>For cities that report directly to the FBI; blank, since the agency reports through its state program (D9). DPS calls it the County Indicator on Levels 8 and 9.</summary>
        public static readonly NibrsField CityIndicator = new("City Indicator", 13, 4);

        public static readonly NibrsField Ori = new("ORI (DE 1)", 17, 9);
        public static readonly NibrsField IncidentNumber = new("Incident Number (DE 2)", 26, 12);

        /// <summary>Positions 1 to 25, then <paramref name="number"/> at 26 to 37.</summary>
        internal static IEnumerable<NibrsField> With(NibrsField number) =>
            [SegmentLength, SegmentLevel, ActionType, SubmissionMonth, SubmissionYear, CityIndicator, Ori, number];
    }

    /// <summary>Level 1, the Administrative Segment: 0087, or 0088 with DE 2A for an agency that reports cargo theft (D8).</summary>
    public static class Administrative
    {
        public static readonly NibrsField IncidentDate = new("Incident Date (DE 3)", 38, 8);
        public static readonly NibrsField ReportDateIndicator = new("Report Date Indicator (DE 3)", 46, 1);
        public static readonly NibrsField IncidentHour = new("Incident Hour (DE 3)", 47, 2, Zero);
        public static readonly NibrsField ClearedExceptionally = new("Cleared Exceptionally (DE 4)", 49, 1);
        public static readonly NibrsField ExceptionalClearanceDate = new("Exceptional Clearance Date (DE 5)", 50, 8);

        /// <summary>Time-Window submissions only: always blank (error 159).</summary>
        public static readonly IReadOnlyList<NibrsField> ExceptionalClearanceOffenseCodes =
            NibrsField.Repeat("Exceptional Clearance Offense Code", 58, 3, 10);

        public static readonly NibrsField CargoTheft = new("Cargo Theft (DE 2A)", 88, 1);

        private static readonly NibrsField[] Common =
        [
            .. Header.With(Header.IncidentNumber), IncidentDate, ReportDateIndicator, IncidentHour, ClearedExceptionally,
            ExceptionalClearanceDate, .. ExceptionalClearanceOffenseCodes,
        ];

        public static readonly NibrsSegmentLayout Layout = new(
            $"Level 1 Administrative ({NibrsFileReadings.AdministrativeLength:0000})", '1', NibrsFileReadings.AdministrativeLength, Common);

        public static readonly NibrsSegmentLayout CargoTheftLayout = new(
            $"Level 1 Administrative ({NibrsFileReadings.AdministrativeCargoTheftLength:0000})", '1',
            NibrsFileReadings.AdministrativeCargoTheftLength, [.. Common, CargoTheft]);

        /// <summary>The agency's one form (D8): with DE 2A when it reports cargo theft.</summary>
        public static NibrsSegmentLayout For(bool reportsCargoTheft) => reportsCargoTheft ? CargoTheftLayout : Layout;
    }

    /// <summary>Level 2, the Offense Segment, in its 0071 form with Bias Motivations #2 to #5 (D8).</summary>
    public static class Offense
    {
        public static readonly NibrsField OffenseCode = new("UCR Offense Code (DE 6)", 38, 3);
        public static readonly NibrsField AttemptedCompleted = new("Offense Attempted/Completed (DE 7)", 41, 1);
        public static readonly IReadOnlyList<NibrsField> OffenderSuspectedOfUsing = NibrsField.Repeat("Offender Suspected of Using (DE 8)", 42, 1, 3);
        public static readonly NibrsField LocationType = new("Location Type (DE 9)", 45, 2, Zero);
        public static readonly NibrsField PremisesEntered = new("Number of Premises Entered (DE 10)", 47, 2, Zero);
        public static readonly NibrsField MethodOfEntry = new("Method of Entry (DE 11)", 49, 1);
        public static readonly IReadOnlyList<NibrsField> CriminalActivity = NibrsField.Repeat("Type Criminal Activity/Gang Information (DE 12)", 50, 1, 3);
        public static readonly IReadOnlyList<NibrsField> Weapons = NibrsField.Repeat("Type Weapon/Force Involved (DE 13)", 53, 2, 3, Zero, stride: 3);
        public static readonly IReadOnlyList<NibrsField> AutomaticWeapons = NibrsField.Repeat("Automatic Weapon Indicator (DE 13)", 55, 1, 3, stride: 3);
        public static readonly IReadOnlyList<NibrsField> BiasMotivations = NibrsField.Repeat("Bias Motivation (DE 8A)", 62, 2, 5, Zero);

        public static readonly NibrsSegmentLayout Layout = new(
            $"Level 2 Offense ({NibrsFileReadings.OffenseLength:0000})", '2', NibrsFileReadings.OffenseLength,
            [
                .. Header.With(Header.IncidentNumber), OffenseCode, AttemptedCompleted, .. OffenderSuspectedOfUsing, LocationType,
                PremisesEntered, MethodOfEntry, .. CriminalActivity, .. Weapons, .. AutomaticWeapons, .. BiasMotivations,
            ]);
    }

    /// <summary>Level 4, the Victim Segment, in its 0141 form with the LEOKA fields DE 25A to 25C (D8).</summary>
    public static class Victim
    {
        public static readonly NibrsField SequenceNumber = new("Victim Sequence Number (DE 23)", 38, 3, Zero);
        public static readonly IReadOnlyList<NibrsField> OffenseCodes = NibrsField.Repeat("Victim Connected to UCR Offense Code (DE 24)", 41, 3, 10);
        public static readonly NibrsField VictimType = new("Type of Victim (DE 25)", 71, 1);
        public static readonly NibrsField Age = new("Age of Victim (DE 26)", 72, 4);
        public static readonly NibrsField Sex = new("Sex of Victim (DE 27)", 76, 1);
        public static readonly NibrsField Race = new("Race of Victim (DE 28)", 77, 1);
        public static readonly NibrsField Ethnicity = new("Ethnicity of Victim (DE 29)", 78, 1);
        public static readonly NibrsField ResidentStatus = new("Resident Status of Victim (DE 30)", 79, 1);
        public static readonly IReadOnlyList<NibrsField> Circumstances = NibrsField.Repeat("Aggravated Assault/Homicide Circumstances (DE 31)", 80, 2, 2, Zero);
        public static readonly NibrsField JustifiableHomicideCircumstance = new("Additional Justifiable Homicide Circumstances (DE 32)", 84, 1);
        public static readonly IReadOnlyList<NibrsField> Injuries = NibrsField.Repeat("Type Injury (DE 33)", 85, 1, 5);
        public static readonly IReadOnlyList<NibrsField> RelatedOffenders = NibrsField.Repeat("Offender Number to be Related (DE 34)", 90, 2, 10, Zero, stride: 4);
        public static readonly IReadOnlyList<NibrsField> Relationships = NibrsField.Repeat("Relationship of Victim to Offender (DE 35)", 92, 2, 10, stride: 4);
        public static readonly NibrsField OfficerActivity = new("Type of Officer Activity/Circumstance (DE 25A)", 130, 2, Zero);
        public static readonly NibrsField OfficerAssignment = new("Officer Assignment Type (DE 25B)", 132, 1);
        public static readonly NibrsField OfficerOtherOri = new("Officer ORI Other Jurisdiction (DE 25C)", 133, 9);

        public static readonly NibrsSegmentLayout Layout = new(
            $"Level 4 Victim ({NibrsFileReadings.VictimLength:0000})", '4', NibrsFileReadings.VictimLength,
            [
                .. Header.With(Header.IncidentNumber), SequenceNumber, .. OffenseCodes, VictimType, Age, Sex, Race, Ethnicity,
                ResidentStatus, .. Circumstances, JustifiableHomicideCircumstance, .. Injuries, .. RelatedOffenders, .. Relationships,
                OfficerActivity, OfficerAssignment, OfficerOtherOri,
            ]);
    }

    /// <summary>Level 5, the Offender Segment, in its 0046 form with DE 39A (D8).</summary>
    public static class Offender
    {
        public static readonly NibrsField SequenceNumber = new("Offender Sequence Number (DE 36)", 38, 2, Zero);
        public static readonly NibrsField Age = new("Age of Offender (DE 37)", 40, 4);
        public static readonly NibrsField Sex = new("Sex of Offender (DE 38)", 44, 1);
        public static readonly NibrsField Race = new("Race of Offender (DE 39)", 45, 1);
        public static readonly NibrsField Ethnicity = new("Ethnicity of Offender (DE 39A)", 46, 1);

        public static readonly NibrsSegmentLayout Layout = new(
            $"Level 5 Offender ({NibrsFileReadings.OffenderLength:0000})", '5', NibrsFileReadings.OffenderLength,
            [.. Header.With(Header.IncidentNumber), SequenceNumber, Age, Sex, Race, Ethnicity]);
    }

    /// <summary>Level 6, the Arrestee Segment (0110).</summary>
    public static class Arrestee
    {
        public static readonly NibrsField SequenceNumber = new("Arrestee Sequence Number (DE 40)", 38, 2, Zero);
        public static readonly NibrsField TransactionNumber = new("Arrest Transaction Number (DE 41)", 40, 12);
        public static readonly NibrsField ArrestDate = new("Arrest Date (DE 42)", 52, 8);
        public static readonly NibrsField TypeOfArrest = new("Type of Arrest (DE 43)", 60, 1);
        public static readonly NibrsField MultipleArresteeIndicator = new("Multiple Arrestee Segments Indicator (DE 44)", 61, 1);
        public static readonly NibrsField ArrestOffenseCode = new("UCR Arrest Offense Code (DE 45)", 62, 3);
        public static readonly IReadOnlyList<NibrsField> ArmedWith = NibrsField.Repeat("Arrestee Was Armed With (DE 46)", 65, 2, 2, Zero, stride: 3);
        public static readonly IReadOnlyList<NibrsField> AutomaticWeapons = NibrsField.Repeat("Automatic Weapon Indicator (DE 46)", 67, 1, 2, stride: 3);
        public static readonly NibrsField Age = new("Age of Arrestee (DE 47)", 71, 4);
        public static readonly NibrsField Sex = new("Sex of Arrestee (DE 48)", 75, 1);
        public static readonly NibrsField Race = new("Race of Arrestee (DE 49)", 76, 1);
        public static readonly NibrsField Ethnicity = new("Ethnicity of Arrestee (DE 50)", 77, 1);
        public static readonly NibrsField ResidentStatus = new("Resident Status of Arrestee (DE 51)", 78, 1);
        public static readonly NibrsField JuvenileDisposition = new("Disposition of Arrestee Under 18 (DE 52)", 79, 1);

        /// <summary>Time-Window submissions only: always blank.</summary>
        public static readonly NibrsField ClearanceIndicator = new("Clearance Indicator", 80, 1);

        /// <summary>Time-Window submissions only: always blank.</summary>
        public static readonly IReadOnlyList<NibrsField> ClearanceOffenseCodes = NibrsField.Repeat("Clearance Offense Code", 81, 3, 10);

        public static readonly NibrsSegmentLayout Layout = new(
            $"Level 6 Arrestee ({NibrsFileReadings.ArresteeLength:0000})", '6', NibrsFileReadings.ArresteeLength,
            [
                .. Header.With(Header.IncidentNumber), SequenceNumber, TransactionNumber, ArrestDate, TypeOfArrest,
                MultipleArresteeIndicator, ArrestOffenseCode, .. ArmedWith, .. AutomaticWeapons, Age, Sex, Race, Ethnicity,
                ResidentStatus, JuvenileDisposition, ClearanceIndicator, .. ClearanceOffenseCodes,
            ]);
    }

    /// <summary>Level 7, the Group B Arrest Report Segment (0066): DE 41 takes DE 2's place, and DE 40 follows it.</summary>
    public static class GroupBArrest
    {
        public static readonly NibrsField TransactionNumber = new("Arrest Transaction Number (DE 41)", 26, 12);
        public static readonly NibrsField SequenceNumber = new("Arrestee Sequence Number (DE 40)", 38, 2, Zero);
        public static readonly NibrsField ArrestDate = new("Arrest Date (DE 42)", 40, 8);
        public static readonly NibrsField TypeOfArrest = new("Type of Arrest (DE 43)", 48, 1);
        public static readonly NibrsField ArrestOffenseCode = new("UCR Arrest Offense Code (DE 45)", 49, 3);
        public static readonly IReadOnlyList<NibrsField> ArmedWith = NibrsField.Repeat("Arrestee Was Armed With (DE 46)", 52, 2, 2, Zero, stride: 3);
        public static readonly IReadOnlyList<NibrsField> AutomaticWeapons = NibrsField.Repeat("Automatic Weapon Indicator (DE 46)", 54, 1, 2, stride: 3);
        public static readonly NibrsField Age = new("Age of Arrestee (DE 47)", 58, 4);
        public static readonly NibrsField Sex = new("Sex of Arrestee (DE 48)", 62, 1);
        public static readonly NibrsField Race = new("Race of Arrestee (DE 49)", 63, 1);
        public static readonly NibrsField Ethnicity = new("Ethnicity of Arrestee (DE 50)", 64, 1);
        public static readonly NibrsField ResidentStatus = new("Resident Status of Arrestee (DE 51)", 65, 1);
        public static readonly NibrsField JuvenileDisposition = new("Disposition of Arrestee Under 18 (DE 52)", 66, 1);

        public static readonly NibrsSegmentLayout Layout = new(
            $"Level 7 Group B Arrest Report ({NibrsFileReadings.GroupBArrestLength:0000})", '7', NibrsFileReadings.GroupBArrestLength,
            [
                .. Header.With(TransactionNumber), SequenceNumber, ArrestDate, TypeOfArrest, ArrestOffenseCode, .. ArmedWith,
                .. AutomaticWeapons, Age, Sex, Race, Ethnicity, ResidentStatus, JuvenileDisposition,
            ]);
    }

    /// <summary>Level 0, the Zero Report Segment (0043): DE 2 all zeros (error 092), then the month and year with no offense.</summary>
    public static class ZeroReport
    {
        /// <summary>DE 2 on a zero report: twelve zeros (error 092).</summary>
        public const string IncidentNumber = "000000000000";

        public static readonly NibrsField Month = new("Zero Report Month", 38, 2, Zero);
        public static readonly NibrsField Year = new("Zero Report Year", 40, 4, Zero);

        public static readonly NibrsSegmentLayout Layout = new(
            $"Level 0 Zero Report ({NibrsFileReadings.ZeroReportLength:0000})", '0', NibrsFileReadings.ZeroReportLength,
            [.. Header.With(Header.IncidentNumber), Month, Year]);
    }

    /// <summary>
    /// Texas DPS Segment Level 8 (318): positions 6 to 37 as a Group A incident's, the incident date and the family
    /// violence indicator (T2). Positions 47 to 318, the drug seizure fields, are 1.15 PR 7's and stay blank here.
    /// </summary>
    public static class TexasSegment8
    {
        public static readonly NibrsField IncidentDate = new("Incident Date", 38, 8);
        public static readonly NibrsField FamilyViolence = new("Family Violence Indicator (T2)", 46, 1);

        public static readonly NibrsSegmentLayout Layout = new(
            $"Texas Segment Level 8 ({NibrsFileReadings.TexasSegment8Length:0000})", '8', NibrsFileReadings.TexasSegment8Length,
            [.. Header.With(Header.IncidentNumber), IncidentDate, FamilyViolence]);
    }

    /// <summary>
    /// Texas DPS Segment Level 9 (127), one line per victim and offender (T-930). Positions 1 to 70 are mandatory
    /// (T-932); the arrest numbers and the extended fields (71 to 127) are written when the line has them.
    /// </summary>
    public static class TexasSegment9
    {
        public static readonly NibrsField IncidentDate = new("Incident Date", 38, 8);
        public static readonly NibrsField VictimSequenceNumber = new("NIBRS Victim Sequence Number", 46, 3, Zero);
        public static readonly NibrsField OffenderSequenceNumber = new("NIBRS Offender Sequence Number", 49, 2, Zero);
        public static readonly IReadOnlyList<NibrsField> SexOffenses = NibrsField.Repeat("Texas Sex Offense", 51, 2, 10, Zero);
        public static readonly NibrsField ArrestTransactionNumber = new("Arrest Transaction Number", 71, 12);
        public static readonly NibrsField ArresteeSequenceNumber = new("Arrestee Sequence Number", 83, 2, Zero);
        public static readonly NibrsField VictimAge = new("Victim Age", 85, 2);
        public static readonly NibrsField VictimSex = new("Victim Sex", 87, 1);
        public static readonly NibrsField VictimRace = new("Victim Race", 88, 1);
        public static readonly NibrsField VictimEthnicity = new("Victim Ethnicity", 89, 1);
        public static readonly NibrsField OffenderAge = new("Offender Age", 90, 2);
        public static readonly NibrsField OffenderSex = new("Offender Sex", 92, 1);
        public static readonly NibrsField OffenderRace = new("Offender Race", 93, 1);
        public static readonly NibrsField OffenderEthnicity = new("Offender Ethnicity", 94, 1);
        public static readonly NibrsField Relationship = new("Victim to Offender Relationship", 95, 2);

        /// <summary>Each a two-digit weapon type and, third, A when automatic.</summary>
        public static readonly IReadOnlyList<NibrsField> Weapons = NibrsField.Repeat("Offense Weapon", 97, 3, 3);

        public static readonly IReadOnlyList<NibrsField> Injuries = NibrsField.Repeat("Injury", 106, 1, 5);
        public static readonly NibrsField IncidentHour = new("Incident Hour", 111, 2, Zero);
        public static readonly NibrsField LocationType = new("Location Type", 113, 2, Zero);
        public static readonly IReadOnlyList<NibrsField> OffenderSuspectedOfUsing = NibrsField.Repeat("Influence", 115, 1, 3);
        public static readonly IReadOnlyList<NibrsField> BiasMotivations = NibrsField.Repeat("Bias Motivation", 118, 2, 5, Zero);

        public static readonly NibrsSegmentLayout Layout = new(
            $"Texas Segment Level 9 ({NibrsFileReadings.TexasSegment9Length:0000})", '9', NibrsFileReadings.TexasSegment9Length,
            [
                .. Header.With(Header.IncidentNumber), IncidentDate, VictimSequenceNumber, OffenderSequenceNumber, .. SexOffenses,
                ArrestTransactionNumber, ArresteeSequenceNumber, VictimAge, VictimSex, VictimRace, VictimEthnicity, OffenderAge,
                OffenderSex, OffenderRace, OffenderEthnicity, Relationship, .. Weapons, .. Injuries, IncidentHour, LocationType,
                .. OffenderSuspectedOfUsing, .. BiasMotivations,
            ]);
    }
}
