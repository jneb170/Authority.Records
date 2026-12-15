using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.Commands.RecordNameDescriptors;
using Modules.Records.Application.Names.Commands.RemoveNameProfileItem;
using Modules.Records.Application.Names.Commands.SaveNameAdditionalDateOfBirth;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Commands.SaveNameEmail;
using Modules.Records.Application.Names.Commands.SaveNameEmployer;
using Modules.Records.Application.Names.Commands.SaveNameIdentifier;
using Modules.Records.Application.Names.Commands.SaveNameScarMarkTattoo;
using Modules.Records.Application.Names.Commands.SoftDeleteName;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Application.Names.Queries.GetNameProfile;
using Modules.Records.Application.Picklists.Commands.CreatePicklistItem;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;

namespace Infrastructure.IntegrationTests.MasterIndices;

/// <summary>
/// Master name index detail (phase 2a of Documents/master-indices-plan.md) against SQLite with
/// the real pipeline: repeating detail rows, dated descriptors, the new name fields, the read
/// model and its rebuild, and what reaches the outbox and audit log.
/// </summary>
public sealed class NameProfileFlowTests : MasterIndexHarness
{
    [Fact]
    public async Task EveryKindOfDetail_IsSaved_AndReturnedWithLabels()
    {
        var nameId = await CreateNameAsync("Reyes", "Anthony", new DateTime(1998, 12, 4));
        var employerId = await CreateNameAsync("Acme Plumbing", null, nameType: NameTypes.Business);
        var locationId = await CreateLocationAsync("Elm St", "Plano");
        var moniker = await RoleAsync(PicklistTypes.AliasType, "Moniker");
        var sid = await RoleAsync(PicklistTypes.NameIdentifierType, "SID");
        var home = await RoleAsync(PicklistTypes.NameAddressType, "Home");
        var tattoo = await Send(new CreatePicklistItemCommand(PicklistTypes.ScarMarkTattooType, "TAT", "Tattoo", 1));

        await Send(new SaveNameAliasCommand(nameId, null, moniker, "Reyes", "Tony", null));
        await Send(new SaveNameAdditionalDateOfBirthCommand(nameId, null, new DateTime(1998, 4, 12)));
        await Send(new SaveNameIdentifierCommand(nameId, null, sid, "TX12345678", "TX"));
        await Send(new SaveNameScarMarkTattooCommand(nameId, null, tattoo, null, "Eagle with banner reading MOM"));
        await Send(new SaveNameAddressCommand(nameId, null, locationId, home, new DateTime(2020, 1, 1), null));
        await Send(new SaveNameEmailCommand(nameId, null, "tony@example.test"));
        await Send(new SaveNameEmployerCommand(nameId, null, "Acme Plumbing", employerId, "Apprentice", new DateTime(2021, 3, 1), null));

        var profile = await Send(new GetNameProfileQuery(nameId));

        Assert.NotNull(profile);
        var alias = Assert.Single(profile!.Aliases);
        Assert.Equal(("Tony", "Nickname or Moniker"), (alias.FirstName, alias.AliasTypeLabel));
        Assert.Equal(new DateTime(1998, 4, 12), Assert.Single(profile.AdditionalDatesOfBirth).DateOfBirth);
        var identifier = Assert.Single(profile.Identifiers);
        Assert.Equal(("SID", "TX12345678", "TX"), (identifier.IdentifierTypeCode, identifier.Value, identifier.IssuingAuthority));
        Assert.Equal("Tattoo", Assert.Single(profile.ScarsMarksTattoos).TypeLabel);
        var address = Assert.Single(profile.Addresses);
        Assert.Equal("Home", address.AddressTypeLabel);
        Assert.Contains("Elm St", address.AddressText);
        Assert.NotNull(address.LocationRecordNumber);
        Assert.Equal("tony@example.test", Assert.Single(profile.Emails).Address);
        var employer = Assert.Single(profile.Employers);
        Assert.Equal(employerId, employer.EmployerNameId);
        Assert.NotNull(employer.EmployerRecordNumber);
        Assert.Equal(UserA, alias.Provenance.RecordedByUserId);
    }

