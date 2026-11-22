using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Cases.Commands.StartCaseFiling;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Cases;

/// <summary>A filing started from a form that still holds a defendant merged away since (phase 2c).</summary>
public sealed partial class CaseManagementFlowTests
{
    [Fact]
    public async Task A_filing_for_a_defendant_merged_into_another_name_takes_the_surviving_name()
    {
        var s = await FilingSetupAsync();

        Guid survivorId;
        await using (var db = CreateDb())
        {
            var survivor = new Name(JurisdictionId, AgencyA, NameTypes.Person, "DOYLE", "MARTY", null, null, null,
                new DateTime(1990, 4, 2), null, null, null, null, null, null, null, null, null, null, null, true, null);
            db.Names.Add(survivor);
            await db.SaveChangesAsync();
            survivorId = survivor.Id;
        }

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor);
        await Send(new MergeNamesCommand(survivorId, s.DefendantId, [], "Same person"));

        // The detective's filing form was opened before the merge.
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var filingId = await Send(new StartCaseFilingCommand(s.CaseId, s.DefendantId, s.ArrestId, s.OfficeId, CaseFilings.InCustody,
            [new FilingChargeInput(s.ChargeId)]));

        await using var check = CreateDb();
        Assert.Equal(survivorId, (await check.CaseFilings.SingleAsync(f => f.Id == filingId)).DefendantNameId);
    }
}
