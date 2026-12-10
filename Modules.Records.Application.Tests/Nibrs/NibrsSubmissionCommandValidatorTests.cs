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

    [Theory]
    [InlineData("101", false)]
    [InlineData("T-943", false)]
    [InlineData("028", false)]
    [InlineData("RMS-999", true)]
    [InlineData("", true)]
    public void A_rule_neither_the_check_nor_the_writers_know_is_unknown(string rule, bool unknown) =>
        Assert.Equal(unknown, NibrsHeldDetail.IsUnknownRule(rule));

    [Fact]
    public void The_preparations_own_reasons_are_shown_but_the_arrest_awaiting_approval_and_none_reads_as_a_refusal()
    {
        // Every fixed reason the preparation gives, so a new one left out of NibrsHoldReasons.Fixed is not missed.
        var own = typeof(NibrsHoldReasons).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f is { IsLiteral: true } && f.FieldType == typeof(string) && f.Name != nameof(NibrsHoldReasons.CheckErrorsPrefix))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();
        Assert.Equal(own.Order(), NibrsHoldReasons.Fixed.Order());

        Assert.All(own.Concat([NibrsHoldReasons.CheckErrors(1), NibrsHoldReasons.CheckErrors(7)]), r =>
        {
            Assert.Null(NibrsHoldReasons.RefusalSegment(r));
            Assert.Equal(r == NibrsHoldReasons.ArrestAwaitsApproval ? NibrsHeldDetail.HeldReasonKind.Arrestee : NibrsHeldDetail.HeldReasonKind.Shown,
                NibrsHeldDetail.KindOf(r));
        });
    }

    [Theory]
    [InlineData(NibrsSegments.Arrestee, NibrsHeldDetail.HeldReasonKind.Arrestee)]
    [InlineData(NibrsSegments.GroupB, NibrsHeldDetail.HeldReasonKind.Arrestee)]
    [InlineData(NibrsSegments.Property, NibrsHeldDetail.HeldReasonKind.Property)]
    [InlineData(NibrsSegments.Administrative, NibrsHeldDetail.HeldReasonKind.Shown)]
    [InlineData(NibrsSegments.Offense, NibrsHeldDetail.HeldReasonKind.Shown)]
    [InlineData(NibrsSegments.Victim, NibrsHeldDetail.HeldReasonKind.Shown)]
    [InlineData(NibrsSegments.Offender, NibrsHeldDetail.HeldReasonKind.Shown)]
    [InlineData(NibrsSegments.Incident, NibrsHeldDetail.HeldReasonKind.Shown)]
    [InlineData(NibrsSegments.FamilyViolence, NibrsHeldDetail.HeldReasonKind.Shown)]
    [InlineData(NibrsSegments.SexualAssault, NibrsHeldDetail.HeldReasonKind.Shown)]
    [InlineData(NibrsSegments.Report, NibrsHeldDetail.HeldReasonKind.Shown)]
    public void A_writer_refusal_is_told_by_the_segment_it_is_about_whatever_its_words(string segment, NibrsHeldDetail.HeldReasonKind kind)
    {
        // The same words under each segment: only the segment decides (the owner's answer on #644, question 3).
        var held = NibrsHoldReasons.Refused(new NibrsWriteRefusal(segment, null, "Level 6 Arrestee (0110): the property is not valid."));

        Assert.Equal(segment, NibrsHoldReasons.RefusalSegment(held));
        Assert.Equal(kind, NibrsHeldDetail.KindOf(held));
    }

    [Theory]
    [InlineData("DE 3 Incident Date is after the month this submission reports.")]
    [InlineData("Level 4 Victim (0141): Age of Victim (DE 26) has a blank inside it.")]
    [InlineData("Arrest: DE 42 Arrest Date is after the month this submission reports.")]
    [InlineData("")]
    public void A_line_that_names_no_known_segment_is_unknown_and_told_only_to_a_reader_of_everything(string reason)
    {
        // A refusal held before refusals carried their segment, or anything else this does not know: never guessed from its words.
        Assert.Null(NibrsHoldReasons.RefusalSegment(reason));
        Assert.Equal(NibrsHeldDetail.HeldReasonKind.Unknown, NibrsHeldDetail.KindOf(reason));
    }
}
