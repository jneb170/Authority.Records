using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Queries.GetArrestByRecordNumber;
using Modules.Records.Application.Citations.Queries.GetCitationByRecordNumber;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.Incidents.Queries.GetIncidentByRecordNumber;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.Time;

/// <summary>
/// #134 step 4: readers use the UTC instant, offset and zone a record was entered with, so a later change to the
/// agency's <see cref="ConfigurationKeys.TimeZoneId"/> moves no old record's date, label or deadline (#196,
/// question 2). The agency starts in Central time and moves to Tokyo (UTC+9, no daylight saving).
/// </summary>
public sealed class RecordTimeReaderTests : RecordTimeHarness
{
    private static DateTime Local(int year, int month, int day, int hour, int minute = 0) => new(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
    private static DateTime Utc(int year, int month, int day, int hour, int minute = 0) => new(year, month, day, hour, minute, 0, DateTimeKind.Utc);

    [Fact]
    public async Task AnIncidentsDate_ForNibrsAndAges_DoesNotMove_WhenTheAgencyZoneChanges()
    {
        // 21:00 CDT on 4 July is 02:00 UTC on 5 July, and 11:00 on 5 July in Tokyo.
        var incident = await CreateIncidentAsync(Utc(2025, 7, 5, 2, 0));
        await SetAgencyTimeZoneAsync("Asia/Tokyo");

        var nibrsDate = await Query(db => IncidentNibrsSupport.IncidentLocalDateAsync(db, incident, CancellationToken.None));

        Assert.Equal(new DateTime(2025, 7, 4), nibrsDate);
    }

    [Fact]
    public async Task AnIncidentsShownZone_StaysTheOneItWasEnteredIn()
    {
        var incident = await CreateIncidentAsync(Utc(2025, 7, 5, 2, 0));
        await SetAgencyTimeZoneAsync("Asia/Tokyo");

        var dto = await Send(new GetIncidentByRecordNumberQuery(incident.RecordNumber));

        Assert.Equal(((short?)-300, "America/Chicago"), (dto!.OccurredOnOffsetMinutes, dto.OccurredOnTimeZoneId));
        Assert.Equal("CDT", AgencyLocalTime.FromStored(dto.OccurredOn, dto.OccurredOnOffsetMinutes, dto.OccurredOnTimeZoneId)!.Value.ZoneLabel);
    }

    [Fact]
    public async Task AnArrestAndACitation_KeepTheirZoneLabels_AndTimeUnknown_WhenTheAgencyZoneChanges()
    {
        var arrest = await CreateArrestAsync(Local(2025, 1, 10, 9, 15));
        var citation = await CreateCitationAsync(Local(2025, 7, 4, 0, 0), timeUnknown: true);
        await SetAgencyTimeZoneAsync("Asia/Tokyo");

        var arrestDto = await Send(new GetArrestByRecordNumberQuery(arrest.RecordNumber));
        var citationDto = await Send(new GetCitationByRecordNumberQuery(citation.RecordNumber));

        Assert.Equal(("CST", false), (arrestDto!.ArrestedAtZone, arrestDto.ArrestedAtTimeUnknown));
        Assert.Equal(("CDT", true), (citationDto!.IssuedAtZone, citationDto.IssuedAtTimeUnknown));
    }

    [Fact]
    public async Task SavingAnArrest_WithItsTimeUnchanged_AfterAZoneChange_KeepsItsInstant()
    {
        var arrest = await CreateArrestAsync(Local(2025, 7, 4, 14, 30));
        await SetAgencyTimeZoneAsync("Asia/Tokyo");

        await Send(new SaveArrestPageCommand(arrest.Id, arrest.NameId!.Value, arrest.ArrestedAt, null, "AR-renumbered"));

        var after = await Query(db => db.Arrests.AsNoTracking().SingleAsync(a => a.Id == arrest.Id));
        Assert.Equal(Utc(2025, 7, 4, 19, 30), DateTime.SpecifyKind(after.ArrestedAtUtc!.Value, DateTimeKind.Utc));
        Assert.Equal("America/Chicago", after.TimeZoneId);
    }
}
