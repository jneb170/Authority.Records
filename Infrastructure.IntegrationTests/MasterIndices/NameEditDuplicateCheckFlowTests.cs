using Authority.Records.Testing;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.SaveNameIdentifier;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Issue #128: the duplicate check on create also runs when an edit changes an identifier, the name or the
/// date of birth, so that editing an existing record is not a way around it. Same rules and settings as a
/// create; the record itself, names merged away, and matches the record already had are left out.
/// </summary>
public sealed class NameEditDuplicateCheckFlowTests : MasterIndexHarness
{
    private static readonly DateTime Dob = new(1994, 3, 12);
    private static readonly DateTime OtherDob = new(1988, 7, 1);

    [Fact]
    public async Task SameLicenceAndName_BlocksTheEdit_AndNothingIsSaved()
    {
        var texas = Guid.NewGuid();
        var existing = await CreateNameAsync("Carter", "Marcus", Dob, dl: "41872256", dlState: texas);
        var edited = await CreateNameAsync("Carter", "Marcus", Dob); // already a possible duplicate, so only the licence makes it a block

        var ex = await Assert.ThrowsAsync<PossibleDuplicateNameException>(() =>
            EditAsync(edited, "Carter", "Marcus", Dob, dl: "41872256", dlState: texas, weight: 190));

        Assert.True(ex.IsEdit);
        Assert.True(ex.IsBlocked);
        Assert.Equal(existing, Assert.Single(ex.Matches).Candidate.NameId);
        Assert.Contains("already holds this identifier", ex.Message);

        // Nothing of the edit was saved, the unrelated weight included, and a review cannot save past a block.
        var saved = await NameAsync(edited);
        Assert.Null(saved.DriversLicenseNumber);
        Assert.Null(saved.WeightLbs);
        await Assert.ThrowsAsync<PossibleDuplicateNameException>(() =>
            EditAsync(edited, "Carter", "Marcus", Dob, dl: "41872256", dlState: texas, reviewed: [existing], reason: "Different person"));
    }

    [Fact]
    public async Task SameLicenceAndName_AsksForAReason_WhenTheAgencyAllowsIt()
    {
        var texas = Guid.NewGuid();
        var existing = await CreateNameAsync("Carter", "Marcus", Dob, dl: "41872256", dlState: texas);
        var edited = await CreateNameAsync("Carter", "Marcus", Dob);
        await SetAsync(ConfigurationKeys.NameDuplicateIdentifierMatch, NameDuplicateIdentifierModes.RequireReason);

        var ex = await Assert.ThrowsAsync<PossibleDuplicateNameException>(() =>
            EditAsync(edited, "Carter", "Marcus", Dob, dl: "41872256", dlState: texas));
        Assert.False(ex.IsBlocked);
        Assert.True(ex.ReasonRequired);

        await EditAsync(edited, "Carter", "Marcus", Dob, dl: "41872256", dlState: texas,
            reviewed: [existing], reason: "Licence keyed from a photocopy; DPS confirms two holders");

        Assert.Equal("41872256", (await NameAsync(edited)).DriversLicenseNumber);
    }

    [Fact]
    public async Task SameSsn_NeedsAReason_AndNeverBlocks_ThenTheOverrideIsAudited()
    {
        var existing = await CreateNameAsync("Carter", "Marcus", Dob, ssn: "123-45-6789");
        var edited = await CreateNameAsync("Nguyen", "Linh", OtherDob);

        var first = await Assert.ThrowsAsync<PossibleDuplicateNameException>(() =>
            EditAsync(edited, "Nguyen", "Linh", OtherDob, ssn: "123-45-6789"));
        Assert.False(first.IsBlocked);
        Assert.True(first.ReasonRequired);
        Assert.False(first.ReasonMissing);

        var noReason = await Assert.ThrowsAsync<PossibleDuplicateNameException>(() =>
            EditAsync(edited, "Nguyen", "Linh", OtherDob, ssn: "123-45-6789", reviewed: [existing]));
        Assert.True(noReason.ReasonMissing);

        await EditAsync(edited, "Nguyen", "Linh", OtherDob, ssn: "123-45-6789",
            reviewed: [existing], reason: "  SSN on the old card was miskeyed by the issuer  ");

        Assert.Equal("123-45-6789", (await NameAsync(edited)).SocialSecurityNumber);
        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.SingleAsync(a => a.EventType == NameDuplicateEditOverrideAudit.EventType);
        Assert.Equal(edited, audit.AggregateId);
        Assert.Contains("SSN on the old card was miskeyed by the issuer", audit.Payload);
        IdentifierLeakAssert.NotInJson(audit.Payload, IdentifierLeakAssert.SsnFragments("123-45-6789")); // codes only, never the matched value
    }

