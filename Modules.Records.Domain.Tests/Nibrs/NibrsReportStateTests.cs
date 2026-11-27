using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>
/// <see cref="NibrsReportState"/> (roadmap 1.2, specification section 5): recording acceptance and deletion, applying
/// the tracker's result, and the events the audit trail records.
/// </summary>
public sealed class NibrsReportStateTests
{
    private static readonly DateOnly Today = new(2026, 11, 26);
    private static readonly DateOnly AcceptedOn = new(2026, 11, 20);
    private static readonly DateTime Now = new(2026, 11, 26, 18, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Clerk = Guid.NewGuid();

    private static (Incident Incident, NibrsCheckContext Context) Assault()
    {
        var incident = NibrsTestIncident.Create(incidentNum: "26-000100");
        incident.AddOffense("13A", NibrsTestIncident.Offense(weapons: ["12"]), NibrsTestIncident.Context);
        incident.AddOffender(NibrsTestIncident.Offender(), NibrsTestIncident.Context);
        incident.AddVictim(NibrsTestIncident.Person(["13A"], injuries: ["B"], circumstances: ["01"], relationships: [(1, "AQ")]), NibrsTestIncident.Context);
        return (incident, NibrsCheckContext.ForTests(new DateOnly(2026, 6, 15), incidentHour: 22));
    }

    private static NibrsIncidentReport Report(Incident incident, NibrsCheckContext context) => NibrsIncidentReport.Build(incident, context);

    private static NibrsReportState Accept(Incident incident, NibrsIncidentReport report, string? reference = "DPS-123") =>
        new NibrsReportStateFactory().Accept(Guid.NewGuid(), Guid.NewGuid(), NibrsReportSourceKind.Incident, incident.Id, 42, report,
            NibrsReportFingerprint.Of(report), AcceptedOn, reference, Today, Clerk, Now);

    private static void ChangeVictimAge(Incident incident, string age)
    {
        var victim = incident.Victims.Single();
        incident.UpdateVictim(victim.Id, victim.Details with { Age = age }, NibrsTestIncident.Context);
    }

    [Fact]
    public void Recording_acceptance_keeps_the_projection_its_keys_and_fingerprint_and_raises_an_event()
    {
        var (incident, context) = Assault();
        var report = Report(incident, context);

        var state = Accept(incident, report);

        Assert.Equal((NibrsReportStatus.Accepted, NibrsReportType.GroupAIncident, NibrsReportFingerprint.Of(report)),
            (state.Status, state.ReportType, state.AcceptedFingerprint));
        Assert.Equal(new NibrsReportKeys("TX0000000", "26-000100", new DateOnly(2026, 6, 15)), state.Keys);
        Assert.Equal((AcceptedOn, Now, Clerk, "DPS-123"), (state.AcceptedOn, state.AcceptedAtUtc, state.AcceptedByUserId, state.AcceptedReference));
        Assert.Equal(NibrsReportProjection.ProjectionVersion, state.AcceptedProjectionVersion);
        Assert.Equal(NibrsReportFingerprint.Of(report), NibrsReportFingerprint.Of(NibrsReportJson.TryRead(state.AcceptedProjection)!));

        var accepted = Assert.IsType<NibrsReportAcceptedDomainEvent>(Assert.Single(state.DomainEvents));
        Assert.Equal((incident.Id, 42L, (NibrsReportStatus?)null, "DPS-123"), (accepted.SourceId, accepted.SourceRecordNumber, accepted.PreviousStatus, accepted.Reference));
    }

    [Fact]
    public void Acceptance_against_a_fingerprint_that_is_no_longer_the_records_is_a_conflict()
    {
        var (incident, context) = Assault();
        var shown = NibrsReportFingerprint.Of(Report(incident, context));
        ChangeVictimAge(incident, "41");

        Assert.Throws<RecordVersionConflictException>(() => new NibrsReportStateFactory().Accept(Guid.NewGuid(), Guid.NewGuid(),
            NibrsReportSourceKind.Incident, incident.Id, 42, Report(incident, context), shown, AcceptedOn, null, Today, Clerk, Now));
    }

    [Fact]
    public void Acceptance_is_refused_for_a_future_date_or_a_long_reference()
    {
        var (incident, context) = Assault();
        var report = Report(incident, context);
        var fingerprint = NibrsReportFingerprint.Of(report);
        var factory = new NibrsReportStateFactory();

        Assert.Equal("nibrs.report.accepted-future", Assert.Throws<DomainException>(() => factory.Accept(Guid.NewGuid(), Guid.NewGuid(),
            NibrsReportSourceKind.Incident, incident.Id, 1, report, fingerprint, Today.AddDays(1), null, Today, Clerk, Now)).Code);
        Assert.Equal("nibrs.report.reference-too-long", Assert.Throws<DomainException>(() => factory.Accept(Guid.NewGuid(), Guid.NewGuid(),
            NibrsReportSourceKind.Incident, incident.Id, 1, report, fingerprint, AcceptedOn, new string('X', 51), Today, Clerk, Now)).Code);
    }

    [Fact]
    public void Acceptance_is_allowed_when_the_check_finds_errors()
    {
        // No offender and no weapon: the check finds errors, and the state's own edits decide acceptance.
        var incident = NibrsTestIncident.Create();
        incident.AddOffense("13A", NibrsTestIncident.Offense(), NibrsTestIncident.Context);
        var context = NibrsCheckContext.ForTests(new DateOnly(2026, 6, 15));
        Assert.Contains(NibrsIncidentCheck.Run(incident, context), f => f.Severity == NibrsFindingSeverity.Error);

        var state = Accept(incident, Report(incident, context));

        Assert.Equal(NibrsReportStatus.Accepted, state.Status);
    }

    [Fact]
    public void A_changed_field_marks_the_report_and_undoing_it_marks_it_accepted_again()
    {
        var (incident, context) = Assault();
        var state = Accept(incident, Report(incident, context));
        state.ClearDomainEvents();

        ChangeVictimAge(incident, "41");
        Assert.True(state.ApplyCurrent(NibrsReportAssessment.Reported(Report(incident, context)), Now));

        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, state.Status);
        Assert.Contains("Victim", state.ChangeSummary);
        Assert.Equal(Now, state.ChangedAtUtc);
        var changed = Assert.IsType<NibrsReportStatusChangedDomainEvent>(Assert.Single(state.DomainEvents));
        Assert.Equal((NibrsReportStatus.Accepted, NibrsReportStatus.ChangedSinceAcceptance), (changed.PreviousStatus, changed.Status));
        Assert.DoesNotContain("41", changed.ChangeSummary);
        state.ClearDomainEvents();

        ChangeVictimAge(incident, "30"); // back to the age the state accepted
        Assert.True(state.ApplyCurrent(NibrsReportAssessment.Reported(Report(incident, context)), Now.AddMinutes(5)));

        Assert.Equal((NibrsReportStatus.Accepted, (string?)null, (DateTime?)null), (state.Status, state.ChangeSummary, state.ChangedAtUtc));
        Assert.Equal(NibrsReportStatus.Accepted, Assert.IsType<NibrsReportStatusChangedDomainEvent>(Assert.Single(state.DomainEvents)).Status);
    }

