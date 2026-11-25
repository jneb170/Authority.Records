using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Arrests.Commands.UpdateArrestDetails;
using Modules.Records.Application.Citations.Commands.UpdateCitationDetails;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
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
    public async Task CreateArrest_WithADateOnly_IsFlaggedTimeUnknown()
    {
        var arrest = await CreateArrestAsync(Local(2025, 1, 10, 0, 0));

        Assert.True(arrest.ArrestedAtTimeUnknown);
        Assert.Equal(Utc(2025, 1, 10, 6, 0), AsUtc(arrest.ArrestedAtUtc));         // midnight is kept, as CST
        Assert.True((await Query(db => db.ArrestReadModels.AsNoTracking().SingleAsync(r => r.Id == arrest.Id))).ArrestedAtTimeUnknown);
    }

    [Fact]
    public async Task CreateArrest_InTheRepeatedFallBackHour_TakesStandardTime_AsTheOldReadersDo()
    {
        var arrest = await CreateArrestAsync(Local(2025, 11, 2, 1, 30));

        Assert.Equal(Utc(2025, 11, 2, 7, 30), AsUtc(arrest.ArrestedAtUtc));          // 01:30 CST
        Assert.Equal((short)-360, arrest.ArrestedAtOffsetMinutes);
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

        await Send(new UpdateArrestDetailsCommand(arrest.Id, nameId, Local(2025, 12, 1, 9, 15), null, arrest.ArrestNum));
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
        await Send(new UpdateArrestDetailsCommand(arrest.Id, nameId, arrest.ArrestedAt, null, arrest.ArrestNum));
        await Send(new UpdateCitationDetailsCommand(citation.Id, null, "Speeding, 45 in a 30", citation.IssueDate, null, citation.CitationNum));
        var saved = await IncidentAsync(incident.Id);
        await Send(new SaveIncidentPageCommand(incident.Id, saved.Details, OccurredOn: AsUtc(saved.OccurredOn)));

        Assert.Equal(("America/Chicago", Utc(2025, 7, 4, 19, 30)), ((await ArrestAsync(arrest.Id)).TimeZoneId, AsUtc((await ArrestAsync(arrest.Id)).ArrestedAtUtc)));
        Assert.Equal(("America/Chicago", Utc(2025, 7, 4, 19, 30)), ((await CitationAsync(citation.Id)).TimeZoneId, AsUtc((await CitationAsync(citation.Id)).IssuedAtUtc)));
        Assert.Equal(("America/Chicago", (short?)-300), ((await IncidentAsync(incident.Id)).TimeZoneId, (await IncidentAsync(incident.Id)).OccurredOnOffsetMinutes));

        // Re-entered after the change: read in Denver time, which the screen labelled them with.
        await Send(new UpdateArrestDetailsCommand(arrest.Id, nameId, Local(2025, 7, 5, 8, 0), null, arrest.ArrestNum));
        await Send(new UpdateCitationDetailsCommand(citation.Id, null, "Speeding", Local(2025, 7, 5, 8, 0), null, citation.CitationNum));
        await Send(new SaveIncidentPageCommand(incident.Id, saved.Details, OccurredOn: Utc(2025, 7, 5, 14, 0)));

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
        Assert.Equal(AsUtc(arrest.ArrestedAtUtc), Modules.Records.Application.Cases.CaseClock.AgencyLocalToUtc(arrest.ArrestedAt, denver));
        Assert.Equal(AsUtc(arrest.ArrestedAtUtc), AsUtc((await Query(db => db.ArrestReadModels.AsNoTracking().SingleAsync(r => r.Id == arrest.Id))).ArrestedAtUtc));

        // A record created after the change takes the new zone.
        var newArrest = await CreateArrestAsync(Local(2025, 7, 4, 14, 30), nameId);
        var newIncident = await CreateIncidentAsync(Utc(2025, 7, 4, 19, 30));
        Assert.Equal(("America/Denver", Utc(2025, 7, 4, 20, 30), (short?)-360), (newArrest.TimeZoneId, AsUtc(newArrest.ArrestedAtUtc), newArrest.ArrestedAtOffsetMinutes));
        Assert.Equal(("America/Denver", (short?)-360), (newIncident.TimeZoneId, newIncident.OccurredOnOffsetMinutes));
    }

    /// <summary>
    /// A details-updated payload written before step 2 has the old time column but no zone. Replayed, it must not
    /// leave the read model's offset or instant from another time beside it; replayed twice, it writes the same.
    /// </summary>
    [Fact]
    public async Task ReplayingAnOldPayload_RecomputesTheReadModelsOffsetAndInstant_InItsZone_Idempotently()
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
            Assert.Equal((Utc(2025, 1, 15, 16, 0), (short?)-360, "America/Chicago"), (AsUtc(incidentRm.OccurredOn), incidentRm.OccurredOnOffsetMinutes, incidentRm.TimeZoneId));

            var arrestRm = await Query(db => db.ArrestReadModels.AsNoTracking().SingleAsync(r => r.Id == arrest.Id));
            Assert.Equal((Utc(2025, 1, 10, 15, 0), (short?)-360, "America/Chicago", false),
                         (AsUtc(arrestRm.ArrestedAtUtc), arrestRm.ArrestedAtOffsetMinutes, arrestRm.TimeZoneId, arrestRm.ArrestedAtTimeUnknown));

            var citationRm = await Query(db => db.CitationReadModels.AsNoTracking().SingleAsync(r => r.Id == citation.Id));
            Assert.Equal((Utc(2025, 1, 10, 6, 0), (short?)-360, "America/Chicago", "America/Chicago", true),
                         (AsUtc(citationRm.IssuedAtUtc), citationRm.IssuedAtOffsetMinutes, citationRm.TimeZoneId, citationRm.CourtAppearanceTimeZoneId, citationRm.IssuedAtTimeUnknown));
        }
    }

    private async Task Publish(INotification notification)
    {
        using var scope = Provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IPublisher>().Publish(notification);
    }

    private static DateTime AsUtc(DateTime? value) => DateTime.SpecifyKind(value!.Value, DateTimeKind.Utc);
}
