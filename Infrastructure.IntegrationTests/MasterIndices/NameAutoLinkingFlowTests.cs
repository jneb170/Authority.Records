using Authority.Records.Testing;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Configurations.Commands.UpdateNameAutoLinking;
using Modules.Records.Application.Configurations.Queries.GetNameIndexSettings;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.SoftDeleteName;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Automatic linking of new names (master indices specification, section 11): off by default,
/// and when an administrator switches it on, only an exact FBI number match to one existing
/// identified person links instead of creating a record.
/// </summary>
public sealed class NameAutoLinkingFlowTests : MasterIndexHarness
{
    private static CreateNameCommand Command(string last, string first, string? fbi, string nameType = NameTypes.Person,
        bool unidentified = false, DateTime? dob = null, int? height = null, string? phone = null) =>
        new(nameType, last, nameType == NameTypes.Person ? first : null, null, null, null, dob, null, null, height, null, null, null,
            null, null, fbi, null, null, false, null, PrimaryPhone: phone, IsUnidentified: unidentified);

    // These tests are about linking, so a create that linking leaves alone goes past the
    // duplicate check on create (issue #128), which NameCreateDuplicateFlowTests covers.
    private Task<CreateNameResult> Create(string last, string first, string? fbi, string nameType = NameTypes.Person,
        bool unidentified = false, DateTime? dob = null, int? height = null, string? phone = null) =>
        CreateNamePastDuplicateCheckAsync(Command(last, first, fbi, nameType, unidentified, dob, height, phone));

    private async Task<int> NameCountAsync()
    {
        await using var db = CreateDb();
        return await db.Names.CountAsync();
    }

    [Fact]
    public async Task Default_IsOff_AndAMatchingFbiNumberIsNotLinked_TheDuplicateCheckOffersTheRecordInstead()
    {
        Assert.False((await Send(new GetNameIndexSettingsQuery())).AutoLinkOnDefinitiveIdentifier);

        var first = await Create("Garza", "Luis", "123456AB7");

        // Not linked automatically: the duplicate check on create (issue #128) refuses it and
        // names the existing record for the user to open.
        var refused = await Assert.ThrowsAsync<PossibleDuplicateNameException>(
            () => Send(Command("Garza", "Luis", "123456AB7")));
        Assert.True(refused.IsBlocked);
        Assert.Equal(first.RecordNumber, Assert.Single(refused.Matches).Candidate.RecordNumber);
        Assert.Equal(1, await NameCountAsync());

        await using var db = CreateDb();
        Assert.False(await db.AuditLogReadModels.AnyAsync(a => a.EventType == NameAutoLinkAudit.EventType));
    }

    [Fact]
    public async Task WhenOn_AnExactFbiMatch_ReturnsTheExistingPerson_AndWritesAnAuditEntry()
    {
        var existing = await Create("Garza", "Luis", "123456AB7");
        await Send(new UpdateNameAutoLinkingCommand(true));

        // Formatting differs; the normalised number is the same.
        var result = await Create("Garza", "Lou", "123456-ab7");

        Assert.True(result.LinkedToExisting);
        Assert.Equal(existing.RecordNumber, result.RecordNumber);
        Assert.Equal(1, await NameCountAsync());

        await using var db = CreateDb();
        var nameId = await db.Names.Where(n => n.RecordNumber == existing.RecordNumber).Select(n => n.Id).SingleAsync();
        var audit = await db.AuditLogReadModels.SingleAsync(a => a.EventType == NameAutoLinkAudit.EventType);
        Assert.Equal(nameId, audit.AggregateId);
        Assert.Equal(UserA, audit.UserId);
        Assert.Equal(AgencyA, audit.AgencyId);
        IdentifierLeakAssert.NotInJson(audit.Payload, "123456AB7", "123456-ab7", "123456");

        // Only the first name differed, and first names are not compared, but it was not saved.
        Assert.Equal(["First name"], result.DetailsProposed);
    }

    [Fact]
    public async Task WhenOn_TheDetailsTheExistingRecordLacks_AreNamed_AndHeldAsAProposal()
    {
        var existing = await Create("Garza", "Luis", "123456AB7", dob: new DateTime(1990, 1, 2), phone: "512-555-0100");
        await Send(new UpdateNameAutoLinkingCommand(true));

        var result = await Create("Garza", "Luis", "123456AB7", dob: new DateTime(1990, 1, 2), height: 70, phone: "(512) 555-0199");

        Assert.True(result.LinkedToExisting);
        Assert.Equal(existing.RecordNumber, result.RecordNumber);
        Assert.Equal(["Height", "Primary phone"], result.DetailsProposed);

        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.SingleAsync(a => a.EventType == NameAutoLinkAudit.EventType);
        Assert.Contains("Primary phone", audit.Payload);
        IdentifierLeakAssert.NotInJson(audit.Payload, "(512) 555-0199", "5125550199", "0199");

        // Held on the record for review; the record itself is unchanged.
        var proposal = await db.NameProposedUpdates.AsNoTracking().SingleAsync();
        var name = await db.Names.AsNoTracking().SingleAsync();
        Assert.Equal((name.Id, NameProposedUpdateStatuses.Pending), (proposal.NameId, proposal.Status));
        Assert.Equal(new NameProposedValues { HeightInches = 70, PrimaryPhone = "(512) 555-0199" }, proposal.Values);
        Assert.Equal((null, "512-555-0100"), (name.HeightInches, name.PrimaryPhone));

        // The same details again: nothing to hold, and no second proposal.
        Assert.Empty((await Create("Garza", "Luis", "123-456-AB7", dob: new DateTime(1990, 1, 2), phone: "5125550100")).DetailsProposed!);
        Assert.Equal(1, await db.NameProposedUpdates.CountAsync());
    }