    [Fact]
    public void Applying_the_same_result_twice_changes_nothing()
    {
        var (incident, context) = Assault();
        var state = Accept(incident, Report(incident, context));
        ChangeVictimAge(incident, "41");
        var current = NibrsReportAssessment.Reported(Report(incident, context));
        state.ApplyCurrent(current, Now);
        state.ClearDomainEvents();

        Assert.False(state.ApplyCurrent(current, Now.AddHours(1)));
        Assert.False(state.ApplyCurrent(NibrsReportAssessment.Reported(Report(incident, context)), Now.AddHours(2)));

        Assert.Equal((NibrsReportStatus.ChangedSinceAcceptance, (DateTime?)Now), (state.Status, state.ChangedAtUtc));
        Assert.Empty(state.DomainEvents);
    }

    [Fact]
    public void A_further_change_moves_the_time_of_the_change_without_a_new_status()
    {
        var (incident, context) = Assault();
        var state = Accept(incident, Report(incident, context));
        ChangeVictimAge(incident, "41");
        state.ApplyCurrent(NibrsReportAssessment.Reported(Report(incident, context)), Now);
        state.ClearDomainEvents();

        ChangeVictimAge(incident, "42");
        Assert.True(state.ApplyCurrent(NibrsReportAssessment.Reported(Report(incident, context)), Now.AddHours(1)));

        Assert.Equal(Now.AddHours(1), state.ChangedAtUtc);
        Assert.Empty(state.DomainEvents);
    }

