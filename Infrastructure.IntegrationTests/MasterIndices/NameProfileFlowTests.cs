using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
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
using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Application.Names.Queries.GetNameProfile;
using Modules.Records.Application.Names.Queries.GetNamesPage;
using Modules.Records.Application.Names.Queries.SearchNames;
using Modules.Records.Application.Picklists.Commands.CreatePicklistItem;
using Modules.Records.Application.Picklists.Commands.DeactivatePicklistItem;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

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
        Assert.Equal((null, (int?)null), (history[2].HairColorLabel, history[2].HeightInches));
        Assert.NotNull(history[2].Provenance.SourceNumber);

        // Nothing newer is known of the weight, so the name shows it, and nothing else of it changed.
        var dto = await Send(new GetNameByIdQuery(nameId));
        Assert.Equal((gray, (int?)160, (int?)69), (dto!.HairColorId, dto.WeightLbs, dto.HeightInches));
        Assert.Equal((160, 69), (history[0].WeightLbs, history[0].HeightInches));

        // A height from before the one there is takes its place in the list, and does not replace it.
        Assert.NotNull(await Send(new RecordNameDescriptorsCommand(nameId, DateTime.UtcNow.Date.AddYears(-3), 66, null, null, null, null)));
        Assert.Equal(69, (await Send(new GetNameByIdQuery(nameId)))!.HeightInches);

        var current = await Send(new RecordNameDescriptorsCommand(nameId, AgencyToday, null, 180, null, null, null));
        Assert.NotNull(current);
        dto = await Send(new GetNameByIdQuery(nameId));
        Assert.Equal((gray, (int?)180), (dto!.HairColorId, dto.WeightLbs));

        // Recording what is already in effect changes nothing.
        Assert.Null(await Send(new RecordNameDescriptorsCommand(nameId, AgencyToday, null, 180, null, null, null)));
    }

    /// <summary>
    /// The current row says what the record shows everybody, also to a reader who may not know of the report that said it last (roadmap 1.29, D15). Where no row they may
    /// read says that, the newest of those is the current one, and nothing tells that something was left out.
    /// </summary>
    [Theory]
    [InlineData(170, "-10: 190, -20 current: 170")]
    [InlineData(200, "-10 current: 190, -20: 170")]
    public async Task WhereAReportIsClosedToTheReader_TheCurrentRowIsOneTheyMayRead(int closedSays, string told)
    {
        var nameId = await CreateNameAsync("Reyes", "Anthony");
        var (late, closed) = (await CreateIncidentAsync(), await CreateIncidentAsync());
        await Send(new RecordNameDescriptorsCommand(nameId, AgencyToday.AddDays(-20), null, 170, null, null, null));
        await Send(new RecordNameDescriptorsCommand(nameId, AgencyToday.AddDays(-5), null, closedSays, null, null, null, InvolvementOwnerTypes.Incident, closed));
        await Send(new RecordNameDescriptorsCommand(nameId, AgencyToday.AddDays(-10), null, 190, null, null, null, InvolvementOwnerTypes.Incident, late));
        Assert.Equal($"-5 current: {closedSays}, -10: 190, -20: 170", await WeightsAsync());

        await using (var db = CreateDb())
        {
            db.Set<RestrictedRecord>().Add(new RestrictedRecord(closed, JurisdictionId, AgencyA, RestrictableRecordTypes.Incident, RecordRestrictions.Sensitive, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(Permissions.All.Except([Permissions.RestrictedSealed, Permissions.RestrictedSensitive]).ToHashSet());
        Assert.Equal(closedSays, (await Send(new GetNameByIdQuery(nameId)))!.WeightLbs);
        Assert.Equal(told, await WeightsAsync());

        async Task<string> WeightsAsync() => string.Join(", ", (await Send(new GetNameProfileQuery(nameId)))!.DescriptorHistory
            .Select(d => $"{(d.EffectiveDate - AgencyToday).Days}{(d.IsCurrent ? " current" : "")}: {d.WeightLbs}"));
    }

    /// <summary>A report that gives only a weight says nothing of the hair, which keeps the day it was last said on (roadmap 1.29).</summary>
    [Fact]
    public async Task EachValueKeepsItsOwnDayAndReport()
    {
        var brown = await RoleAsync(PicklistTypes.HairColor, "BRO");
        var nameId = await CreateNameAsync("Reyes", "Anthony");
        var (first, second) = (await CreateIncidentAsync(), await CreateIncidentAsync());
        var (then, later) = (AgencyToday.AddDays(-20), AgencyToday.AddDays(-5));
        await Send(new RecordNameDescriptorsCommand(nameId, then, null, 170, brown, null, null, InvolvementOwnerTypes.Incident, first));
        await Send(new RecordNameDescriptorsCommand(nameId, later, null, 190, null, null, null, InvolvementOwnerTypes.Incident, second));

        await using (var db = CreateDb())
            Assert.Equal(
                [("hair", brown.ToString("D"), then, first, "Filled"), ("weight", "170", then, first, "Filled"), ("weight", "190", later, second, "Changed")],
                (await db.IndexFacts.AsNoTracking().Where(f => f.SubjectId == nameId).ToListAsync())
                    .Select(f => (f.Field, f.Value!, f.EarliestOn!.Value.ToDateTime(default), f.SourceOwnerId!.Value, f.Kind)).Order());

        // The same color from the second report is kept as that report's, and the list says nothing new.
        await Send(new RecordNameDescriptorsCommand(nameId, later, null, null, brown, null, null, InvolvementOwnerTypes.Incident, second));
        await using (var db = CreateDb())
        {
            var again = await db.IndexFacts.AsNoTracking().SingleAsync(f => f.Field == "hair" && f.SourceOwnerId == second);
            Assert.Equal((IndexFactKinds.SeenAgain, IndexFactOrigins.Report, IndexFactDateBases.Seen), (again.Kind, again.Origin, again.DateBasis));
            Assert.Empty(await db.Names.SelectMany(n => n.DescriptorHistory).ToListAsync());
        }
        Assert.Null(await Send(new RecordNameDescriptorsCommand(nameId, later, null, null, brown, null, null, InvolvementOwnerTypes.Incident, second)));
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

    // Roadmap 1.13 PR 3a: names over time (D6), the identifier rule (D8) and the identifier search.

    [Fact]
    public async Task AliasDates_AreKept_ByASaveThatSendsNone_AndShownOnTheProfile()
    {
        var id = await CreateNameAsync("Walgreens", null, nameType: NameTypes.Business);
        var legal = await RoleAsync(PicklistTypes.AliasType, AliasTypes.LegalName);
        var alias = await Send(new SaveNameAliasCommand(id, null, legal, "Walgreen Co.", null, null,
            Dates: new AliasDates(new DateTime(2001, 3, 1), new DateTime(2019, 12, 31))));

        // The classic panel's save knows no dates: the stored ones stay.
        await Send(new SaveNameAliasCommand(id, alias, legal, "Walgreen Company", null, null));
        var row = Assert.Single((await Send(new GetNameProfileQuery(id)))!.Aliases);
        Assert.Equal(("Walgreen Company", AliasTypes.LegalName, (DateTime?)new DateTime(2001, 3, 1), (DateTime?)new DateTime(2019, 12, 31)),
            (row.LastOrBusinessName, row.AliasTypeCode, row.FromDate, row.ToDate));

        // Dates sent replace both, so none clears them; an end before the start is refused.
        await Send(new SaveNameAliasCommand(id, alias, legal, "Walgreen Company", null, null, Dates: new AliasDates(null, null)));
        row = Assert.Single((await Send(new GetNameProfileQuery(id)))!.Aliases);
        Assert.Equal(((DateTime?)null, (DateTime?)null), (row.FromDate, row.ToDate));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new SaveNameAliasCommand(id, alias, legal,
            "Walgreen Company", null, null, Dates: new AliasDates(new DateTime(2020, 1, 1), new DateTime(2019, 1, 1)))));
    }

    [Fact]
    public async Task Renaming_AnOrganization_KeepsItsEarlierName_AsAPriorNameEndingOnTheDayGiven()
    {
        var id = await CreateNameAsync("Prairie Creek Bank", null, nameType: NameTypes.Business);
        var prior = await RoleAsync(PicklistTypes.AliasType, AliasTypes.PriorName);

        await Send(Versioned(Business(id, "Prairie Creek Community Bank") with { KeepPriorNameUntil = new DateOnly(2024, 6, 30) }));

        var profile = (await Send(new GetNameProfileQuery(id)))!;
        var alias = Assert.Single(profile.Aliases);
        Assert.Equal(("Prairie Creek Bank", AliasTypes.PriorName, (DateTime?)null, (DateTime?)new DateTime(2024, 6, 30)),
            (alias.LastOrBusinessName, alias.AliasTypeCode, alias.FromDate, alias.ToDate));
        Assert.Equal("Prairie Creek Community Bank", (await Send(new GetNameByIdQuery(id)))!.LastOrBusinessName);

        // Saved again with the same name, nothing more is kept; a person keeps no prior name this way.
        await Send(Versioned(Business(id, "Prairie Creek Community Bank") with { KeepPriorNameUntil = new DateOnly(2024, 6, 30) }));
        Assert.Single((await Send(new GetNameProfileQuery(id)))!.Aliases);
        var person = await CreateNameAsync("Reyes", "Anthony");
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(Versioned(new UpdateNameDetailsCommand(person,
            NameTypes.Person, "Reyes-Diaz", "Anthony", null, null, null, null, null, null, null, null, null, null, null, null, null,
            null, null, false, null, KeepPriorNameUntil: new DateOnly(2024, 6, 30)))));

        // With the agency's prior name type switched off, the rename is refused rather than the name lost.
        await Send(new DeactivatePicklistItemCommand(prior));
        var error = await Assert.ThrowsAsync<DomainException>(() => Send(Versioned(
            Business(id, "Prairie Creek Bank & Trust") with { KeepPriorNameUntil = new DateOnly(2025, 1, 31) })));
        Assert.Equal("name.prior-name.type", error.Code);
        Assert.Equal("Prairie Creek Community Bank", (await Send(new GetNameByIdQuery(id)))!.LastOrBusinessName);
    }

    [Fact]
    public async Task IdentifierTypes_MustFitTheName_OnAddAndChange_AndAnAgencysOwnTypeFitsEither()
    {
        var organization = await CreateNameAsync("Prairie Creek Community Bank", null, nameType: NameTypes.Business);
        var person = await CreateNameAsync("Reyes", "Anthony");
        var fein = await RoleAsync(PicklistTypes.NameIdentifierType, OrganizationIdentifierTypes.Fein);
        var sid = await RoleAsync(PicklistTypes.NameIdentifierType, "SID");
        var own = await Send(new CreatePicklistItemCommand(PicklistTypes.NameIdentifierType, "MEMBER", "Membership number", 90));

        async Task RefusedAsync(string code, SaveNameIdentifierCommand command) =>
            Assert.Equal(code, (await Assert.ThrowsAsync<DomainException>(() => Send(command))).Code);

        await RefusedAsync("name.identifier.organization-type", new SaveNameIdentifierCommand(person, null, fein, "12-3456789", "IRS"));
        await RefusedAsync("name.identifier.person-type", new SaveNameIdentifierCommand(organization, null, sid, "TX12345678", "TX"));
        await Send(new SaveNameIdentifierCommand(organization, null, own, "M-1", null));
        await Send(new SaveNameIdentifierCommand(person, null, own, "M-2", null));

        // A row changed to a type that does not fit is refused too.
        var feinRow = await Send(new SaveNameIdentifierCommand(organization, null, fein, "12-3456789", "IRS"));
        var sidRow = await Send(new SaveNameIdentifierCommand(person, null, sid, "TX12345678", "TX"));
        await RefusedAsync("name.identifier.person-type", new SaveNameIdentifierCommand(organization, feinRow, sid, "TX1", "TX"));
        await RefusedAsync("name.identifier.organization-type", new SaveNameIdentifierCommand(person, sidRow, fein, "12-3456789", "IRS"));

        var profile = (await Send(new GetNameProfileQuery(organization)))!;
        Assert.Equal(new[] { ("FEIN", "12-3456789"), ("MEMBER", "M-1") },
            profile.Identifiers.Select(i => (i.IdentifierTypeCode, i.Value)).Order());
    }

    [Fact]
    public async Task APersonIdentifier_HeldBeforeTheRule_IsKept_UntilItIsChanged()
    {
        // A person given a state ID, then made a business: the row stays and shows; only a change of it is checked.
        var id = await CreateNameAsync("Reyes Plumbing", "Anthony");
        var sid = await RoleAsync(PicklistTypes.NameIdentifierType, "SID");
        var row = await Send(new SaveNameIdentifierCommand(id, null, sid, "TX12345678", "TX"));
        await Send(Versioned(Business(id, "Reyes Plumbing")));

        Assert.Equal("TX12345678", Assert.Single((await Send(new GetNameProfileQuery(id)))!.Identifiers).Value);
        var error = await Assert.ThrowsAsync<DomainException>(() => Send(new SaveNameIdentifierCommand(id, row, sid, "TX12345679", "TX")));
        Assert.Equal("name.identifier.person-type", error.Code);
        await Send(new RemoveNameProfileItemCommand(id, NameProfileItemKinds.Identifier, row));
        Assert.Empty((await Send(new GetNameProfileQuery(id)))!.Identifiers);
    }

    [Fact]
    public async Task AnOrganizationHoldingAnOrganizationIdentifier_CannotBecomeAPerson()
    {
        var id = await CreateNameAsync("Reyes Plumbing", null, nameType: NameTypes.Business);
        var fein = await RoleAsync(PicklistTypes.NameIdentifierType, OrganizationIdentifierTypes.Fein);
        var row = await Send(new SaveNameIdentifierCommand(id, null, fein, "12-3456789", "IRS"));

        var toPerson = new UpdateNameDetailsCommand(id, NameTypes.Person, "Reyes", "Anthony", null, null, null, null, null,
            null, null, null, null, null, null, null, null, null, null, false, null);
        Assert.Equal("name.type.organization-detail", (await Assert.ThrowsAsync<DomainException>(() => Send(Versioned(toPerson)))).Code);

        // Once it is removed, the name can become a person.
        await Send(new RemoveNameProfileItemCommand(id, NameProfileItemKinds.Identifier, row));
        await Send(Versioned(toPerson));
        Assert.Equal(NameTypes.Person, (await Send(new GetNameByIdQuery(id)))!.NameType);
    }

    [Fact]
    public async Task AnOrganizationIdentifier_FindsTheOrganization_WrittenAnyWay_AndNeverAPerson()
    {
        var bank = await CreateNameAsync("Prairie Creek Community Bank", null, nameType: NameTypes.Business);
        var store = await CreateNameAsync("Walgreens", null, nameType: NameTypes.Business);
        var person = await CreateNameAsync("Reyes", "Anthony");
        var fein = await RoleAsync(PicklistTypes.NameIdentifierType, OrganizationIdentifierTypes.Fein);
        var permit = await RoleAsync(PicklistTypes.NameIdentifierType, OrganizationIdentifierTypes.SalesTaxPermit);
        var own = await Send(new CreatePicklistItemCommand(PicklistTypes.NameIdentifierType, "MEMBER", "Membership number", 90));
        await Send(new SaveNameIdentifierCommand(bank, null, fein, "12-3456789", "IRS"));
        await Send(new SaveNameIdentifierCommand(store, null, permit, "3-12345-6789-0", "TX"));
        await Send(new SaveNameIdentifierCommand(person, null, own, "123456789", null));
        var removed = await Send(new SaveNameIdentifierCommand(store, null, fein, "98-7654321", "IRS"));
        await Send(new RemoveNameProfileItemCommand(store, NameProfileItemKinds.Identifier, removed));

        async Task<Guid[]> PageAsync(string value) =>
            (await Send(new GetNamesPageQuery(new NameSearchCriteria(IdentifierValue: value)))).Items.Select(n => n.Id).ToArray();
        async Task<Guid[]> SearchAsync(string value) =>
            (await Send(new SearchNamesQuery(IdentifierValue: value))).Select(n => n.Id).ToArray();

        Assert.Equal(new[] { bank }, await PageAsync("123456789"));
        Assert.Equal(new[] { bank }, await SearchAsync("12 3456789"));
        Assert.Equal(new[] { store }, await SearchAsync("31234567890"));
        // Exact on the whole value, not a part of it; a removed row and a person's value are never found.
        Assert.Empty(await SearchAsync("3456789"));
        Assert.Empty(await SearchAsync("98-7654321"));
        Assert.Empty(await PageAsync("M-123456789"));
        // Written as a Social Security number, it is refused.
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => SearchAsync("123-45-6789"));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => PageAsync("123-45-6789"));

        // A branch holding the same number, merged into the bank, keeps its row (the bank has one) but is never found.
        var branch = await CreateNameAsync("Prairie Creek Bank Branch", null, nameType: NameTypes.Business);
        await Send(new SaveNameIdentifierCommand(branch, null, fein, "12-3456789", "IRS"));
        Assert.Equal(new[] { bank, branch }.Order(), (await SearchAsync("123456789")).Order());
        await Send(new MergeNamesCommand(bank, branch, [], "The same bank"));
        Assert.Equal(new[] { bank }, await SearchAsync("123456789"));
        Assert.Equal(new[] { bank }, await PageAsync("123456789"));
        await using var db = CreateDb();
        Assert.True(await db.Names.Where(n => n.Id == branch).SelectMany(n => n.Identifiers).AnyAsync(i => i.RemovedAtUtc == null));
    }

    private static UpdateNameDetailsCommand Business(Guid id, string name) => new(id, NameTypes.Business, name, null, null,
        null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null);

    private Task UpdateAsync(Guid nameId, int? height, Guid? hair) =>
        Send(Versioned(new UpdateNameDetailsCommand(nameId, NameTypes.Person, "Reyes", "Anthony", null,
            null, null, null, null, null, height, null, hair, null, null, null, null, null, null, false, null)));
}
