using System.Text.Json;
using Authority.Records.Testing;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Configurations.Commands.UpdateNameAutoLinking;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.ResolveNameProposedUpdate;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Queries.GetNameProposedUpdates;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Details an automatically linked entry held for an existing person: listed on the record,
/// applied through the record's edit (under its lock) or dismissed, and audited without values.
/// </summary>
public sealed class NameProposedUpdateFlowTests : MasterIndexHarness
{
    private Task<CreateNameResult> Create(int? height = null, string? phone = null, string? ssn = null) =>
        Send(new CreateNameCommand(
            NameTypes.Person, "Garza", "Luis", null, null, null, null, null, null, height, null, null, null,
            null, null, "123456AB7", null, ssn, false, null, PrimaryPhone: phone));

    private async Task<(Guid NameId, NameProposedUpdateDto Proposal)> LinkWithNewDetailsAsync()
    {
        await Create(phone: "512-555-0100");
        await Send(new UpdateNameAutoLinkingCommand(true));
        await Create(height: 70, phone: "512-555-0199", ssn: "123-45-6789");

        await using var db = CreateDb();
        var nameId = await db.Names.Select(n => n.Id).SingleAsync();
        var proposal = Assert.Single(await Send(new GetNameProposedUpdatesQuery(nameId)));
        return (nameId, proposal);
    }

    [Fact]
    public async Task A_proposal_lists_its_fields_and_values_and_is_audited_without_values()
    {
        var (_, proposal) = await LinkWithNewDetailsAsync();

        Assert.Equal(["Height", "Social Security number", "Primary phone"], proposal.Fields);
        Assert.Equal((70, "123-45-6789", "512-555-0199"),
            (proposal.Values.HeightInches, proposal.Values.SocialSecurityNumber, proposal.Values.PrimaryPhone));
        Assert.Equal((UserA, AgencyA, NameProposedUpdateSources.AutoLink),
            (proposal.ProposedByUserId, proposal.ProposedByAgencyId, proposal.Source));

        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.AsNoTracking().SingleAsync(a => a.ActionType == "UpdateProposed");
        Assert.Contains("Height, Social Security number, Primary phone", audit.Message);
        string[] proposedValues = [.. IdentifierLeakAssert.SsnFragments("123-45-6789"), "512-555-0199", "5125550199", "0199"];
        IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(await db.OutboxMessages.Select(o => o.Content).ToListAsync()), proposedValues);
        IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(await db.AuditLogReadModels.AsNoTracking().ToListAsync()), proposedValues);
    }

    [Fact]
    public async Task Another_agency_in_the_jurisdiction_sees_the_proposal_on_the_shared_record()
    {
        var (nameId, proposal) = await LinkWithNewDetailsAsync();

        ActAs(UserB, AgencyB);
        Assert.Equal(proposal.Id, Assert.Single(await Send(new GetNameProposedUpdatesQuery(nameId))).Id);
    }

    [Fact]
    public async Task Dismissing_leaves_the_record_alone_and_closes_the_proposal_once()
    {
        var (nameId, proposal) = await LinkWithNewDetailsAsync();

        await Send(new ResolveNameProposedUpdateCommand(proposal.Id, Applied: false));

        Assert.Empty(await Send(new GetNameProposedUpdatesQuery(nameId)));
        await using (var db = CreateDb())
        {
            var stored = await db.NameProposedUpdates.AsNoTracking().SingleAsync();
            Assert.Equal((NameProposedUpdateStatuses.Dismissed, UserA), (stored.Status, stored.ResolvedByUserId));
            Assert.Null((await db.Names.AsNoTracking().SingleAsync()).HeightInches);
            Assert.True(await db.AuditLogReadModels.AnyAsync(a => a.ActionType == "ProposedUpdateDismissed" && a.UserId == UserA));
        }

        await Assert.ThrowsAsync<DomainException>(() => Send(new ResolveNameProposedUpdateCommand(proposal.Id, Applied: false)));
    }

    [Fact]
    public async Task Applying_needs_the_record_lock_held_by_the_person_applying()
    {
        var (nameId, proposal) = await LinkWithNewDetailsAsync();

        // Not open for editing: refused.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ResolveNameProposedUpdateCommand(proposal.Id, Applied: true)));

        // Open for editing by someone else: refused.
        ActAs(UserB, AgencyA);
        await Send(new AcquireNameLockCommand(nameId));
        ActAs(UserA, AgencyA);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ResolveNameProposedUpdateCommand(proposal.Id, Applied: true)));

        // The lock holder (who saved the details through the edit form) can mark it applied.
        ActAs(UserB, AgencyA);
        await Send(new ResolveNameProposedUpdateCommand(proposal.Id, Applied: true));

        Assert.Empty(await Send(new GetNameProposedUpdatesQuery(nameId)));
        await using var db = CreateDb();
        Assert.Equal(NameProposedUpdateStatuses.Applied, (await db.NameProposedUpdates.AsNoTracking().SingleAsync()).Status);
        Assert.True(await db.AuditLogReadModels.AnyAsync(a => a.ActionType == "ProposedUpdateApplied" && a.UserId == UserB));
    }

    [Fact]
    public async Task A_proposal_on_a_record_merged_away_shows_and_applies_on_the_survivor()
    {
        var (retiredId, proposal) = await LinkWithNewDetailsAsync();
        var survivorId = await CreateNameAsync("Garza", "Luis");

        await Send(new MergeNamesCommand(survivorId, retiredId, [], "Same person: fingerprints match"));

        Assert.Empty(await Send(new GetNameProposedUpdatesQuery(retiredId)));
        Assert.Equal(proposal.Id, Assert.Single(await Send(new GetNameProposedUpdatesQuery(survivorId))).Id);

        // Applied through the survivor's edit, so it is the survivor's lock that counts.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ResolveNameProposedUpdateCommand(proposal.Id, Applied: true)));
        await Send(new AcquireNameLockCommand(survivorId));
        await Send(new ResolveNameProposedUpdateCommand(proposal.Id, Applied: true));
        Assert.Empty(await Send(new GetNameProposedUpdatesQuery(survivorId)));
    }
}
