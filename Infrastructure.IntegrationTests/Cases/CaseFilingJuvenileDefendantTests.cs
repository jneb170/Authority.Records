using Modules.Records.Application.Abstractions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Cases.Commands.StartCaseFiling;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>Roadmap 1.3, D15: a filing's defendant is a place of the name on the case's incident (the stamper's input).</summary>
public sealed partial class CaseManagementFlowTests
{
    [Fact]
    public async Task A_filing_defendant_no_longer_on_the_incident_still_keeps_the_child_from_being_only_a_juvenile_subject()
    {
        var s = await FilingSetupAsync();

        // A fourteen-year-old arrested on no report (one row, the arrest) and a suspect on the case's incident (two rows).
        Guid childId, involvementId;
        await using (var db = CreateDb())
        {
            var suspectRole = await db.PicklistItems.SingleAsync(p => p.AgencyId == AgencyA && p.PicklistType == PicklistTypes.NameInvolvementRole && p.Value == "Suspect");
            var child = new Name(JurisdictionId, AgencyA, NameTypes.Person, "YOUNG", "KID", null, null, null,
                DateTime.UtcNow.Date.AddYears(-14).AddDays(-10), null, null, null, null, null, null, null, null, null, null, null, true, null);
            db.Names.Add(child);
            db.Arrests.Add(new Arrest(JurisdictionId, AgencyA, child.Id, DateTime.SpecifyKind(DateTime.UtcNow.AddDays(-1), DateTimeKind.Unspecified), "A26-0098", null));
            var involvement = new NameInvolvement(JurisdictionId, AgencyA, InvolvementOwnerTypes.Incident, s.Incident.Id,
                child.Id, suspectRole.Id, s.Incident.OccurredOn, 2, ReportingOfficer);
            db.NameInvolvements.Add(involvement);
            await db.SaveChangesAsync();
            childId = child.Id;
            involvementId = involvement.Id;
        }
        await using (var db = CreateDb())
            Assert.Equal(2, await db.JuvenileOnlyNameRecords.CountAsync(j => j.NameId == childId));

        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        await Send(new StartCaseFilingCommand(s.CaseId, childId, null, s.OfficeId, CaseFilings.InCustody, [new FilingChargeInput(s.ChargeId)]));

        // The report no longer names the child, but the filing against them on its case does: not only a juvenile subject.
        await using (var db = CreateDb())
        {
            var involvement = await db.NameInvolvements.SingleAsync(i => i.Id == involvementId);
            involvement.Unlink(ReportingOfficer);
            await db.SaveChangesAsync();
        }

        await using var check = CreateDb();
        Assert.Equal(0, await check.JuvenileOnlyNameRecords.CountAsync(j => j.NameId == childId));
    }
}
