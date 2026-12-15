using System.Text.Json.Nodes;
using System.Text.Json;
using Authority.Records.Testing;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.RestoreName;
using Modules.Records.Application.Names.Commands.SoftDeleteName;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Application.Names.Queries.FindNameMatches;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Matching;
using Xunit.Sdk;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// "Search before create" (master indices plan, phase 1): names are written through the real
/// commands, the match-key projection follows, and FindNameMatches ranks candidates with evidence.
/// </summary>
public sealed class NameMatchingFlowTests : MasterIndexHarness
{
    private static readonly DateTime Dob = new(1985, 3, 7);

    private Task<IReadOnlyList<Modules.Records.Application.DTOs.NameMatchCandidateDto>> Find(FindNameMatchesQuery query) => Send(query);

    [Fact]
    public async Task CreatedNames_AreRankedWithTheirEvidence()
    {
        var exact = await CreateNameAsync("Carter", "Marcus", Dob);
        var nearMiss = await CreateNameAsync("Carter", "Marcus", new DateTime(1985, 7, 3));
        var soundAlike = await CreateNameAsync("Kartar", "Markus", Dob); // K636 vs C636: not a sound-alike
        var phonetic = await CreateNameAsync("Cartor", "Marcus", Dob);
        await CreateNameAsync("Carter", "Marcus", new DateTime(1962, 11, 30)); // different person
        await CreateNameAsync("Unrelated", "Person", Dob);

        var matches = await Find(new FindNameMatchesQuery(NameTypes.Person, "carter", "MARCUS", Dob));

        Assert.Equal([exact, nearMiss, phonetic], matches.Select(m => m.NameId));
        Assert.DoesNotContain(matches, m => m.NameId == soundAlike);

        Assert.Equal(MatchStrength.Strong, matches[0].Strength);
        Assert.Equal("NAME_DOB", Assert.Single(matches[0].Evidence).Code);
        Assert.Equal("NAME_DOB_DAY_MONTH_SWAPPED", Assert.Single(matches[1].Evidence).Code);
        Assert.Equal("PHONETIC_NAME_DOB", Assert.Single(matches[2].Evidence).Code);
        Assert.All(matches, m => Assert.False(string.IsNullOrWhiteSpace(m.Evidence[0].Description)));
    }

    [Fact]
    public async Task Identifiers_FindANameEvenWhenTheNameIsDifferent()
    {
        var texas = Guid.NewGuid();
        var byDl = await CreateNameAsync("Smith", "John", dl: "12345678", dlState: texas);
        var byFbi = await CreateNameAsync("Jones", "Ann", fbi: "123456AB9");

        var dlMatch = Assert.Single(await Find(new FindNameMatchesQuery(
            NameTypes.Person, "Smyth-Jones", "J", DriversLicenseNumber: "1234 5678", DriversLicenseStateId: texas)));
        Assert.Equal(byDl, dlMatch.NameId);
        Assert.Equal(MatchStrength.VeryStrong, dlMatch.Strength);

        var fbiMatch = Assert.Single(await Find(new FindNameMatchesQuery(NameTypes.Person, "Doe", "Jane", FbiNumber: "123456-ab9")));
        Assert.Equal(byFbi, fbiMatch.NameId);
        Assert.Equal(MatchStrength.Definitive, fbiMatch.Strength);
    }

    [Fact]
    public async Task SsnMatch_IsStrong_AndTheSsnAppearsNowhereInTheResult()
    {
        const string ssn = "212-55-1234";
        var nameId = await CreateNameAsync("Carter", "Marcus", ssn: ssn);

        var matches = await Find(new FindNameMatchesQuery(NameTypes.Person, "Different", "Person", SocialSecurityNumber: "212551234"));

        var match = Assert.Single(matches);
        Assert.Equal(nameId, match.NameId);
        Assert.Equal(MatchStrength.Strong, match.Strength);
        Assert.Equal("SSN", Assert.Single(match.Evidence).Code);

        // Not the number, its digits, its last four or its area number, in any field: every value is
        // checked except those that are wholly a GUID or a timestamp, which can hold these digits by
        // chance (IdentifierLeakAssert; the negative control is the next test).
        var ssnFragments = IdentifierLeakAssert.SsnFragments(ssn);
        IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(matches), ssnFragments);

