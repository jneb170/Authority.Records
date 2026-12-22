using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.Tests.Common;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>When a report was last closed (roadmap 1.11, PR 4b), which its evidence's retention counts from.</summary>
public sealed class ReportClosingTests
{
    private static readonly DateTime Now = new(2026, 12, 22, 15, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Earlier = new(2026, 11, 2, 9, 30, 0, DateTimeKind.Utc);
    private static readonly UserModificationContext Context = new(Guid.NewGuid());

    [Theory]
    [InlineData(RecordStatus.Draft)]
    [InlineData(RecordStatus.Open)]
    [InlineData(RecordStatus.Voided)]
    public void A_report_that_is_not_closed_has_no_close_time(RecordStatus status)
        => Assert.Null(ReportClosing.TimeAfter(Earlier, status, new FixedClock(Now)));

    [Fact]
    public void A_close_counts_from_now_and_an_archive_from_the_close_before_it()
    {
        Assert.Equal(Now, ReportClosing.TimeAfter(null, RecordStatus.Closed, new FixedClock(Now)));
        Assert.Equal(Now, ReportClosing.TimeAfter(Earlier, RecordStatus.Closed, new FixedClock(Now)));
        Assert.Equal(Earlier, ReportClosing.TimeAfter(Earlier, RecordStatus.Archived, new FixedClock(Now)));
        // A report closed before the time was kept: archiving it now doesn't start the count.
        Assert.Null(ReportClosing.TimeAfter(null, RecordStatus.Archived, new FixedClock(Now)));
    }

    [Fact]
    public void An_incident_keeps_the_time_of_its_last_close_through_an_archive_and_loses_it_on_a_reopen_or_a_void()
    {
        var (incident, policy) = (OpenIncident(), Policy<Incident>());
        Assert.Null(incident.ClosedAtUtc);
        var before = DateTime.UtcNow;
        incident.Close(Context, policy);
        var first = AssertClosedSince(before, incident.ClosedAtUtc);

        incident.Reopen("Correction", Context, TimeSpan.FromMinutes(10));
        Assert.Null(incident.ClosedAtUtc);
        incident.Close(Context, policy);
        var second = AssertClosedSince(first, incident.ClosedAtUtc);
        incident.Archive(Context, policy);
        Assert.Equal(second, incident.ClosedAtUtc);

        var voided = OpenIncident();
        voided.Close(Context, policy);
        voided.Void("Entered twice", Context, TimeSpan.FromMinutes(10));
        Assert.Null(voided.ClosedAtUtc);
    }

    [Fact]
    public void An_arrest_keeps_the_time_it_was_closed()
    {
        var (arrest, policy) = (new Arrest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Earlier, "AR-26-1", null), Policy<Arrest>());
        arrest.Open(Context, policy);
        Assert.Null(arrest.ClosedAtUtc);
        var before = DateTime.UtcNow;
        arrest.Close(Context, policy);
        var closed = AssertClosedSince(before, arrest.ClosedAtUtc);
        arrest.Finalize();
        arrest.Archive(Context, policy);
        Assert.Equal(closed, arrest.ClosedAtUtc);
    }

    [Fact]
    public void A_citation_keeps_the_time_it_was_closed()
    {
        var (citation, policy) = (new Citation(Guid.NewGuid(), Guid.NewGuid(), "Speeding", Earlier, "CT-26-1"), Policy<Citation>());
        citation.Open(Context, policy);
        Assert.Null(citation.ClosedAtUtc);
        var before = DateTime.UtcNow;
        citation.Close(Context, policy);
        var closed = AssertClosedSince(before, citation.ClosedAtUtc);
        citation.Archive(Context, policy);
        Assert.Equal(closed, citation.ClosedAtUtc);
    }

    private static DateTime AssertClosedSince(DateTime before, DateTime? closedAtUtc)
    {
        Assert.InRange(Assert.NotNull(closedAtUtc), before, DateTime.UtcNow);
        return closedAtUtc.Value;
    }

    private static Incident OpenIncident()
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Guid.NewGuid(),
            AgencyId = Guid.NewGuid(),
            Details = new IncidentDetails { IncidentNum = "26-000001", LocalNum = "", Description = "Burglary", CFSNum = "" },
        });
        incident.Open(Context, Policy<Incident>());
        return incident;
    }

    private static ILifecyclePolicy<T> Policy<T>() where T : AggregateRoot => new DefaultLifecyclePolicy<T>(new DefaultClosePolicy<T>());
}
