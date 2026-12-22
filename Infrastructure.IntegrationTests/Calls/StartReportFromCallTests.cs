using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Calls;

/// <summary>
/// A report started from a call for service (roadmap 1G.0, D12, D17): a person starts it, in their own agency's sequence, linked
/// to the call in the same save, with the call's number and time and nothing the caller said.
/// </summary>
public sealed class StartReportFromCallTests : CallHarness
{
    private async Task<Incident> ReportAsync(long number)
    {
        await using var db = CreateDb();
        return await db.Incidents.SingleAsync(i => i.RecordNumber == number);
    }

    [Fact]
    public async Task The_report_takes_the_agencys_own_number_and_the_calls_number_and_time_and_is_linked_to_it()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("26-0101") { Case = "DISP-9", Caller = CallerName, Remarks = RemarkText, Badge = "412" });
        var call = await StoredCallAsync("26-0101");

        As(Officer);
        var report = await ReportAsync(await Send(new CreateIncidentCommand(Details(), FromCallId: call.Id)));

        Assert.Equal("26-0101", report.CFSNum);
        Assert.Equal(call.CallReceivedUtc, report.ReportedOnUtc);
        // Dispatch's report number stays on the call (D12).
        Assert.NotEqual("DISP-9", report.IncidentNum);
        Assert.NotEqual("26-0101", report.IncidentNum);
        Assert.Equal((Officer, AgencyA), (report.CreatedBy, report.AgencyId));
        var written = JsonSerializer.Serialize(report.Details);
        Assert.DoesNotContain("Quillfeather", written);
        Assert.DoesNotContain("Zanzibarred", written);

        await using var db = CreateDb();
        Assert.False(await db.Narratives.AnyAsync());
        var link = await db.CallIncidentLinks.SingleAsync();
        Assert.Equal((call.Id, report.Id, AgencyA, Officer, Now), (link.CallId, link.IncidentId, link.AgencyId, link.LinkedByUserId, link.LinkedAtUtc));
        Assert.Contains(await db.OutboxMessages.Select(m => m.Type).ToListAsync(), t => t.Contains(nameof(CallLinkedToIncidentDomainEvent)));

        var read = (await Send(new GetCallQuery(call.Id)))!;
        Assert.Equal(("Dispatch", "Olive Officer", "DISP-9"), (read.ConnectionName is { Length: > 0 } ? "Dispatch" : "", read.OfficerName, read.DispatchReportNumber));
        var listed = Assert.Single(read.Reports);
        Assert.Equal((report.Id, report.RecordNumber, report.IncidentNum, "Olive Officer"), (listed.IncidentId, listed.RecordNumber, listed.IncidentNum, listed.LinkedBy));
    }

    [Fact]
    public async Task What_the_writer_entered_stands_and_a_second_report_may_be_started_from_the_call()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, new Row("26-0102"));
        var call = await StoredCallAsync("26-0102");
        As(Officer);

        var reported = new DateTime(2026, 12, 21, 9, 30, 0, DateTimeKind.Utc);
        var first = await ReportAsync(await Send(new CreateIncidentCommand(Details() with { CFSNum = "OTHER-1" }, reported, call.Id)));
        Assert.Equal(("OTHER-1", reported), (first.CFSNum, first.ReportedOnUtc));

        var second = await ReportAsync(await Send(new CreateIncidentCommand(Details(), FromCallId: call.Id)));
        Assert.NotEqual(first.IncidentNum, second.IncidentNum);
        Assert.Equal(2, (await Send(new GetCallQuery(call.Id)))!.Reports.Count);
        Assert.Equal(2, (await Send(new GetCallsPageQuery())).Items.Single().Reports);
    }

    [Fact]
    public async Task A_report_started_from_no_call_is_as_it_was_and_links_nothing()
    {
        AsAdmin();
        var report = await ReportAsync(await Send(new CreateIncidentCommand(Details())));

        Assert.Equal(string.Empty, report.CFSNum);
        Assert.Equal(Now, report.ReportedOnUtc);
        await using var db = CreateDb();
        Assert.False(await db.CallIncidentLinks.AnyAsync());
    }

    [Fact]
    public async Task A_call_that_does_not_exist_starts_nothing_and_takes_no_number()
    {
        AsAdmin();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new CreateIncidentCommand(Details(), FromCallId: Guid.NewGuid())));
        await using var db = CreateDb();
        Assert.False(await db.Incidents.AnyAsync());
        Assert.False(await db.Set<CallIncidentLink>().AnyAsync());
    }
}
