using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;
using Modules.Records.Application.Names.Merging.Queries.GetNameMerges;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Roadmap 1.3, D35: a name merge moves every agency's links, but the counts that describe a shared name's links to
/// agency records count only the links the caller can see (their agency, a record they can read), and each agency's
/// audit trail gets its own row with its own count, so no reader learns that another agency's report names the person.
/// </summary>
public sealed class NameMergeAgencyCountTests : MasterIndexHarness
{
    private static readonly DateTime Dob = new(1979, 9, 9);

    [Fact]
    public async Task Merge_and_unmerge_counts_and_audit_rows_are_per_agency()
    {
        // Agency A: one arrest naming the retired record. Agency B: an arrest and a person on a report.
        ActAs(UserA, AgencyA);
        var survivor = await CreateNameAsync("Okafor", "Chidi", Dob);
        var retired = await CreateNameAsync("Okafor", "Chidi", Dob);
        await ArrestAsync(retired, AgencyA);

        ActAs(UserB, AgencyB);
        await ArrestAsync(retired, AgencyB);
        var theirIncident = await CreateIncidentAsync();
        var witness = await RoleAsync(PicklistTypes.NameInvolvementRole, "Witness");
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, theirIncident, retired, witness));

        ActAs(UserA, AgencyA);
        var merged = await Send(new MergeNamesCommand(survivor, retired, [], "Same person: fingerprints match"));
        Assert.Equal(1, merged.ReportLinksMoved);
        Assert.Equal(0, merged.InvolvementsLeft);

        int nameChanges;
        await using (var db = CreateDb())
        {
            var entries = await db.NameMerges.Where(m => m.Id == merged.MergeId).SelectMany(m => m.Entries).ToListAsync();
            Assert.Equal(3, entries.Count(e => NameMergeEntryKinds.IsReportLink(e.Kind))); // every agency's moved
            nameChanges = entries.Count(e => !NameMergeEntryKinds.IsReportLink(e.Kind));

            // One row per agency whose records' links moved, in that agency, with its own count.
            var rows = await db.AuditLogReadModels.Where(a => a.AggregateId == merged.MergeId).ToListAsync();
            var mergedRow = Assert.Single(rows, r => r.ActionType == "Merged");
            Assert.Equal(AgencyA, mergedRow.AgencyId);
            Assert.Contains($"({nameChanges + 1} changes recorded for undoing)", mergedRow.Message);
            var theirs = Assert.Single(rows, r => r.ActionType == "MergeLinksMoved");
            Assert.Equal(AgencyB, theirs.AgencyId);
            Assert.Contains("2 links on this agency's records", theirs.Message);
        }

        // The history counts what each reader can see.
        Assert.Equal(nameChanges + 1, Assert.Single(await Send(new GetNameMergesQuery(survivor))).EntryCount);
        ActAs(UserB, AgencyB);
        Assert.Equal(nameChanges + 2, Assert.Single(await Send(new GetNameMergesQuery(survivor))).EntryCount);

        // Undone by agency B: every link goes back, and B is told of its own two.
        int profileRows;
        await using (var db = CreateDb())
            profileRows = await db.NameMerges.Where(m => m.Id == merged.MergeId)
                .SelectMany(m => m.Entries).CountAsync(e => e.Kind == NameMergeEntryKinds.ProfileItem);
        var undone = await Send(new UnmergeNameCommand(merged.MergeId, "Different people after all"));
        Assert.Equal(profileRows + 2, undone.ItemsMovedBack);
        Assert.Equal(0, undone.ItemsKept);

        await using var check = CreateDb();
        Assert.Equal(2, await check.Arrests.IgnoreQueryFilters([Modules.Records.Application.Abstractions.QueryFilterNames.Agency])
            .CountAsync(a => a.NameId == retired));
    }

    private async Task ArrestAsync(Guid nameId, Guid agencyId)
    {
        await using var db = CreateDb();
        db.Arrests.Add(new Arrest(JurisdictionId, agencyId, nameId, DateTime.UtcNow.AddHours(-2), "AR-" + Random.Shared.Next(100000, 999999), null));
        await db.SaveChangesAsync();
    }
}
