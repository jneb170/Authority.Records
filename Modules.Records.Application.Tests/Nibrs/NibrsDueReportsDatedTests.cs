using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Application.Tests.Nibrs;

/// <summary>
/// Post-MVP item 2: an incident whose occurrence date is unknown is dated, for the submission's month and the due counts,
/// by when it was reported (DE 3 with Report Date Indicator R), read on the agency's days.
/// </summary>
public sealed class NibrsDueReportsDatedTests
{
    private static readonly TimeZoneInfo Chicago = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");

    // 31 January 2025, 11:30 PM CST: already 1 February in UTC.
    private static readonly DateTime LateOnTheLastDay = new(2025, 2, 1, 5, 30, 0, DateTimeKind.Utc);

    private static Incident NewIncident(DateTime? occurredOn, DateTime? reportedOn)
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Guid.NewGuid(),
            AgencyId = Guid.NewGuid(),
            Details = new IncidentDetails { Description = "Theft", IncidentNum = "I-1", LocalNum = "" },
            TimeZone = Chicago,
            ReportedOnUtc = reportedOn,
        });
        if (occurredOn is not null)
            incident.UpdateDetails(incident.Details, occurredOn, new UserModificationContext(Guid.NewGuid()), Chicago);
        return incident;
    }

    [Fact]
    public void An_incident_with_no_start_counts_in_the_agency_month_it_was_reported_in()
    {
        var reported = NewIncident(occurredOn: null, LateOnTheLastDay);
        var incidents = new[] { reported }.AsQueryable();

        Assert.Single(incidents.DatedBetween(new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 31), Chicago));
        Assert.Empty(incidents.DatedBetween(new DateOnly(2025, 2, 1), new DateOnly(2025, 2, 28), Chicago));
        Assert.Single(incidents.DatedBefore(new DateOnly(2025, 2, 1), Chicago));
        Assert.Empty(incidents.DatedBefore(new DateOnly(2025, 1, 31), Chicago));
    }

    [Fact]
    public void The_start_decides_when_it_is_known()
    {
        // Occurred 2 January, reported on the last evening of the month: January, by the start.
        var incident = NewIncident(new DateTime(2025, 1, 2, 18, 0, 0, DateTimeKind.Utc), LateOnTheLastDay);
        var incidents = new[] { incident }.AsQueryable();

        Assert.Single(incidents.DatedBetween(new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 1), Chicago, marginDays: 1));
        Assert.Empty(incidents.DatedBetween(new DateOnly(2025, 1, 31), new DateOnly(2025, 1, 31), Chicago));
    }
}