    [Fact]
    public async Task SameNameAndDateOfBirth_AsksToConfirm_WithAnOptionalReason()
    {
        var existing = await CreateNameAsync("Carter", "Marcus", Dob);
        var edited = await CreateNameAsync("Carter", "Marcus", OtherDob);

        var ex = await Assert.ThrowsAsync<PossibleDuplicateNameException>(() => EditAsync(edited, "Carter", "Marcus", Dob));
        Assert.False(ex.IsBlocked);
        Assert.False(ex.ReasonRequired);
        Assert.StartsWith("With this change, this may be the same person as name No.", ex.Message);

        await EditAsync(edited, "Carter", "Marcus", Dob, reviewed: [existing]);

        Assert.Equal(Dob, (await NameAsync(edited)).DateOfBirth);
    }

    [Fact]
    public async Task EditThatChangesNoIdentifier_IsNotChecked()
    {
        // The pair predates the check (or was confirmed on create); editing other details does not ask again.
        await CreateNameAsync("Carter", "Marcus", Dob);
        var edited = await CreateNameAsync("Carter", "Marcus", Dob);

        await EditAsync(edited, "Carter", "Marcus", Dob, weight: 185);

        Assert.Equal(185, (await NameAsync(edited)).WeightLbs);
    }

    [Fact]
    public async Task MatchTheRecordAlreadyHad_IsNotAskedAgain_WhenAnotherIdentifierChanges()
    {
        await CreateNameAsync("Carter", "Marcus", Dob);
        var edited = await CreateNameAsync("Carter", "Marcus", Dob);

        await EditAsync(edited, "Carter", "Marcus", Dob, fbi: "123456AB7");

        Assert.Equal("123456AB7", (await NameAsync(edited)).FbiNumber);
    }

    [Fact]
    public async Task TheRecordItself_IsNotAMatch()
    {
        var texas = Guid.NewGuid();
        var edited = await CreateNameAsync("Carter", "Marcus", Dob, dl: "41872256", dlState: texas);

        // Correcting the spelling keeps the licence: the only name holding it is this one.
        await EditAsync(edited, "Carter", "Marcos", Dob, dl: "41872256", dlState: texas);

        Assert.Equal("Marcos", (await NameAsync(edited)).FirstName);
    }

    [Fact]
    public async Task ANameMergedAway_IsNotAMatch()
    {
        var texas = Guid.NewGuid();
        var survivor = await CreateNameAsync("Carter", "Marcus", Dob);
        var retired = await CreateNameAsync("Carter", "Marcus", Dob, dl: "41872256", dlState: texas);
        await Send(new MergeNamesCommand(survivor, retired, [], "Same person: fingerprints match"));

        // The licence from the retired record, typed onto the survivor.
        await EditAsync(survivor, "Carter", "Marcus", Dob, dl: "41872256", dlState: texas);

        Assert.Equal("41872256", (await NameAsync(survivor)).DriversLicenseNumber);
    }

    [Fact]
    public async Task AddingAnotherNamesSid_BlocksTheIdentifier()
    {
        var sid = await RoleAsync(PicklistTypes.NameIdentifierType, "SID");
        var existing = await CreateNameAsync("Carter", "Marcus", Dob);
        await Send(new SaveNameIdentifierCommand(existing, null, sid, "TX0123456", "TX"));
        var edited = await CreateNameAsync("Carter", "Marcus", Dob);

        var ex = await Assert.ThrowsAsync<PossibleDuplicateNameException>(() =>
            Send(new SaveNameIdentifierCommand(edited, null, sid, "tx-0123456", "TX")));

        Assert.True(ex.IsEdit);
        Assert.True(ex.IsBlocked);
        Assert.Equal(existing, Assert.Single(ex.Matches).Candidate.NameId);
        await using var db = CreateDb();
        Assert.Empty(await db.Names.Where(n => n.Id == edited).SelectMany(n => n.Identifiers).ToListAsync());
    }

    [Fact]
    public async Task CorrectingASidToAnotherNamesSid_IsChecked_AndOtherIdentifierTypesAreNot()
    {
        var sid = await RoleAsync(PicklistTypes.NameIdentifierType, "SID");
        var passport = await RoleAsync(PicklistTypes.NameIdentifierType, "PP");
        var existing = await CreateNameAsync("Nguyen", "Linh", OtherDob);
        await Send(new SaveNameIdentifierCommand(existing, null, sid, "TX0123456", "TX"));
        await Send(new SaveNameIdentifierCommand(existing, null, passport, "X1234567", "USA"));
        var edited = await CreateNameAsync("Carter", "Marcus", Dob);

        // A passport number is not matched on, so the same one saves without a check.
        await Send(new SaveNameIdentifierCommand(edited, null, passport, "X1234567", "USA"));

        var row = await Send(new SaveNameIdentifierCommand(edited, null, sid, "TX9999999", "TX"));
        var ex = await Assert.ThrowsAsync<PossibleDuplicateNameException>(() =>
            Send(new SaveNameIdentifierCommand(edited, row, sid, "TX0123456", "TX")));
        // A different name: a keying error or a shared number is possible, so a reason lets it through.
        Assert.False(ex.IsBlocked);
        Assert.True(ex.ReasonRequired);

        await Send(new SaveNameIdentifierCommand(edited, row, sid, "TX0123456", "TX",
            ReviewedMatchNameIds: [existing], NotDuplicateReason: "SID reissued after an expunction"));
    }

