using Authority.Records.Testing;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.SoftDeleteName;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// The duplicate check on create (issue #128): an entry that matches an existing name strongly
/// is not saved until the user has seen the match. The same licence number and state with the
/// same name blocks (by default); the same name and date of birth, or the same SSN, asks the
/// user to confirm a different person, and the confirmation is audited.
/// </summary>
public sealed class NameCreateDuplicateFlowTests : MasterIndexHarness
{
    private static readonly DateTime Dob = new(1994, 3, 12);
    private static readonly Guid Texas = Guid.NewGuid();

    private static CreateNameCommand Person(
        string last, string? first, DateTime? dob = null, string? dl = null, Guid? dlState = null,
        string? ssn = null, Guid? sex = null, string nameType = NameTypes.Person,
        IReadOnlyList<Guid>? reviewed = null, string? reason = null, bool unidentified = false) =>
        new(nameType, last, first, null, sex, null, dob, dl, dlState, null, null, null, null,
            null, null, null, null, ssn, false, null, IsUnidentified: unidentified,
            ReviewedMatchNameIds: reviewed, NotDuplicateReason: reason);

    private async Task<int> NameCountAsync()
    {
        await using var db = CreateDb();
        return await db.Names.CountAsync();
    }

    private async Task SetAsync(string key, string value)
    {
        await using var db = CreateDb();
        db.AgencyConfigurations.Add(new AgencyConfiguration(JurisdictionId, AgencyA, key, value));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task SameNameDobAndLicence_AsTheIssueReports_IsBlocked_AndOffersTheExistingRecord()
    {
        var existing = await Send(Person("Carter", "Marcus", Dob, "41872256", Texas));

        var refused = await Assert.ThrowsAsync<PossibleDuplicateNameException>(
            () => Send(Person("Carter", "Marcus", Dob, "41872256", Texas)));

        Assert.True(refused.IsBlocked);
        var match = Assert.Single(refused.Matches);
        Assert.Equal(NameCreateMatchAction.Block, match.Action);
        Assert.Equal(existing.RecordNumber, match.Candidate.RecordNumber);
        Assert.Contains(match.Candidate.Evidence, e => e.Code == "DL_NUMBER_STATE");
        Assert.Contains(existing.RecordNumber.ToString(), refused.Message);
        Assert.DoesNotContain("41872256", refused.Message);
        Assert.Equal(1, await NameCountAsync());

        // The check showed the caller the existing person, so the refused create's audit row names them (roadmap 1.4).
        await using (var audit = CreateDb())
        {
            var row = await audit.AuditLogReadModels.Include(a => a.Subjects)
                .SingleAsync(a => a.RequestName == nameof(CreateNameCommand) && a.Category == AuditCategories.Command);
            Assert.Equal(AuditOutcomes.Rejected, row.Outcome);
            var named = row.Subjects.Select(x => x.RecordId).Append(row.AggregateId == Guid.Empty ? null : row.AggregateId);
            Assert.Contains(match.Candidate.NameId, named);
            Assert.DoesNotContain("41872256", row.Payload);
        }

        // A block is not something a confirmation or reason gets past.
        await Assert.ThrowsAsync<PossibleDuplicateNameException>(() => Send(Person(
            "Carter", "Marcus", Dob, "4187-2256", Texas, reviewed: [match.Candidate.NameId], reason: "I am sure")));
        Assert.Equal(1, await NameCountAsync());
    }

    [Fact]
    public async Task SameNameAndDob_WithoutALicenceState_AsksForConfirmation_ThenCreates_AndAudits()
    {
        var existing = await Send(Person("Carter", "Marcus", Dob, "41872256", Texas));

        // The licence number entered without its state: name and date of birth still match.
        var refused = await Assert.ThrowsAsync<PossibleDuplicateNameException>(
            () => Send(Person("Carter", "Marcus", Dob, "41872256")));
        Assert.False(refused.IsBlocked);
        Assert.False(refused.ReasonRequired);
        var match = Assert.Single(refused.Matches);
        Assert.Equal(NameCreateMatchAction.Confirm, match.Action);
        Assert.Equal(1, await NameCountAsync());

        var created = await Send(Person("Carter", "Marcus", Dob, "41872256", reviewed: [match.Candidate.NameId]));
        Assert.False(created.LinkedToExisting);
        Assert.NotEqual(existing.RecordNumber, created.RecordNumber);
        Assert.Equal(2, await NameCountAsync());

        await using var db = CreateDb();
        var newId = await db.Names.Where(n => n.RecordNumber == created.RecordNumber).Select(n => n.Id).SingleAsync();
        var audit = await db.AuditLogReadModels.SingleAsync(a => a.EventType == NameDuplicateOverrideAudit.EventType);
        Assert.Equal((newId, UserA, AgencyA), (audit.AggregateId, audit.UserId, audit.AgencyId));
        Assert.Contains(match.Candidate.NameId.ToString(), audit.Payload);
        Assert.Contains("NAME_DOB", audit.Payload);
        Assert.DoesNotContain("41872256", audit.Payload);
    }

    [Fact]
    public async Task SameNameAndDob_OnTheQuickCreate_IsStopped_UntilConfirmed()
    {
        await Send(Person("Brooks", "Hannah", new DateTime(2001, 5, 30)));

        var refused = await Assert.ThrowsAsync<PossibleDuplicateNameException>(
            () => Send(Person("Brooks", "Hannah", new DateTime(2001, 5, 30))));
        Assert.Equal(1, await NameCountAsync());

        await Send(Person("Brooks", "Hannah", new DateTime(2001, 5, 30),
            reviewed: refused.Matches.Select(m => m.Candidate.NameId).ToList(), reason: "Twin sister"));
        Assert.Equal(2, await NameCountAsync());

        await using var db = CreateDb();
        Assert.Contains("Twin sister", (await db.AuditLogReadModels.SingleAsync(a => a.EventType == NameDuplicateOverrideAudit.EventType)).Payload);
    }

    [Fact]
    public async Task AConfirmation_CoversOnlyTheMatchesReviewed()
    {
        var first = await Send(Person("Brooks", "Hannah", Dob));
        var firstId = await IdOfAsync(first.RecordNumber);
        await Send(Person("Brooks", "Hannah", Dob, reviewed: [firstId]));

        // A third entry reviewed against the first only: the second, entered since, is shown first.
        var refused = await Assert.ThrowsAsync<PossibleDuplicateNameException>(
            () => Send(Person("Brooks", "Hannah", Dob, reviewed: [firstId])));
        Assert.Equal(2, refused.Matches.Count);
        Assert.Equal(2, await NameCountAsync());
    }

    [Fact]
    public async Task WeakerMatches_AndDifferentPeople_AreCreatedWithoutAsking()
    {
        await Send(Person("Carter", "Marcus", Dob, "41872256", Texas));

        await Send(Person("Karter", "Marcus", Dob));                    // sound-alike: moderate
        await Send(Person("Carter", "Marcus", new DateTime(1971, 8, 2))); // a different date of birth
        await Send(Person("Carter", "Marcus"));                          // no date of birth to compare
        await Send(Person("Carter", null, nameType: NameTypes.Business)); // a business
        await Send(Person("Okafor", "Chidi", Dob, "41872256", Guid.NewGuid())); // same number, another state

        Assert.Equal(6, await NameCountAsync());
    }

    [Fact]
    public async Task ALicenceMatch_WithAConflictOrAnotherName_IsNotBlocked_ButNeedsAReason()
    {
        await Send(Person("Carter", "Marcus", Dob, "41872256", Texas));

        // Same licence, a different date of birth: a keying error is as likely as a duplicate.
        var conflict = await Assert.ThrowsAsync<PossibleDuplicateNameException>(
            () => Send(Person("Carter", "Marcus", new DateTime(1971, 8, 2), "41872256", Texas)));
        Assert.False(conflict.IsBlocked);
        Assert.True(conflict.ReasonRequired);

        // Same licence, a different name.
        var otherName = await Assert.ThrowsAsync<PossibleDuplicateNameException>(
            () => Send(Person("Okafor", "Chidi", null, "41872256", Texas)));
        Assert.False(otherName.IsBlocked);
        Assert.True(otherName.ReasonRequired);

        var ids = otherName.Matches.Select(m => m.Candidate.NameId).ToList();
        var noReason = await Assert.ThrowsAsync<PossibleDuplicateNameException>(
            () => Send(Person("Okafor", "Chidi", null, "41872256", Texas, reviewed: ids)));
        Assert.True(noReason.ReasonMissing);

        await Send(Person("Okafor", "Chidi", null, "41872256", Texas, reviewed: ids, reason: "Licence number misread on the existing record"));
        Assert.Equal(2, await NameCountAsync());
    }

    [Fact]
    public async Task SameSsn_IsNeverABlock_ButNeedsAReason()
    {
        await Send(Person("Carter", "Marcus", Dob, ssn: "212-55-1234"));

        var refused = await Assert.ThrowsAsync<PossibleDuplicateNameException>(
            () => Send(Person("Carter", "Marcus", Dob, ssn: "212551234")));
        Assert.False(refused.IsBlocked);
        Assert.True(refused.ReasonRequired);
        IdentifierLeakAssert.NotInText(refused.Message, IdentifierLeakAssert.SsnFragments("212-55-1234"));

        await Send(Person("Carter", "Marcus", Dob, ssn: "212551234",
            reviewed: refused.Matches.Select(m => m.Candidate.NameId).ToList(), reason: "Identity theft victim's number"));
        Assert.Equal(2, await NameCountAsync());

        await using var db = CreateDb();
        var payload = (await db.AuditLogReadModels.SingleAsync(a => a.EventType == NameDuplicateOverrideAudit.EventType)).Payload;
        IdentifierLeakAssert.NotInJson(payload, IdentifierLeakAssert.SsnFragments("212-55-1234"));
    }

    [Fact]
    public async Task AgencySetting_RequireReason_LetsALicenceMatchThroughWithAReason()
    {
        await Send(Person("Carter", "Marcus", Dob, "41872256", Texas));
        await SetAsync(ConfigurationKeys.NameDuplicateIdentifierMatch, NameDuplicateIdentifierModes.RequireReason);

        var refused = await Assert.ThrowsAsync<PossibleDuplicateNameException>(
            () => Send(Person("Carter", "Marcus", Dob, "41872256", Texas)));
        Assert.False(refused.IsBlocked);
        Assert.Equal(NameCreateMatchAction.ConfirmWithReason, Assert.Single(refused.Matches).Action);

        await Send(Person("Carter", "Marcus", Dob, "41872256", Texas,
            reviewed: [refused.Matches[0].Candidate.NameId], reason: "Reissued licence number"));
        Assert.Equal(2, await NameCountAsync());

        // The setting is the acting agency's: another agency in the jurisdiction still blocks.
        ActAs(UserB, AgencyB);
        var other = await Assert.ThrowsAsync<PossibleDuplicateNameException>(
            () => Send(Person("Carter", "Marcus", Dob, "41872256", Texas)));
        Assert.True(other.IsBlocked);
    }

    [Fact]
    public async Task AgencySetting_RequireReason_ForStrongMatches_AsksForAReason()
    {
        await Send(Person("Brooks", "Hannah", Dob));
        await SetAsync(ConfigurationKeys.NameDuplicateStrongMatch, NameDuplicateStrongMatchModes.RequireReason);

        var refused = await Assert.ThrowsAsync<PossibleDuplicateNameException>(() => Send(Person("Brooks", "Hannah", Dob)));
        Assert.True(refused.ReasonRequired);

        var ids = refused.Matches.Select(m => m.Candidate.NameId).ToList();
        Assert.True((await Assert.ThrowsAsync<PossibleDuplicateNameException>(
            () => Send(Person("Brooks", "Hannah", Dob, reviewed: ids, reason: "  ")))).ReasonMissing);

        await Send(Person("Brooks", "Hannah", Dob, reviewed: ids, reason: "Different middle name and address"));
        Assert.Equal(2, await NameCountAsync());
    }

    [Fact]
    public async Task ADeletedRecord_DoesNotStopTheCreate_NorDoesAnUnidentifiedPlaceholder()
    {
        var deleted = await Send(Person("Carter", "Marcus", Dob, "41872256", Texas));
        await Send(new SoftDeleteNameCommand(await IdOfAsync(deleted.RecordNumber)));
        await Send(Person("Doe", "John", Dob, unidentified: true));

        await Send(Person("Carter", "Marcus", Dob, "41872256", Texas));
        await Send(Person("Doe", "John", Dob, unidentified: true));

        Assert.Equal(3, await NameCountAsync());
    }

    [Fact]
    public async Task TheMatchAcrossAgencies_InOneJurisdiction_IsFound()
    {
        await Send(Person("Carter", "Marcus", Dob, "41872256", Texas));

        ActAs(UserB, AgencyB);
        var refused = await Assert.ThrowsAsync<PossibleDuplicateNameException>(
            () => Send(Person("Carter", "Marcus", Dob, "41872256", Texas)));
        Assert.True(refused.IsBlocked);
    }

    private async Task<Guid> IdOfAsync(long recordNumber)
    {
        await using var db = CreateDb();
        return await db.Names.Where(n => n.RecordNumber == recordNumber).Select(n => n.Id).SingleAsync();
    }
}
