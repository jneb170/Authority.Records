using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ValueObjects;

namespace Infrastructure.IntegrationTests.Time;

/// <summary>
/// Post-MVP item 2, "When it happened", through the real pipeline: a new report is reported the minute it is started unless
/// its writer says when; a save carries the end of a span and the report time, which the incident, its read model and its
/// answer keep with their offsets (#134); the order is refused on the field, or by the incident when a save leaves them
/// out; and NIBRS DE 3 reports the reported date, with indicator R, when the occurrence date is unknown. The agency uses
/// the default zone (America/Chicago).
/// </summary>
public sealed class IncidentWhenFlowTests : RecordTimeHarness
{
    // Fixed days in the past (CLAUDE.md, tests): a January day, CST (-360), and a July day, CDT (-300).
    private static readonly DateTime Entry = new(2025, 1, 15, 8, 47, 0, DateTimeKind.Utc);   // 2:47 AM CST
    private static readonly DateTime Exit = new(2025, 1, 15, 8, 58, 0, DateTimeKind.Utc);    // 2:58 AM CST
    private static readonly DateTime Found = new(2025, 1, 15, 12, 40, 0, DateTimeKind.Utc);  // 6:40 AM CST
    private static readonly IncidentDetails Details = new() { Description = "Burglary of a building", IncidentNum = "", LocalNum = "" };

    private async Task<Guid> CreateAsync(DateTime? reportedOn = null)
    {
        var record = await Send(new CreateIncidentCommand(Details, reportedOn));
        return await Query(db => db.Incidents.AsNoTracking().Where(i => i.RecordNumber == record).Select(i => i.Id).SingleAsync());
    }

    private async Task SaveAsync(Guid id, DateTime? occurredOn, IncidentWhen? when)
    {
        var saved = await IncidentAsync(id);
        await Send(Versioned(new SaveIncidentPageCommand(id, saved.Details, OccurredOn: occurredOn, When: when)));
    }

    [Fact]
    public async Task A_new_report_is_reported_the_minute_it_was_started_unless_its_writer_says_when()
    {
        var before = DateTime.UtcNow;
        var started = await IncidentAsync(await CreateAsync());
        var after = DateTime.UtcNow;

        var reported = Assert.IsType<DateTime>(started.ReportedOnUtc);
        Assert.Equal(0, reported.Ticks % TimeSpan.TicksPerMinute);
        Assert.InRange(reported, before.AddMinutes(-1), after);
        Assert.NotNull(started.ReportedOnOffsetMinutes);

        var given = await IncidentAsync(await CreateAsync(Found));
        Assert.Equal((Found, (short?)-360), (given.ReportedOnUtc, given.ReportedOnOffsetMinutes));
    }

    [Fact]
    public async Task A_save_with_when_keeps_the_span_and_the_report_and_the_answer_carries_them()
    {
        var id = await CreateAsync();

        await SaveAsync(id, Entry, new IncidentWhen(Exit, Found));

        var incident = await IncidentAsync(id);
        Assert.Equal((Entry, Exit, Found), (incident.OccurredOn, incident.OccurredToUtc, incident.ReportedOnUtc));
        Assert.Equal(((short?)-360, (short?)-360, (short?)-360),
            (incident.OccurredOnOffsetMinutes, incident.OccurredToOffsetMinutes, incident.ReportedOnOffsetMinutes));

        var dto = await Send(new GetIncidentByIdQuery(id));
        Assert.NotNull(dto);
        Assert.Equal((Entry, Exit, Found), (dto.OccurredOn, dto.OccurredTo, dto.ReportedOn));
        Assert.Equal(((short?)-360, (short?)-360, "America/Chicago"), (dto.OccurredToOffsetMinutes, dto.ReportedOnOffsetMinutes, dto.OccurredOnTimeZoneId));
    }

    [Fact]
    public async Task A_save_without_when_leaves_them_as_they_are_and_one_with_when_clears_what_it_leaves_out()
    {
        var id = await CreateAsync();
        await SaveAsync(id, Entry, new IncidentWhen(Exit, Found));

        await SaveAsync(id, Entry, when: null);
        var kept = await Send(new GetIncidentByIdQuery(id));
        Assert.Equal((Exit, Found), (kept!.OccurredTo, kept.ReportedOn));

        await SaveAsync(id, Entry, new IncidentWhen(null, Found));
        var cleared = await Send(new GetIncidentByIdQuery(id));
        Assert.Equal(((DateTime?)null, (short?)null, Found), (cleared!.OccurredTo, cleared.OccurredToOffsetMinutes, cleared.ReportedOn));
    }

    [Fact]
    public async Task Times_out_of_order_are_refused_on_their_fields_and_nothing_is_saved()
    {
        var id = await CreateAsync(Found);

        var ex = await Assert.ThrowsAsync<ValidationException>(() => SaveAsync(id, Exit, new IncidentWhen(Entry, Entry)));
        Assert.Equal(["When.OccurredTo", "When.ReportedOn"], ex.Errors.Select(e => e.PropertyName).Order());

        var incident = await IncidentAsync(id);
        Assert.Equal(((DateTime?)null, (DateTime?)null, Found), (incident.OccurredOn, incident.OccurredToUtc, incident.ReportedOnUtc));
    }

    [Fact]
    public async Task A_save_without_when_that_moves_the_start_past_the_report_is_refused_by_the_incident()
    {
        var id = await CreateAsync(Found);

        var ex = await Assert.ThrowsAsync<DomainException>(() => SaveAsync(id, Found.AddMinutes(1), when: null));

        Assert.Equal(Incident.ReportedBeforeStartCode, ex.Code);
        Assert.Null((await IncidentAsync(id)).OccurredOn);
    }

    [Fact]
    public async Task Nibrs_reports_the_reported_date_with_indicator_R_when_the_occurrence_date_is_unknown()
    {
        // Reported at 11:30 PM CST on 14 January, which is 15 January in UTC: the report's own date is the 14th.
        var lateEvening = new DateTime(2025, 1, 15, 5, 30, 0, DateTimeKind.Utc);
        var id = await CreateAsync(lateEvening);

        var unknown = await Query(async db => await IncidentNibrsContext.BuildAsync(db, await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == id), default));
        Assert.Equal((new DateOnly(2025, 1, 14), true, (int?)null), (unknown.IncidentDate, unknown.IsReportDate, unknown.IncidentHour));

        // Once the start is known, DE 3 is its date and hour, not the report's.
        await SaveAsync(id, Entry, new IncidentWhen(Exit, lateEvening.AddDays(1)));
        var known = await Query(async db => await IncidentNibrsContext.BuildAsync(db, await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == id), default));
        Assert.Equal((new DateOnly(2025, 1, 15), false, (int?)2), (known.IncidentDate, known.IsReportDate, known.IncidentHour));
    }
}
