using Modules.Records.Domain.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Citations.Commands.SaveCitationPage;
using Modules.Records.Application.Citations.Commands.UpdateCitationDetails;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Commands.UpdateIncidentDetails;
using Modules.Records.Domain.DomainEvents;

namespace Infrastructure.IntegrationTests.Time;

/// <summary>
/// #134 step 2: creating or saving an incident, arrest or citation fills the UTC, offset and zone columns beside
/// the old ones, from the agency's zone read at save time, and the projections copy them. The old columns are
/// unchanged, since readers still use them.
/// </summary>
public sealed class RecordTimeDualWriteTests : RecordTimeHarness
{
    private static DateTime Local(int year, int month, int day, int hour, int minute = 0) => new(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
    private static DateTime Utc(int year, int month, int day, int hour, int minute = 0) => new(year, month, day, hour, minute, 0, DateTimeKind.Utc);

    [Fact]
    public async Task CreateArrest_WritesUtcOffsetAndZone_InTheDefaultZone()
    {
        var arrest = await CreateArrestAsync(Local(2025, 7, 4, 14, 30));

        Assert.Equal(Local(2025, 7, 4, 14, 30), arrest.ArrestedAt);                 // the old column, as entered
        Assert.Equal(Utc(2025, 7, 4, 19, 30), AsUtc(arrest.ArrestedAtUtc));          // 14:30 CDT
        Assert.Equal((short)-300, arrest.ArrestedAtOffsetMinutes);
        Assert.Equal("America/Chicago", arrest.TimeZoneId);
        Assert.False(arrest.ArrestedAtTimeUnknown);

        var rm = await Query(db => db.ArrestReadModels.AsNoTracking().SingleAsync(r => r.Id == arrest.Id));
        Assert.Equal((AsUtc(arrest.ArrestedAtUtc), arrest.ArrestedAtOffsetMinutes, arrest.TimeZoneId, false),
                     (AsUtc(rm.ArrestedAtUtc), rm.ArrestedAtOffsetMinutes, rm.TimeZoneId, rm.ArrestedAtTimeUnknown));
    }

    [Fact]
    public async Task CreateArrest_WithTimeUnknown_IsFlagged_AndKeepsMidnightOfTheDate()
    {
        var arrest = await CreateArrestAsync(Local(2025, 1, 10, 15, 45), timeUnknown: true);

        Assert.True(arrest.ArrestedAtTimeUnknown);
        Assert.Equal(Local(2025, 1, 10, 0, 0), arrest.ArrestedAt);                   // only the date is kept
        Assert.Equal(Utc(2025, 1, 10, 6, 0), AsUtc(arrest.ArrestedAtUtc));         // midnight, as CST
        Assert.True((await Query(db => db.ArrestReadModels.AsNoTracking().SingleAsync(r => r.Id == arrest.Id))).ArrestedAtTimeUnknown);
    }

    [Fact]
    public async Task CreateArrest_AtARealMidnight_IsNotFlaggedTimeUnknown()
    {
        // #134 step 4: "time unknown" is an explicit choice on the create screen, so a real 00:00 arrest is a time.
        var arrest = await CreateArrestAsync(Local(2025, 1, 10, 0, 0));

        Assert.False(arrest.ArrestedAtTimeUnknown);
        Assert.Equal(Utc(2025, 1, 10, 6, 0), AsUtc(arrest.ArrestedAtUtc));
    }

    [Fact]
    public async Task CreateArrest_InTheRepeatedFallBackHour_IsRefused_UntilTheUserChooses()
    {
        var ex = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => CreateArrestAsync(Local(2025, 11, 2, 1, 30)));
        Assert.Contains(ex.Errors, e => e.ErrorCode == LocalTimeEntry.AmbiguousErrorCode);

        var first = await CreateArrestAsync(Local(2025, 11, 2, 1, 30), choice: AmbiguousTimeChoice.Daylight);
        Assert.Equal(Utc(2025, 11, 2, 6, 30), AsUtc(first.ArrestedAtUtc));          // 01:30 CDT
        Assert.Equal((short)-300, first.ArrestedAtOffsetMinutes);

        var second = await CreateArrestAsync(Local(2025, 11, 2, 1, 30), choice: AmbiguousTimeChoice.Standard);
        Assert.Equal(Utc(2025, 11, 2, 7, 30), AsUtc(second.ArrestedAtUtc));         // 01:30 CST
        Assert.Equal((short)-360, second.ArrestedAtOffsetMinutes);
    }

