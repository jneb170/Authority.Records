using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using static Modules.Records.Domain.Common.Nibrs.Submission.NibrsSegmentLayouts;
using static Modules.Records.Domain.Tests.Nibrs.Submission.SubmissionTestData;

namespace Modules.Records.Domain.Tests.Nibrs.Submission;

/// <summary>
/// The flat-file writer, one report at a time (roadmap 1.15 PR 2): each segment written and read back to the projection,
/// the fills (D9), every action type (D4), the long forms (D8), the refusals (D10), Texas Segments 8 and 9 (D12), and
/// nothing Texas for another state (D7).
/// </summary>
public sealed class FlatFileWriterTests
{
    /// <summary>Several fields at once, compared as one string so a nullable value needs no overload of its own.</summary>
    private static void AssertFields(IReadOnlyList<string?> expected, IReadOnlyList<string?> actual) =>
        Assert.Equal(string.Join("|", expected), string.Join("|", actual));

    // ---------------------------------------------------------------------
    // Round trips: every segment written and read back to the projection
    // ---------------------------------------------------------------------

    [Fact]
    public void An_incident_is_written_Level_1_to_6_in_order_and_each_line_reads_back_to_its_segment()
    {
        var report = Assault();
        var lines = Fbi.Lines(NibrsFileEntry.First(report));

        Assert.Equal(["1I", "2I", "4I", "5I", "5I", "6I"], Shape(lines));
        Assert.All(lines, l => Assert.Equal(int.Parse(l[..4]), l.Length));

        var level1 = Read(lines[0]);
        Assert.Equal("20260615", level1[Administrative.IncidentDate]);
        Assert.Null(level1[Administrative.ReportDateIndicator]);
        Assert.Equal("22", level1[Administrative.IncidentHour]);
        Assert.Equal("N", level1[Administrative.ClearedExceptionally]);
        Assert.Null(level1[Administrative.ExceptionalClearanceDate]);
        Assert.Empty(level1.Each(Administrative.ExceptionalClearanceOffenseCodes));
        Assert.Equal("N", level1[Administrative.CargoTheft]);

        var offense = Read(lines[1]);
        var o = report.Offenses[0];
        Assert.Equal(o.OffenseCode, offense[Offense.OffenseCode]);
        Assert.Equal(o.AttemptedCompleted, offense[Offense.AttemptedCompleted]);
        Assert.Equal(o.OffenderSuspectedOfUsing, offense.Each(Offense.OffenderSuspectedOfUsing));
        Assert.Equal(o.LocationType, offense[Offense.LocationType]);
        Assert.Null(offense[Offense.PremisesEntered]);
        Assert.Null(offense[Offense.MethodOfEntry]);
        Assert.Empty(offense.Each(Offense.CriminalActivity));
        Assert.Equal(["11", "12"], offense.Each(Offense.Weapons));
        Assert.Equal("A", offense[Offense.AutomaticWeapons[0]]);
        Assert.Null(offense[Offense.AutomaticWeapons[1]]);
        Assert.Equal(o.BiasMotivations, offense.Each(Offense.BiasMotivations));

        var victim = Read(lines[2]);
        var v = report.Victims[0];
        Assert.Equal("001", victim[Victim.SequenceNumber]);
        Assert.Equal(v.OffenseCodes, victim.Each(Victim.OffenseCodes));
        Assert.Equal(v.VictimType, victim[Victim.VictimType]);
        Assert.Equal(v.Age, victim[Victim.Age]);
        AssertFields([v.Sex, v.Race, v.Ethnicity, v.ResidentStatus],
            [victim[Victim.Sex], victim[Victim.Race], victim[Victim.Ethnicity], victim[Victim.ResidentStatus]]);
        Assert.Equal(v.Circumstances, victim.Each(Victim.Circumstances));
        Assert.Null(victim[Victim.JustifiableHomicideCircumstance]);
        Assert.Equal(v.Injuries, victim.Each(Victim.Injuries));
        Assert.Equal(["00", "01"], victim.Each(Victim.RelatedOffenders));
        Assert.Equal(["RU", "AQ"], victim.Each(Victim.Relationships));
        Assert.Null(victim[Victim.OfficerActivity]);
        Assert.Null(victim[Victim.OfficerOtherOri]);

        var unknown = Read(lines[3]);
        Assert.Equal("00", unknown[Offender.SequenceNumber]);
        Assert.Null(unknown[Offender.Age]);
        var offender = Read(lines[4]);
        AssertFields(["01", "2530", "M", "W", "N"],
            [offender[Offender.SequenceNumber], offender[Offender.Age], offender[Offender.Sex], offender[Offender.Race], offender[Offender.Ethnicity]]);

        var arrestee = Read(lines[5]);
        var a = report.Arrestees[0];
        Assert.Equal("01", arrestee[Arrestee.SequenceNumber]);
        Assert.Equal(a.TransactionNumber, arrestee[Arrestee.TransactionNumber]);
        Assert.Equal("20260616", arrestee[Arrestee.ArrestDate]);
        AssertFields([a.TypeOfArrest, a.MultipleArresteeIndicator, a.ArrestOffenseCode],
            [arrestee[Arrestee.TypeOfArrest], arrestee[Arrestee.MultipleArresteeIndicator], arrestee[Arrestee.ArrestOffenseCode]]);
        Assert.Equal(["11"], arrestee.Each(Arrestee.ArmedWith));
        Assert.Equal("A", arrestee[Arrestee.AutomaticWeapons[0]]);
        AssertFields([a.Age, a.Sex, a.Race, a.Ethnicity, a.ResidentStatus],
            [arrestee[Arrestee.Age], arrestee[Arrestee.Sex], arrestee[Arrestee.Race], arrestee[Arrestee.Ethnicity], arrestee[Arrestee.ResidentStatus]]);
        Assert.Null(arrestee[Arrestee.JuvenileDisposition]);
        Assert.Null(arrestee[Arrestee.ClearanceIndicator]);
        Assert.Empty(arrestee.Each(Arrestee.ClearanceOffenseCodes));
    }

