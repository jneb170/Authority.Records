using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Names.Merging.Queries.GetNameLinks;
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
    public async Task A_filing_on_a_case_outside_the_readers_case_scope_is_not_listed_on_the_name_nor_relinked()
    {
        // Roadmap 1.3, PR 5: a reviewer who reads cases at own scope, and wrote none of this case's incident, is not told of its
        // filing on the defendant's links, and cannot move the filing's defendant link either.
        var s = await FilingSetupAsync();
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var filingId = await StartFilingAsync(s);
        Guid otherId;
        await using (var db = CreateDb())
        {
            var other = new Name(JurisdictionId, AgencyA, NameTypes.Person, "DOYLE", "M", null, null, null,
                new DateTime(1990, 4, 2), null, null, null, null, null, null, null, null, null, null, null, true, null);
            db.Names.Add(other);
            await db.SaveChangesAsync();
            otherId = other.Id;
        }

        var reviewer = Guid.NewGuid();
        ActAs(reviewer, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Contains(await Send(new GetNameLinksQuery(s.DefendantId)), l => l.RecordId == filingId);

        _actor.Scopes[Permissions.CaseRead] = PermissionScope.Own;
        Assert.DoesNotContain(await Send(new GetNameLinksQuery(s.DefendantId)), l => l.RecordId == filingId);
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new RelinkNameRecordCommand(
            NameLinkRecordTypes.CaseFiling, filingId, s.DefendantId, otherId, "Wrong person")));
        await using (var db = CreateDb())
            Assert.Equal(s.DefendantId, await db.CaseFilings.IgnoreQueryFilters().Where(f => f.Id == filingId).Select(f => f.DefendantNameId).SingleAsync());
    }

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

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new MergeNamesCommand(survivorId, s.DefendantId, [], "Same person"));

        // The detective's filing form was opened before the merge.
        ActAs(DetectiveA, AgencyA, RoleNames.Investigator);
        var filingId = await Send(new StartCaseFilingCommand(s.CaseId, s.DefendantId, s.ArrestId, s.OfficeId, CaseFilings.InCustody,
            [new FilingChargeInput(s.ChargeId)]));

        await using var check = CreateDb();
        Assert.Equal(survivorId, (await check.CaseFilings.SingleAsync(f => f.Id == filingId)).DefendantNameId);
    }
}
