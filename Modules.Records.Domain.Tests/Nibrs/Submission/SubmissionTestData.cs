using System.Runtime.CompilerServices;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;

namespace Modules.Records.Domain.Tests.Nibrs.Submission;

/// <summary>Reports, headers and entries for the submission writer's tests (roadmap 1.15 PR 2), built as the projection builds them.</summary>
internal static class SubmissionTestData
{
    public const string Ori = "TX0000000";

    /// <summary>The written file's date: after June 2026, the reporting month the tests prepare.</summary>
    public static readonly DateOnly WrittenOn = new(2026, 7, 3);

    public static readonly DateOnly MayDate = new(2026, 5, 20);
    public static readonly DateOnly JuneDate = new(2026, 6, 15);

    public static NibrsSubmissionHeader FileHeader(bool reportsCargoTheft = true, int year = 2026, int month = 6, string ori = Ori) =>
        new(ori, year, month, WrittenOn, reportsCargoTheft);

    public static readonly INibrsSubmissionWriter Fbi = NibrsSubmissionWriters.For(NibrsSubmissionFormat.FbiFlatFile);
    public static readonly INibrsSubmissionWriter Texas = NibrsSubmissionWriters.For(NibrsSubmissionFormat.TexasDpsFlatFile);

    /// <summary>
    /// An aggravated assault with every segment the writer fills: one offense, one victim related to two offenders (one
    /// unknown), and one arrestee; the values are full-width, so each field's fill shows.
    /// </summary>
    public static NibrsIncidentReport Assault(string number = "26-000100", DateOnly? date = null, string? ori = Ori, string? cargoTheft = "N") =>
        new(
            ori,
            new NibrsAdministrativeSegment(number, date ?? JuneDate, null, "22", cargoTheft, "N", null),
            [new NibrsOffenseSegment("13A", "C", ["A"], ["88"], "20", null, null, [], ["11A", "12"])],
            [],
            [
                new NibrsVictimSegment(1, ["13A"], "I", null, null, null, "40", "F", "W", "N", "R", ["01"], null, ["B"],
                    [new NibrsRelationship(0, "RU"), new NibrsRelationship(1, "AQ")]),
            ],
            [new NibrsOffenderSegment(0, null, null, null, null), new NibrsOffenderSegment(1, "2530", "M", "W", "N")],
            [ArresteeSegment()],
            null,
            []);

    public static NibrsArresteeSegment ArresteeSegment(string number = "AR-26-000001", DateOnly? date = null, int sequence = 1, string? multiple = "N") =>
        new(sequence, number, date ?? new DateOnly(2026, 6, 16), "O", multiple, "13A", ["11A"], "25", "M", "W", "N", "R", null);

    public static NibrsGroupBArrestReport GroupB(string number = "AR-26-000050", DateOnly? date = null, string? ori = Ori) =>
        new(ori, new NibrsArresteeSegment(1, number, date ?? JuneDate, "S", null, "90D", ["01"], "17", "F", "B", "N", "R", "H"));

    /// <summary>
    /// A Texas incident: the assault with Segment 8 (family violence) and two Segment 9 lines, each with the arrest numbers
    /// 1.2 derives for its offender: one with 04 and 02 only (positions 71 to 127 blank, T-935) and one with 03 (extended).
    /// </summary>
    public static NibrsIncidentReport TexasAssault(string number = "26-000100", DateOnly? date = null, string? familyViolence = "Y") =>
        Assault(number, date) with
        {
            TexasFamilyViolence = new TexasFamilyViolenceSegment(familyViolence),
            TexasSexualAssault =
            [
                new TexasSexualAssaultSegment(1, 1, ["04", "02"], "AR-26-000001", 1, null),
                new TexasSexualAssaultSegment(1, 0, ["03"], "AR-26-000001", 1, new TexasSexualAssaultExtendedSegment(
                    "12", "F", "W", "N", "25", "M", "W", "N", "AQ", ["11A", "12"], ["B", "N"], "20", ["A"], ["88"])),
            ],
        };

