using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Nibrs;

/// <summary>
/// The submission commands' and queries' shapes (roadmap 1.15 PR 4b): a month from January 1991, the clerk's additions
/// named by kind and id and at most <see cref="NibrsSubmission.MaxIncludedReports"/>, an earlier submission by its id, and
/// what reaches the audit trail of a refused Prepare (#500): the records it names, from the request alone. The held rules
/// and reasons a reader is told of are reduced as the check's own findings are.
/// </summary>
public sealed class NibrsSubmissionCommandValidatorTests
{
    private readonly PrepareNibrsSubmissionValidator _prepare = new();

    [Fact]
    public void A_month_with_nothing_added_is_valid() =>
        Assert.True(_prepare.Validate(new PrepareNibrsSubmissionCommand(2026, 11)).IsValid);

    [Theory]
    [InlineData(2026, 0)]
    [InlineData(2026, 13)]
    [InlineData(1990, 12)]
    [InlineData(9999, 1)]
    public void A_month_or_year_out_of_range_is_refused(int year, int month)
    {
        var result = _prepare.Validate(new PrepareNibrsSubmissionCommand(year, month));

        Assert.False(result.IsValid);
        Assert.All(result.Errors, e => Assert.Contains(e.PropertyName, new[] { nameof(PrepareNibrsSubmissionCommand.Year), nameof(PrepareNibrsSubmissionCommand.Month) }));
    }

    [Fact]
    public void Each_report_added_is_named_by_a_known_kind_and_an_id()
    {
        var result = _prepare.Validate(new PrepareNibrsSubmissionCommand(2026, 11, Include:
        [
            new NibrsReportSource(NibrsReportSourceKind.Incident, Guid.NewGuid()),
            new NibrsReportSource(NibrsReportSourceKind.Arrest, Guid.Empty),
            new NibrsReportSource((NibrsReportSourceKind)9, Guid.NewGuid()),
        ]));

        Assert.Equal(2, result.Errors.Count);
        Assert.All(result.Errors, e => Assert.StartsWith(nameof(PrepareNibrsSubmissionCommand.Include), e.PropertyName));
    }

    [Fact]
    public void A_null_report_added_is_refused_and_its_refusal_still_names_the_others()
    {
        var incident = Guid.NewGuid();
        var request = new PrepareNibrsSubmissionCommand(2026, 11, Include: [null!, new NibrsReportSource(NibrsReportSourceKind.Incident, incident)]);

        Assert.Equal(nameof(PrepareNibrsSubmissionCommand.Include), Assert.Single(_prepare.Validate(request).Errors).PropertyName);
        Assert.Equal(incident, Assert.Single(request.GetAuditSubjects()).RecordId);
    }

    [Fact]
    public void At_most_the_cap_of_reports_can_be_added_by_name()
    {
        var many = Enumerable.Range(0, NibrsSubmission.MaxIncludedReports + 1)
            .Select(_ => new NibrsReportSource(NibrsReportSourceKind.Incident, Guid.NewGuid()))
            .ToList();

        Assert.True(_prepare.Validate(new PrepareNibrsSubmissionCommand(2026, 11, Include: many[..^1])).IsValid);
        var result = _prepare.Validate(new PrepareNibrsSubmissionCommand(2026, 11, Include: many));
        Assert.Equal(nameof(PrepareNibrsSubmissionCommand.Include), Assert.Single(result.Errors).PropertyName);
    }

    [Fact]
    public void The_earlier_submission_is_named_by_an_id()
    {
        var result = _prepare.Validate(new PrepareNibrsSubmissionCommand(2026, 11, IncludeRejectedFrom: Guid.Empty));

        Assert.Equal(nameof(PrepareNibrsSubmissionCommand.IncludeRejectedFrom), Assert.Single(result.Errors).PropertyName);
        Assert.True(_prepare.Validate(new PrepareNibrsSubmissionCommand(2026, 11, IncludeRejectedFrom: Guid.NewGuid())).IsValid);
    }

    [Fact]
    public void Discard_names_the_submission() =>
        Assert.False(new DiscardNibrsSubmissionValidator().Validate(new DiscardNibrsSubmissionCommand(Guid.Empty)).IsValid);

    [Fact]
    public void A_refused_prepare_names_what_the_request_carries_and_nothing_else()
    {
        var earlier = Guid.NewGuid();
        var incident = Guid.NewGuid();
        var citation = Guid.NewGuid();
        var named = new PrepareNibrsSubmissionCommand(2026, 11, Include:
            [new NibrsReportSource(NibrsReportSourceKind.Incident, incident), new NibrsReportSource(NibrsReportSourceKind.Citation, citation)],
            IncludeRejectedFrom: earlier).GetAuditSubjects().ToList();

        Assert.Equal(
            [("NibrsSubmission", earlier), ("Incident", incident), ("Citation", citation)],
            named.Select(s => (s.RecordType, s.RecordId!.Value)));
        Assert.Empty(new PrepareNibrsSubmissionCommand(2026, 11).GetAuditSubjects());
    }

