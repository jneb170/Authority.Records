using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// The media blotter and public statistics, prepared then issued (roadmap 1.21, D40): who prepared and decided, the checks at
/// issue, and an issued output that never changes, with its records, figures, file and the issue it replaces.
/// </summary>
public sealed class PublicOutputTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Preparer = Guid.NewGuid();
    private static readonly Guid Issuer = Guid.NewGuid();
    private static readonly DateTime At = new(2026, 12, 3, 16, 0, 0, DateTimeKind.Utc);
    private static readonly string Fingerprint = new('A', 64);
    private static readonly string Sha = IssuedPublicOutputFile.HashOf([1, 2, 3]);

    private static PreparedPublicOutput Blotter(int held = 0, params (string Decision, string Key)[] decisions) =>
        PreparedPublicOutput.PrepareBlotter(Jurisdiction, Agency, new DateOnly(2026, 12, 2), "{}", Fingerprint, 7, held, decisions, Preparer, At);

    private static PreparedPublicOutput Statistics() =>
        PreparedPublicOutput.PrepareStatistics(Jurisdiction, Agency, "victims-by-sex", PublicOutputs.Year, new DateOnly(2025, 1, 1),
            new DateOnly(2025, 12, 31), "{}", Fingerprint, 4, Preparer, At);

    [Fact]
    public void A_prepared_blotter_keeps_its_date_its_fingerprint_its_preparer_and_the_decisions_about_held_rows()
    {
        var decider = Blotter(0, (PublicOutputs.AgeConfirmed, "person.1.child"), (PublicOutputs.LeftOut, "incident.2"),
            (PublicOutputs.AgeConfirmed, "person.1.child"));

        Assert.Equal(PublicOutputs.MediaBlotter, decider.Kind);
        Assert.Equal(new DateOnly(2026, 12, 2), decider.BlotterDate);
        Assert.Null(decider.Table);
        Assert.Equal(PublicOutputs.Prepared, decider.Status);
        Assert.Equal(["person.1.child"], decider.ConfirmedAges);
        Assert.Equal(["incident.2"], decider.LeftOutRows);
        Assert.Equal(2, decider.Decisions.Count);
        Assert.True(decider.WasPreparedOrDecidedBy(Preparer));
        Assert.False(decider.WasPreparedOrDecidedBy(Issuer));
        var raised = Assert.IsType<PublicOutputPreparedDomainEvent>(Assert.Single(decider.DomainEvents));
        Assert.Equal((7, 0, 2), (raised.RowCount, raised.HeldCount, raised.Decisions));
    }

    [Fact]
    public void A_decision_is_one_of_two_and_names_what_it_is_about()
    {
        Assert.Throws<DomainException>(() => Blotter(0, ("Approved", "incident.1")));
        Assert.Throws<DomainException>(() => Blotter(0, (PublicOutputs.LeftOut, " ")));
        Assert.Throws<DomainException>(() => Blotter(0, (PublicOutputs.LeftOut, new string('k', PublicOutputs.KeyMaxLength + 1))));
        Assert.Throws<ArgumentException>(() =>
            PreparedPublicOutput.PrepareBlotter(Jurisdiction, Agency, new DateOnly(2026, 12, 2), "{}", "short", 1, 0, [], Preparer, At));
    }

    [Theory]
    [InlineData(PublicOutputs.Month, "2025-03-01", "2025-03-31", true)]
    [InlineData(PublicOutputs.Quarter, "2025-04-01", "2025-06-30", true)]
    [InlineData(PublicOutputs.Year, "2025-01-01", "2025-12-31", true)]
    [InlineData(PublicOutputs.Month, "2025-03-02", "2025-03-31", false)]
    [InlineData(PublicOutputs.Quarter, "2025-03-01", "2025-05-31", false)]
    [InlineData(PublicOutputs.Year, "2025-01-01", "2025-06-30", false)]
    public void Public_statistics_are_prepared_only_for_a_whole_calendar_period(string period, string from, string to, bool accepted)
    {
        var act = () => PreparedPublicOutput.PrepareStatistics(Jurisdiction, Agency, "offenses-by-month", period, DateOnly.Parse(from),
            DateOnly.Parse(to), "{}", Fingerprint, 1, Preparer, At);
        if (accepted)
            Assert.Equal(period, act().Period);
        else
            Assert.Equal("public-output.period", Assert.Throws<DomainException>(act).Code);
    }

    [Fact]
    public void Issue_is_refused_while_a_held_row_is_undecided_or_once_the_output_built_again_differs()
    {
        Assert.Equal(PublicOutputCodes.HeldRows, Assert.Throws<DomainException>(() => Blotter(held: 1).EnsureIssuable(Fingerprint, 1)).Code);
        Assert.Equal(PublicOutputCodes.Changed, Assert.Throws<DomainException>(() => Blotter().EnsureIssuable(new string('B', 64), 0)).Code);
        Blotter().EnsureIssuable(Fingerprint, 0);
    }

    [Fact]
    public void Issuing_stores_what_left_and_the_prepared_output_cannot_be_issued_twice()
    {
        var prepared = Blotter();
        var version = prepared.ContentVersion;
        var incident = Guid.NewGuid();
        var replaced = Guid.NewGuid();

        var issued = IssuedPublicOutput.Issue(prepared, Guid.NewGuid(), " P-2026-000046 ", Sha,
            [("Incident", incident), ("Incident", incident), ("Arrest", Guid.NewGuid())], [], replaced, Issuer, At);
        prepared.MarkIssued(issued.Id);

        Assert.Equal("P-2026-000046", issued.OutputNumber);
        Assert.Equal(prepared.Id, issued.PreparedOutputId);
        Assert.Equal((Preparer, Issuer), (issued.PreparedByUserId, issued.IssuedByUserId));
        Assert.Equal(prepared.BlotterDate, issued.BlotterDate);
        Assert.Equal(replaced, issued.ReplacesId);
        Assert.Equal(2, issued.Records.Count); // each record once
        Assert.Empty(issued.Cells);
        var raised = Assert.IsType<PublicOutputIssuedDomainEvent>(Assert.Single(issued.DomainEvents));
        Assert.Equal((2, replaced), (raised.Records, raised.ReplacesId));
        Assert.True(prepared.IsIssued);
        Assert.NotEqual(version, prepared.ContentVersion);

        Assert.Throws<DomainException>(() => prepared.MarkIssued(Guid.NewGuid()));
        Assert.Throws<DomainException>(() => prepared.EnsureIssuable(Fingerprint, 0));
        Assert.Throws<DomainException>(() => IssuedPublicOutput.Issue(prepared, Guid.NewGuid(), "P-2026-000047", Sha, [], [], null, Issuer, At));
        Assert.Throws<RecordVersionConflictException>(() => prepared.EnsureVersion(version));
    }

    [Fact]
    public void Issued_statistics_keep_every_figure_and_name_no_record()
    {
        var issued = IssuedPublicOutput.Issue(Statistics(), Guid.NewGuid(), "P-2026-000048", Sha, [],
            [("F", "count", 3, true), ("M", "count", 120, true), ("U", "count", 0, false)], null, Issuer, At);

        Assert.Equal(3, issued.Cells.Count);
        Assert.Equal((3, true), (issued.Cells[0].Value, issued.Cells[0].Suppressed));
        Assert.Empty(issued.Records);
        Assert.Throws<ArgumentException>(() =>
            IssuedPublicOutput.Issue(Statistics(), Guid.NewGuid(), "P-2026-000049", Sha, [("Incident", Guid.NewGuid())], [], null, Issuer, At));
        Assert.Throws<ArgumentException>(() =>
            IssuedPublicOutput.Issue(Blotter(), Guid.NewGuid(), "P-2026-000050", Sha, [], [("F", "count", 1, true)], null, Issuer, At));
    }

    [Fact]
    public void The_stored_file_is_the_one_the_issued_output_records()
    {
        var issued = IssuedPublicOutput.Issue(Blotter(), Guid.NewGuid(), "P-2026-000051", Sha, [], [], null, Issuer, At);

        var file = IssuedPublicOutputFile.For(issued, [1, 2, 3], At);
        Assert.Equal(Sha, file.Sha256);
        Assert.Equal(3, file.Length);
        Assert.Equal(issued.Id, file.IssuedOutputId);
        Assert.Throws<ArgumentException>(() => IssuedPublicOutputFile.For(issued, [9, 9], At));
        Assert.Throws<ArgumentException>(() => IssuedPublicOutputFile.For(issued, [], At));
    }

    [Theory]
    [InlineData(PublicOutputs.Month, "2026-03-17", "2026-03-01", "2026-03-31", "March 2026")]
    [InlineData(PublicOutputs.Quarter, "2026-05-17", "2026-04-01", "2026-06-30", "Q2 2026")]
    [InlineData(PublicOutputs.Year, "2026-05-17", "2026-01-01", "2026-12-31", "2026")]
    public void A_calendar_period_holds_its_day(string period, string day, string start, string end, string label)
    {
        var (from, to) = PublicOutputs.CalendarPeriod(period, DateOnly.Parse(day));
        Assert.Equal((DateOnly.Parse(start), DateOnly.Parse(end)), (from, to));
        Assert.Equal(label, PublicOutputs.PeriodLabel(period, from));
    }

    // ---- Public releases (roadmap 1.21, D40) ----

    [Theory]
    [InlineData(RecordOutputs.MediaBlotter, "Media blotter")]
    [InlineData(RecordOutputs.PublicStatistics, "Public statistics")]
    public void A_public_release_names_no_record_and_no_request_and_says_which_output_it_is(string type, string label)
    {
        var output = RecordOutput.PublicRelease(Jurisdiction, Agency, 2026, 46, type, "  Media blotter for 12/03/2026 ", 12, Preparer, At);

        Assert.Equal(RecordOutputs.Release, output.Kind);
        Assert.Equal(type, output.OutputType);
        Assert.Equal(RecordOutputs.Pdf, output.Format);
        Assert.Equal(RecordOutputs.Completed, output.Outcome);
        Assert.Null(output.SubjectRecordType);
        Assert.Null(output.SubjectId);
        Assert.Null(output.Recipient);
        // What was left out for the preparer is counted only in the prepared output, never in the log.
        Assert.Null(output.WithheldCount);
        Assert.Equal(12, output.RowCount);
        Assert.Equal("Media blotter for 12/03/2026", output.FilterDescription);
        Assert.Equal(label, RecordOutputs.Label(type));
        var raised = Assert.IsType<RecordOutputRecordedDomainEvent>(Assert.Single(output.DomainEvents));
        Assert.Equal(RecordOutputs.Release, raised.Kind);
        Assert.Null(raised.SubjectId);
    }

    [Fact]
    public void A_public_release_is_only_the_blotter_or_public_statistics_and_says_what_it_is()
    {
        Assert.Throws<ArgumentException>(() => RecordOutput.PublicRelease(Jurisdiction, Agency, 2026, 1, RecordOutputs.IncidentRelease, "x", 1, Preparer, At));
        Assert.Throws<ArgumentException>(() => RecordOutput.PublicRelease(Jurisdiction, Agency, 2026, 1, RecordOutputs.ReportResult, "x", 1, Preparer, At));
        Assert.Throws<ArgumentException>(() => RecordOutput.PublicRelease(Jurisdiction, Agency, 2026, 1, RecordOutputs.MediaBlotter, " ", 1, Preparer, At));
        Assert.Throws<ArgumentOutOfRangeException>(() => RecordOutput.PublicRelease(Jurisdiction, Agency, 2026, 1, RecordOutputs.MediaBlotter, "x", -1, Preparer, At));
        var prepared = RecordOutput.PublicRelease(Jurisdiction, Agency, 2026, 1, RecordOutputs.PublicStatistics, new string('x', 400), 3, Preparer, At, prepared: true);
        Assert.Equal(RecordOutputs.Prepared, prepared.Outcome);
        Assert.Equal(RecordOutputs.FilterDescriptionMaxLength, prepared.FilterDescription!.Length);
    }
}
