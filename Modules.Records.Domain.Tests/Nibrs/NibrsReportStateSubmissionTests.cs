using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>
/// What a submission records on <see cref="NibrsReportState"/> (roadmap 1.15): the acceptance of the report as sent (D14),
/// with or without a change made since, and a copy the state holds that the agency never recorded (errors 056 and 759).
/// </summary>
public sealed class NibrsReportStateSubmissionTests
{
    private static readonly DateOnly Today = new(2026, 12, 8);
    private static readonly DateOnly AcceptedOn = new(2026, 12, 4);
    private static readonly DateTime Now = new(2026, 12, 8, 15, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Clerk = Guid.NewGuid();
    private static readonly Guid Submission = Guid.NewGuid();
    private static readonly NibrsCheckContext Context = NibrsCheckContext.ForTests(new DateOnly(2026, 11, 15), incidentHour: 22);

    private static Incident Assault()
    {
        var incident = NibrsTestIncident.Create(incidentNum: "26-000100");
        incident.AddOffense("13A", NibrsTestIncident.Offense(weapons: ["12"]), NibrsTestIncident.Context);
        incident.AddOffender(NibrsTestIncident.Offender(), NibrsTestIncident.Context);
        incident.AddVictim(NibrsTestIncident.Person(["13A"], injuries: ["B"], circumstances: ["01"], relationships: [(1, "AQ")]), NibrsTestIncident.Context);
        return incident;
    }

    private static NibrsIncidentReport Report(Incident incident) => NibrsIncidentReport.Build(incident, Context);

    private static NibrsReportState AcceptSent(Incident incident, NibrsIncidentReport sent) =>
        new NibrsReportStateFactory().AcceptSent(Guid.NewGuid(), Guid.NewGuid(), NibrsReportSourceKind.Incident, incident.Id, 42, sent,
            AcceptedOn, "B-1", Today, Submission, Clerk, Now);

    private static void ChangeVictimAge(Incident incident, string age)
    {
        var victim = incident.Victims.Single();
        incident.UpdateVictim(victim.Id, victim.Details with { Age = age }, NibrsTestIncident.Context);
    }

    [Fact]
    public void A_first_sent_acceptance_stores_the_report_as_sent_and_names_its_submission()
    {
        var incident = Assault();
        var sent = Report(incident);

        var state = AcceptSent(incident, sent);

        Assert.Equal((NibrsReportStatus.Accepted, NibrsReportFingerprint.Of(sent), "B-1"), (state.Status, state.AcceptedFingerprint, state.AcceptedReference));
        Assert.Equal(sent.Keys, state.Keys);
        var accepted = Assert.IsType<NibrsReportAcceptedDomainEvent>(Assert.Single(state.DomainEvents));
        Assert.Equal(((Guid?)Submission, (NibrsReportStatus?)null), (accepted.SubmissionId, accepted.PreviousStatus));
    }

    [Fact]
    public void A_report_changed_after_preparing_shows_changed_once_its_sent_acceptance_is_recorded()
    {
        var incident = Assault();
        var sent = Report(incident);
        ChangeVictimAge(incident, "41");
        var current = NibrsReportAssessment.Reported(Report(incident));

        // No expected-fingerprint check: the state holds what was sent, not what the record says now.
        var state = AcceptSent(incident, sent);
        Assert.Equal(NibrsReportFingerprint.Of(sent), state.AcceptedFingerprint);
        Assert.True(state.ApplyCurrent(current, Now));

        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, state.Status);
        Assert.Contains("Victim", state.ChangeSummary);
    }

    [Fact]
    public void An_unchanged_report_stays_accepted_and_a_deleted_one_reported_again_is_accepted_as_new()
    {
        var incident = Assault();
        var sent = Report(incident);
        var state = AcceptSent(incident, sent);
        Assert.False(state.ApplyCurrent(NibrsReportAssessment.Reported(Report(incident)), Now));
        Assert.Equal(NibrsReportStatus.Accepted, state.Status);

        state.RecordDeletion(Today, Today, Clerk, Now);
        state.ClearDomainEvents();
        state.RecordSentAcceptance(sent, Today, null, Today, Submission, Clerk, Now);

        Assert.Equal((NibrsReportStatus.Accepted, (DateOnly?)null), (state.Status, state.DeletedOn));
        Assert.Equal(NibrsReportStatus.Deleted, Assert.IsType<NibrsReportAcceptedDomainEvent>(Assert.Single(state.DomainEvents)).PreviousStatus);
    }