    [Fact]
    public async Task SavingWithAnItemId_CorrectsTheRow_AndSavingTheSameValueAgainDoesNotDuplicate()
    {
        var nameId = await CreateNameAsync("Reyes", "Anthony");

        var id = await Send(new SaveNameAliasCommand(nameId, null, null, "Reyez", "Anthony", null));
        Assert.Equal(id, await Send(new SaveNameAliasCommand(nameId, null, null, "REYEZ", "anthony", null)));

        Assert.Equal(id, await Send(new SaveNameAliasCommand(nameId, id, null, "Reyes-Diaz", "Anthony", null)));

        var alias = Assert.Single((await Send(new GetNameProfileQuery(nameId)))!.Aliases);
        Assert.Equal("Reyes-Diaz", alias.LastOrBusinessName);
    }

    [Fact]
    public async Task Removing_HidesTheRow_ButKeepsItWithWhoRemovedIt()
    {
        var nameId = await CreateNameAsync("Reyes", "Anthony");
        var emailId = await Send(new SaveNameEmailCommand(nameId, null, "tony@example.test"));

        await Send(new RemoveNameProfileItemCommand(nameId, NameProfileItemKinds.Email, emailId));

        Assert.Empty((await Send(new GetNameProfileQuery(nameId)))!.Emails);
        await using var db = CreateDb();
        var row = await db.Names.Where(n => n.Id == nameId).SelectMany(n => n.Emails).SingleAsync();
        Assert.Equal(UserA, row.RemovedByUserId);
        Assert.NotNull(row.RemovedAtUtc);
    }