    [Fact]
    public async Task WhenOn_AMatchWithADifferentSurnameOrDateOfBirth_CreatesARecord_SoNothingIsLost()
    {
        await Create("Garza", "Luis", "123456AB7", dob: new DateTime(1990, 1, 2));
        await Send(new UpdateNameAutoLinkingCommand(true));

        // A mistyped FBI number that happens to be someone else's.
        Assert.False((await Create("Okafor", "Chidi", "123456AB7")).LinkedToExisting);
        Assert.False((await Create("Garza", "Luis", "123456AB7", dob: new DateTime(1985, 6, 30))).LinkedToExisting);
        Assert.Equal(3, await NameCountAsync());

        await using var db = CreateDb();
        Assert.False(await db.AuditLogReadModels.AnyAsync(a => a.EventType == NameAutoLinkAudit.EventType));
    }

    [Fact]
    public async Task SwitchingOff_WhenItWasNeverOn_RecordsNothing()
    {
        await Send(new UpdateNameAutoLinkingCommand(false));

        await using var db = CreateDb();
        Assert.False(await db.AuditLogReadModels.AnyAsync(a => a.EventType == "NameAutoLinkingChanged"));
        Assert.False(await db.JurisdictionConfigurations.AnyAsync());
    }

    [Fact]
    public async Task WhenOn_TheSettingAppliesAcrossAgencies()
    {
        var existing = await Create("Garza", "Luis", "123456AB7");
        await Send(new UpdateNameAutoLinkingCommand(true));

        ActAs(UserB, AgencyB);
        var result = await Create("Garza", "Luis", "123456AB7");

        Assert.True(result.LinkedToExisting);
        Assert.Equal(existing.RecordNumber, result.RecordNumber);
    }

    [Fact]
    public async Task WhenOn_NoFbiNumber_OrADifferentOne_CreatesARecord()
    {
        await Create("Garza", "Luis", "123456AB7", dob: new DateTime(1990, 1, 2));
        await Send(new UpdateNameAutoLinkingCommand(true));

        // Same name and date of birth is never enough on its own.
        Assert.False((await Create("Garza", "Luis", null, dob: new DateTime(1990, 1, 2))).LinkedToExisting);
        Assert.False((await Create("Garza", "Luis", "999999ZZ9")).LinkedToExisting);
        Assert.Equal(3, await NameCountAsync());
    }

    [Fact]
    public async Task WhenOn_TwoPeopleAlreadyShareTheFbiNumber_NothingIsLinked()
    {
        await Create("Garza", "Luis", "123456AB7");
        await Create("Garza", "Luis", "123456AB7");
        await Send(new UpdateNameAutoLinkingCommand(true));

        var result = await Create("Garza", "Luis", "123456AB7");

        Assert.False(result.LinkedToExisting);
        Assert.Equal(3, await NameCountAsync());
    }

    [Fact]
    public async Task WhenOn_UnidentifiedPeople_AndDeletedRecords_NeverLink()
    {
        var unidentified = await Create("Unknown", "Male", "123456AB7", unidentified: true);
        var deleted = await Create("Garza", "Luis", "777777CC7");
        await using (var db = CreateDb())
        {
            var id = await db.Names.Where(n => n.RecordNumber == deleted.RecordNumber).Select(n => n.Id).SingleAsync();
            await Send(new SoftDeleteNameCommand(id));
        }
        await Send(new UpdateNameAutoLinkingCommand(true));

        Assert.False((await Create("Garza", "Luis", "123456AB7")).LinkedToExisting);
        Assert.False((await Create("Garza", "Luis", "777777CC7")).LinkedToExisting);
        Assert.False((await Create("Garza", "Luis", "123456AB7", unidentified: true)).LinkedToExisting);
        _ = unidentified;
    }

    [Fact]
    public async Task SwitchingTheSetting_IsAudited_AndSwitchingOffStopsLinking()
    {
        await Create("Garza", "Luis", "123456AB7");
        await Send(new UpdateNameAutoLinkingCommand(true));
        await Send(new UpdateNameAutoLinkingCommand(true)); // no change, no second entry
        await Send(new UpdateNameAutoLinkingCommand(false));

        Assert.False((await Send(new GetNameIndexSettingsQuery())).AutoLinkOnDefinitiveIdentifier);
        Assert.False((await Create("Garza", "Luis", "123456AB7")).LinkedToExisting);

        await using var db = CreateDb();
        var changes = await db.AuditLogReadModels
            .Where(a => a.EventType == "NameAutoLinkingChanged")
            .OrderBy(a => a.OccurredOnUtc)
            .Select(a => a.Message)
            .ToListAsync();
        Assert.Equal(2, changes.Count);
        Assert.Contains("switched on", changes[0]);
        Assert.Contains("switched off", changes[1]);
    }
}