    [Fact]
    public async Task CreateArrest_InTheRepeatedFallBackHour_TakesTheAgencysAssumption_WhenItDoesNotAsk()
    {
        await SetAgencySettingAsync(ConfigurationKeys.AmbiguousLocalTime, AmbiguousLocalTimeModes.AssumeDaylight);

        var arrest = await CreateArrestAsync(Local(2025, 11, 2, 1, 30));

        Assert.Equal(Utc(2025, 11, 2, 6, 30), AsUtc(arrest.ArrestedAtUtc));         // 01:30 CDT
    }

    [Fact]
    public async Task CreateCitation_InTheSpringForwardGap_IsRefused_OrShifted_ByTheAgencysSetting()
    {
        var ex = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => CreateCitationAsync(Local(2025, 3, 9, 2, 30)));
        Assert.Contains(ex.Errors, e => e.ErrorCode == LocalTimeEntry.NonexistentErrorCode && e.ErrorMessage.Contains("03:30 CDT"));

        await SetAgencySettingAsync(ConfigurationKeys.NonexistentLocalTime, NonexistentLocalTimeModes.ShiftForward);
        var citation = await CreateCitationAsync(Local(2025, 3, 9, 2, 30));

        Assert.Equal(Local(2025, 3, 9, 3, 30), citation.IssueDate);                  // stored as the time it names
        Assert.Equal(Utc(2025, 3, 9, 8, 30), AsUtc(citation.IssuedAtUtc));
    }

    [Fact]
    public async Task CreateCitation_UsesTheConfiguredZone_ForTheIssueTimeAndTheCourtAppearance()
    {
        await SetAgencyTimeZoneAsync("US Mountain Standard Time");   // Windows id, saved as America/Phoenix

        var citation = await CreateCitationAsync(Local(2025, 7, 4, 14, 30));

        Assert.Equal(Utc(2025, 7, 4, 21, 30), AsUtc(citation.IssuedAtUtc));         // Phoenix keeps MST all year
        Assert.Equal((short)-420, citation.IssuedAtOffsetMinutes);
        Assert.Equal("America/Phoenix", citation.TimeZoneId);
        Assert.Equal("America/Phoenix", citation.CourtAppearanceTimeZoneId);
        Assert.False(citation.IssuedAtTimeUnknown);

        var rm = await Query(db => db.CitationReadModels.AsNoTracking().SingleAsync(r => r.Id == citation.Id));
        Assert.Equal((AsUtc(citation.IssuedAtUtc), citation.IssuedAtOffsetMinutes, "America/Phoenix", "America/Phoenix"),
                     (AsUtc(rm.IssuedAtUtc), rm.IssuedAtOffsetMinutes, rm.TimeZoneId, rm.CourtAppearanceTimeZoneId));
    }

    [Fact]
    public async Task CreateAndSaveIncident_StampsTheZone_AndTheOffsetOfOccurredOn()
    {
        var incident = await CreateIncidentAsync(Utc(2025, 1, 15, 16, 0));   // 10:00 CST

        Assert.Equal(Utc(2025, 1, 15, 16, 0), AsUtc(incident.OccurredOn));
        Assert.Equal("America/Chicago", incident.TimeZoneId);
        Assert.Equal((short)-360, incident.OccurredOnOffsetMinutes);

        var rm = await Query(db => db.IncidentReadModels.AsNoTracking().SingleAsync(r => r.Id == incident.Id));
        Assert.Equal(((short?)-360, "America/Chicago"), (rm.OccurredOnOffsetMinutes, rm.TimeZoneId));
    }

    [Fact]
    public async Task CreateIncident_WithoutAnOccurredOn_StillKeepsTheZoneItWasEnteredIn()
    {
        var incident = await CreateIncidentAsync(null);

        Assert.Equal("America/Chicago", incident.TimeZoneId);
        Assert.Null(incident.OccurredOnOffsetMinutes);
        Assert.Equal("America/Chicago", (await Query(db => db.IncidentReadModels.AsNoTracking().SingleAsync(r => r.Id == incident.Id))).TimeZoneId);
    }

    [Fact]
    public async Task UpdateArrestAndCitation_RewriteTheInstant()
    {
        var nameId = await CreateNameAsync();
        var arrest = await CreateArrestAsync(Local(2025, 7, 4, 14, 30), nameId);
        var citation = await CreateCitationAsync(Local(2025, 7, 4, 14, 30));

        await Send(Versioned(new SaveArrestPageCommand(arrest.Id, nameId, Local(2025, 12, 1, 9, 15), null, arrest.ArrestNum)));
        await Send(new UpdateCitationDetailsCommand(citation.Id, null, "Speeding", Local(2025, 12, 1, 9, 15), null, citation.CitationNum));

        arrest = await ArrestAsync(arrest.Id);
        citation = await CitationAsync(citation.Id);
        Assert.Equal((Utc(2025, 12, 1, 15, 15), (short)-360), (AsUtc(arrest.ArrestedAtUtc), arrest.ArrestedAtOffsetMinutes!.Value));
        Assert.Equal((Utc(2025, 12, 1, 15, 15), (short)-360), (AsUtc(citation.IssuedAtUtc), citation.IssuedAtOffsetMinutes!.Value));
        Assert.Equal(Utc(2025, 12, 1, 15, 15), AsUtc((await Query(db => db.ArrestReadModels.AsNoTracking().SingleAsync(r => r.Id == arrest.Id))).ArrestedAtUtc));
        Assert.Equal(Utc(2025, 12, 1, 15, 15), AsUtc((await Query(db => db.CitationReadModels.AsNoTracking().SingleAsync(r => r.Id == citation.Id))).IssuedAtUtc));
    }

    /// <summary>
    /// #196, question 2: a record keeps the zone it was entered in, so a later <c>TimeZoneId</c> change affects new
    /// records only. A save that leaves an existing record's time alone keeps its zone, and the backfill leaves it
    /// alone. A time re-entered after the change was typed in the agency's new zone, which the screen showed and the
    /// deadline code reads it in, so it is read in that zone and the record takes it.
    /// </summary>
    [Fact]
    public async Task ChangingTheAgencyZone_LeavesExistingRecordsZoneAndOffset_AndAppliesToNewRecords()
    {
        var nameId = await CreateNameAsync();
        var arrest = await CreateArrestAsync(Local(2025, 7, 4, 14, 30), nameId);
        var citation = await CreateCitationAsync(Local(2025, 7, 4, 14, 30));
        var incident = await CreateIncidentAsync(Utc(2025, 7, 4, 19, 30));

        await SetAgencyTimeZoneAsync("America/Denver");

        // Untouched records keep what they had, and the backfill finds nothing to do.
        var backfill = await BackfillAsync();
        Assert.Equal(0, backfill.Changed);
        Assert.Equal(("America/Chicago", (short?)-300), ((await ArrestAsync(arrest.Id)).TimeZoneId, (await ArrestAsync(arrest.Id)).ArrestedAtOffsetMinutes));
        Assert.Equal(("America/Chicago", (short?)-300), ((await CitationAsync(citation.Id)).TimeZoneId, (await CitationAsync(citation.Id)).IssuedAtOffsetMinutes));
        Assert.Equal(("America/Chicago", (short?)-300), ((await IncidentAsync(incident.Id)).TimeZoneId, (await IncidentAsync(incident.Id)).OccurredOnOffsetMinutes));

        // Saved again after the change with the same times, each keeps Chicago.
        await Send(Versioned(new SaveArrestPageCommand(arrest.Id, nameId, arrest.ArrestedAt, null, arrest.ArrestNum)));
        await Send(new UpdateCitationDetailsCommand(citation.Id, null, "Speeding, 45 in a 30", citation.IssueDate, null, citation.CitationNum));
        var saved = await IncidentAsync(incident.Id);
        await Send(Versioned(new SaveIncidentPageCommand(incident.Id, saved.Details, OccurredOn: AsUtc(saved.OccurredOn))));

        Assert.Equal(("America/Chicago", Utc(2025, 7, 4, 19, 30)), ((await ArrestAsync(arrest.Id)).TimeZoneId, AsUtc((await ArrestAsync(arrest.Id)).ArrestedAtUtc)));
        Assert.Equal(("America/Chicago", Utc(2025, 7, 4, 19, 30)), ((await CitationAsync(citation.Id)).TimeZoneId, AsUtc((await CitationAsync(citation.Id)).IssuedAtUtc)));
        Assert.Equal(("America/Chicago", (short?)-300), ((await IncidentAsync(incident.Id)).TimeZoneId, (await IncidentAsync(incident.Id)).OccurredOnOffsetMinutes));

        // Re-entered after the change: read in Denver time, which the screen labelled them with.
        await Send(Versioned(new SaveArrestPageCommand(arrest.Id, nameId, Local(2025, 7, 5, 8, 0), null, arrest.ArrestNum)));
        await Send(new UpdateCitationDetailsCommand(citation.Id, null, "Speeding", Local(2025, 7, 5, 8, 0), null, citation.CitationNum));
        await Send(Versioned(new SaveIncidentPageCommand(incident.Id, saved.Details, OccurredOn: Utc(2025, 7, 5, 14, 0))));

        arrest = await ArrestAsync(arrest.Id);
        citation = await CitationAsync(citation.Id);
        incident = await IncidentAsync(incident.Id);
        Assert.Equal(("America/Denver", Utc(2025, 7, 5, 14, 0), (short?)-360), (arrest.TimeZoneId, AsUtc(arrest.ArrestedAtUtc), arrest.ArrestedAtOffsetMinutes));
        Assert.Equal(("America/Denver", Utc(2025, 7, 5, 14, 0), (short?)-360), (citation.TimeZoneId, AsUtc(citation.IssuedAtUtc), citation.IssuedAtOffsetMinutes));
        Assert.Equal("America/Chicago", citation.CourtAppearanceTimeZoneId);
        Assert.Equal(("America/Denver", (short?)-360), (incident.TimeZoneId, incident.OccurredOnOffsetMinutes));

        // The old column, read in the agency's current zone as the in-custody filing deadline reads it, names the
        // same instant as the new one, and the projection carries it.
        var denver = TimeZoneInfo.FindSystemTimeZoneById("America/Denver");
        Assert.Equal(AsUtc(arrest.ArrestedAtUtc), Modules.Records.Domain.Common.AgencyLocalTime.FromLocal(arrest.ArrestedAt, denver).Utc);
        Assert.Equal(AsUtc(arrest.ArrestedAtUtc), AsUtc((await Query(db => db.ArrestReadModels.AsNoTracking().SingleAsync(r => r.Id == arrest.Id))).ArrestedAtUtc));

        // A record created after the change takes the new zone.
        var newArrest = await CreateArrestAsync(Local(2025, 7, 4, 14, 30), nameId);
        var newIncident = await CreateIncidentAsync(Utc(2025, 7, 4, 19, 30));
        Assert.Equal(("America/Denver", Utc(2025, 7, 4, 20, 30), (short?)-360), (newArrest.TimeZoneId, AsUtc(newArrest.ArrestedAtUtc), newArrest.ArrestedAtOffsetMinutes));
        Assert.Equal(("America/Denver", (short?)-360), (newIncident.TimeZoneId, newIncident.OccurredOnOffsetMinutes));
    }

    /// <summary>
    /// A details-updated payload written before step 2 has the old time column but no zone. The projections write
    /// the record as it stands and use the event only to find it, so replaying such a payload, once or twice, leaves
    /// the read model's time columns as the record has them: never the payload's older time beside another offset.
    /// </summary>
    [Fact]
    public async Task ReplayingAnOldPayload_LeavesTheReadModelsTimeColumnsAsTheRecordHasThem_Idempotently()
    {
        var nameId = await CreateNameAsync();
        var incident = await CreateIncidentAsync(Utc(2025, 7, 4, 19, 30));          // 14:30 CDT
        var arrest = await CreateArrestAsync(Local(2025, 7, 4, 14, 30), nameId);
        var citation = await CreateCitationAsync(Local(2025, 7, 4, 14, 30));

        for (var replay = 0; replay < 2; replay++)
        {
            await Publish(new IncidentDetailsUpdatedDomainEvent(incident.Id, incident.Details, OccurredOn: Utc(2025, 1, 15, 16, 0)));
            await Publish(new ArrestDetailsUpdatedDomainEvent(arrest.Id, nameId, Local(2025, 1, 10, 9, 0), null, arrest.ArrestNum, null, null, null));
            await Publish(new CitationDetailsUpdatedDomainEvent(citation.Id, "Speeding", Local(2025, 1, 10, 0, 0), null, citation.CitationNum, null, null, null));

            var incidentRm = await Query(db => db.IncidentReadModels.AsNoTracking().SingleAsync(r => r.Id == incident.Id));
            Assert.Equal((Utc(2025, 7, 4, 19, 30), (short?)-300, "America/Chicago"), (AsUtc(incidentRm.OccurredOn), incidentRm.OccurredOnOffsetMinutes, incidentRm.TimeZoneId));

            var arrestRm = await Query(db => db.ArrestReadModels.AsNoTracking().SingleAsync(r => r.Id == arrest.Id));
            Assert.Equal((Local(2025, 7, 4, 14, 30), Utc(2025, 7, 4, 19, 30), (short?)-300, "America/Chicago", false),
                         (arrestRm.ArrestedAt, AsUtc(arrestRm.ArrestedAtUtc), arrestRm.ArrestedAtOffsetMinutes, arrestRm.TimeZoneId, arrestRm.ArrestedAtTimeUnknown));

            var citationRm = await Query(db => db.CitationReadModels.AsNoTracking().SingleAsync(r => r.Id == citation.Id));
            Assert.Equal((Local(2025, 7, 4, 14, 30), Utc(2025, 7, 4, 19, 30), (short?)-300, "America/Chicago", "America/Chicago", false),
                         (citationRm.IssueDate, AsUtc(citationRm.IssuedAtUtc), citationRm.IssuedAtOffsetMinutes, citationRm.TimeZoneId, citationRm.CourtAppearanceTimeZoneId, citationRm.IssuedAtTimeUnknown));
        }
    }

    /// <summary>
    /// A read model whose time columns disagree with the record (here a zone this host does not know) is put back to
    /// the record's columns by the next delivery of any of its events, an old payload included: the row follows the
    /// record, not the row's own earlier state.
    /// </summary>
    [Fact]
    public async Task ReplayingAnOldPayload_OverARowWithAnUnknownZone_CopiesTheRecordsZoneAndTimes()
    {
        var nameId = await CreateNameAsync();
        var incident = await CreateIncidentAsync(Utc(2025, 7, 4, 19, 30));
        var arrest = await CreateArrestAsync(Local(2025, 7, 4, 14, 30), nameId);
        var citation = await CreateCitationAsync(Local(2025, 7, 4, 14, 30));
        var unknown = $"Nowhere/{Guid.NewGuid():N}";
        await Query(async db =>
        {
            await db.IncidentReadModels.IgnoreQueryFilters().Where(r => r.Id == incident.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.TimeZoneId, unknown));
            await db.ArrestReadModels.IgnoreQueryFilters().Where(r => r.Id == arrest.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.TimeZoneId, unknown));
            return await db.CitationReadModels.IgnoreQueryFilters().Where(r => r.Id == citation.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.TimeZoneId, unknown));
        });

        await Publish(new IncidentDetailsUpdatedDomainEvent(incident.Id, incident.Details, OccurredOn: Utc(2025, 1, 15, 16, 0)));
        await Publish(new ArrestDetailsUpdatedDomainEvent(arrest.Id, nameId, Local(2025, 1, 10, 9, 0), null, arrest.ArrestNum, null, null, null));
        await Publish(new CitationDetailsUpdatedDomainEvent(citation.Id, "Speeding", Local(2025, 1, 10, 9, 0), null, citation.CitationNum, null, null, null));

        var incidentRm = await Query(db => db.IncidentReadModels.AsNoTracking().SingleAsync(r => r.Id == incident.Id));
        Assert.Equal(((short?)-300, "America/Chicago"), (incidentRm.OccurredOnOffsetMinutes, incidentRm.TimeZoneId));
        var arrestRm = await Query(db => db.ArrestReadModels.AsNoTracking().SingleAsync(r => r.Id == arrest.Id));
        Assert.Equal((Utc(2025, 7, 4, 19, 30), (short?)-300, "America/Chicago", Local(2025, 7, 4, 14, 30)),
                     (AsUtc(arrestRm.ArrestedAtUtc), arrestRm.ArrestedAtOffsetMinutes, arrestRm.TimeZoneId, arrestRm.ArrestedAt));
        var citationRm = await Query(db => db.CitationReadModels.AsNoTracking().SingleAsync(r => r.Id == citation.Id));
        Assert.Equal((Utc(2025, 7, 4, 19, 30), (short?)-300, "America/Chicago", Local(2025, 7, 4, 14, 30)),
                     (AsUtc(citationRm.IssuedAtUtc), citationRm.IssuedAtOffsetMinutes, citationRm.TimeZoneId, citationRm.IssueDate));
    }

    /// <summary>
    /// A writer with no agency zone clears the record's time columns for the backfill, and its payload carries no
    /// zone either. The read model takes the empty columns too, like the record, rather than keeping an instant the
    /// record no longer has, and the backfill fills both later.
    /// </summary>
    [Fact]
    public async Task ALivePayloadWithNoZone_ClearsTheReadModelsTimeColumns_LikeTheRecords()
    {
        var nameId = await CreateNameAsync();
        var incident = await CreateIncidentAsync(Utc(2025, 7, 4, 19, 30));
        var arrest = await CreateArrestAsync(Local(2025, 7, 4, 14, 30), nameId);
        var citation = await CreateCitationAsync(Local(2025, 7, 4, 14, 30));
        await Query(async db =>
        {
            await db.Incidents.IgnoreQueryFilters().Where(r => r.Id == incident.Id).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.OccurredOnOffsetMinutes, (short?)null).SetProperty(r => r.TimeZoneId, (string?)null));
            await db.Arrests.IgnoreQueryFilters().Where(r => r.Id == arrest.Id).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.ArrestedAtUtc, (DateTime?)null).SetProperty(r => r.ArrestedAtOffsetMinutes, (short?)null)
                .SetProperty(r => r.TimeZoneId, (string?)null));
            return await db.Citations.IgnoreQueryFilters().Where(r => r.Id == citation.Id).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.IssuedAtUtc, (DateTime?)null).SetProperty(r => r.IssuedAtOffsetMinutes, (short?)null)
                .SetProperty(r => r.TimeZoneId, (string?)null));
        });

        await Publish(new IncidentDetailsUpdatedDomainEvent(incident.Id, incident.Details, OccurredOn: Utc(2025, 7, 4, 19, 30), CarriesRecordTime: true));
        await Publish(new ArrestDetailsUpdatedDomainEvent(arrest.Id, nameId, Local(2025, 7, 4, 14, 30), null, arrest.ArrestNum, null, null, null, CarriesRecordTime: true));
        await Publish(new CitationDetailsUpdatedDomainEvent(citation.Id, "Speeding", Local(2025, 7, 4, 14, 30), null, citation.CitationNum, null, null, null,
            CourtAppearanceTimeZoneId: "America/Chicago", CarriesRecordTime: true));

        var incidentRm = await Query(db => db.IncidentReadModels.AsNoTracking().SingleAsync(r => r.Id == incident.Id));
        Assert.Equal(((short?)null, (string?)null), (incidentRm.OccurredOnOffsetMinutes, incidentRm.TimeZoneId));
        var arrestRm = await Query(db => db.ArrestReadModels.AsNoTracking().SingleAsync(r => r.Id == arrest.Id));
        Assert.Equal(((DateTime?)null, (short?)null, (string?)null), (arrestRm.ArrestedAtUtc, arrestRm.ArrestedAtOffsetMinutes, arrestRm.TimeZoneId));
        var citationRm = await Query(db => db.CitationReadModels.AsNoTracking().SingleAsync(r => r.Id == citation.Id));
        Assert.Equal(((DateTime?)null, (string?)null, "America/Chicago"), (citationRm.IssuedAtUtc, citationRm.TimeZoneId, citationRm.CourtAppearanceTimeZoneId));
    }

    /// <summary>
    /// A page open since before an admin changed the agency's zone still converts the time the user types with the
    /// old zone. The command carries that zone, and the incident is tagged with it, so its offset describes the
    /// instant as it was entered rather than as the new zone would have read it.
    /// </summary>
    [Fact]
    public async Task SaveIncident_TagsTheZoneTheScreenConvertedWith_NotAZoneChangedSince()
    {
        var incident = await CreateIncidentAsync(Utc(2025, 7, 4, 19, 30));
        await SetAgencyTimeZoneAsync("America/Denver");

        // 14:00 typed on a page still showing Central time: 19:00Z.
        await Send(Versioned(new SaveIncidentPageCommand(incident.Id, incident.Details, OccurredOn: Utc(2025, 7, 5, 19, 0), OccurredOnTimeZoneId: "America/Chicago")));

        incident = await IncidentAsync(incident.Id);
        Assert.Equal((Utc(2025, 7, 5, 19, 0), "America/Chicago", (short?)-300), (AsUtc(incident.OccurredOn), incident.TimeZoneId, incident.OccurredOnOffsetMinutes));
        var rm = await Query(db => db.IncidentReadModels.AsNoTracking().SingleAsync(r => r.Id == incident.Id));
        Assert.Equal(((short?)-300, "America/Chicago"), (rm.OccurredOnOffsetMinutes, rm.TimeZoneId));

        // Without one, the agency's current zone, as before.
        await Send(new UpdateIncidentDetailsCommand(incident.Id, incident.Details, OccurredOn: Utc(2025, 7, 6, 20, 0)));
        incident = await IncidentAsync(incident.Id);
        Assert.Equal(("America/Denver", (short?)-360), (incident.TimeZoneId, incident.OccurredOnOffsetMinutes));
    }

    [Fact]
    public async Task SaveIncident_WithAnUnknownEntryZone_IsRefused()
    {
        var incident = await CreateIncidentAsync(Utc(2025, 7, 4, 19, 30));

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(Versioned(new SaveIncidentPageCommand(incident.Id, incident.Details, OccurredOn: Utc(2025, 7, 5, 19, 0), OccurredOnTimeZoneId: "Not/AZone"))));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new UpdateIncidentDetailsCommand(incident.Id, incident.Details, OccurredOn: Utc(2025, 7, 5, 19, 0), OccurredOnTimeZoneId: "Not/AZone")));
    }

    /// <summary>
    /// The court appearance's zone follows the court time, not the issue time: a court date entered after the agency
    /// changes zone takes the new zone, and one left alone keeps the zone it was entered in, even when the issue
    /// time is re-entered in another zone.
    /// </summary>
    [Fact]
    public async Task CourtAppearanceZone_FollowsTheCourtTime_AsItIsEntered()
    {
        var citation = await CreateCitationAsync(Local(2025, 7, 4, 14, 30));
        Assert.Equal("America/Chicago", citation.CourtAppearanceTimeZoneId);

        Task SavePage(DateTime issueDate, DateTime? court) => Send(Versioned(new SaveCitationPageCommand(
            citation.Id, null, "Speeding", issueDate, null, citation.CitationNum,
            OffenseDetails: new CitationOffenseDetailsInput(CourtAppearanceDateTime: court))));

        // Issue time and court date both entered after the move to Denver: both read in Denver.
        await SetAgencyTimeZoneAsync("America/Denver");
        await SavePage(Local(2025, 7, 5, 8, 0), Local(2025, 8, 1, 9, 0));
        citation = await CitationAsync(citation.Id);
        Assert.Equal(("America/Denver", "America/Denver"), (citation.TimeZoneId, citation.CourtAppearanceTimeZoneId));
        Assert.Equal("America/Denver", (await Query(db => db.CitationReadModels.AsNoTracking().SingleAsync(r => r.Id == citation.Id))).CourtAppearanceTimeZoneId);

        // After a move to Phoenix, the issue time is re-entered but the court date is left alone: it keeps Denver.
        await SetAgencyTimeZoneAsync("America/Phoenix");
        await SavePage(Local(2025, 7, 5, 9, 0), Local(2025, 8, 1, 9, 0));
        citation = await CitationAsync(citation.Id);
        Assert.Equal(("America/Phoenix", "America/Denver"), (citation.TimeZoneId, citation.CourtAppearanceTimeZoneId));

        // The court date changed: Phoenix.
        await SavePage(Local(2025, 7, 5, 9, 0), Local(2025, 8, 2, 9, 0));
        citation = await CitationAsync(citation.Id);
        Assert.Equal("America/Phoenix", citation.CourtAppearanceTimeZoneId);
        Assert.Equal("America/Phoenix", (await Query(db => db.CitationReadModels.AsNoTracking().SingleAsync(r => r.Id == citation.Id))).CourtAppearanceTimeZoneId);
    }

    /// <summary>
    /// A citation page open since before an admin changed the agency's zone still labels the issue and court
    /// appearance inputs with the old zone. The command carries that zone, so the times entered are read in it and
    /// the citation and its court appearance are tagged with it, not with the zone the agency has moved to.
    /// </summary>
    [Fact]
    public async Task SaveCitation_ReadsTimesInTheZoneTheScreenShowed_NotAZoneChangedSince()
    {
        var citation = await CreateCitationAsync(Local(2025, 7, 4, 14, 30));
        await SetAgencyTimeZoneAsync("America/Denver");

        // 08:00 and a 09:00 court date typed on a page still labelled Central.
        await Send(Versioned(new SaveCitationPageCommand(
            citation.Id, null, "Speeding", Local(2025, 7, 5, 8, 0), null, citation.CitationNum,
            OffenseDetails: new CitationOffenseDetailsInput(CourtAppearanceDateTime: Local(2025, 8, 1, 9, 0)),
            EntryTimeZoneId: "America/Chicago")));

        citation = await CitationAsync(citation.Id);
        Assert.Equal(("America/Chicago", "America/Chicago", (short?)-300, Utc(2025, 7, 5, 13, 0)),
                     (citation.TimeZoneId, citation.CourtAppearanceTimeZoneId, citation.IssuedAtOffsetMinutes, AsUtc(citation.IssuedAtUtc)));
        var rm = await Query(db => db.CitationReadModels.AsNoTracking().SingleAsync(r => r.Id == citation.Id));
        Assert.Equal(("America/Chicago", "America/Chicago"), (rm.TimeZoneId, rm.CourtAppearanceTimeZoneId));

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(Versioned(new SaveCitationPageCommand(
                citation.Id, null, "Speeding", Local(2025, 7, 5, 8, 0), null, citation.CitationNum, EntryTimeZoneId: "Not/AZone"))));
    }

    /// <summary>
    /// An arrest page open since before an admin changed the agency's zone still labels the arrest time with the old
    /// zone. The command carries that zone, so the time entered is read in it and the arrest is tagged with it.
    /// </summary>
    [Fact]
    public async Task SaveArrest_ReadsTheTimeInTheZoneTheScreenShowed_NotAZoneChangedSince()
    {
        var nameId = await CreateNameAsync();
        var arrest = await CreateArrestAsync(Local(2025, 7, 4, 14, 30), nameId);
        await SetAgencyTimeZoneAsync("America/Denver");

        // 08:00 typed on a page still labelled Central: 13:00Z.
        await Send(Versioned(new SaveArrestPageCommand(arrest.Id, nameId, Local(2025, 7, 5, 8, 0), null, arrest.ArrestNum,
            EntryTimeZoneId: "America/Chicago")));

        arrest = await ArrestAsync(arrest.Id);
        Assert.Equal(("America/Chicago", Utc(2025, 7, 5, 13, 0), (short?)-300),
                     (arrest.TimeZoneId, AsUtc(arrest.ArrestedAtUtc), arrest.ArrestedAtOffsetMinutes));
        var rm = await Query(db => db.ArrestReadModels.AsNoTracking().SingleAsync(r => r.Id == arrest.Id));
        Assert.Equal(("America/Chicago", Utc(2025, 7, 5, 13, 0)), (rm.TimeZoneId, AsUtc(rm.ArrestedAtUtc)));

        // Without one, the agency's current zone, as before.
        await Send(Versioned(new SaveArrestPageCommand(arrest.Id, nameId, Local(2025, 7, 6, 8, 0), null, arrest.ArrestNum)));
        Assert.Equal("America/Denver", (await ArrestAsync(arrest.Id)).TimeZoneId);

        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(Versioned(new SaveArrestPageCommand(arrest.Id, nameId, Local(2025, 7, 6, 8, 0), null, arrest.ArrestNum, EntryTimeZoneId: "Not/AZone"))));
    }

    private async Task Publish(INotification notification)
    {
        using var scope = Provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IPublisher>().Publish(notification);
    }

    private static DateTime AsUtc(DateTime? value) => DateTime.SpecifyKind(value!.Value, DateTimeKind.Utc);
}
