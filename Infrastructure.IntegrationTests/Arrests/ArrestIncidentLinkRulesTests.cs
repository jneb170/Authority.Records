using Modules.Records.Application.Incidents;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Arrests.Commands.LinkArrestToIncident;
using Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Arrests;

/// <summary>
/// 1.25 PR 8 (the conductor's ruling after QA's test of arrest links): the link commands the incident and arrest pages
/// send link no arrest to a voided or archived incident and unlink none from it, as the incident refuses changes to the
/// rest of what it says once voided or archived. The arrest save and create are covered over HTTP (ArrestApiTests).
/// </summary>
public sealed class ArrestIncidentLinkRulesTests : MasterIndexHarness
{
    [Fact]
    public async Task TheLinkCommands_NeitherLinkNorUnlinkAVoidedOrArchivedIncident()
    {
        var linked = await CreateIncidentAsync(open: true);
        var voided = await CreateIncidentAsync(open: true);
        var archived = await CreateArchivedIncidentAsync();
        var open = await CreateIncidentAsync(open: true);
        var arrestId = await CreateArrestAsync();

        await Send(new LinkArrestToIncidentCommand(arrestId, linked));
        await Send(new VoidIncidentCommand(linked, "Duplicate report"));
        await Send(new VoidIncidentCommand(voided, "Duplicate report"));

        static void Refused(IncidentLinkRefusedException refused, string code, Guid incidentId)
        {
            Assert.Equal(code, refused.Code);
            Assert.Equal(incidentId, refused.IncidentId);
        }
        Refused(await Assert.ThrowsAsync<IncidentLinkRefusedException>(() => Send(new UnlinkArrestFromIncidentCommand(arrestId, linked))),
            IncidentLinkRefusedException.VoidedCode, linked);
        Refused(await Assert.ThrowsAsync<IncidentLinkRefusedException>(() => Send(new LinkArrestToIncidentCommand(arrestId, voided))),
            IncidentLinkRefusedException.VoidedCode, voided);
        Refused(await Assert.ThrowsAsync<IncidentLinkRefusedException>(() => Send(new LinkArrestToIncidentCommand(arrestId, archived))),
            IncidentLinkRefusedException.ArchivedCode, archived);

        // An open incident still links and unlinks, and re-linking one already linked is a no-op even once it is voided.
        await Send(new LinkArrestToIncidentCommand(arrestId, open));
        await Send(new UnlinkArrestFromIncidentCommand(arrestId, open));
        await Send(new LinkArrestToIncidentCommand(arrestId, linked));

        await using var db = CreateDb();
        Assert.Equal([linked], await db.IncidentArrestLinks.Where(l => l.ArrestId == arrestId).Select(l => l.IncidentId).ToListAsync());
    }

    private async Task<Guid> CreateArchivedIncidentAsync()
    {
        var id = await CreateIncidentAsync(open: true);
        await using var db = CreateDb();
        var incident = await db.Incidents.SingleAsync(i => i.Id == id);
        var context = new UserModificationContext(UserA);
        var policy = new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>());
        incident.Close(context, policy);
        incident.Archive(context, policy);
        await db.SaveChangesAsync();
        Assert.Equal(RecordStatus.Archived, incident.Status);
        return id;
    }

    private async Task<Guid> CreateArrestAsync()
    {
        var nameId = await CreateNameAsync("Linkrule", "Sam");
        var arrest = new Arrest(JurisdictionId, AgencyA, nameId, DateTime.Today.AddDays(-1).AddHours(9), "AR-LINKRULE", null);
        await using var db = CreateDb();
        db.Arrests.Add(arrest);
        await db.SaveChangesAsync();
        return arrest.Id;
    }
}