    [Fact]
    public void Every_line_carries_the_header_one_ORI_and_the_incident_number()
    {
        var lines = Fbi.Lines(NibrsFileEntry.First(Assault()));

        Assert.All(lines.Select(Read), values =>
        {
            Assert.Equal("I", values[Header.ActionType]);
            Assert.Equal("06", values[Header.SubmissionMonth]);
            Assert.Equal("2026", values[Header.SubmissionYear]);
            Assert.Null(values[Header.CityIndicator]);
            Assert.Equal(Ori, values[Header.Ori]);
            Assert.Equal("26-000100", values[Header.IncidentNumber]);
        });
    }

    [Fact]
    public void A_Group_B_report_is_one_Level_7_A_that_reads_back_to_its_arrestee()
    {
        var report = GroupB();
        var line = Assert.Single(Fbi.Lines(NibrsFileEntry.First(report)));

        Assert.Equal(66, line.Length);
        Assert.Equal("7A", $"{line[4]}{line[5]}");
        var values = GroupBArrest.Layout.Read(line);
        var a = report.Arrestee;
        Assert.Equal(a.TransactionNumber, values[GroupBArrest.TransactionNumber]);
        Assert.Equal("01", values[GroupBArrest.SequenceNumber]);
        Assert.Equal("20260615", values[GroupBArrest.ArrestDate]);
        AssertFields([a.TypeOfArrest, a.ArrestOffenseCode, a.Age, a.Sex, a.Race, a.Ethnicity, a.ResidentStatus, a.JuvenileDisposition],
        [
            values[GroupBArrest.TypeOfArrest], values[GroupBArrest.ArrestOffenseCode], values[GroupBArrest.Age], values[GroupBArrest.Sex],
            values[GroupBArrest.Race], values[GroupBArrest.Ethnicity], values[GroupBArrest.ResidentStatus], values[GroupBArrest.JuvenileDisposition],
        ]);
        Assert.Equal(["01"], values.Each(GroupBArrest.ArmedWith));
        Assert.Null(values[GroupBArrest.AutomaticWeapons[0]]);
    }

    [Fact]
    public void A_report_the_projection_builds_from_an_incident_reads_back()
    {
        var person = Guid.NewGuid();
        var incident = NibrsTestIncident.Create(incidentNum: "26-000777");
        incident.AddOffense("13A", NibrsTestIncident.Offense(weapons: ["12"], bias: ["88"]), NibrsTestIncident.Context);
        incident.AddOffender(NibrsTestIncident.Offender(age: "36", sex: "M", race: "W") with { NameId = person }, NibrsTestIncident.Context);
        incident.AddVictim(NibrsTestIncident.Person(["13A"], age: "40", sex: "F", race: "W", injuries: ["B"], circumstances: ["01"],
            relationships: [(1, "AQ")]), NibrsTestIncident.Context);
        var arrestees = NibrsTestArrest.ArresteesOn(incident.Id, NibrsTestArrest.Arrest(
            NibrsTestArrest.Details(offense: "13A", age: "36"), person: person, number: "AR-26-000001", incidents: [incident.Id]));
        var context = NibrsCheckContext.ForTests(JuneDate, ori: Ori, incidentHour: 22, arrestees: arrestees,
            state: StateProfile.FromConfigValue("OK"), reportsCargoTheft: false);
        var report = NibrsIncidentReport.Build(incident, context);

        var lines = Fbi.Lines(NibrsFileEntry.First(report), FileHeader(reportsCargoTheft: false));

        Assert.Equal(["1I", "2I", "4I", "5I", "6I"], Shape(lines));
        var values = lines.Select(Read).ToList();
        Assert.Equal("26-000777", values[0][Header.IncidentNumber]);
        Assert.Equal("13A", values[1][Offense.OffenseCode]);
        Assert.Equal(["12"], values[1].Each(Offense.Weapons));
        Assert.Equal("40", values[2][Victim.Age]);
        Assert.Equal(["AQ"], values[2].Each(Victim.Relationships));
        Assert.Equal("36", values[3][Offender.Age]);
        Assert.Equal(report.Arrestees[0].TransactionNumber, values[4][Arrestee.TransactionNumber]);
    }

