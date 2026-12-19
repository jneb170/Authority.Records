using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// Post-MVP item 2, "When it happened": an incident keeps when it occurred from and to and when it was reported, each a UTC
/// instant with its offset when entered (#134), in an order it refuses to break.
/// </summary>
public sealed class IncidentWhenTests
{
    private static readonly TimeZoneInfo Chicago = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
    private static readonly TimeZoneInfo Denver = TimeZoneInfo.FindSystemTimeZoneById("America/Denver");
    private static readonly UserModificationContext User = new(Guid.NewGuid());

    private static DateTime Utc(int month, int day, int hour, int minute = 0) => new(2025, month, day, hour, minute, 0, DateTimeKind.Utc);

    private static Incident NewIncident(TimeZoneInfo? zone, DateTime? reportedOn = null) => new IncidentFactory().Create(new CreateIncidentRequest
    {
        JurisdictionId = Guid.NewGuid(),
        AgencyId = Guid.NewGuid(),
        Details = new IncidentDetails { Description = "Burglary", IncidentNum = "I-1", LocalNum = "" },
        TimeZone = zone,
        ReportedOnUtc = reportedOn,
    });

    [Fact]
    public void Created_WithAReportedTime_KeepsIt_WithItsOffsetInTheIncidentsZone()
    {
        var incident = NewIncident(Chicago, Utc(1, 15, 12, 40));

        Assert.Equal(Utc(1, 15, 12, 40), incident.ReportedOnUtc);
        Assert.Equal(DateTimeKind.Utc, incident.ReportedOnUtc!.Value.Kind);
        Assert.Equal((short?)-360, incident.ReportedOnOffsetMinutes);
        Assert.Null(incident.OccurredToUtc);
        // The create's audit row (the event's payload) shows it.
        var created = Assert.Single(incident.DomainEvents.OfType<IncidentCreatedDomainEvent>());
        Assert.Equal((Utc(1, 15, 12, 40), (short?)-360), (created.ReportedOnUtc, created.ReportedOnOffsetMinutes));
    }

    [Fact]
    public void Created_WithoutAReportedTime_LeavesItEmpty()
    {
        var incident = NewIncident(Chicago);

        Assert.Null(incident.ReportedOnUtc);
        Assert.Null(incident.ReportedOnOffsetMinutes);
    }

    [Fact]
    public void Created_WithoutAZone_KeepsTheReportedTime_WithNoOffset()
    {
        var incident = NewIncident(zone: null, Utc(1, 15, 12, 40));

        Assert.Equal(Utc(1, 15, 12, 40), incident.ReportedOnUtc);
        Assert.Null(incident.ReportedOnOffsetMinutes);
    }

    [Fact]
    public void A_span_and_the_report_are_written_with_the_offset_each_had_when_entered()
    {
        var incident = NewIncident(Chicago);

        // 2:47 to 2:58 AM CDT on 4 July, reported 7:40 AM CST on 3 November (after the clocks went back).
        incident.UpdateDetails(incident.Details, Utc(7, 4, 7, 47), User, Chicago, new IncidentWhen(Utc(7, 4, 7, 58), Utc(11, 3, 13, 40)));

        Assert.Equal((Utc(7, 4, 7, 47), Utc(7, 4, 7, 58), Utc(11, 3, 13, 40)), (incident.OccurredOn, incident.OccurredToUtc, incident.ReportedOnUtc));
        Assert.Equal(((short?)-300, (short?)-300, (short?)-360),
            (incident.OccurredOnOffsetMinutes, incident.OccurredToOffsetMinutes, incident.ReportedOnOffsetMinutes));
        Assert.Equal("America/Chicago", incident.TimeZoneId);
    }

    [Fact]
    public void The_change_event_carries_the_end_and_the_report_time_for_the_audit_row()
    {
        var incident = NewIncident(Chicago);

        incident.UpdateDetails(incident.Details, Utc(1, 15, 8, 47), User, Chicago, new IncidentWhen(Utc(1, 15, 8, 58), Utc(1, 15, 12, 40)));

        var evt = Assert.Single(incident.DomainEvents.OfType<IncidentDetailsUpdatedDomainEvent>());
        Assert.Equal((Utc(1, 15, 8, 58), (short?)-360), (evt.OccurredToUtc, evt.OccurredToOffsetMinutes));
        Assert.Equal((Utc(1, 15, 12, 40), (short?)-360), (evt.ReportedOnUtc, evt.ReportedOnOffsetMinutes));
    }

