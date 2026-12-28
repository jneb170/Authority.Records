using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Calls;

/// <summary>
/// How long a call for service is kept (roadmap 1G.0 PR 5a, D11, D34): always, until the agency sets a number of days; then
/// deleted with its caller and remarks once it is that old, unless a report was started from it, with one audit row to say so.
/// </summary>
public sealed class CallRetentionTests : CallHarness
{
    private const int Days = 800;

    private async Task SetDaysAsync(int days, Guid? agencyId = null)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(
            JurisdictionId, agencyId ?? AgencyA, ConfigurationKeys.InterfaceCallDays, days.ToString(CultureInfo.InvariantCulture)));
        await db.SaveChangesAsync();
    }

    private async Task<string[]> HeldAsync() => (await StoredCallsAsync()).Select(c => c.CallNumber).Order().ToArray();

    [Fact]
    public async Task No_call_is_deleted_until_the_agency_sets_how_long_they_are_kept()
    {
        await ImportAsync(await DispatchAsync(), new Row("K-1") { Remarks = RemarkText });

        Time.Advance(TimeSpan.FromDays(ConfigurationKeys.MaxInterfaceCallDays * 2));
        await RunCleanerAsync();

        Assert.Equal(["K-1"], await HeldAsync());
        await using (var db = CreateDb())
            Assert.Equal(1, await db.CallRemarks.CountAsync());

        // A number under the period on file for the agency's state is no number: nothing is deleted by it.
        await SetDaysAsync(730);
        await RunCleanerAsync();
        Assert.Equal(["K-1"], await HeldAsync());
    }

    [Fact]
    public async Task A_call_past_the_agencys_period_goes_with_its_caller_and_remarks_and_one_with_a_report_stays()
    {
        var connection = await DispatchAsync();
        await SetDaysAsync(Days);
        await ImportAsync(connection, new Row("K-1") { Remarks = RemarkText }, new Row("K-2") { Remarks = RemarkText }, new Row("K-3"),
            // Long past when it came: kept for the period from the day it came here.
            new Row("K-4") { Received = "01/05/2020 08:00" });
        As(Officer);
        await Send(new CreateIncidentCommand(Details(), FromCallId: (await StoredCallAsync("K-2")).Id));
        var number = await Send(new CreateIncidentCommand(Details(), FromCallId: (await StoredCallAsync("K-3")).Id));
        await DeleteReportAsync(number);

        Time.Advance(TimeSpan.FromDays(Days) - TimeSpan.FromHours(1));
        AsAdmin();
        await ImportAsync(connection, new Row("K-5") { Received = "02/20/2029 08:00" });
        await RunCleanerAsync();
        Assert.Equal(5, (await HeldAsync()).Length);
        Assert.Empty(await DeletionsAsync());

        Time.Advance(TimeSpan.FromDays(1));
        await RunCleanerAsync();
        Assert.Equal(["K-2", "K-3", "K-5"], await HeldAsync());
        await using (var db = CreateDb())
        {
            Assert.Equal((await StoredCallAsync("K-2")).Id, (await db.CallRemarks.SingleAsync()).CallId);
            // What came and what became of it stays on the messages.
            Assert.Equal(5, await db.InterfaceMessages.IgnoreQueryFilters().CountAsync());
        }

        var row = Assert.Single(await DeletionsAsync());
        Assert.Equal((AgencyA, null, "CallForService"), (row.AgencyId!.Value, row.UserId, row.RecordType));
        Assert.Equal("System deleted 2 calls for service kept for the agency's 800 days.", row.Message);
        Assert.DoesNotContain("K-1", row.Payload);

        // Nothing is left to delete, and nothing more is said.
        await RunCleanerAsync();
        Assert.Single(await DeletionsAsync());
    }

    [Fact]
    public async Task One_agencys_period_deletes_no_other_agencys_calls()
    {
        // Both agencies hold an old call; one has a period and the other has none.
        await ImportAsync(await DispatchAsync(), new Row("K-1"));
        await ImportAsync(await DispatchAsync(agencyId: AgencyB), new Row("K-2"));
        await SetDaysAsync(Days);

        Time.Advance(TimeSpan.FromDays(Days + 1));
        await RunCleanerAsync();

        Assert.Equal(["K-2"], await HeldAsync());
        Assert.Equal("System deleted 1 call for service kept for the agency's 800 days.", Assert.Single(await DeletionsAsync()).Message);
    }

    [Fact]
    public async Task A_deleted_call_its_old_file_brings_back_is_as_old_as_the_file_and_goes_again()
    {
        var connection = await DispatchAsync();
        await SetDaysAsync(Days);
        await ImportAsync(connection, new Row("K-1"));
        Time.Advance(TimeSpan.FromDays(Days + 1));
        await RunCleanerAsync();
        Assert.Empty(await HeldAsync());

        AsAdmin();
        await ImportAsync(connection, new Row("K-1"));
        await RunCleanerAsync();
        Assert.Empty(await HeldAsync());
    }

    private async Task DeleteReportAsync(long recordNumber)
    {
        As(Supervisor, Permissions.IncidentDelete);
        Guid id;
        await using (var db = CreateDb())
            id = (await db.Incidents.IgnoreQueryFilters().SingleAsync(i => i.RecordNumber == recordNumber && i.AgencyId == AgencyA)).Id;
        await Send(new SoftDeleteIncidentCommand(id));
    }

    private async Task<List<Modules.Records.Application.ReadModels.AuditLogReadModel>> DeletionsAsync()
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(a => a.EventType == "SystemCallsDeleted").ToListAsync();
    }
}
