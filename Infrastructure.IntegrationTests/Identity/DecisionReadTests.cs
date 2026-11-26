using Infrastructure.IntegrationTests.Organization;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.Citations.Commands.CreateCitation;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.SoftDeleteName;
using Modules.Records.Application.Names.Queries.GetNameByRecordNumber;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.Identity;

/// <summary>
/// Roadmap 1.3: a protective check must not weaken because the caller sees less. <c>ReadToDecide</c> reads the active
/// agency's records, and the jurisdiction's names, whatever the caller's read permissions and module switches, deleted
/// ones included, and nothing of another agency, nor anything agency-owned without an active agency. Runs over the
/// real database context and its global query filters.
/// </summary>
public sealed class DecisionReadTests : OrganizationHarness
{
    private async Task<Guid> CreateNameAsync()
    {
        var record = (await Send(new CreateNameCommand(
            "Person", "Smith", "John", null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, null, false, null))).RecordNumber;
        return (await Send(new GetNameByRecordNumberQuery(record)))!.Id;
    }

    [Fact]
    public async Task A_decision_read_sees_what_the_caller_cannot_read_and_deleted_rows_but_no_other_agency()
    {
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var live = await CreateIncidentAsync("Theft");
        var deleted = await CreateIncidentAsync("Entered by mistake");
        var nameId = await CreateNameAsync();
        AsAdminA();
        await Send(new SoftDeleteIncidentCommand(deleted.Id));
        await Send(new SoftDeleteNameCommand(nameId));
        ActAs(OfficerB, AgencyB, RoleNames.Officer);
        var foreign = await CreateIncidentAsync("Another agency's report");

        // OfficerA, with an access that reads nothing at all: as if every module were switched off.
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        var readsNothing = RecordAccess.For(AgencyA, OfficerA, _ => false);
        await using var db = CreateDb();

        Assert.Empty(await db.Incidents.WhereVisibleTo(readsNothing).ToListAsync());
        var decided = await db.Incidents.ReadToDecide(readsNothing).Select(i => i.Id).ToListAsync();
        Assert.Contains(live.Id, decided);
        Assert.Contains(deleted.Id, decided);
        Assert.DoesNotContain(foreign.Id, decided);

        Assert.DoesNotContain(nameId, await db.Names.Select(n => n.Id).ToListAsync());
        Assert.Contains(nameId, await db.Names.ReadToDecide(readsNothing).Select(n => n.Id).ToListAsync());
    }

    [Fact]
    public async Task Without_an_active_agency_nothing_agency_owned_is_read()
    {
        ActAs(OfficerA, AgencyA, RoleNames.Officer);
        await CreateIncidentAsync();
        await Send(new CreateArrestCommand(await CreateNameAsync(), TestAgencyTime.Now.AddHours(-1), []));
        await Send(new CreateCitationCommand("Speeding", TestAgencyTime.Now.AddHours(-1), []));
        await using var db = CreateDb();
        Assert.NotEmpty(await db.Incidents.ReadToDecide(RecordAccess.AllOf(AgencyA)).ToListAsync());

        var noAgency = RecordAccess.AllOf(Guid.Empty);
        Assert.Empty(await db.Incidents.ReadToDecide(noAgency).ToListAsync());
        Assert.Empty(await db.Arrests.ReadToDecide(noAgency).ToListAsync());
        Assert.Empty(await db.Citations.ReadToDecide(noAgency).ToListAsync());
    }
}