    [Fact]
    public void A_record_that_is_no_longer_reported_needs_deleting_and_the_deletion_is_recorded()
    {
        var (incident, context) = Assault();
        var state = Accept(incident, Report(incident, context));
        state.ClearDomainEvents();

        state.ApplyCurrent(NibrsReportAssessment.NotReportedFor(new NibrsNotReported(NibrsNotReportedReason.Voided, "The incident is voided.")), Now);

        Assert.Equal((NibrsReportStatus.DeletionNeeded, "The incident is voided."), (state.Status, state.ChangeSummary));
        state.ClearDomainEvents();

        state.RecordDeletion(Today, Today, Clerk, Now);

        Assert.Equal((NibrsReportStatus.Deleted, (DateOnly?)Today, (Guid?)Clerk), (state.Status, state.DeletedOn, state.DeletedByUserId));
        var deleted = Assert.IsType<NibrsReportDeletedDomainEvent>(Assert.Single(state.DomainEvents));
        Assert.Equal(NibrsReportStatus.DeletionNeeded, deleted.PreviousStatus);
    }

    [Fact]
    public void A_report_that_needs_deleting_keeps_only_the_neutral_reason()
    {
        var (incident, context) = Assault();
        var state = Accept(incident, Report(incident, context));

        state.ApplyCurrent(NibrsReportAssessment.NotReportedFor(new NibrsNotReported(NibrsNotReportedReason.ReportedUnderAnotherRecord,
            "The apprehension is now reported under Citation CT-26-000009, the person's earliest record of the day.")), Now);

        Assert.Equal(NibrsReportStatus.DeletionNeeded, state.Status);
        Assert.DoesNotContain("CT-26", state.ChangeSummary);
        var changed = Assert.IsType<NibrsReportStatusChangedDomainEvent>(state.DomainEvents.Last());
        Assert.DoesNotContain("CT-26", changed.ChangeSummary);
    }

    [Fact]
    public void A_change_summary_that_names_the_arrestee_segment_says_less_to_a_reader_who_cannot_open_the_arrestees()
    {
        var (incident, context) = Assault();
        var state = Accept(incident, Report(incident, context));
        ChangeVictimAge(incident, "41");
        state.ApplyCurrent(NibrsReportAssessment.Reported(Report(incident, context)), Now);
        var victimOnly = state.ChangeSummary;

        var withArrestee = NibrsReportState.WithoutArresteeDetail("Changed since the state accepted it: Victim, Arrestee.");

        Assert.Equal(victimOnly, NibrsReportState.WithoutArresteeDetail(victimOnly));
        Assert.Equal("Changed since the state accepted it.", withArrestee);
        Assert.Equal("Changed since the state accepted it.",
            NibrsReportState.WithoutArresteeDetail("Changed since the state accepted it: Texas sexual assault (Segment 9)."));
        Assert.Equal("The incident is voided.", NibrsReportState.WithoutArresteeDetail("The incident is voided."));
        Assert.Null(NibrsReportState.WithoutArresteeDetail(null));
    }

