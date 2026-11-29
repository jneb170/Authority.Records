using Modules.Records.Application.Incidents;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Citations.Commands.LinkCitationToIncident;
using Modules.Records.Application.Citations.Commands.UnlinkCitationFromIncident;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Citations;

/// <summary>
/// The conductor's ruling (1.25 PR 8's <c>IncidentLinkRules</c>), on the citation's link commands as on the arrest's:
/// no citation is linked to a voided or archived incident, nor unlinked from one. The citation save and create are
/// covered over HTTP (CitationApiTests).
/// </summary>
public sealed class CitationIncidentLinkRulesTests : MasterIndexHarness
{
    [Fact]
    public async Task TheLinkCommands_NeitherLinkNorUnlinkAVoidedOrArchivedIncident()
    {
        var linked = await CreateIncidentAsync(open: true);
        var voided = await CreateIncidentAsync(open: true);
        var archived = await CreateArchivedIncidentAsync();
        var open = await CreateIncidentAsync(open: true);
        var citationId = await CreateCitationAsync();

        await Send(new LinkCitationToIncidentCommand(citationId, linked));
        await Send(new VoidIncidentCommand(linked, "Duplicate report"));
        await Send(new VoidIncidentCommand(voided, "Duplicate report"));

        static void Refused(IncidentLinkRefusedException refused, string code, Guid incidentId)
        {
            Assert.Equal(code, refused.Code);
            Assert.Equal(incidentId, refused.IncidentId);
        }
        Refused(await Assert.ThrowsAsync<IncidentLinkRefusedException>(() => Send(new UnlinkCitationFromIncidentCommand(citationId, linked))),
            IncidentLinkRefusedException.VoidedCode, linked);
        Refused(await Assert.ThrowsAsync<IncidentLinkRefusedException>(() => Send(new LinkCitationToIncidentCommand(citationId, voided))),
            IncidentLinkRefusedException.VoidedCode, voided);
        Refused(await Assert.ThrowsAsync<IncidentLinkRefusedException>(() => Send(new LinkCitationToIncidentCommand(citationId, archived))),
            IncidentLinkRefusedException.ArchivedCode, archived);

        // An open incident still links and unlinks, and re-linking one already linked is a no-op even once it is voided.
        await Send(new LinkCitationToIncidentCommand(citationId, open));
        await Send(new UnlinkCitationFromIncidentCommand(citationId, open));
        await Send(new LinkCitationToIncidentCommand(citationId, linked));

        await using var db = CreateDb();
        Assert.Equal([linked], await db.IncidentCitationLinks.Where(l => l.CitationId == citationId).Select(l => l.IncidentId).ToListAsync());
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

    private async Task<Guid> CreateCitationAsync()
    {
        var citation = new Citation(JurisdictionId, AgencyA, "Speeding", DateTime.Today.AddDays(-1).AddHours(9), "CT-LINKRULE");
        await using var db = CreateDb();
        db.Citations.Add(citation);
        await db.SaveChangesAsync();
        return citation.Id;
    }
}