    [Fact]
    public void A_save_without_when_leaves_the_end_and_the_report_as_they_are()
    {
        var incident = NewIncident(Chicago);
        incident.UpdateDetails(incident.Details, Utc(1, 15, 8, 47), User, Chicago, new IncidentWhen(Utc(1, 15, 8, 58), Utc(1, 15, 12, 40)));

        incident.UpdateDetails(incident.Details with { Description = "Burglary of a building" }, Utc(1, 15, 8, 47), User, Chicago);

        Assert.Equal((Utc(1, 15, 8, 58), Utc(1, 15, 12, 40)), (incident.OccurredToUtc, incident.ReportedOnUtc));
        Assert.Equal(((short?)-360, (short?)-360), (incident.OccurredToOffsetMinutes, incident.ReportedOnOffsetMinutes));
    }

    [Fact]
    public void A_save_with_when_clears_what_it_leaves_out()
    {
        var incident = NewIncident(Chicago);
        incident.UpdateDetails(incident.Details, Utc(1, 15, 8, 47), User, Chicago, new IncidentWhen(Utc(1, 15, 8, 58), Utc(1, 15, 12, 40)));

        incident.UpdateDetails(incident.Details, Utc(1, 15, 8, 47), User, Chicago, new IncidentWhen(null, null));

        Assert.Equal((null, null, null, null),
            (incident.OccurredToUtc, incident.OccurredToOffsetMinutes, incident.ReportedOnUtc, incident.ReportedOnOffsetMinutes));
        Assert.Equal((short?)-360, incident.OccurredOnOffsetMinutes);
    }

    [Fact]
    public void An_end_needs_a_start()
    {
        var incident = NewIncident(Chicago);

        var ex = Assert.Throws<DomainException>(() =>
            incident.UpdateDetails(incident.Details, null, User, Chicago, new IncidentWhen(Utc(1, 15, 8, 58), null)));

        Assert.Equal(Incident.OccurredToNeedsStartCode, ex.Code);
        Assert.Null(incident.OccurredToUtc);
    }

    [Fact]
    public void An_end_before_the_start_is_refused_and_one_at_the_start_is_not()
    {
        var incident = NewIncident(Chicago);

        var ex = Assert.Throws<DomainException>(() =>
            incident.UpdateDetails(incident.Details, Utc(1, 15, 8, 58), User, Chicago, new IncidentWhen(Utc(1, 15, 8, 57), null)));
        Assert.Equal(Incident.OccurredToBeforeStartCode, ex.Code);
        Assert.Null(incident.OccurredOn);

        incident.UpdateDetails(incident.Details, Utc(1, 15, 8, 58), User, Chicago, new IncidentWhen(Utc(1, 15, 8, 58), null));
        Assert.Equal(Utc(1, 15, 8, 58), incident.OccurredToUtc);
    }

    [Fact]
    public void A_report_before_the_start_is_refused_but_one_while_it_went_on_is_not()
    {
        var incident = NewIncident(Chicago);

        var ex = Assert.Throws<DomainException>(() =>
            incident.UpdateDetails(incident.Details, Utc(1, 15, 8, 47), User, Chicago, new IncidentWhen(null, Utc(1, 15, 8, 46))));
        Assert.Equal(Incident.ReportedBeforeStartCode, ex.Code);

        // Reported during a span that went on after it: allowed.
        incident.UpdateDetails(incident.Details, Utc(1, 15, 8, 47), User, Chicago, new IncidentWhen(Utc(1, 20, 8, 0), Utc(1, 16, 9, 0)));
        Assert.Equal(Utc(1, 16, 9, 0), incident.ReportedOnUtc);
    }

    [Fact]
    public void The_order_is_kept_to_the_minute_as_the_times_are_entered()
    {
        // Reported on taken as the minute the report was started (12:40), then a start sent with seconds in that minute.
        var incident = NewIncident(Chicago, Utc(1, 15, 12, 40));

        incident.UpdateDetails(incident.Details, Utc(1, 15, 12, 40).AddSeconds(30), User, Chicago);
        incident.UpdateDetails(incident.Details, Utc(1, 15, 12, 40).AddSeconds(30), User, Chicago,
            new IncidentWhen(Utc(1, 15, 12, 40).AddSeconds(5), Utc(1, 15, 12, 40)));
        Assert.Equal(Utc(1, 15, 12, 40).AddSeconds(5), incident.OccurredToUtc);

        // The next minute is after it.
        var ex = Assert.Throws<DomainException>(() => incident.UpdateDetails(incident.Details, Utc(1, 15, 12, 41), User, Chicago,
            new IncidentWhen(null, Utc(1, 15, 12, 40).AddSeconds(59))));
        Assert.Equal(Incident.ReportedBeforeStartCode, ex.Code);
    }