    [Fact]
    public void An_accepted_or_changed_report_can_be_withdrawn()
    {
        var (incident, context) = Assault();
        var accepted = Accept(incident, Report(incident, context));
        accepted.RecordDeletion(Today, Today, Clerk, Now);
        Assert.Equal(NibrsReportStatus.Deleted, accepted.Status);

        var changed = Accept(incident, Report(incident, context));
        ChangeVictimAge(incident, "41");
        changed.ApplyCurrent(NibrsReportAssessment.Reported(Report(incident, context)), Now);
        changed.RecordDeletion(Today, Today, Clerk, Now);
        Assert.Equal(NibrsReportStatus.Deleted, changed.Status);
    }

    [Fact]
    public void A_deletion_is_refused_twice_in_the_future_or_before_the_acceptance()
    {
        var (incident, context) = Assault();
        var state = Accept(incident, Report(incident, context));

        Assert.Equal("nibrs.report.deleted-future", Assert.Throws<DomainException>(() => state.RecordDeletion(Today.AddDays(1), Today, Clerk, Now)).Code);
        Assert.Equal("nibrs.report.deleted-before-accepted", Assert.Throws<DomainException>(() => state.RecordDeletion(AcceptedOn.AddDays(-1), Today, Clerk, Now)).Code);

        state.RecordDeletion(Today, Today, Clerk, Now);
        Assert.Equal("nibrs.report.already-deleted", Assert.Throws<DomainException>(() => state.RecordDeletion(Today, Today, Clerk, Now)).Code);
    }

    [Fact]
    public void A_deleted_report_stays_deleted_until_it_is_accepted_again()
    {
        var (incident, context) = Assault();
        var state = Accept(incident, Report(incident, context));
        state.RecordDeletion(Today, Today, Clerk, Now);
        state.ClearDomainEvents();

        ChangeVictimAge(incident, "41");
        var current = NibrsReportAssessment.Reported(Report(incident, context));
        Assert.False(state.ApplyCurrent(current, Now));
        Assert.Equal(NibrsReportStatus.Deleted, state.Evaluate(current).Status);

        state.RecordAcceptance(current.Report!, current.Fingerprint!, Today, null, Today, Clerk, Now);

        Assert.Equal((NibrsReportStatus.Accepted, (DateOnly?)null), (state.Status, state.DeletedOn));
        Assert.Equal(NibrsReportStatus.Deleted, Assert.IsType<NibrsReportAcceptedDomainEvent>(Assert.Single(state.DomainEvents)).PreviousStatus);
    }

    [Fact]
    public void A_report_accepted_under_another_projection_version_is_resubmitted_whole()
    {
        var (incident, context) = Assault();
        var report = Report(incident, context);
        var state = Accept(incident, report);

        var (status, summary) = state.Evaluate(NibrsReportAssessment.Reported(report with { Version = NibrsReportProjection.ProjectionVersion + 1 }));

        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, status);
        Assert.Contains("projection changed", summary);
    }

    [Fact]
    public void A_source_holds_its_own_kind_of_report()
    {
        var (apprehension, classification) = NibrsTestArrest.Classify([NibrsTestArrest.Arrest(NibrsTestArrest.Details(offense: "90C"))]).Single();
        var groupB = NibrsGroupBArrestReport.Build(apprehension, classification, new NibrsArrestCheckContext("TX0000000", Today));

        var state = new NibrsReportStateFactory().Accept(Guid.NewGuid(), Guid.NewGuid(), NibrsReportSourceKind.Arrest, apprehension.Primary.Id, 7,
            groupB, NibrsReportFingerprint.Of(groupB), AcceptedOn, null, Today, Clerk, Now);
        Assert.Equal((NibrsReportType.GroupBArrest, "AR2026000001"), (state.ReportType, state.AcceptedNumber));

        var (incident, context) = Assault();
        Assert.Throws<ArgumentException>(() => new NibrsReportStateFactory().Accept(Guid.NewGuid(), Guid.NewGuid(), NibrsReportSourceKind.Arrest,
            incident.Id, 1, Report(incident, context), "x", AcceptedOn, null, Today, Clerk, Now));
    }
}