    [Fact]
    public async Task ChangingTheSex_IsChecked_BecauseADifferentSexWeakensAMatch()
    {
        var texas = Guid.NewGuid();
        var male = await RoleAsync(PicklistTypes.Sex, "M");
        var female = await RoleAsync(PicklistTypes.Sex, "F");
        var existing = await CreatePersonAsync("Carter", "Marcus", Dob, male, "41872256", texas);
        // The same licence and name, but recorded as another sex: a conflict, so a reason was enough.
        var edited = await CreatePersonAsync("Carter", "Marcus", Dob, female, "41872256", texas);

        // Correcting the sex removes the conflict, and the same licence and name block.
        var ex = await Assert.ThrowsAsync<PossibleDuplicateNameException>(() =>
            EditAsync(edited, "Carter", "Marcus", Dob, dl: "41872256", dlState: texas, sex: male));

        Assert.True(ex.IsBlocked);
        Assert.Equal(existing, Assert.Single(ex.Matches).Candidate.NameId);
        Assert.Equal(female, (await NameAsync(edited)).SexId);
    }

    [Fact]
    public async Task NoIndexEntry_AnEditThatChangesNothingMatched_IsNotChecked()
    {
        // A name whose index row is missing (a rebuild in progress) is compared with its own fields,
        // so a match it already had is not raised again by an unrelated edit.
        await CreateNameAsync("Carter", "Marcus", Dob);
        var edited = await CreateNameAsync("Carter", "Marcus", Dob);
        await RemoveFromIndexAsync(edited);

        await EditAsync(edited, "Carter", "Marcus", Dob, weight: 185);

        Assert.Equal(185, (await NameAsync(edited)).WeightLbs);
    }

    [Fact]
    public async Task NoIndexEntry_AddingASid_DoesNotRaiseAMatchTheNameAlreadyHad()
    {
        var sid = await RoleAsync(PicklistTypes.NameIdentifierType, "SID");
        await CreateNameAsync("Carter", "Marcus", Dob);
        var edited = await CreateNameAsync("Carter", "Marcus", Dob);
        await RemoveFromIndexAsync(edited);

        await Send(new SaveNameIdentifierCommand(edited, null, sid, "TX7777777", "TX"));

        await using var db = CreateDb();
        Assert.Single(await db.Names.Where(n => n.Id == edited).SelectMany(n => n.Identifiers).ToListAsync());
    }

    private async Task<Guid> CreatePersonAsync(string last, string first, DateTime dob, Guid sexId, string dl, Guid dlState)
    {
        var recordNumber = (await CreateNamePastDuplicateCheckAsync(new CreateNameCommand(
            NameTypes.Person, last, first, null, sexId, null, dob, dl, dlState, null, null, null, null,
            null, null, null, null, null, false, null))).RecordNumber;
        await using var db = CreateDb();
        return await db.Names.Where(n => n.RecordNumber == recordNumber).Select(n => n.Id).SingleAsync();
    }

    private async Task RemoveFromIndexAsync(Guid nameId)
    {
        await using var db = CreateDb();
        await db.NameReadModels.Where(n => n.Id == nameId).ExecuteDeleteAsync();
    }

    private async Task<Name> NameAsync(Guid id)
    {
        await using var db = CreateDb();
        return await db.Names.AsNoTracking().SingleAsync(n => n.Id == id);
    }

    private async Task SetAsync(string key, string value)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, key, value));
        await db.SaveChangesAsync();
    }

    private async Task EditAsync(
        Guid nameId, string last, string first, DateTime dob,
        string? dl = null, Guid? dlState = null, string? fbi = null, string? ssn = null, int? weight = null,
        IReadOnlyList<Guid>? reviewed = null, string? reason = null, Guid? sex = null)
    {
        await Send(new AcquireNameLockCommand(nameId));
        await Send(Versioned(new UpdateNameDetailsCommand(
            nameId, NameTypes.Person, last, first, null, sex, null, dob, dl, dlState, null, weight, null, null,
            null, null, fbi, null, ssn, false, null,
            ReviewedMatchNameIds: reviewed, NotDuplicateReason: reason)));
    }
}