    // ---------------------------------------------------------------------
    // Fills: blanks, zero fill and justification (D9)
    // ---------------------------------------------------------------------

    [Fact]
    public void Numbers_are_left_justified_with_blank_fill_and_numeric_codes_right_justified_with_zeros()
    {
        var report = Assault(number: "26-100") with
        {
            Offenses = [Assault().Offenses[0] with { OffenseCode = "220", PremisesEntered = 3, MethodOfEntry = "F" }],
        };
        var lines = Fbi.Lines(NibrsFileEntry.First(report));

        Assert.Equal("26-100      ", lines[0][25..37]);   // DE 2, left-justified (116)
        Assert.Equal("03", lines[1][46..48]);             // DE 10, zero-filled (4.3)
        Assert.Equal("001", lines[2][37..40]);            // DE 23
        Assert.Equal("40  ", lines[2][71..75]);           // DE 26, an age left-justified (408)
        Assert.Equal("00", lines[3][37..39]);             // DE 36, the unknown offender
        Assert.Equal("2530", lines[4][39..43]);           // DE 37, an age range
        Assert.Equal("AR-26-000001", lines[5][39..51]);   // DE 41 at its full 12
    }

    [Fact]
    public void A_field_with_no_value_is_blanks_never_zeros()
    {
        var report = Assault() with
        {
            Administrative = Assault().Administrative with { IncidentHour = null, ReportDateIndicator = "R" },
        };
        var lines = Fbi.Lines(NibrsFileEntry.First(report));

        Assert.Equal("R  ", lines[0][45..48]);                     // report date, no hour
        Assert.Equal(new string(' ', 8), lines[0][49..57]);        // DE 5
        Assert.Equal(new string(' ', 30), lines[0][57..87]);       // Time-Window codes (159)
        Assert.Equal("  ", lines[1][46..48]);                      // DE 10 not used
        Assert.Equal(new string(' ', 12), lines[2][129..141]);     // LEOKA fields not used (0141 form)
        Assert.Equal(new string(' ', 31), lines[5][79..110]);      // Time-Window clearance fields
    }

    [Fact]
    public void Repeated_values_are_left_packed_with_no_gaps()
    {
        var report = Assault() with
        {
            Offenses = [Assault().Offenses[0] with { Weapons = ["12", "13", "11A"], BiasMotivations = ["15", "88"] }],
        };
        var line = Fbi.Lines(NibrsFileEntry.First(report))[1];

        Assert.Equal("12 13 11A", line[52..61]);   // DE 13 #1 to #3, each with its automatic indicator
        Assert.Equal("1588      ", line[61..71]);  // DE 8A #1 and #2, then blanks
    }

    // ---------------------------------------------------------------------
    // Actions: I, A and D (D4)
    // ---------------------------------------------------------------------

    [Fact]
    public void A_Group_A_delete_is_one_Level_1_D_with_the_accepted_ORI_number_and_date_only()
    {
        var line = Assert.Single(Fbi.Lines(NibrsFileEntry.Deletion(AcceptedIncident("26-000099", new DateOnly(2026, 3, 2)))));

        Assert.Equal("1D", $"{line[4]}{line[5]}");
        var values = Administrative.CargoTheftLayout.Read(line);
        Assert.Equal(Ori, values[Header.Ori]);
        Assert.Equal("26-000099", values[Header.IncidentNumber]);
        Assert.Equal("20260302", values[Administrative.IncidentDate]);
        Assert.Equal(new string(' ', 88 - 45), line[45..]);
    }