    /// <summary>A standalone Texas Segment 9: no Group A offense, one line with 03 (DPS "Standalone Segment 9 submissions").</summary>
    public static NibrsIncidentReport StandaloneSegment9(string number = "26-000400", string? arrestNumber = null) =>
        new(
            Ori,
            new NibrsAdministrativeSegment(number, JuneDate, null, "09", null, "N", null),
            [],
            [],
            [new NibrsVictimSegment(1, [], "I", null, null, null, "12", "F", "W", "N", "R", [], null, [], [])],
            [new NibrsOffenderSegment(1, "30", "M", "W", "N")],
            [],
            null,
            [
                new TexasSexualAssaultSegment(1, 1, ["03"], arrestNumber, arrestNumber is null ? null : 1,
                    new TexasSexualAssaultExtendedSegment("12", "F", "W", "N", "30", "M", "W", "N", "ST", ["99"], ["N"], "20", ["N"], ["88"])),
            ]);

    public static NibrsAcceptedReport Accepted(INibrsReport report) => NibrsAcceptedReport.From(report);

    public static NibrsAcceptedReport AcceptedIncident(string number = "26-000100", DateOnly? date = null, string? ori = Ori) =>
        new(NibrsReportType.GroupAIncident, new NibrsReportKeys(ori, number, date ?? MayDate), StandaloneSegment9: false);

    public static NibrsAcceptedReport AcceptedGroupB(string number = "AR-26-000050", DateOnly? date = null, string? ori = Ori) =>
        new(NibrsReportType.GroupBArrest, new NibrsReportKeys(ori, number, date ?? MayDate), StandaloneSegment9: false);

    /// <summary>
    /// A Property Segment. The type is empty until 1.10N fills it, so it is made without its constructor: the writer only
    /// counts property segments until 1.15 PR 7 writes them, and this test data then needs no change when 1.10N adds fields.
    /// </summary>
    public static NibrsPropertySegment AnyPropertySegment() =>
        (NibrsPropertySegment)RuntimeHelpers.GetUninitializedObject(typeof(NibrsPropertySegment));

    /// <summary>The lines of an entry the writer must write; fails with the refusals otherwise.</summary>
    public static IReadOnlyList<string> Lines(this INibrsSubmissionWriter writer, NibrsFileEntry entry, NibrsSubmissionHeader? header = null)
    {
        var result = writer.Write(header ?? FileHeader(), entry);
        Assert.True(result.IsWritten, string.Join(" | ", result.Refusals.Select(r => $"{r.Rule}: {r.Reason}")));
        return result.Lines;
    }

    /// <summary>The refusals for an entry the writer must refuse; it writes no line.</summary>
    public static IReadOnlyList<NibrsWriteRefusal> Refusals(this INibrsSubmissionWriter writer, NibrsFileEntry entry, NibrsSubmissionHeader? header = null)
    {
        var result = writer.Write(header ?? FileHeader(), entry);
        Assert.False(result.IsWritten, "The writer wrote the report.");
        Assert.Empty(result.Lines);
        return result.Refusals;
    }

    /// <summary>The layout a written line belongs to, by its Segment Level and Segment Length.</summary>
    public static NibrsSegmentLayout LayoutOf(string line) => (line[4], line[..4]) switch
    {
        ('0', _) => NibrsSegmentLayouts.ZeroReport.Layout,
        ('1', "0088") => NibrsSegmentLayouts.Administrative.CargoTheftLayout,
        ('1', _) => NibrsSegmentLayouts.Administrative.Layout,
        ('2', _) => NibrsSegmentLayouts.Offense.Layout,
        ('4', _) => NibrsSegmentLayouts.Victim.Layout,
        ('5', _) => NibrsSegmentLayouts.Offender.Layout,
        ('6', _) => NibrsSegmentLayouts.Arrestee.Layout,
        ('7', _) => NibrsSegmentLayouts.GroupBArrest.Layout,
        ('8', _) => NibrsSegmentLayouts.TexasSegment8.Layout,
        ('9', _) => NibrsSegmentLayouts.TexasSegment9.Layout,
        _ => throw new InvalidOperationException($"No layout for level {line[4]}."),
    };

    /// <summary>Reads a line with its own layout, strictly (<see cref="NibrsSegmentLayout.Read"/>).</summary>
    public static NibrsSegmentValues Read(string line) => LayoutOf(line).Read(line);

    /// <summary>Each line's level and action, as "1I", "7D".</summary>
    public static IReadOnlyList<string> Shape(IEnumerable<string> lines) => lines.Select(l => $"{l[4]}{l[5]}").ToList();
}