    // ---------------------------------------------------------------------
    // What a reader is told of the held rules and reasons
    // ---------------------------------------------------------------------

    [Theory]
    [InlineData("605", true)]   // Arrestee (Level 6), the writer's DE 42 after the month
    [InlineData("705", true)]   // Group B (Level 7)
    [InlineData("797", true)]   // the writer's accepted DE 42 unknown
    [InlineData("615", true)]   // the writer's blank inside an arrestee's DE 41
    [InlineData("715", true)]   // and a Group B report's
    [InlineData("T-943", true)] // a standalone Segment 9 line's arrest numbers
    [InlineData("101", false)]
    [InlineData("305", false)]
    public void Arrestee_rules_are_those_filed_under_levels_6_and_7_and_the_writers_own(string rule, bool arrestee) =>
        Assert.Equal(arrestee, NibrsHeldDetail.IsArresteeRule(rule));

    [Theory]
    [InlineData("305", true)]   // DE 17 after the month
    [InlineData("T-841", true)] // X without Segment 8's overflow
    [InlineData("T-840", true)] // the overflow without X
    [InlineData("605", false)]
    [InlineData("075", false)]
    public void Property_rules_are_those_filed_under_the_property_segment_and_the_writers_own(string rule, bool property) =>
        Assert.Equal(property, NibrsHeldDetail.IsPropertyRule(rule));

    [Fact]
    public void The_preparations_own_reasons_are_neither_but_the_arrest_awaiting_approval()
    {
        // Every fixed reason the preparation gives, so a new one is not left to be read by its words.
        var own = typeof(NibrsHoldReasons).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f is { IsLiteral: true } && f.FieldType == typeof(string)
                        && f.Name is not (nameof(NibrsHoldReasons.CheckErrorsPrefix) or nameof(NibrsHoldReasons.ArrestAwaitsApproval)))
            .Select(f => (string)f.GetRawConstantValue()!)
            .Concat([NibrsHoldReasons.CheckErrors(1), NibrsHoldReasons.CheckErrors(7)])
            .ToList();
        Assert.Contains(NibrsHoldReasons.NotBuilt, own);

        Assert.All(own, r => Assert.False(NibrsHeldDetail.IsArresteeReason(r) || NibrsHeldDetail.IsPropertyReason(r), r));
        Assert.True(NibrsHeldDetail.IsArresteeReason(NibrsHoldReasons.ArrestAwaitsApproval));
    }

    [Theory]
    [InlineData("DE 42 Arrest Date on an Arrestee Segment is after the month this submission reports.", true, false)]
    [InlineData("Level 6 Arrestee (0110): DE 47 Age of Arrestee is longer than its 4 positions.", true, false)]
    [InlineData("Level 7 Group B Arrest Report (0066): DE 41 Arrest Transaction Number must be digits.", true, false)]
    [InlineData("DE 17 Date Recovered is after the month this submission reports.", false, true)]
    [InlineData("Level 3 Property (0307): the segment has 11 property descriptions; it holds 10.", false, true)]
    [InlineData("Level 3 reports X (over 3 drug types), but Texas Segment 8 carries no drug overflow.", false, true)]
    [InlineData("DE 3 Incident Date is after the month this submission reports.", false, false)]
    [InlineData("A Group A incident needs an Offense, a Victim and an Offender Segment.", false, false)]
    public void A_writer_refusal_is_about_an_arrestee_or_property_by_what_it_names(string reason, bool arrestee, bool property)
    {
        Assert.Equal(arrestee, NibrsHeldDetail.IsArresteeReason(reason));
        Assert.Equal(property, NibrsHeldDetail.IsPropertyReason(reason));
    }

    [Fact]
    public void A_refusal_on_any_field_of_a_property_or_arrest_segment_is_withheld_by_its_segment_whatever_the_field_is_called()
    {
        // The writers word a field's refusal "{layout}: {field} {problem}" (NibrsFlatFileLayout), so a field whose name says
        // neither property nor arrest (Segment 8's "Number of Meth Labs") is still classified, and a new field with it.
        static IEnumerable<string> Refusals(NibrsSegmentLayout layout) => layout.Fields.Select(f => $"{layout.Name}: {f.Name} is not valid.");

        Assert.All(Refusals(NibrsSegmentLayouts.Property.Layout).Concat(Refusals(NibrsSegmentLayouts.TexasSegment8.Layout)),
            r => Assert.True(NibrsHeldDetail.IsPropertyReason(r), r));
        Assert.All(Refusals(NibrsSegmentLayouts.Arrestee.Layout).Concat(Refusals(NibrsSegmentLayouts.GroupBArrest.Layout)),
            r => Assert.True(NibrsHeldDetail.IsArresteeReason(r), r));
        Assert.All(Refusals(NibrsSegmentLayouts.Offense.Layout).Concat(Refusals(NibrsSegmentLayouts.Victim.Layout)),
            r => Assert.False(NibrsHeldDetail.IsPropertyReason(r) || NibrsHeldDetail.IsArresteeReason(r), r));
    }
}