    [Fact]
    public void A_Group_B_delete_is_one_Level_7_D_with_DE_40_blank_so_every_arrestee_of_the_transaction_goes()
    {
        var line = Assert.Single(Fbi.Lines(NibrsFileEntry.Deletion(AcceptedGroupB("AR-26-000050", new DateOnly(2026, 4, 9)))));

        Assert.Equal("7D", $"{line[4]}{line[5]}");
        var values = GroupBArrest.Layout.Read(line);
        Assert.Equal("AR-26-000050", values[GroupBArrest.TransactionNumber]);
        Assert.Null(values[GroupBArrest.SequenceNumber]);
        Assert.Equal("20260409", values[GroupBArrest.ArrestDate]);
        Assert.Equal(new string(' ', 66 - 47), line[47..]);
    }

    [Fact]
    public void A_replacement_is_the_delete_with_the_accepted_keys_then_the_whole_report()
    {
        var lines = Fbi.Lines(NibrsFileEntry.Replacement(AcceptedIncident("26-000100", MayDate), Assault(date: JuneDate)));

        Assert.Equal(["1D", "1I", "2I", "4I", "5I", "5I", "6I"], Shape(lines));
        Assert.Equal("20260520", Read(lines[0])[Administrative.IncidentDate]);
        Assert.Equal("20260615", Read(lines[1])[Administrative.IncidentDate]);
    }

    [Fact]
    public void A_Group_B_replacement_is_its_D_then_its_A()
    {
        var lines = Fbi.Lines(NibrsFileEntry.Replacement(AcceptedGroupB(), GroupB()));

        Assert.Equal(["7D", "7A"], Shape(lines));
    }

    [Fact]
    public void The_zero_report_is_Level_0_A_with_twelve_zeros_and_the_reporting_month()
    {
        var result = Fbi.WriteZeroReport(FileHeader(month: 2));
        var line = Assert.Single(result.Lines);

        Assert.Equal("00430A022026    TX0000000000000000000022026", line);
        var values = ZeroReport.Layout.Read(line);
        Assert.Equal("02", values[ZeroReport.Month]);
        Assert.Equal("2026", values[ZeroReport.Year]);
    }

    [Fact]
    public void An_entry_refuses_a_replacement_of_another_report_type()
    {
        Assert.Throws<ArgumentException>(() => NibrsFileEntry.Replacement(AcceptedGroupB(), Assault()));
    }

    // ---------------------------------------------------------------------
    // Refusals (D10): nothing is written, and each says why
    // ---------------------------------------------------------------------

    public static TheoryData<string, string> BadIncidentNumbers => new()
    {
        { "26-0001000000", "RMS-001" },
        { "26 000100", "115" },
        { "26_000100", "117" },
        { "26-000100é", "117" },
        { "", "101" },
    };

    [Theory]
    [MemberData(nameof(BadIncidentNumbers))]
    public void An_incident_number_the_file_cannot_carry_is_refused_with_its_rule(string number, string rule)
    {
        var refusals = Fbi.Refusals(NibrsFileEntry.First(Assault(number)));

        Assert.Contains(refusals, r => r.Rule == rule && r.Reason.Contains("DE 2", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("AR-26-0000001", "RMS-002")]
    [InlineData("AR 26 1", "615")]
    [InlineData("AR/26/1", "617")]
    public void An_arrestee_s_transaction_number_the_file_cannot_carry_is_refused(string number, string rule)
    {
        var report = Assault() with { Arrestees = [ArresteeSegment(number)] };

        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(report)), r => r.Rule == rule);
    }

