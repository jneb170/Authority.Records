using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using static Modules.Records.Domain.Tests.Nibrs.Submission.SubmissionTestData;

namespace Modules.Records.Domain.Tests.Nibrs.Submission;

/// <summary>
/// Every writer refusal says what it is about (roadmap 1.15 PR 5a; the owner's answer on #644, question 3), so a held
/// report's reasons are reduced for a reader by that segment rather than by their wording: an arrestee's (Level 6, a Group B
/// report's Level 7, Segment 9's arrest numbers) and property's (Level 3, Segment 8's drug part) apart from the rest.
/// </summary>
public sealed class WriteRefusalSegmentTests
{
    private static readonly DateOnly July = new(2026, 7, 1);

    private static NibrsWriteRefusal Refusal(INibrsSubmissionWriter writer, NibrsFileEntry entry, Func<NibrsWriteRefusal, bool> which) =>
        Assert.Single(writer.Refusals(entry), r => which(r));

    private static Func<NibrsWriteRefusal, bool> Rule(string rule) => r => r.Rule == rule;

    private static Func<NibrsWriteRefusal, bool> Saying(string text) => r => r.Reason.Contains(text, StringComparison.Ordinal);

    /// <summary>Entries the writers refuse, each with the refusal looked for and the segment it is about.</summary>
    public static TheoryData<string, Func<NibrsWriteRefusal>, string> Refusals() => new()
    {
        // Level 1, the incident and the report as a whole.
        { "DE 3 after the month (170)", () => Refusal(Fbi, NibrsFileEntry.First(Assault(date: July)), Rule("170")), NibrsSegments.Administrative },
        { "DE 2 with a blank (115)", () => Refusal(Fbi, NibrsFileEntry.First(Assault("26 000100")), Rule("115")), NibrsSegments.Administrative },
        { "no ORI (101)", () => Refusal(Fbi, NibrsFileEntry.First(Assault(ori: null)), Rule("101")), NibrsSegments.Administrative },
        { "no victim (075)", () => Refusal(Fbi, NibrsFileEntry.First(Assault() with { Victims = [] }), Rule("075")), NibrsSegments.Incident },
        { "another projection version", () => Refusal(Fbi, NibrsFileEntry.First(Assault() with { Version = 2 }), Saying("projection version")), NibrsSegments.Report },
        { "Texas segments in the FBI's file", () => Refusal(Fbi, NibrsFileEntry.First(TexasAssault()), Saying("does not write")), NibrsSegments.Report },
        { "a Group A delete with no accepted date (197)", () => Refusal(Fbi, NibrsFileEntry.Deletion(new NibrsAcceptedReport(NibrsReportType.GroupAIncident, new NibrsReportKeys(Ori, "26-000100", null), StandaloneSegment9: false)), Rule("197")), NibrsSegments.Administrative },
        { "a Group A delete under another ORI", () => Refusal(Fbi, NibrsFileEntry.Deletion(AcceptedIncident(ori: "TX9999999")), Saying("ORI changed")), NibrsSegments.Administrative },

        // A field of a line, filed under its level.
        { "a victim's sequence number too long", () => Refusal(Fbi, NibrsFileEntry.First(Assault() with { Victims = [Assault().Victims[0] with { SequenceNumber = 1000 }] }), Saying("Victim Sequence Number")), NibrsSegments.Victim },
        { "an offense's location not digits", () => Refusal(Fbi, NibrsFileEntry.First(Assault() with { Offenses = [Assault().Offenses[0] with { LocationType = "2A" }] }), Saying("Location Type")), NibrsSegments.Offense },

        // An arrestee: Level 6, Level 7 and Segment 9's arrest numbers.
        { "DE 42 after the month (605)", () => Refusal(Fbi, NibrsFileEntry.First(Assault() with { Arrestees = [ArresteeSegment(date: July)] }), Rule("605")), NibrsSegments.Arrestee },
        { "DE 41 with a blank on Level 7 (715)", () => Refusal(Fbi, NibrsFileEntry.First(GroupB("AR 26")), Rule("715")), NibrsSegments.GroupB },
        { "DE 41 with a blank on Level 6 (615)", () => Refusal(Fbi, NibrsFileEntry.First(Assault() with { Arrestees = [ArresteeSegment("AR 26")] }), Rule("615")), NibrsSegments.Arrestee },
        { "an arrestee's age with a blank", () => Refusal(Fbi, NibrsFileEntry.First(Assault() with { Arrestees = [ArresteeSegment() with { Age = "2 5" }] }), Saying("Level 6")), NibrsSegments.Arrestee },
        { "a Group B arrest after the month (705)", () => Refusal(Fbi, NibrsFileEntry.First(GroupB(date: July)), Rule("705")), NibrsSegments.GroupB },
        { "a Group B report with no ORI (701)", () => Refusal(Fbi, NibrsFileEntry.First(GroupB(ori: null)), Rule("701")), NibrsSegments.GroupB },
        { "a Group B delete with no accepted date (797)", () => Refusal(Fbi, NibrsFileEntry.Deletion(new NibrsAcceptedReport(NibrsReportType.GroupBArrest, new NibrsReportKeys(Ori, "AR-26-000050", null), StandaloneSegment9: false)), Rule("797")), NibrsSegments.GroupB },
        { "Segment 9's arrest number (617)", () => Refusal(Texas, NibrsFileEntry.First(TexasAssault() with { TexasSexualAssault = [TexasAssault().TexasSexualAssault[1] with { ArrestTransactionNumber = "AR/26/1" }] }), Rule("617")), NibrsSegments.Arrestee },
        { "a standalone Segment 9's arrest number (T-943)", () => Refusal(Texas, NibrsFileEntry.First(StandaloneSegment9(arrestNumber: "AR-26-000009")), Rule("T-943")), NibrsSegments.Arrestee },

        // Property: Level 3 and Segment 8's drug part.
        { "a recovery after the month (305)", () => Refusal(Fbi, NibrsFileEntry.First(Assault() with { Property = [new NibrsPropertySegment(NibrsCodes.LossRecovered, [new NibrsPropertyDescription(NibrsCodes.PropertyFirearms, 400, July)], null, null, [])] }), Rule("305")), NibrsSegments.Property },
        { "a loss type too long", () => Refusal(Fbi, NibrsFileEntry.First(Assault() with { Property = [AnyPropertySegment() with { LossType = "77" }] }), Saying("Level 3")), NibrsSegments.Property },
        { "Segment 8's drug overflow without X in Level 3 (T-840)", () => Refusal(Texas, NibrsFileEntry.First(Assault() with { TexasDrugSeizure = new([new NibrsDrugEntry("F", 2m, "FO")], null, null, [null, null, null, null, null, null], []) }), Rule("T-840")), NibrsSegments.Property },
        { "a Segment 8 marijuana field count too long", () => Refusal(Texas, NibrsFileEntry.First(Assault() with { TexasDrugSeizure = new([], 4, 12, [null, null, null, null, null, null], []) }), Saying("Number of Marijuana Fields")), NibrsSegments.Property },

        // The report as a whole, and its ORI.
        { "a Group A report under another ORI", () => Refusal(Fbi, NibrsFileEntry.First(Assault(ori: "TX0000001")), Saying("another ORI")), NibrsSegments.Administrative },
        { "a Group B report under another ORI", () => Refusal(Fbi, NibrsFileEntry.First(GroupB(ori: "TX0000001")), Saying("another ORI")), NibrsSegments.GroupB },

        // A standalone Segment 9 with a Segment 8: each part under what it is about.
        { "a standalone Segment 9 with a family violence indicator", () => Refusal(Texas, NibrsFileEntry.First(StandaloneSegment9() with { TexasFamilyViolence = new("N") }), Saying("family violence indicator is sent only")), NibrsSegments.FamilyViolence },
        { "a standalone Segment 9 with a drug seizure", () => Refusal(Texas, NibrsFileEntry.First(StandaloneSegment9() with { TexasDrugSeizure = new([], 4, 2, [null, null, null, null, null, null], []) }), Saying("drug seizure is sent only")), NibrsSegments.Property },

        // Texas Segments 8 and 9 otherwise.
        { "a Segment 8 family violence indicator too long", () => Refusal(Texas, NibrsFileEntry.First(TexasAssault(familyViolence: "YY") with { TexasSexualAssault = [] }), Saying("Family Violence Indicator")), NibrsSegments.FamilyViolence },
        { "a Segment 9 line with extended fields and no 03, 06 or 08 (T-935)", () => Refusal(Texas, NibrsFileEntry.First(TexasAssault() with { TexasSexualAssault = [new TexasSexualAssaultSegment(1, 1, ["04"], null, null, TexasAssault().TexasSexualAssault[1].Extended)] }), Rule("T-935")), NibrsSegments.SexualAssault },
        { "a Segment 9 line without a Texas code (T-932)", () => Refusal(Texas, NibrsFileEntry.First(TexasAssault() with { TexasSexualAssault = [new TexasSexualAssaultSegment(1, 1, [], null, null, null)] }), Rule("T-932")), NibrsSegments.SexualAssault },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public void A_refusal_is_filed_under_what_it_is_about(string because, Func<NibrsWriteRefusal> refusal, string segment)
    {
        Assert.False(string.IsNullOrEmpty(because));
        Assert.Equal(segment, refusal().Segment);
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public void A_refusals_rule_is_about_what_the_check_or_the_writers_table_files_it_under(string because, Func<NibrsWriteRefusal> make, string _)
    {
        var refusal = make();
        if (refusal.Rule is not { } rule)
            return;

        // A held rule is told to a reader by NibrsSegments.OfRule, a held reason by the refusal's segment: they must agree,
        // so a rule the catalogue does not list must be in WriterRules. An arrest number refused on a Group B report is filed
        // under Group B, which the check's DE 41 rules call Arrestee: both are an arrestee's.
        var filed = NibrsSegments.OfRule(rule);
        Assert.True(filed is not null, $"{because}: rule {rule} is neither in the check's catalogue nor in NibrsSegments.WriterRules.");
        Assert.True(
            filed == refusal.Segment || (NibrsSegments.IsAboutArrestee(filed) && NibrsSegments.IsAboutArrestee(refusal.Segment)),
            $"{because}: rule {rule} is filed under {filed}, the refusal under {refusal.Segment}.");
    }

    [Fact]
    public void The_writers_rules_table_lists_only_rules_the_check_does_not_and_only_known_segments()
    {
        Assert.All(NibrsSegments.WriterRules, r =>
        {
            Assert.DoesNotContain(NibrsRules.All, listed => listed.Number == r.Key);
            Assert.Contains(r.Value, NibrsSegments.All);
        });
    }

    [Fact]
    public void A_refusal_over_the_whole_file_is_filed_under_what_it_is_about()
    {
        // Two reports naming one number: a Group A collision is DE 2's (Administrative), a Group B one DE 41's (Group B).
        var incidents = Fbi.WriteFile(FileHeader(), [NibrsFileEntry.First(Assault()), NibrsFileEntry.First(Assault())], zeroReport: false, fileNumber: 1);
        Assert.Contains(incidents.Items.SelectMany(i => i.Result.Refusals), r => r.Reason.Contains("(DE 2)", StringComparison.Ordinal) && r.Segment == NibrsSegments.Administrative);
        var arrests = Fbi.WriteFile(FileHeader(), [NibrsFileEntry.First(GroupB()), NibrsFileEntry.First(GroupB())], zeroReport: false, fileNumber: 1);
        Assert.Contains(arrests.Items.SelectMany(i => i.Result.Refusals), r => r.Reason.Contains("(DE 41)", StringComparison.Ordinal) && r.Segment == NibrsSegments.GroupB);

        // 088: a Group B number that is an incident number in the file.
        var clash = Fbi.WriteFile(FileHeader(), [NibrsFileEntry.First(Assault("AR-26-000050")), NibrsFileEntry.First(GroupB("AR-26-000050"))], zeroReport: false, fileNumber: 1);
        Assert.Equal(NibrsSegments.GroupB, Assert.Single(clash.Items.SelectMany(i => i.Result.Refusals), r => r.Rule == "088").Segment);

        // The zero report beside a report of the month (028, 029) is about the report as a whole.
        var zero = Fbi.WriteFile(FileHeader(), [NibrsFileEntry.First(Assault())], zeroReport: true, fileNumber: 1);
        var withIncident = Assert.Single(zero.ZeroReport!.Result.Refusals);
        Assert.Equal(("028", NibrsSegments.Report), (withIncident.Rule, withIncident.Segment));
        var zeroB = Fbi.WriteFile(FileHeader(), [NibrsFileEntry.First(GroupB())], zeroReport: true, fileNumber: 1);
        var withArrest = Assert.Single(zeroB.ZeroReport!.Result.Refusals);
        Assert.Equal(("029", NibrsSegments.Report), (withArrest.Rule, withArrest.Segment));
        Assert.All(new[] { withIncident, withArrest }, r => Assert.Equal(NibrsSegments.OfRule(r.Rule!), r.Segment));
    }

    [Fact]
    public void Every_rule_of_the_check_is_filed_under_a_known_segment() =>
        Assert.All(NibrsRules.All, r => Assert.Contains(r.Segment, NibrsSegments.All));

    [Fact]
    public void A_refusal_needs_a_known_segment()
    {
        Assert.Throws<ArgumentException>(() => new NibrsWriteRefusal("Level 6", null, "Anything."));
        Assert.Equal(NibrsSegments.Arrestee, new NibrsWriteRefusal(NibrsSegments.Arrestee, "605", "DE 42.").Segment);
    }

    [Fact]
    public void Each_level_is_about_its_own_segment_and_the_texas_fields_that_are_not_say_so()
    {
        Assert.Equal(NibrsSegments.Arrestee, NibrsSegmentLayouts.Arrestee.Layout.Segment);
        Assert.Equal(NibrsSegments.GroupB, NibrsSegmentLayouts.GroupBArrest.Layout.Segment);
        Assert.Equal(NibrsSegments.Property, NibrsSegmentLayouts.Property.Layout.Segment);
        Assert.Equal(NibrsSegments.FamilyViolence, NibrsSegmentLayouts.TexasSegment8.Layout.Segment);
        Assert.Equal(NibrsSegments.SexualAssault, NibrsSegmentLayouts.TexasSegment9.Layout.Segment);

        // Segment 8: every field past the family violence indicator (the drug part) is property's; Segment 9's arrest
        // numbers are an arrestee's and nothing else on it is.
        var segment8 = NibrsSegmentLayouts.TexasSegment8.Layout.Fields;
        Assert.All(segment8.Where(f => f.Start > NibrsSegmentLayouts.TexasSegment8.FamilyViolence.End), f => Assert.Equal(NibrsSegments.Property, f.Segment));
        Assert.All(segment8.Where(f => f.Start <= NibrsSegmentLayouts.TexasSegment8.FamilyViolence.End), f => Assert.Null(f.Segment));
        Assert.Equal(
            [NibrsSegmentLayouts.TexasSegment9.ArrestTransactionNumber, NibrsSegmentLayouts.TexasSegment9.ArresteeSequenceNumber],
            NibrsSegmentLayouts.TexasSegment9.Layout.Fields.Where(f => f.Segment is not null).ToList());
        Assert.All(NibrsSegmentLayouts.TexasSegment9.Layout.Fields.Where(f => f.Segment is not null), f => Assert.Equal(NibrsSegments.Arrestee, f.Segment));
    }
}