    [Fact]
    public async Task SocialSecurityNumber_IsRefusedAsAnIdentifier()
    {
        var nameId = await CreateNameAsync("Reyes", "Anthony");
        var soc = await RoleAsync(PicklistTypes.NameIdentifierType, "SOC");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new SaveNameIdentifierCommand(nameId, null, soc, "123456789", null)));
        Assert.Contains("SSN field", ex.Message);

        // An agency's own type for it, by code or by label.
        var ssn = await Send(new CreatePicklistItemCommand(PicklistTypes.NameIdentifierType, "SSN", "SSN", 90));
        var other = await Send(new CreatePicklistItemCommand(PicklistTypes.NameIdentifierType, "XSS", "Social security no.", 91));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new SaveNameIdentifierCommand(nameId, null, ssn, "123456789", null)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new SaveNameIdentifierCommand(nameId, null, other, "123456789", null)));

        // Written as an SSN, under any type.
        var oa = await RoleAsync(PicklistTypes.NameIdentifierType, "OA");
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new SaveNameIdentifierCommand(nameId, null, oa, "123-45-6789", null)));

        await using var db = CreateDb();
        Assert.False(await db.Names.Where(n => n.Id == nameId).SelectMany(n => n.Identifiers).AnyAsync());
    }

    [Fact]
    public async Task PicklistValues_MustBeOfTheRightTypeAndFromTheUsersAgency()
    {
        var nameId = await CreateNameAsync("Reyes", "Anthony");
        var wrongType = await RoleAsync(PicklistTypes.NameAddressType, "Home");
        ActAs(UserB, AgencyB);
        var otherAgency = await RoleAsync(PicklistTypes.AliasType, "Alias");
        ActAs(UserA, AgencyA);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new SaveNameAliasCommand(nameId, null, wrongType, "Reyez", null, null)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new SaveNameAliasCommand(nameId, null, otherAgency, "Reyez", null, null)));
    }

    [Fact]
    public async Task AnyAgencyInTheJurisdiction_CanAddDetail_ToTheSharedIndex()
    {
        var nameId = await CreateNameAsync("Reyes", "Anthony");

        ActAs(UserB, AgencyB);
        await Send(new SaveNameEmailCommand(nameId, null, "tony@example.test"));

        ActAs(UserA, AgencyA);
        var email = Assert.Single((await Send(new GetNameProfileQuery(nameId)))!.Emails);
        Assert.Equal(UserB, email.Provenance.RecordedByUserId);
    }

    [Fact]
    public async Task Employer_MustBeABusiness()
    {
        var nameId = await CreateNameAsync("Reyes", "Anthony");
        var person = await CreateNameAsync("Smith", "Jane");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new SaveNameEmployerCommand(nameId, null, "Jane Smith", person, null, null, null)));
    }

    [Fact]
    public async Task DeletedName_HasNoProfile_AndRefusesDetail()
    {
        var nameId = await CreateNameAsync("Reyes", "Anthony");
        await Send(new SoftDeleteNameCommand(nameId));

        Assert.Null(await Send(new GetNameProfileQuery(nameId)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new SaveNameEmailCommand(nameId, null, "tony@example.test")));
    }

    [Fact]
    public async Task Detail_IsRefused_WhileAnotherUserHoldsTheLock()
    {
        var nameId = await CreateNameAsync("Reyes", "Anthony");
        ActAs(UserB, AgencyA);
        await Send(new AcquireNameLockCommand(nameId));
        ActAs(UserA, AgencyA);

        await Assert.ThrowsAnyAsync<Exception>(() => Send(new SaveNameEmailCommand(nameId, null, "tony@example.test")));
    }

    [Fact]
    public async Task SourceReport_ShowsItsNumberToItsOwnAgencyOnly()
    {
        var nameId = await CreateNameAsync("Reyes", "Anthony");
        var incidentId = await CreateIncidentAsync(number: "26-424242");
        await Send(new SaveNameAliasCommand(nameId, null, null, "Reyez", null, null,
            InvolvementOwnerTypes.Incident, incidentId));

        var own = Assert.Single((await Send(new GetNameProfileQuery(nameId)))!.Aliases).Provenance;
        Assert.Equal(("26-424242", incidentId), (own.SourceNumber, own.SourceOwnerId));

        ActAs(UserB, AgencyB);
        var other = Assert.Single((await Send(new GetNameProfileQuery(nameId)))!.Aliases).Provenance;
        Assert.Equal(InvolvementOwnerTypes.Incident, other.SourceOwnerType);
        Assert.Null(other.SourceNumber);
        Assert.Null(other.SourceOwnerId);

        // Another agency's report cannot be named as a source at all.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new SaveNameEmailCommand(nameId, null, "b@example.test", InvolvementOwnerTypes.Incident, incidentId)));
    }

    [Fact]
    public async Task ChangingDescriptors_KeepsDatedHistory_AndTheReadModelFollowsTheCurrentDescription()
    {
        var brown = await RoleAsync(PicklistTypes.HairColor, "BRO");
        var gray = await RoleAsync(PicklistTypes.HairColor, "GRY");
        var nameId = await CreateNameAsync("Reyes", "Anthony");
        await UpdateAsync(nameId, height: 69, hair: brown);
        await UpdateAsync(nameId, height: 69, hair: gray);

        var incidentId = await CreateIncidentAsync();
        var backdated = await Send(new RecordNameDescriptorsCommand(nameId, DateTime.UtcNow.Date.AddYears(-2),
            null, 160, null, null, null, InvolvementOwnerTypes.Incident, incidentId));
        Assert.NotNull(backdated);

        var history = (await Send(new GetNameProfileQuery(nameId)))!.DescriptorHistory;
        Assert.Equal(3, history.Count);
        Assert.True(history[0].IsCurrent);
        Assert.Equal("Gray or partially gray", history[0].HairColorLabel);
        Assert.Equal("Brown", history[1].HairColorLabel);
        Assert.Equal((160, backdated), (history[2].WeightLbs, (Guid?)history[2].Id));
        Assert.NotNull(history[2].Provenance.SourceNumber);

        // The backdated description did not replace the current one.
        var dto = await Send(new GetNameByIdQuery(nameId));
        Assert.Equal((gray, (int?)null, (int?)69), (dto!.HairColorId, dto.WeightLbs, dto.HeightInches));

        var current = await Send(new RecordNameDescriptorsCommand(nameId, DateTime.UtcNow.Date, null, 180, null, null, null));
        Assert.NotNull(current);
        dto = await Send(new GetNameByIdQuery(nameId));
        Assert.Equal((gray, (int?)180), (dto!.HairColorId, dto.WeightLbs));

        // Recording what is already in effect changes nothing.
        Assert.Null(await Send(new RecordNameDescriptorsCommand(nameId, DateTime.UtcNow.Date, null, 180, null, null, null)));
    }

    [Fact]
    public async Task NewNameFields_ReachTheReadModel_AndSurviveARebuild()
    {
        var ethnicity = await RoleAsync(PicklistTypes.Ethnicity, "H");
        var skin = await RoleAsync(PicklistTypes.SkinTone, "MED");
        var nameId = await CreateNameAsync("Doe", "John");
        await Send(Versioned(new UpdateNameDetailsCommand(nameId, NameTypes.Person, "Doe", "John", null,
            null, null, null, null, null, 70, null, null, null, null, null, null, null, null, false, null,
            EthnicityId: ethnicity, SkinToneId: skin, IsUnidentified: true,
            FingerprintClassification: "poaa12pm", ModusOperandi: "Enters through rear windows")));

        void AssertFields(Modules.Records.Application.DTOs.NameDto? dto)
        {
            Assert.NotNull(dto);
            Assert.Equal(ethnicity, dto!.EthnicityId);
            Assert.Equal(skin, dto.SkinToneId);
            Assert.True(dto.IsUnidentified);
            Assert.Equal("POAA12PM", dto.FingerprintClassification);
            Assert.Equal("Enters through rear windows", dto.ModusOperandi);
            Assert.Equal(70, dto.HeightInches);
        }

        AssertFields(await Send(new GetNameByIdQuery(nameId)));

        await Send(new RebuildReadModelsCommand());
        AssertFields(await Send(new GetNameByIdQuery(nameId)));
    }

    [Fact]
    public async Task ReplayingADescriptorEvent_IsHarmless()
    {
        var nameId = await CreateNameAsync("Reyes", "Anthony");
        await UpdateAsync(nameId, height: 70, hair: null);
        var entryId = await Send(new RecordNameDescriptorsCommand(nameId, DateTime.UtcNow.Date.AddYears(-1), 66, null, null, null, null));

        await Publish(new NameDescriptorsRecordedDomainEvent(nameId, entryId!.Value, DateTime.UtcNow.Date.AddYears(-1),
            BecameCurrent: true, null, null, UserA));

        Assert.Equal(70, (await Send(new GetNameByIdQuery(nameId)))!.HeightInches);
    }

    [Fact]
    public async Task DetailEvents_CarryNoValues_IntoTheOutboxOrAuditLog()
    {
        var nameId = await CreateNameAsync("Reyes", "Anthony");
        var passport = await RoleAsync(PicklistTypes.NameIdentifierType, "PP");
        await Send(new SaveNameIdentifierCommand(nameId, null, passport, "X98765432", "US"));
        await Send(new SaveNameEmailCommand(nameId, null, "tony@example.test"));
        await Send(Versioned(new UpdateNameDetailsCommand(nameId, NameTypes.Person, "Reyes", "Anthony", null,
            null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null,
            ModusOperandi: "Poses as a utility worker")));

        await using var db = CreateDb();
        var outbox = await db.OutboxMessages.Where(o => o.AggregateId == nameId).Select(o => o.Content).ToListAsync();
        var audit = await db.AuditLogReadModels.Where(a => a.AggregateId == nameId).ToListAsync();

        foreach (var secret in new[] { "X98765432", "tony@example.test", "utility worker" })
        {
            Assert.DoesNotContain(outbox, c => c.Contains(secret));
            Assert.DoesNotContain(audit, a => a.Payload.Contains(secret) || a.Message.Contains(secret));
        }

        Assert.Contains(audit, a => a.Message == "Name identifier added." && a.RecordType == "Name");
        Assert.Contains(audit, a => a.Message == "Name email address added.");
    }

    [Fact]
    public async Task UpdatingDetails_ChecksTheDetailRows_ItDidNotUsedToLoad()
    {
        var nameId = await CreateNameAsync("Reyes", "Anthony", new DateTime(1998, 12, 4));
        await Send(new SaveNameAdditionalDateOfBirthCommand(nameId, null, new DateTime(1998, 4, 12)));
        await Send(new SaveNameScarMarkTattooCommand(nameId, null, null, null, "Scar, left forearm"));

        var dob = await Assert.ThrowsAsync<Modules.Records.Domain.Common.Exceptions.DomainException>(() =>
            Send(Versioned(new UpdateNameDetailsCommand(nameId, NameTypes.Person, "Reyes", "Anthony", null,
                null, null, new DateTime(1998, 4, 12), null, null, null, null, null, null, null, null, null, null, null, false, null))));
        Assert.Equal("name.dob.additional", dob.Code);

        var type = await Assert.ThrowsAsync<Modules.Records.Domain.Common.Exceptions.DomainException>(() =>
            Send(Versioned(new UpdateNameDetailsCommand(nameId, NameTypes.Business, "Reyes", null, null,
                null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null))));
        Assert.Equal("name.type.person-detail", type.Code);
    }

    private Task UpdateAsync(Guid nameId, int? height, Guid? hair) =>
        Send(Versioned(new UpdateNameDetailsCommand(nameId, NameTypes.Person, "Reyes", "Anthony", null,
            null, null, null, null, null, height, null, hair, null, null, null, null, null, null, false, null)));
}