    [Fact]
    public void A_sent_acceptance_is_refused_for_a_future_date_or_without_its_submission()
    {
        var incident = Assault();
        var sent = Report(incident);
        var factory = new NibrsReportStateFactory();

        Assert.Equal("nibrs.report.accepted-future", Assert.Throws<DomainException>(() => factory.AcceptSent(Guid.NewGuid(), Guid.NewGuid(),
            NibrsReportSourceKind.Incident, incident.Id, 42, sent, Today.AddDays(1), null, Today, Submission, Clerk, Now)).Code);
        Assert.Throws<ArgumentException>(() => factory.AcceptSent(Guid.NewGuid(), Guid.NewGuid(),
            NibrsReportSourceKind.Incident, incident.Id, 42, sent, Today, null, Today, Guid.Empty, Clerk, Now));
        Assert.Throws<ArgumentException>(() => factory.AcceptSent(Guid.NewGuid(), Guid.NewGuid(),
            NibrsReportSourceKind.Arrest, incident.Id, 42, sent, Today, null, Today, Submission, Clerk, Now));
    }

    [Fact]
    public void A_copy_the_state_holds_is_recorded_with_its_keys_and_no_projection_so_the_next_submission_replaces_it()
    {
        var incident = Assault();
        var keys = Report(incident).Keys;

        var state = new NibrsReportStateFactory().RecordStateCopy(Guid.NewGuid(), Guid.NewGuid(), NibrsReportSourceKind.Incident, incident.Id, 42,
            keys, Today, Today, Submission, Clerk, Now);

        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, state.Status);
        Assert.Equal("The state holds a copy this agency did not record: replace it.", state.ChangeSummary);
        Assert.Equal((keys, string.Empty, string.Empty, (DateTime?)Now), (state.Keys, state.AcceptedProjection, state.AcceptedFingerprint, state.ChangedAtUtc));
        Assert.True(state.HoldsUnrecordedStateCopy);
        var copy = Assert.IsType<NibrsReportStateCopyRecordedDomainEvent>(Assert.Single(state.DomainEvents));
        // The same copy recorded again changes nothing (D16); other keys are refused.
        Assert.False(state.RecordStateCopy(keys, Today, Today, Submission, Clerk, Now));
        Assert.Single(state.DomainEvents);
        Assert.Equal("nibrs.report.copy-on-file", Assert.Throws<DomainException>(() =>
            state.RecordStateCopy(keys with { Number = "26-000999" }, Today, Today, Submission, Clerk, Now)).Code);
        Assert.Equal((Submission, (NibrsReportStatus?)null, Today), (copy.SubmissionId, copy.PreviousStatus, copy.RecordedOn));

        // The tracker keeps it to replace, whatever the record says now, and to delete once it is no longer reported.
        state.ApplyCurrent(NibrsReportAssessment.Reported(Report(incident)), Now);
        Assert.Equal((NibrsReportStatus.ChangedSinceAcceptance, "The state holds a copy this agency did not record: replace it."),
            (state.Status, state.ChangeSummary));
        state.ApplyCurrent(NibrsReportAssessment.NotReportedFor(new NibrsNotReported(NibrsNotReportedReason.Voided, "Voided.")), Now);
        Assert.Equal(NibrsReportStatus.DeletionNeeded, state.Status);
        // Once the state deletes it, it holds no copy.
        state.RecordDeletion(Today, Today, Clerk, Now);
        Assert.False(state.HoldsUnrecordedStateCopy);
    }

    [Fact]
    public void A_state_copy_is_recorded_on_a_report_the_state_deleted_but_not_on_one_whose_copy_is_recorded()
    {
        var incident = Assault();
        var sent = Report(incident);
        var state = AcceptSent(incident, sent);
        Assert.Equal("nibrs.report.copy-on-file", Assert.Throws<DomainException>(() =>
            state.RecordStateCopy(sent.Keys, Today, Today, Submission, Clerk, Now)).Code);

        state.RecordDeletion(Today, Today, Clerk, Now);
        state.ClearDomainEvents();
        state.RecordStateCopy(sent.Keys, Today, Today, Submission, Clerk, Now);

        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, state.Status);
        Assert.Equal(NibrsReportStatus.Deleted, Assert.IsType<NibrsReportStateCopyRecordedDomainEvent>(Assert.Single(state.DomainEvents)).PreviousStatus);
        Assert.Equal("nibrs.report.accepted-future", Assert.Throws<DomainException>(() => new NibrsReportStateFactory().RecordStateCopy(
            Guid.NewGuid(), Guid.NewGuid(), NibrsReportSourceKind.Incident, incident.Id, 42, sent.Keys, Today.AddDays(1), Today, Submission, Clerk, Now)).Code);

        // Once replaced and accepted, the row is an ordinary accepted report again.
        state.RecordSentAcceptance(sent, Today, null, Today, Submission, Clerk, Now);
        Assert.Equal((NibrsReportStatus.Accepted, false), (state.Status, state.HoldsUnrecordedStateCopy));
    }
}
