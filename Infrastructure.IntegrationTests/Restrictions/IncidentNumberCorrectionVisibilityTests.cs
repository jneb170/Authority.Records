using Infrastructure.IntegrationTests.MasterIndices;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Commands.CorrectIncidentNumber;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Restrictions;

/// <summary>
/// "Correct incident number" (the owner's ruling of 14 December 2026) and what the corrector may not see: a restricted
/// report is not found by the command, a number it holds is still refused as taken without naming it (a read to decide),
/// and a number another agency of the jurisdiction uses is that agency's, not this one's.
/// </summary>
public sealed class IncidentNumberCorrectionVisibilityTests : MasterIndexHarness
{
    private static readonly Guid Clerk = Guid.NewGuid();

    [Fact]
    public async Task A_hidden_reports_number_is_refused_naming_nothing_and_another_agencys_number_is_free()
    {
        // Written by the harness's user; restricted as sensitive, which the Records role does not qualify for.
        var hidden = await CreateIncidentAsync(open: false, number: "26-R0001");
        var id = await CreateIncidentAsync(open: true, number: "26-R0002");
        await using (var db = CreateDb())
        {
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(hidden, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident,
                RecordRestrictions.Sensitive, new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc)));
            await db.SaveChangesAsync();
        }
        var acting = Acting;
        ActAs(acting.UserId, AgencyB);
        var elsewhere = await CreateIncidentAsync(open: false, number: "26-R0003");
        ActAs(Clerk, AgencyA);
        ActInRole(RoleNames.Records);
        Assert.Null(await Send(new GetIncidentByIdQuery(hidden)));
        Assert.Null(await Send(new GetIncidentByIdQuery(elsewhere)));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new CorrectIncidentNumberCommand(hidden, "26-R0099", "Typed wrong.")));
        var taken = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CorrectIncidentNumberCommand(id, "26-r0001", "Typed wrong.")));
        Assert.Equal("incident.number.taken", taken.Code);
        Assert.Equal("Another incident in your agency already has the number 26-R0001.", taken.Message);

        await Send(new CorrectIncidentNumberCommand(id, "26-R0003", "Typed wrong."));
        Assert.Equal("26-R0003", (await Send(new GetIncidentByIdQuery(id)))!.Details.IncidentNum);
    }
}