    [Theory]
    [InlineData("AR-26-0000001", "RMS-002")]
    [InlineData("AR 26 1", "715")]
    [InlineData("AR/26/1", "717")]
    public void A_Group_B_transaction_number_the_file_cannot_carry_is_refused(string number, string rule)
    {
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(GroupB(number))), r => r.Rule == rule);
    }

    [Fact]
    public void A_report_with_no_ORI_or_another_ORI_than_the_file_s_is_refused()
    {
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(Assault(ori: null))), r => r.Rule == "101");
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(GroupB(ori: null))), r => r.Rule == "701");
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(Assault(ori: "TX0000001"))), r => r.Reason.Contains("another ORI", StringComparison.Ordinal));
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(GroupB(ori: "TX0000001"))), r => r.Reason.Contains("another ORI", StringComparison.Ordinal));
    }

    [Fact]
    public void A_file_header_needs_a_valid_ORI()
    {
        var error = Assert.Throws<DomainException>(() => FileHeader(ori: "TX00"));
        Assert.Equal("nibrs.submission.ori-required", error.Code);
        Assert.Throws<DomainException>(() => new NibrsSubmissionHeader(null, 2026, 6, WrittenOn, true));
        Assert.Equal("TX0000000", FileHeader(ori: " tx0000000 ").Ori);
    }

    [Fact]
    public void A_file_header_refuses_a_reporting_month_not_yet_begun()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => FileHeader(month: 8));
        Assert.Throws<ArgumentOutOfRangeException>(() => FileHeader(month: 13));
        Assert.Equal(7, FileHeader(month: 7).ReportingMonth);
    }

    [Fact]
    public void A_delete_under_an_ORI_the_agency_no_longer_has_is_refused()
    {
        var refusals = Fbi.Refusals(NibrsFileEntry.Deletion(AcceptedIncident(ori: "TX9999999")));

        Assert.Contains(refusals, r => r.Reason.StartsWith("The ORI changed since the state accepted this report", StringComparison.Ordinal));
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.Deletion(AcceptedGroupB(ori: null))), r => r.Reason.Contains("recorded with no ORI", StringComparison.Ordinal));
        Assert.Single(Fbi.Lines(NibrsFileEntry.Deletion(AcceptedIncident(ori: "tx0000000"))));
    }

    [Fact]
    public void A_delete_without_its_accepted_date_is_refused()
    {
        var incident = new NibrsAcceptedReport(NibrsReportType.GroupAIncident, new NibrsReportKeys(Ori, "26-000100", null), StandaloneSegment9: false);
        var groupB = new NibrsAcceptedReport(NibrsReportType.GroupBArrest, new NibrsReportKeys(Ori, "AR-26-000050", null), StandaloneSegment9: false);

        Assert.Contains(Fbi.Refusals(NibrsFileEntry.Deletion(incident)), r => r.Rule == "197");
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.Deletion(groupB)), r => r.Rule == "797");
    }

    [Fact]
    public void A_report_dated_after_the_reporting_month_is_refused()
    {
        var july = new DateOnly(2026, 7, 1);

        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(Assault(date: july))), r => r.Rule == "170");
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(GroupB(date: july))), r => r.Rule == "705" && r.Reason.Contains("after the month", StringComparison.Ordinal));
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(Assault() with { Arrestees = [ArresteeSegment(date: july)] })), r => r.Rule == "605");
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(Assault(date: new DateOnly(1990, 12, 31)))), r => r.Rule == "172");
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(Assault() with { Administrative = Assault().Administrative with { IncidentDate = null } })),
            r => r.Rule == "101" && r.Reason.Contains("DE 3", StringComparison.Ordinal));
        Assert.NotEmpty(Fbi.Lines(NibrsFileEntry.First(Assault(date: new DateOnly(2026, 6, 30)))));
    }

    [Fact]
    public void A_replacement_is_both_lines_or_neither()
    {
        // The report is now dated after the month: its I is refused, so its D is not written either (D4, D5).
        var refusals = Fbi.Refusals(NibrsFileEntry.Replacement(AcceptedIncident(), Assault(date: new DateOnly(2026, 7, 2))));
        Assert.Contains(refusals, r => r.Rule == "170");

        // The delete names an earlier ORI: the report is not written either.
        Assert.NotEmpty(Fbi.Refusals(NibrsFileEntry.Replacement(AcceptedIncident(ori: "TX9999999"), Assault())));
    }

    [Fact]
    public void An_incident_without_an_offense_a_victim_or_an_offender_is_refused_075()
    {
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(Assault() with { Victims = [] })), r => r.Rule == "075");
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(Assault() with { Offenders = [] })), r => r.Rule == "075");
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(Assault() with { Offenses = [] })), r => r.Rule == "075");
    }

    [Fact]
    public void A_report_with_a_Property_Segment_writes_it_as_Level_3_in_both_formats()
    {
        // D25: written since 1.15 PR 7 (PropertyAndDrugSeizureWriterTests), no longer held.
        var report = Assault() with { Property = [AnyPropertySegment()] };

        Assert.Equal(["1I", "2I", "3I", "4I", "5I", "5I", "6I"], Shape(Fbi.Lines(NibrsFileEntry.First(report))));
        Assert.Equal(["1I", "2I", "3I", "4I", "5I", "5I", "6I"], Shape(Texas.Lines(NibrsFileEntry.First(report))));
    }

    [Fact]
    public void A_report_of_another_projection_version_is_refused()
    {
        Assert.Equal(NibrsReportProjection.ProjectionVersion, FbiFlatFileWriter.WrittenForProjectionVersion);

        var refusals = Fbi.Refusals(NibrsFileEntry.First(Assault() with { Version = 2 }));
        Assert.Contains(refusals, r => r.Reason.Contains("projection version 2", StringComparison.Ordinal));
        Assert.NotEmpty(Fbi.Refusals(NibrsFileEntry.First(GroupB() with { Version = 2 })));
    }

    [Fact]
    public void More_values_than_a_segment_holds_are_refused_never_cut()
    {
        var weapons = Assault() with { Offenses = [Assault().Offenses[0] with { Weapons = ["11", "12", "13", "14"] }] };
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(weapons)), r => r.Reason.Contains("Type Weapon/Force Involved (DE 13) has 4 values", StringComparison.Ordinal));

        var relationships = Assault() with
        {
            Victims = [Assault().Victims[0] with { Relationships = Enumerable.Range(1, 11).Select(i => new NibrsRelationship(i, "AQ")).ToList() }],
        };
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(relationships)), r => r.Reason.Contains("related to 11 offenders", StringComparison.Ordinal));

        var sequence = Assault() with { Victims = [Assault().Victims[0] with { SequenceNumber = 1000 }] };
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(sequence)), r => r.Reason.Contains("Victim Sequence Number (DE 23) is longer than its 3 positions", StringComparison.Ordinal));
    }

    [Fact]
    public void A_value_with_a_character_outside_ASCII_or_a_blank_inside_is_refused_without_echoing_it()
    {
        var report = Assault() with { Victims = [Assault().Victims[0] with { Age = "4é" }] };
        var refusal = Assert.Single(Fbi.Refusals(NibrsFileEntry.First(report)));

        Assert.Null(refusal.Rule);
        Assert.Equal("Level 4 Victim (0141): Age of Victim (DE 26) has a character the file can't carry (only letters A to Z, digits and ASCII punctuation).", refusal.Reason);
        Assert.DoesNotContain("4é", refusal.Reason, StringComparison.Ordinal);

        var blank = Assault() with { Offenders = [new NibrsOffenderSegment(1, "2 5", "M", "W", "N")] };
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(blank)), r => r.Reason.EndsWith("has a blank inside it.", StringComparison.Ordinal));
    }

    [Fact]
    public void A_numeric_field_given_letters_is_refused()
    {
        var report = Assault() with { Offenses = [Assault().Offenses[0] with { LocationType = "XX" }] };

        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(report)), r => r.Reason.Contains("Location Type (DE 9) must be digits", StringComparison.Ordinal));
    }

    [Fact]
    public void Cargo_theft_entered_for_an_agency_that_does_not_report_it_is_refused()
    {
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(Assault(cargoTheft: "Y")), FileHeader(reportsCargoTheft: false)),
            r => r.Reason.Contains("DE 2A Cargo Theft", StringComparison.Ordinal));
        Assert.Equal(87, Fbi.Lines(NibrsFileEntry.First(Assault(cargoTheft: null)), FileHeader(reportsCargoTheft: false))[0].Length);
    }

    // ---------------------------------------------------------------------
    // Texas Segments 8 and 9, and nothing Texas elsewhere (D7, D12)
    // ---------------------------------------------------------------------

    [Fact]
    public void A_Texas_incident_writes_Segment_8_then_its_Segment_9_lines_after_the_FBI_segments()
    {
        var report = TexasAssault();
        var lines = Texas.Lines(NibrsFileEntry.First(report));

        Assert.Equal(["1I", "2I", "4I", "5I", "5I", "6I", "8I", "9I", "9I"], Shape(lines));

        var segment8 = TexasSegment8.Layout.Read(lines[6]);
        Assert.Equal(318, lines[6].Length);
        Assert.Equal("26-000100", segment8[Header.IncidentNumber]);
        Assert.Equal("20260615", segment8[TexasSegment8.IncidentDate]);
        Assert.Equal("Y", segment8[TexasSegment8.FamilyViolence]);
        Assert.Equal(new string(' ', 318 - 46), lines[6][46..]);

        var first = TexasSegment9.Layout.Read(lines[7]);
        Assert.Equal(127, lines[7].Length);
        AssertFields(["001", "01"], [first[TexasSegment9.VictimSequenceNumber], first[TexasSegment9.OffenderSequenceNumber]]);
        Assert.Equal(["04", "02"], first.Each(TexasSegment9.SexOffenses));
        Assert.Equal(new string(' ', 127 - 70), lines[7][70..]);   // T-935: no 03, 06 or 08, so 71 to 127 blank, arrest numbers too

        var extended = TexasSegment9.Layout.Read(lines[8]);
        var e = report.TexasSexualAssault[1].Extended!;
        Assert.Equal("00", extended[TexasSegment9.OffenderSequenceNumber]);
        Assert.Equal("AR-26-000001", extended[TexasSegment9.ArrestTransactionNumber]);
        Assert.Equal("01", extended[TexasSegment9.ArresteeSequenceNumber]);
        AssertFields([e.VictimAge, e.VictimSex, e.VictimRace, e.VictimEthnicity, e.OffenderAge, e.OffenderSex, e.OffenderRace, e.OffenderEthnicity, e.Relationship],
        [
            extended[TexasSegment9.VictimAge], extended[TexasSegment9.VictimSex], extended[TexasSegment9.VictimRace],
            extended[TexasSegment9.VictimEthnicity], extended[TexasSegment9.OffenderAge], extended[TexasSegment9.OffenderSex],
            extended[TexasSegment9.OffenderRace], extended[TexasSegment9.OffenderEthnicity], extended[TexasSegment9.Relationship],
        ]);
        Assert.Equal("11A12    ", lines[8][96..105]);
        Assert.Equal(e.Injuries, extended.Each(TexasSegment9.Injuries));
        Assert.Equal("22", extended[TexasSegment9.IncidentHour]);
        Assert.Equal("20", extended[TexasSegment9.LocationType]);
        Assert.Equal(e.OffenderSuspectedOfUsing, extended.Each(TexasSegment9.OffenderSuspectedOfUsing));
        Assert.Equal(e.BiasMotivations, extended.Each(TexasSegment9.BiasMotivations));
    }

    [Fact]
    public void Segment_8_with_its_indicator_unanswered_is_written_blank_for_the_check_s_T_850_to_hold()
    {
        var lines = Texas.Lines(NibrsFileEntry.First(TexasAssault(familyViolence: null) with { TexasSexualAssault = [] }));

        Assert.Equal("8I", Shape(lines)[^1]);
        Assert.Null(TexasSegment8.Layout.Read(lines[^1])[TexasSegment8.FamilyViolence]);
    }

    [Fact]
    public void A_standalone_Segment_9_is_its_Level_9_lines_alone()
    {
        var lines = Texas.Lines(NibrsFileEntry.First(StandaloneSegment9()));

        Assert.Equal(["9I"], Shape(lines));
        var values = TexasSegment9.Layout.Read(lines[0]);
        Assert.Equal("26-000400", values[Header.IncidentNumber]);
        Assert.Equal(["03"], values.Each(TexasSegment9.SexOffenses));
        Assert.Equal("09", values[TexasSegment9.IncidentHour]);
    }

    [Fact]
    public void A_standalone_Segment_9_with_arrest_numbers_or_a_Segment_8_is_refused()
    {
        Assert.Contains(Texas.Refusals(NibrsFileEntry.First(StandaloneSegment9(arrestNumber: "AR-26-000009"))), r => r.Rule == "T-943");
        Assert.NotEmpty(Texas.Refusals(NibrsFileEntry.First(StandaloneSegment9() with { TexasFamilyViolence = new("N") })));
    }

    [Fact]
    public void A_Segment_9_line_without_03_06_or_08_carrying_extended_fields_is_refused_T_935()
    {
        var extended = TexasAssault().TexasSexualAssault[1].Extended;
        var report = TexasAssault() with { TexasSexualAssault = [new TexasSexualAssaultSegment(1, 1, ["04"], null, null, extended)] };

        Assert.Contains(Texas.Refusals(NibrsFileEntry.First(report)), r => r.Rule == "T-935");
    }

    [Fact]
    public void A_Segment_9_arrest_transaction_number_follows_DE_41_s_rules()
    {
        var line = TexasAssault().TexasSexualAssault[1];
        var report = TexasAssault() with { TexasSexualAssault = [line with { ArrestTransactionNumber = "AR/26/1" }] };

        Assert.Contains(Texas.Refusals(NibrsFileEntry.First(report)), r => r.Rule == "617");
    }

    [Fact]
    public void An_incident_hour_outside_00_to_23_is_refused_152()
    {
        var report = Assault() with { Administrative = Assault().Administrative with { IncidentHour = "24" } };

        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(report)), r => r.Rule == "152");
        Assert.Contains(Texas.Refusals(NibrsFileEntry.First(StandaloneSegment9() with
        {
            Administrative = StandaloneSegment9().Administrative with { IncidentHour = "7" },
        })), r => r.Rule == "152");
        Assert.Equal("23", Read(Fbi.Lines(NibrsFileEntry.First(Assault() with
        {
            Administrative = Assault().Administrative with { IncidentHour = "23" },
        }))[0])[Administrative.IncidentHour]);
    }

    [Fact]
    public void A_Segment_9_line_mixing_03_06_or_08_with_other_codes_is_written_extended_as_1_2_saves_it()
    {
        // T-935 asks 71 to 127 blank for 01, 02, 04, 05, 07 and 09, and the layout asks them for 03, 06 and 08: for a line
        // with both, the writer follows 1.2's save rule (IncidentTexasSexOffense.IsExtended), extended when any code is
        // 03, 06 or 08. A question for DPS with the open readings.
        var line = TexasAssault().TexasSexualAssault[1] with { Codes = ["02", "03"] };
        var lines = Texas.Lines(NibrsFileEntry.First(TexasAssault() with { TexasSexualAssault = [line] }));

        var values = TexasSegment9.Layout.Read(lines[^1]);
        Assert.Equal(["02", "03"], values.Each(TexasSegment9.SexOffenses));
        Assert.Equal("AR-26-000001", values[TexasSegment9.ArrestTransactionNumber]);
        Assert.Equal(line.Extended!.VictimAge, values[TexasSegment9.VictimAge]);
    }

    [Fact]
    public void A_Segment_9_line_without_a_Texas_code_is_refused_T_932()
    {
        var report = TexasAssault() with { TexasSexualAssault = [new TexasSexualAssaultSegment(1, 1, [], null, null, null)] };

        Assert.Contains(Texas.Refusals(NibrsFileEntry.First(report)), r => r.Rule == "T-932");
    }

    [Fact]
    public void A_change_to_a_standalone_Segment_9_is_held_for_DPS_s_portal()
    {
        var accepted = Accepted(StandaloneSegment9());
        Assert.True(accepted.StandaloneSegment9);

        Assert.Contains(Texas.Refusals(NibrsFileEntry.Replacement(accepted, StandaloneSegment9())), r => r.Reason.Contains("key the change in DPS's portal", StringComparison.Ordinal));
        Assert.Contains(Texas.Refusals(NibrsFileEntry.Deletion(accepted)), r => r.Reason.Contains("key the change in DPS's portal", StringComparison.Ordinal));
        Assert.Contains(Texas.Refusals(NibrsFileEntry.Replacement(accepted, TexasAssault("26-000400"))), r => r.Reason.Contains("no Level 1 to delete", StringComparison.Ordinal));
    }

    [Fact]
    public void An_incident_that_became_a_standalone_Segment_9_is_deleted_at_Level_1_and_sent_as_Segment_9_alone()
    {
        var lines = Texas.Lines(NibrsFileEntry.Replacement(Accepted(TexasAssault("26-000400")), StandaloneSegment9("26-000400")));

        Assert.Equal(["1D", "9I"], Shape(lines));
    }

    [Fact]
    public void The_FBI_format_writes_no_Texas_segment_and_refuses_a_report_that_has_one()
    {
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(TexasAssault())), r => r.Reason.Contains("Texas DPS Segments 8 or 9", StringComparison.Ordinal));
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(StandaloneSegment9())), r => r.Reason.Contains("Texas DPS Segments 8 or 9", StringComparison.Ordinal));
        Assert.Contains(Fbi.Refusals(NibrsFileEntry.First(Assault() with { TexasFamilyViolence = new("N") })), r => r.Reason.Contains("Texas", StringComparison.Ordinal));

        var lines = Fbi.Lines(NibrsFileEntry.First(Assault()));
        Assert.DoesNotContain(lines, l => l[4] is '8' or '9');
    }

    [Fact]
    public void The_state_profile_chooses_the_format_never_a_check_for_TX()
    {
        Assert.Equal(NibrsSubmissionFormat.TexasDpsFlatFile, StateProfile.Texas.NibrsSubmissionFormat);
        Assert.Equal(NibrsSubmissionFormat.FbiFlatFile, StateProfile.FromConfigValue("OK").NibrsSubmissionFormat);
        Assert.Equal(NibrsSubmissionFormat.FbiFlatFile, StateProfile.Unknown.NibrsSubmissionFormat);

        Assert.IsType<TexasDpsFlatFileWriter>(NibrsSubmissionWriters.For(StateProfile.Texas));
        Assert.IsType<FbiFlatFileWriter>(NibrsSubmissionWriters.For(StateProfile.FromConfigValue("OK")));
        Assert.Equal(NibrsSubmissionFormat.FbiFlatFile, Fbi.Format);
        Assert.Equal(NibrsSubmissionFormat.TexasDpsFlatFile, Texas.Format);
    }

    [Fact]
    public void Another_state_s_incident_writes_the_FBI_levels_the_same_as_Texas()
    {
        var fbi = Fbi.Lines(NibrsFileEntry.First(Assault()));
        var texas = Texas.Lines(NibrsFileEntry.First(Assault()));

        Assert.Equal(fbi, texas);
    }
}
