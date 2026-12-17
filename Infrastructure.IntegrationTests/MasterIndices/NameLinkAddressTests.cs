using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The addresses a name's links open, exactly: an incident's and a citation's are the React screens' <c>by-number</c>
/// addresses (the classic incident and citation pages went in classic retirement B4 and B6, and their addresses only
/// redirect there), an arrest's is still its classic page, whether the link is the arrestee's or defendant's own or an
/// involvement on the record.
/// </summary>
public sealed class NameLinkAddressTests : MasterIndexHarness
{
    [Fact]
    public async Task A_names_links_open_the_React_incident_and_citation_and_the_classic_arrest_by_record_number()
    {
        var name = await CreateNameAsync("Linkaddress", "Robin", new DateTime(1990, 5, 1));
        var witness = await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness");
        var incident = await CreateIncidentAsync();
        var arrest = await CreateArrestAsync(name);
        var citation = await CreateCitationAsync(name);
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, incident, name, witness));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Arrest, arrest, name, witness));
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Citation, citation, name, witness));

        long incidentNumber, arrestNumber, citationNumber;
        await using (var db = CreateDb())
        {
            incidentNumber = await db.Incidents.Where(i => i.Id == incident).Select(i => i.RecordNumber).SingleAsync();
            arrestNumber = await db.Arrests.Where(a => a.Id == arrest).Select(a => a.RecordNumber).SingleAsync();
            citationNumber = await db.Citations.Where(c => c.Id == citation).Select(c => c.RecordNumber).SingleAsync();
        }

        var links = await Send(new GetNameLinksQuery(name));

        var involvements = links.Where(l => l.RecordType == NameLinkRecordTypes.Involvement).Select(l => l.Url).Order().ToList();
        Assert.Equal(new[]
        {
            $"/app/incidents/by-number/{incidentNumber}", $"/arrests/{arrestNumber}", $"/app/citations/by-number/{citationNumber}",
        }.Order(), involvements);
        Assert.Equal($"/arrests/{arrestNumber}", Assert.Single(links, l => l.RecordType == NameLinkRecordTypes.Arrest).Url);
        Assert.Equal($"/app/citations/by-number/{citationNumber}", Assert.Single(links, l => l.RecordType == NameLinkRecordTypes.Citation).Url);
    }

    private async Task<Guid> CreateCitationAsync(Guid defendantNameId)
    {
        await using var db = CreateDb();
        var citation = new Citation(JurisdictionId, AgencyA, "Speeding", new DateTime(2026, 6, 2), NextIncidentNumber("CT-"));
        citation.UpdateDetails("Speeding", new DateTime(2026, 6, 2), null, citation.CitationNum, defendantNameId, new UserModificationContext(UserA));
        db.Citations.Add(citation);
        await db.SaveChangesAsync();
        return citation.Id;
    }

    private async Task<Guid> CreateArrestAsync(Guid nameId)
    {
        await using var db = CreateDb();
        var arrest = new Arrest(JurisdictionId, AgencyA, nameId, DateTime.UtcNow.AddHours(-2), NextIncidentNumber("AR-"), null);
        db.Arrests.Add(arrest);
        await db.SaveChangesAsync();
        return arrest.Id;
    }
}