        // The search is audited (roadmap 1.4: who searched, for what, and which names it returned), but the SSN is
        // written nowhere: not in the audit row, which records only that one was given, not in an outbox message,
        // not in a stored key.
        await using var db = CreateDb();
        var search = Assert.Single(await db.AuditLogReadModels.Where(a => a.RequestName == nameof(FindNameMatchesQuery)).ToListAsync());
        Assert.Contains("\"SocialSecurityNumber\":\"provided\"", search.Payload);
        Assert.Equal(nameId, search.AggregateId); // the one name it returned is the row's own subject
        // Every field of every audit row but DurationMs: elapsed milliseconds are a random number, which the check
        // would match at random (a search taking 1212 ms holds "212"), as IdentifierLeakAssert says to avoid.
        var auditRows = JsonNode.Parse(JsonSerializer.Serialize(await db.AuditLogReadModels.ToListAsync()))!.AsArray();
        foreach (var row in auditRows)
            row!.AsObject().Remove(nameof(AuditLogReadModel.DurationMs));
        IdentifierLeakAssert.NotInJson(auditRows.ToJsonString(), ssnFragments);
        IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(await db.OutboxMessages.Select(o => o.Content).ToListAsync()), ssnFragments);
        IdentifierLeakAssert.NotInJson(JsonSerializer.Serialize(await db.NameMatchKeyReadModels.ToListAsync()), ssnFragments);
    }

    [Fact]
    public async Task SsnMatch_TheCheckAbove_CatchesTheSsnPlantedAnywhereInTheResult()
    {
        const string ssn = "212-55-1234";
        var nameId = await CreateNameAsync("Carter", "Marcus", ssn: ssn);
        var json = JsonSerializer.Serialize(
            await Find(new FindNameMatchesQuery(NameTypes.Person, "Different", "Person", SocialSecurityNumber: "212551234")));
        var ssnFragments = IdentifierLeakAssert.SsnFragments(ssn);

        IdentifierLeakAssert.NotInJson(json, ssnFragments); // the real result passes, ids and all

        var plants = new (string Where, Action<JsonNode> Plant)[]
        {
            ("the number in a field the result has", r => r[0]!["MiddleName"] = ssn),
            ("its digits in the evidence", r => r[0]!["Evidence"]![0]!["Description"] = "Same SSN 212551234"),
            ("its last four in a field added later", r => r[0]!["SsnLastFour"] = "1234"),
            ("its last four as a number", r => r[0]!["SsnLastFour"] = 1234),
            ("its area number as a number", r => r[0]!["SsnArea"] = 212),
            ("its last four beside the candidate's id", r => r[0]!["Note"] = $"{nameId} 1234"),
            ("inside JSON held in a string", r => r[0]!["Payload"] = "{\"Ssn\":\"212-55-1234\"}"),
            ("as a property name", r => r[0]!["ByNumber"] = new JsonObject { ["212551234"] = true }),
        };

        Assert.All(plants, p =>
        {
            var result = JsonNode.Parse(json)!;
            p.Plant(result);
            Assert.ThrowsAny<XunitException>(() => IdentifierLeakAssert.NotInJson(result.ToJsonString(), ssnFragments));
        });
    }

    [Fact]
    public async Task CompoundSurnames_AreFoundByEitherPart()
    {
        var nameId = await CreateNameAsync("García-López", "Ana", Dob);

        Assert.Equal(nameId, Assert.Single(await Find(new FindNameMatchesQuery(NameTypes.Person, "Lopez", "Ana", Dob))).NameId);
        Assert.Equal(nameId, Assert.Single(await Find(new FindNameMatchesQuery(NameTypes.Person, "Garcia Lopez", "Ana", Dob))).NameId);

        await using var db = CreateDb();
        Assert.Equal(["GARCIA", "GARCIALOPEZ", "LOPEZ"],
            (await db.NameMatchKeyReadModels.Where(k => k.NameId == nameId).Select(k => k.LastNameKey).ToListAsync()).OrderBy(x => x));
    }

    [Fact]
    public async Task ACommonSurnamePart_CannotCrowdTheExactNameOutOfTheCandidates()
    {
        // More "Garcia, Maria" records than the candidate cap; each matches a part of the probe.
        for (var i = 0; i < 510; i++)
            await CreateNameAsync("Garcia", "Maria");
        var exact = await CreateNameAsync("García-López", "Maria", Dob);

        var matches = await Find(new FindNameMatchesQuery(NameTypes.Person, "Garcia Lopez", "Maria", Dob));

        Assert.Equal(exact, matches[0].NameId);
        Assert.Equal("NAME_DOB", Assert.Single(matches[0].Evidence).Code);
    }

    [Fact]
    public async Task LastNameOnly_FindsPeopleWithThatLastName()
    {
        var sameDob = await CreateNameAsync("Carter", "Marcus", Dob);
        var noDob = await CreateNameAsync("Carter", "Ann");
        await CreateNameAsync("Carter", "Lee", new DateTime(1962, 11, 30)); // a different person
        await CreateNameAsync("Cartor", "Marcus", Dob); // sounds alike, but only the last name was entered

        var matches = await Find(new FindNameMatchesQuery(NameTypes.Person, "Carter", DateOfBirth: Dob));

        Assert.Equal([sameDob, noDob], matches.Select(m => m.NameId));
        Assert.Equal("LAST_NAME_DOB", Assert.Single(matches[0].Evidence).Code);
        Assert.Equal("LAST_NAME_ONLY", Assert.Single(matches[1].Evidence).Code);
    }

    [Fact]
    public async Task SwappedNames_AreFound()
    {
        var nameId = await CreateNameAsync("Van", "Nguyen");

        var match = Assert.Single(await Find(new FindNameMatchesQuery(NameTypes.Person, "Nguyen", "Van")));
        Assert.Equal(nameId, match.NameId);
        Assert.Contains(match.Evidence, e => e.Code == "NAME_SWAPPED");
    }

    [Fact]
    public async Task Businesses_AreMatchedOnlyToBusinesses()
    {
        var business = await CreateNameAsync("Joe's Bar & Grill", null, phone: "512-555-0100", nameType: NameTypes.Business);
        await CreateNameAsync("Joes", "Bar");

        var match = Assert.Single(await Find(new FindNameMatchesQuery(NameTypes.Business, "JOES BAR GRILL", Phone: "(512) 555-0100")));
        Assert.Equal(business, match.NameId);
        Assert.Contains(match.Evidence, e => e.Code == "BUSINESS_NAME");
        Assert.Contains(match.Evidence, e => e.Code == "NAME_PHONE");
    }

    [Fact]
    public async Task Keys_FollowUpdate_Delete_AndRestore()
    {
        var nameId = await CreateNameAsync("Carter", "Marcus", Dob);
        Assert.Single(await Find(new FindNameMatchesQuery(NameTypes.Person, "Carter", "Marcus", Dob)));

        await Send(new AcquireNameLockCommand(nameId));
        await Send(Versioned(new UpdateNameDetailsCommand(
            nameId, NameTypes.Person, "Whitfield", "Marcus", null, null, null, Dob, null, null, null, null, null, null,
            null, null, null, null, null, false, null)));

        Assert.Empty(await Find(new FindNameMatchesQuery(NameTypes.Person, "Carter", "Marcus", Dob)));
        Assert.Equal(nameId, Assert.Single(await Find(new FindNameMatchesQuery(NameTypes.Person, "Whitfield", "Marcus", Dob))).NameId);

        await Send(new SoftDeleteNameCommand(nameId));
        Assert.Empty(await Find(new FindNameMatchesQuery(NameTypes.Person, "Whitfield", "Marcus", Dob)));
        await using (var db = CreateDb())
            Assert.False(await db.NameMatchKeyReadModels.AnyAsync(k => k.NameId == nameId));

        await Send(new RestoreNameCommand(nameId));
        Assert.Single(await Find(new FindNameMatchesQuery(NameTypes.Person, "Whitfield", "Marcus", Dob)));
    }

    [Fact]
    public async Task ExcludeNameId_LeavesOutTheRecordBeingEdited()
    {
        var self = await CreateNameAsync("Carter", "Marcus", Dob);
        var duplicate = await CreateNameAsync("Carter", "Marcus", Dob);

        var matches = await Find(new FindNameMatchesQuery(NameTypes.Person, "Carter", "Marcus", Dob, ExcludeNameId: self));

        Assert.Equal(duplicate, Assert.Single(matches).NameId);
    }

    [Fact]
    public async Task MaxResults_LimitsTheList()
    {
        for (var i = 0; i < 5; i++)
            await CreateNameAsync("Carter", "Marcus", Dob);

        Assert.Equal(3, (await Find(new FindNameMatchesQuery(NameTypes.Person, "Carter", "Marcus", Dob, MaxResults: 3))).Count);
    }

    [Fact]
    public async Task Names_AreShared_SoAnotherAgencyFindsThemToo()
    {
        var nameId = await CreateNameAsync("Carter", "Marcus", Dob);

        ActAs(UserB, AgencyB);

        Assert.Equal(nameId, Assert.Single(await Find(new FindNameMatchesQuery(NameTypes.Person, "Carter", "Marcus", Dob))).NameId);
    }

    [Fact]
    public async Task ReplayedEvents_DoNotDuplicateKeys_AndRebuildRestoresThem()
    {
        var nameId = await CreateNameAsync("García-López", "Ana", Dob);
        await using (var db = CreateDb())
        {
            var created = await db.OutboxMessages.Where(o => o.AggregateId == nameId).CountAsync();
            Assert.True(created > 0);
        }

        await Publish(new Modules.Records.Domain.DomainEvents.NameCreatedDomainEvent(nameId, JurisdictionId, NameTypes.Person, "García-López", "Ana", null));
        await using (var db = CreateDb())
            Assert.Equal(3, await db.NameMatchKeyReadModels.CountAsync(k => k.NameId == nameId));

        await using (var db = CreateDb())
            await db.NameMatchKeyReadModels.ExecuteDeleteAsync();
        Assert.Empty(await Find(new FindNameMatchesQuery(NameTypes.Person, "Lopez", "Ana", Dob)));

        var result = await Send(new RebuildReadModelsCommand());

        Assert.Equal(3, result.NameMatchKeysRebuilt);
        Assert.Equal(nameId, Assert.Single(await Find(new FindNameMatchesQuery(NameTypes.Person, "Lopez", "Ana", Dob))).NameId);
    }

    [Fact]
    public async Task InvalidSearch_IsRejectedByTheValidator()
    {
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Find(new FindNameMatchesQuery(NameTypes.Person, "")));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Find(new FindNameMatchesQuery(NameTypes.Person, "Carter", SocialSecurityNumber: "000-12-3456")));
    }
}
