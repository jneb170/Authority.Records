using Modules.Records.Domain.Common;
using System.Text.Json;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// #134 step 2: incidents, arrests and citations write a UTC instant, its offset and the record's own zone beside
/// the old time column, and carry them on their domain events beside the old fields.
/// </summary>
public sealed class RecordTimeColumnsTests
{
    private static readonly TimeZoneInfo Chicago = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
    private static readonly TimeZoneInfo Denver = TimeZoneInfo.FindSystemTimeZoneById("America/Denver");
    private static readonly Guid UserId = Guid.NewGuid();

    private static DateTime Local(int month, int day, int hour, int minute = 0) => new(2025, month, day, hour, minute, 0, DateTimeKind.Unspecified);
    private static DateTime Utc(int month, int day, int hour, int minute = 0) => new(2025, month, day, hour, minute, 0, DateTimeKind.Utc);

    private static Arrest NewArrest(DateTime arrestedAt, TimeZoneInfo? zone) =>
        new ArrestFactory().Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), arrestedAt, "AR-1", null, zone);

    private static Citation NewCitation(DateTime issuedAt, TimeZoneInfo? zone) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "Speeding", issuedAt, "CT-1", zone);

    private static Incident NewIncident(TimeZoneInfo? zone) => new IncidentFactory().Create(new CreateIncidentRequest
    {
        JurisdictionId = Guid.NewGuid(),
        AgencyId = Guid.NewGuid(),
        Details = new IncidentDetails { Description = "Theft", IncidentNum = "I-1", LocalNum = "" },
        TimeZone = zone,
    });

    [Fact]
    public void Arrest_Created_WritesTheInstantOffsetAndZone_AndRaisesThem()
    {
        var arrest = NewArrest(Local(7, 4, 14, 30), Chicago);

        Assert.Equal(Local(7, 4, 14, 30), arrest.ArrestedAt);
        Assert.Equal(Utc(7, 4, 19, 30), arrest.ArrestedAtUtc);
        Assert.Equal((short)-300, arrest.ArrestedAtOffsetMinutes);
        Assert.Equal("America/Chicago", arrest.TimeZoneId);
        Assert.False(arrest.ArrestedAtTimeUnknown);

        var evt = Assert.Single(arrest.DomainEvents.OfType<ArrestCreatedDomainEvent>());
        Assert.Equal(Local(7, 4, 14, 30), evt.ArrestedAt);
        Assert.Equal((Utc(7, 4, 19, 30), (short)-300, "America/Chicago", false),
                     (evt.ArrestedAtUtc!.Value, evt.ArrestedAtOffsetMinutes!.Value, evt.TimeZoneId, evt.ArrestedAtTimeUnknown));
    }

    [Fact]
    public void Arrest_AtMidnight_IsTimeUnknown()
    {
        var arrest = NewArrest(Local(1, 10, 0), Chicago);

        Assert.True(arrest.ArrestedAtTimeUnknown);
        Assert.True(Assert.Single(arrest.DomainEvents.OfType<ArrestCreatedDomainEvent>()).ArrestedAtTimeUnknown);
    }

    [Fact]
    public void Arrest_WithoutAZone_LeavesTheNewColumnsForTheBackfill()
    {
        var arrest = NewArrest(Local(7, 4, 14, 30), null);

        Assert.Null(arrest.ArrestedAtUtc);
        Assert.Null(arrest.ArrestedAtOffsetMinutes);
        Assert.Null(arrest.TimeZoneId);
        Assert.Null(Assert.Single(arrest.DomainEvents.OfType<ArrestCreatedDomainEvent>()).TimeZoneId);
    }

    /// <summary>
    /// A time re-entered after the agency's zone changed was typed on a screen labelled with the new zone, and the
    /// deadline code reads <see cref="Arrest.ArrestedAt"/> in that zone, so the instant is read in it and the
    /// arrest takes it as its own: both columns name the same instant.
    /// </summary>
    [Fact]
    public void Arrest_UpdatedWithANewTime_ReadsItInTheAgencysCurrentZone_WhichBecomesItsOwn()
    {
        var arrest = NewArrest(Local(7, 4, 14, 30), Chicago);
        arrest.ClearDomainEvents();

        arrest.UpdateDetails(arrest.NameId, Local(12, 1, 9, 15), null, "AR-1", null, new UserModificationContext(UserId), Denver);

        Assert.Equal("America/Denver", arrest.TimeZoneId);
        Assert.Equal(Utc(12, 1, 16, 15), arrest.ArrestedAtUtc);          // 09:15 MST, as the screen showed it
        Assert.Equal((short)-420, arrest.ArrestedAtOffsetMinutes);
        Assert.Equal(AgencyLocalTime.FromLocal(arrest.ArrestedAt, Denver).Utc, arrest.ArrestedAtUtc);
        var evt = Assert.Single(arrest.DomainEvents.OfType<ArrestDetailsUpdatedDomainEvent>());
        Assert.Equal((Utc(12, 1, 16, 15), "America/Denver"), (evt.ArrestedAtUtc!.Value, evt.TimeZoneId));
    }

    [Fact]
    public void Arrest_UpdatedWithTheSameTime_KeepsItsOwnZone_WhenTheAgencyHasMoved()
    {
        var arrest = NewArrest(Local(7, 4, 14, 30), Chicago);

        arrest.UpdateDetails(arrest.NameId, Local(7, 4, 14, 30), null, "AR-2", null, new UserModificationContext(UserId), Denver);

        Assert.Equal(("America/Chicago", Utc(7, 4, 19, 30), (short?)-300), (arrest.TimeZoneId, arrest.ArrestedAtUtc!.Value, arrest.ArrestedAtOffsetMinutes));
    }

    [Fact]
    public void Arrest_UpdatedWithANewTime_AndNoAgencyZone_LeavesTheInstantForTheBackfill()
    {
        var arrest = NewArrest(Local(7, 4, 14, 30), Chicago);

        arrest.UpdateDetails(arrest.NameId, Local(12, 1, 9, 15), null, "AR-1", null, new UserModificationContext(UserId));

        // Not read in the arrest's old zone, which the screen did not show: the backfill reads it in the agency's.
        Assert.Equal(((string?)null, (DateTime?)null, (short?)null), (arrest.TimeZoneId, arrest.ArrestedAtUtc, arrest.ArrestedAtOffsetMinutes));
    }

    [Fact]
    public void Arrest_WithNoZoneYet_TakesTheAgencyZoneOnItsFirstUpdate()
    {
        var arrest = NewArrest(Local(7, 4, 14, 30), null);

        arrest.UpdateDetails(arrest.NameId, Local(7, 4, 14, 30), null, "AR-1", null, new UserModificationContext(UserId), Denver);

        Assert.Equal(("America/Denver", (short?)-360), (arrest.TimeZoneId, arrest.ArrestedAtOffsetMinutes));
        Assert.Equal(Utc(7, 4, 20, 30), arrest.ArrestedAtUtc);
    }

    [Fact]
    public void Citation_Created_WritesTheIssueInstant_AndTakesItsZoneForTheCourtAppearance()
    {
        var citation = NewCitation(Local(11, 2, 1, 30), Chicago);   // the repeated fall-back hour: standard time

        Assert.Equal(Utc(11, 2, 7, 30), citation.IssuedAtUtc);
        Assert.Equal((short)-360, citation.IssuedAtOffsetMinutes);
        Assert.Equal("America/Chicago", citation.TimeZoneId);
        Assert.Equal("America/Chicago", citation.CourtAppearanceTimeZoneId);

        var evt = Assert.Single(citation.DomainEvents.OfType<CitationCreatedDomainEvent>());
        Assert.Equal((Utc(11, 2, 7, 30), (short)-360, "America/Chicago", "America/Chicago", false),
                     (evt.IssuedAtUtc!.Value, evt.IssuedAtOffsetMinutes!.Value, evt.TimeZoneId, evt.CourtAppearanceTimeZoneId, evt.IssuedAtTimeUnknown));
    }

    [Fact]
    public void Citation_UpdatedWithANewTime_ReadsItInTheAgencysCurrentZone_AndRaisesTheNewInstant()
    {
        var citation = NewCitation(Local(7, 4, 14, 30), Chicago);
        citation.ClearDomainEvents();

        citation.UpdateDetails("Speeding", Local(7, 5, 0, 0), null, "CT-1", null, new UserModificationContext(UserId), Denver);

        // The issue time was entered now, in Denver; the court appearance keeps its own zone.
        Assert.Equal(("America/Denver", "America/Chicago"), (citation.TimeZoneId, citation.CourtAppearanceTimeZoneId));
        Assert.Equal(Utc(7, 5, 6, 0), citation.IssuedAtUtc);
        Assert.Equal((short)-360, citation.IssuedAtOffsetMinutes);
        Assert.True(citation.IssuedAtTimeUnknown);
        var evt = Assert.Single(citation.DomainEvents.OfType<CitationDetailsUpdatedDomainEvent>());
        Assert.Equal((Utc(7, 5, 6, 0), "America/Denver", true), (evt.IssuedAtUtc!.Value, evt.TimeZoneId, evt.IssuedAtTimeUnknown));
    }

    [Fact]
    public void Citation_UpdatedWithTheSameTime_KeepsItsOwnZone()
    {
        var citation = NewCitation(Local(7, 4, 14, 30), Chicago);

        citation.UpdateDetails("Speeding, 45 in a 30", Local(7, 4, 14, 30), null, "CT-1", null, new UserModificationContext(UserId), Denver);

        Assert.Equal(("America/Chicago", Utc(7, 4, 19, 30), (short?)-300), (citation.TimeZoneId, citation.IssuedAtUtc!.Value, citation.IssuedAtOffsetMinutes));
    }

    [Fact]
    public void Incident_WritesTheOffsetOfOccurredOn_InTheZoneItWasEnteredIn()
    {
        var incident = NewIncident(Chicago);
        Assert.Equal("America/Chicago", incident.TimeZoneId);
        Assert.Null(incident.OccurredOnOffsetMinutes);

        incident.UpdateDetails(incident.Details, Utc(1, 15, 16, 0), new UserModificationContext(UserId), Chicago);

        Assert.Equal(Utc(1, 15, 16, 0), incident.OccurredOn);
        Assert.Equal(("America/Chicago", (short?)-360), (incident.TimeZoneId, incident.OccurredOnOffsetMinutes));
        var evt = Assert.Single(incident.DomainEvents.OfType<IncidentDetailsUpdatedDomainEvent>());
        Assert.Equal(((short?)-360, "America/Chicago"), (evt.OccurredOnOffsetMinutes, evt.TimeZoneId));
    }

    [Fact]
    public void Incident_KeepsItsOwnZone_WhenOccurredOnIsUnchanged_AndTakesTheAgencysWhenItIsReentered()
    {
        var incident = NewIncident(Chicago);
        incident.UpdateDetails(incident.Details, Utc(1, 15, 16, 0), new UserModificationContext(UserId), Chicago);

        // Saved again after the agency moved, with the same time: still Chicago.
        incident.UpdateDetails(incident.Details, Utc(1, 15, 16, 0), new UserModificationContext(UserId), Denver);
        Assert.Equal(("America/Chicago", (short?)-360), (incident.TimeZoneId, incident.OccurredOnOffsetMinutes));

        // Re-entered: the screen converted it to UTC in Denver time, so the label follows.
        incident.UpdateDetails(incident.Details, Utc(1, 15, 17, 0), new UserModificationContext(UserId), Denver);
        Assert.Equal(("America/Denver", (short?)-420), (incident.TimeZoneId, incident.OccurredOnOffsetMinutes));
    }

    [Fact]
    public void Incident_ClearingOccurredOn_ClearsItsOffset()
    {
        var incident = NewIncident(Chicago);
        incident.UpdateDetails(incident.Details, Utc(7, 4, 19, 30), new UserModificationContext(UserId), Chicago);

        incident.UpdateDetails(incident.Details, null, new UserModificationContext(UserId), Chicago);

        Assert.Null(incident.OccurredOnOffsetMinutes);
        Assert.Equal("America/Chicago", incident.TimeZoneId);
    }

    /// <summary>
    /// Read-model handlers replay outbox payloads written before #134 step 2; they must still deserialize, with the
    /// new fields empty.
    /// </summary>
    [Fact]
    public void EventPayloadsWrittenBeforeStep2_StillDeserialize_WithTheNewFieldsEmpty()
    {
        var arrestId = Guid.NewGuid();
        var arrestJson = $$"""{"ArrestId":"{{arrestId}}","JurisdictionId":"{{Guid.NewGuid()}}","NameId":null,"ArrestedAt":"2025-07-04T14:30:00","ArrestNum":"AR-1","PrimaryIncidentId":null,"EventId":"{{Guid.NewGuid()}}","OccurredOnUtc":"2025-07-04T19:31:00Z"}""";
        var citationJson = $$"""{"CitationId":"{{Guid.NewGuid()}}","Description":"Speeding","IssueDate":"2025-07-04T14:30:00","CourtId":null,"CitationNum":"CT-1","DefendantNameId":null,"LocationId":null,"ModifiedBy":null}""";

        var arrest = JsonSerializer.Deserialize<ArrestCreatedDomainEvent>(arrestJson)!;
        var citation = JsonSerializer.Deserialize<CitationDetailsUpdatedDomainEvent>(citationJson)!;

        Assert.Equal(arrestId, arrest.ArrestId);
        Assert.Equal((null, null, null, false), (arrest.ArrestedAtUtc, arrest.ArrestedAtOffsetMinutes, arrest.TimeZoneId, arrest.ArrestedAtTimeUnknown));
        Assert.Equal((null, null, null, null, false),
                     (citation.IssuedAtUtc, citation.IssuedAtOffsetMinutes, citation.TimeZoneId, citation.CourtAppearanceTimeZoneId, citation.IssuedAtTimeUnknown));
    }
}
