using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Arrests.Commands.SaveArrestPage;
using Modules.Records.Application.Arrests.Queries.GetArrestsByJurisdiction;
using Modules.Records.Application.Arrests.Queries.GetArrestsPage;
using Modules.Records.Application.Citations.Queries.GetCitationsPage;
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

        await Send(Versioned(new SaveArrestPageCommand(arrest.Id, arrest.NameId!.Value, arrest.ArrestedAt, null, "AR-renumbered")));

        var after = await Query(db => db.Arrests.AsNoTracking().SingleAsync(a => a.Id == arrest.Id));
        Assert.Equal(Utc(2025, 7, 4, 19, 30), DateTime.SpecifyKind(after.ArrestedAtUtc!.Value, DateTimeKind.Utc));
        Assert.Equal("America/Chicago", after.TimeZoneId);
    }

    [Fact]
    public async Task Lists_SortRowsNotYetBackfilled_AmongTheInstants()
    {
        // 15:00 CDT (20:00 UTC) is backfilled; 16:00 CDT (21:00 UTC) is not yet. Compared raw, 16:00 would sort
        // before 20:00 UTC.
        var earlier = await CreateArrestAsync(Local(2025, 7, 4, 15, 0));
        var later = await CreateArrestAsync(Local(2025, 7, 4, 16, 0));
        var earlierCitation = await CreateCitationAsync(Local(2025, 7, 4, 15, 0));
        var laterCitation = await CreateCitationAsync(Local(2025, 7, 4, 16, 0));
        await ForgetRecordTimeAsync(later.Id, laterCitation.Id);

        var page = await Send(new GetArrestsPageQuery(SortField: ArrestListSortFields.ArrestedAt, SortDescending: false));
        var citations = await Send(new GetCitationsPageQuery(SortField: CitationListSortFields.IssueDate, SortDescending: false));
        var byJurisdiction = await Send(new GetArrestsByJurisdictionQuery());

        Assert.Equal([earlier.Id, later.Id], page.Items.Select(a => a.Id));
        Assert.Equal([earlierCitation.Id, laterCitation.Id], citations.Items.Select(c => c.Id));
        Assert.Equal([later.Id, earlier.Id], byJurisdiction.Select(a => a.Id));
    }

    [Fact]
    public async Task ALegacyGapTime_IsShownAsTheTimeItsInstantNames_AndSavingItUnchanged_KeepsItsZone()
    {
        // Saved before #134 at 02:30 on the spring-forward day, which did not exist; the backfill stored 03:30 CDT.
        var arrest = await CreateArrestAsync(Local(2025, 7, 4, 14, 30));
        await Query(db => db.Arrests.IgnoreQueryFilters().Where(a => a.Id == arrest.Id).ExecuteUpdateAsync(u => u
            .SetProperty(a => a.ArrestedAt, Local(2025, 3, 9, 2, 30))
            .SetProperty(a => a.ArrestedAtUtc, Utc(2025, 3, 9, 8, 30)).SetProperty(a => a.ArrestedAtOffsetMinutes, (short?)-300)));
        await Query(db => db.ArrestReadModels.IgnoreQueryFilters().Where(a => a.Id == arrest.Id).ExecuteUpdateAsync(u => u
            .SetProperty(a => a.ArrestedAt, Local(2025, 3, 9, 2, 30))
            .SetProperty(a => a.ArrestedAtUtc, Utc(2025, 3, 9, 8, 30)).SetProperty(a => a.ArrestedAtOffsetMinutes, (short?)-300)));
        await SetAgencyTimeZoneAsync("Asia/Tokyo");

        var dto = await Send(new GetArrestByRecordNumberQuery(arrest.RecordNumber));
        Assert.Equal((Local(2025, 3, 9, 3, 30), "CDT"), (dto!.ArrestedAt, dto.ArrestedAtZone));

        await Send(Versioned(new SaveArrestPageCommand(arrest.Id, arrest.NameId!.Value, dto.ArrestedAt, null, "AR-renumbered")));

        var after = await Query(db => db.Arrests.AsNoTracking().SingleAsync(a => a.Id == arrest.Id));
        Assert.Equal(Utc(2025, 3, 9, 8, 30), DateTime.SpecifyKind(after.ArrestedAtUtc!.Value, DateTimeKind.Utc));
        Assert.Equal("America/Chicago", after.TimeZoneId);
    }

    /// <summary>Empties the #134 columns of one arrest and one citation, as on rows the backfill has not reached.</summary>
    private Task ForgetRecordTimeAsync(Guid arrestId, Guid citationId) => Query(async db =>
    {
        await db.ArrestReadModels.IgnoreQueryFilters().Where(a => a.Id == arrestId).ExecuteUpdateAsync(u => u
            .SetProperty(a => a.ArrestedAtUtc, (DateTime?)null).SetProperty(a => a.ArrestedAtOffsetMinutes, (short?)null));
        await db.CitationReadModels.IgnoreQueryFilters().Where(c => c.Id == citationId).ExecuteUpdateAsync(u => u
            .SetProperty(c => c.IssuedAtUtc, (DateTime?)null).SetProperty(c => c.IssuedAtOffsetMinutes, (short?)null));
        return 0;
    });
}
