using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// Issue #123: an empty incident could be opened, closed and archived; narratives could be added
/// after Close and Archive; nothing reopened a closed report.
/// </summary>
public sealed class IncidentLifecycleIntegrityTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly TimeSpan LockTimeout = TimeSpan.FromMinutes(10);

    private static readonly IncidentReportFacts Complete = new(
        HasOccurredOn: true, HasLocation: true, HasDescription: true, WrittenNarrativeCount: 1, ChargeCount: 1);

    private static readonly IncidentReportFacts Empty = new(
        HasOccurredOn: false, HasLocation: false, HasDescription: false, WrittenNarrativeCount: 0, ChargeCount: 0);

    // ---- Required fields ----

    [Fact]
    public void Default_requires_occurred_time_location_and_narrative_but_not_a_charge()
    {
        Assert.Equal(
            [IncidentReportRequirements.OccurredOn, IncidentReportRequirements.Location, IncidentReportRequirements.Narrative],
            IncidentReportRequirements.Default);
        Assert.Equal(IncidentReportRequirements.Default, IncidentReportRequirements.DefaultFor(StateProfile.FromConfigValue("OK")));
        Assert.Equal([.. IncidentReportRequirements.Default, IncidentReportRequirements.FamilyViolence], IncidentReportRequirements.DefaultFor(StateProfile.Texas));
    }

    [Fact]
    public void Empty_report_is_missing_every_default_field()
    {
        var missing = IncidentReportRequirements.Missing(IncidentReportRequirements.Default, Empty);

        Assert.Equal(IncidentReportRequirements.Default, missing);
    }

    [Fact]
    public void Complete_report_is_missing_nothing()
    {
        Assert.Empty(IncidentReportRequirements.Missing(IncidentReportRequirements.All, Complete));
    }

    [Fact]
    public void Empty_narratives_do_not_count()
    {
        var facts = Complete with { WrittenNarrativeCount = 0 };

        Assert.Equal([IncidentReportRequirements.Narrative], IncidentReportRequirements.Missing(IncidentReportRequirements.Default, facts));
    }

    [Fact]
    public void EnsureComplete_names_what_is_missing()
    {
        var facts = Complete with { HasLocation = false, WrittenNarrativeCount = 0 };

        var ex = Assert.Throws<DomainException>(
            () => IncidentReportRequirements.EnsureComplete(IncidentReportRequirements.Default, facts, "open"));

        Assert.Equal("incident.incomplete", ex.Code);
        Assert.Equal("Before you open this incident, add a location and a narrative.", ex.Message);
    }

    [Theory]
    [InlineData("OccurredOn,Location,Narrative", new[] { "OccurredOn", "Location", "Narrative" })]
    [InlineData(" narrative , charge ", new[] { "Narrative", "Charge" })]
    [InlineData("Charge,OccurredOn,Charge", new[] { "OccurredOn", "Charge" })]
    [InlineData("None", new string[0])]
    [InlineData("none", new string[0])]
    public void TryParse_accepts_known_codes_in_any_case_and_order(string value, string[] expected)
    {
        Assert.True(IncidentReportRequirements.TryParse(value, out var codes, out var error));
        Assert.Null(error);
        Assert.Equal(expected, codes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("OccurredOn,Offense")]
    [InlineData(null)]
    public void TryParse_rejects_blank_and_unknown_values(string? value)
    {
        Assert.False(IncidentReportRequirements.TryParse(value, out _, out var error));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Offense")]
    public void FromSetting_falls_back_to_the_default(string? value)
    {
        Assert.Equal(IncidentReportRequirements.DefaultFor(StateProfile.Texas), IncidentReportRequirements.FromSetting(value, StateProfile.Texas));
        Assert.Equal(IncidentReportRequirements.Default, IncidentReportRequirements.FromSetting(value, StateProfile.FromConfigValue("OK")));
    }

    // ---- Narratives by status ----

    [Theory]
    [InlineData(RecordStatus.Draft, false)]
    [InlineData(RecordStatus.Open, false)]
    [InlineData(RecordStatus.Draft, true)]
    [InlineData(RecordStatus.Open, true)]
    [InlineData(RecordStatus.Closed, true)]
    public void Narrative_changes_allowed(RecordStatus status, bool isSupplement)
    {
        IncidentNarrativeRules.EnsureCanChange(status, isSupplement);
    }

    [Theory]
    [InlineData(RecordStatus.Closed, false, "incident.narrative.closed")]
    [InlineData(RecordStatus.Archived, false, "incident.narrative.archived")]
    [InlineData(RecordStatus.Archived, true, "incident.narrative.archived")]
    [InlineData(RecordStatus.Voided, true, "incident.narrative.voided")]
    public void Narrative_changes_refused(RecordStatus status, bool isSupplement, string code)
    {
        var ex = Assert.Throws<DomainException>(
            () => IncidentNarrativeRules.EnsureCanChange(status, isSupplement));
        Assert.Equal(code, ex.Code);
    }

    [Fact]
    public void Nothing_is_added_to_a_deleted_incident()
    {
        var ex = Assert.Throws<DomainException>(
            () => IncidentNarrativeRules.EnsureCanAdd(RecordStatus.Draft, incidentIsDeleted: true, isSupplement: false));
        Assert.Equal("incident.narrative.deleted", ex.Code);
    }

    [Fact]
    public void Supplements_need_an_opened_report()
    {
        IncidentNarrativeRules.EnsureCanAdd(RecordStatus.Open, incidentIsDeleted: false, isSupplement: true);
        IncidentNarrativeRules.EnsureCanAdd(RecordStatus.Closed, incidentIsDeleted: false, isSupplement: true);

        var ex = Assert.Throws<DomainException>(
            () => IncidentNarrativeRules.EnsureCanAdd(RecordStatus.Draft, incidentIsDeleted: false, isSupplement: true));
        Assert.Equal("incident.supplement.draft", ex.Code);
    }

    [Fact]
    public void A_closed_report_takes_no_new_report_narrative()
    {
        var ex = Assert.Throws<DomainException>(
            () => IncidentNarrativeRules.EnsureCanAdd(RecordStatus.Closed, incidentIsDeleted: false, isSupplement: false));
        Assert.Equal("incident.narrative.closed", ex.Code);
    }

    [Fact]
    public void NarrativeLink_records_whether_it_is_a_supplement()
    {
        var link = new NarrativeLink(Guid.NewGuid(), Guid.NewGuid(), NarrativeOwnerTypes.Incident, Guid.NewGuid(), UserId, 0, isSupplement: true);

        Assert.True(link.IsSupplement);
        var evt = Assert.Single(link.DomainEvents.OfType<NarrativeLinkedToOwnerDomainEvent>());
        Assert.True(evt.IsSupplement);
        Assert.False(new NarrativeLink(Guid.NewGuid(), Guid.NewGuid(), NarrativeOwnerTypes.Incident, Guid.NewGuid(), UserId, 0).IsSupplement);
    }

    // ---- Reopen ----

    [Fact]
    public void Reopen_returns_a_closed_incident_to_open_and_keeps_the_reason()
    {
        var incident = CreateIncidentInStatus(RecordStatus.Closed);

        incident.Reopen("  Wrong victim address in the report  ", Context(), LockTimeout);

        Assert.Equal(RecordStatus.Open, incident.Status);
        Assert.Equal("Wrong victim address in the report", incident.ReopenReason);
        Assert.Equal(UserId, incident.ReopenedByUserId);
        Assert.NotNull(incident.ReopenedAtUtc);

        var status = Assert.Single(incident.DomainEvents.OfType<LifecycleStatusChangedDomainEvent<Incident>>());
        Assert.Equal((RecordStatus.Closed, RecordStatus.Open), (status.PreviousStatus, status.NewStatus));
        var reopened = Assert.Single(incident.DomainEvents.OfType<IncidentReopenedDomainEvent>());
        Assert.Equal((incident.Id, UserId, "Wrong victim address in the report"), (reopened.IncidentId, reopened.UserId, reopened.Reason));
    }

    [Fact]
    public void A_reopened_incident_can_be_closed_again()
    {
        var incident = CreateIncidentInStatus(RecordStatus.Closed);
        incident.Reopen("Correction", Context(), LockTimeout);

        incident.Close(Context(), Policy());

        Assert.Equal(RecordStatus.Closed, incident.Status);
    }

    [Theory]
    [InlineData(RecordStatus.Draft, "Only closed incidents can be reopened.")]
    [InlineData(RecordStatus.Open, "Only closed incidents can be reopened.")]
    [InlineData(RecordStatus.Archived, "Archived incidents are final and can't be reopened.")]
    public void Reopen_only_from_closed(RecordStatus status, string message)
    {
        var incident = CreateIncidentInStatus(status);

        var ex = Assert.Throws<DomainException>(() => incident.Reopen("Correction", Context(), LockTimeout));

        Assert.Equal("incident.reopen.not-closed", ex.Code);
        Assert.Equal(message, ex.Message);
        Assert.Equal(status, incident.Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Reopen_needs_a_reason(string reason)
    {
        var incident = CreateIncidentInStatus(RecordStatus.Closed);

        var ex = Assert.Throws<DomainException>(() => incident.Reopen(reason, Context(), LockTimeout));

        Assert.Equal("incident.reopen.reason-required", ex.Code);
        Assert.Equal(RecordStatus.Closed, incident.Status);
    }

    [Fact]
    public void Reopen_reason_has_a_length_limit()
    {
        var incident = CreateIncidentInStatus(RecordStatus.Closed);

        var ex = Assert.Throws<DomainException>(
            () => incident.Reopen(new string('x', Incident.ReopenReasonMaxLength + 1), Context(), LockTimeout));

        Assert.Equal("incident.reopen.reason-too-long", ex.Code);
    }

    [Fact]
    public void Reopen_respects_another_users_active_lock()
    {
        var incident = CreateIncidentInStatus(RecordStatus.Closed);
        incident.AcquireLock(Context(Guid.NewGuid(), canOverrideLocks: true), LockTimeout);

        var ex = Assert.Throws<DomainException>(() => incident.Reopen("Correction", Context(), LockTimeout));

        Assert.Equal("record.locked", ex.Code);
        Assert.Equal(RecordStatus.Closed, incident.Status);
    }

    [Fact]
    public void Reopen_a_deleted_incident_is_refused()
    {
        var incident = CreateIncidentInStatus(RecordStatus.Closed);
        incident.SoftDelete(UserId);

        var ex = Assert.Throws<DomainException>(() => incident.Reopen("Correction", Context(), LockTimeout));

        Assert.Equal("incident.reopen.deleted", ex.Code);
    }

    // ---- helpers ----

    private static Incident CreateIncidentInStatus(RecordStatus status)
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Guid.NewGuid(),
            AgencyId = Guid.NewGuid(),
            Details = new IncidentDetails { IncidentNum = "26-000001", LocalNum = "", Description = "Burglary", CFSNum = "" },
        });

        if (status >= RecordStatus.Open) incident.Open(Context(), Policy());
        if (status >= RecordStatus.Closed) incident.Close(Context(), Policy());
        if (status >= RecordStatus.Archived) incident.Archive(Context(), Policy());
        incident.ClearDomainEvents();
        return incident;
    }

    private static IModificationContext Context(Guid? userId = null, bool canOverrideLocks = false) =>
        new TestContext(userId ?? UserId, canOverrideLocks);

    private static ILifecyclePolicy<Incident> Policy() =>
        new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>());

    private sealed record TestContext(Guid UserId, bool CanOverrideLocks) : IModificationContext
    {
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