    [Fact]
    public void Moving_the_start_past_the_stored_times_is_refused_on_a_save_without_when()
    {
        var incident = NewIncident(Chicago, reportedOn: Utc(1, 15, 12, 40));
        incident.UpdateDetails(incident.Details, Utc(1, 15, 8, 47), User, Chicago, new IncidentWhen(Utc(1, 15, 8, 58), Utc(1, 15, 12, 40)));

        Assert.Equal(Incident.OccurredToBeforeStartCode, Assert.Throws<DomainException>(() =>
            incident.UpdateDetails(incident.Details, Utc(1, 15, 9, 0), User, Chicago)).Code);
        Assert.Equal(Incident.OccurredToNeedsStartCode, Assert.Throws<DomainException>(() =>
            incident.UpdateDetails(incident.Details, null, User, Chicago)).Code);
        Assert.Equal(Utc(1, 15, 8, 47), incident.OccurredOn);
    }

    [Fact]
    public void A_report_without_a_span_refuses_a_start_after_it_on_a_save_without_when()
    {
        var incident = NewIncident(Chicago, reportedOn: Utc(1, 15, 12, 40));

        Assert.Equal(Incident.ReportedBeforeStartCode, Assert.Throws<DomainException>(() =>
            incident.UpdateDetails(incident.Details, Utc(1, 15, 12, 41), User, Chicago)).Code);

        incident.UpdateDetails(incident.Details, Utc(1, 15, 12, 40), User, Chicago);
        Assert.Equal(Utc(1, 15, 12, 40), incident.OccurredOn);
    }

    [Fact]
    public void After_the_agency_moved_only_a_new_start_moves_the_incident_and_its_times_to_the_new_zone()
    {
        var incident = NewIncident(Chicago, reportedOn: Utc(1, 15, 12, 40));
        incident.UpdateDetails(incident.Details, Utc(1, 15, 8, 47), User, Chicago, new IncidentWhen(Utc(1, 15, 8, 58), Utc(1, 15, 12, 40)));
        var chicago = ((short?)-360, (short?)-360, (short?)-360);

        // Saved again unchanged after the agency moved to Denver: everything stays as entered.
        incident.UpdateDetails(incident.Details, Utc(1, 15, 8, 47), User, Denver, new IncidentWhen(Utc(1, 15, 8, 58), Utc(1, 15, 12, 40)));
        Assert.Equal("America/Chicago", incident.TimeZoneId);
        Assert.Equal(chicago, (incident.OccurredOnOffsetMinutes, incident.OccurredToOffsetMinutes, incident.ReportedOnOffsetMinutes));

        // Only the report time re-entered: the incident stays in Chicago, and so does the report time's offset, so the
        // start's date and hour (NIBRS DE 3, the juvenile restriction) do not move, on this save or the next.
        incident.UpdateDetails(incident.Details, Utc(1, 15, 8, 47), User, Denver, new IncidentWhen(Utc(1, 15, 8, 58), Utc(1, 15, 13, 40)));
        Assert.Equal("America/Chicago", incident.TimeZoneId);
        Assert.Equal(chicago, (incident.OccurredOnOffsetMinutes, incident.OccurredToOffsetMinutes, incident.ReportedOnOffsetMinutes));
        incident.UpdateDetails(incident.Details, Utc(1, 15, 8, 47), User, Denver);
        Assert.Equal(chicago, (incident.OccurredOnOffsetMinutes, incident.OccurredToOffsetMinutes, incident.ReportedOnOffsetMinutes));

        // A new start, typed on a screen showing Denver: the incident and all its times move to Denver, and stay there.
        incident.UpdateDetails(incident.Details, Utc(1, 15, 8, 30), User, Denver);
        Assert.Equal("America/Denver", incident.TimeZoneId);
        var denver = ((short?)-420, (short?)-420, (short?)-420);
        Assert.Equal(denver, (incident.OccurredOnOffsetMinutes, incident.OccurredToOffsetMinutes, incident.ReportedOnOffsetMinutes));
        incident.UpdateDetails(incident.Details, Utc(1, 15, 8, 30), User, Chicago);
        Assert.Equal(denver, (incident.OccurredOnOffsetMinutes, incident.OccurredToOffsetMinutes, incident.ReportedOnOffsetMinutes));
    }

    [Fact]
    public void Without_a_zone_the_offsets_are_left_empty()
    {
        var incident = NewIncident(zone: null);

        incident.UpdateDetails(incident.Details, Utc(1, 15, 8, 47), User, agencyTimeZone: null, new IncidentWhen(Utc(1, 15, 8, 58), Utc(1, 15, 12, 40)));

        Assert.Equal((Utc(1, 15, 8, 58), Utc(1, 15, 12, 40)), (incident.OccurredToUtc, incident.ReportedOnUtc));
        Assert.Equal((null, null, null, null),
            (incident.TimeZoneId, incident.OccurredOnOffsetMinutes, incident.OccurredToOffsetMinutes, incident.ReportedOnOffsetMinutes));
    }
}
