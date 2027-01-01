using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// The master name index detail added for LEITSC section 2: new fields, repeating detail rows
/// (aliases, dates of birth, identifiers, SMT, addresses, emails, employers) and dated
/// descriptor history.
/// </summary>
public sealed class NameProfileTests
{
    private static readonly Guid JurisdictionId = Guid.NewGuid();
    private static readonly Guid AgencyId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly IModificationContext Context = new Ctx(UserId);

    private static Name Person(int? height = null, Guid? hair = null, DateTime? dob = null) =>
        new(JurisdictionId, AgencyId, NameTypes.Person, "Smith", "John", null,
            null, null, dob, null, null, height, null, hair, null, null, null, null, null, null, false, null);

    private static Name Business() =>
        new(JurisdictionId, AgencyId, NameTypes.Business, "Acme Corp", null, null,
            null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null);

    private static void UpdateDescriptors(Name name, int? height, Guid? hair, Guid? skin = null, IModificationContext? context = null) =>
        name.UpdateDetails(name.NameType, name.LastOrBusinessName, name.FirstName, name.MiddleName,
            name.SexId, name.RaceId, name.DateOfBirth, name.DriversLicenseNumber, name.DriversLicenseStateId,
            height, name.WeightLbs, hair, name.EyeColorId, name.SuffixId, name.PlaceOfBirth, name.FbiNumber,
            name.LocalNumber, name.SocialSecurityNumber, name.IsCitizen, name.DeceasedDate, TestCalendar.Utc, context ?? Context,
            ethnicityId: name.EthnicityId, skinToneId: skin, isUnidentified: name.IsUnidentified,
            fingerprintClassification: name.FingerprintClassification, modusOperandi: name.ModusOperandi);

    // ── New fields ──────────────────────────────────────────────────────────

    [Fact]
    public void Constructor_SetsNewFields_AndNormalisesThem()
    {
        var ethnicity = Guid.NewGuid();
        var skin = Guid.NewGuid();

        var name = new Name(JurisdictionId, AgencyId, NameTypes.Person, "Doe", "John", null,
            null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null,
            ethnicityId: ethnicity, skinToneId: skin, isUnidentified: true,
            fingerprintClassification: " poaa12pm ", modusOperandi: "  Enters through rear windows.  ");

        Assert.Equal(ethnicity, name.EthnicityId);
        Assert.Equal(skin, name.SkinToneId);
        Assert.True(name.IsUnidentified);
        Assert.Equal("POAA12PM", name.FingerprintClassification);
        Assert.Equal("Enters through rear windows.", name.ModusOperandi);
    }

    [Fact]
    public void Business_CannotBeUnidentified()
    {
        var ex = Assert.Throws<DomainException>(() =>
            new Name(JurisdictionId, AgencyId, NameTypes.Business, "Unknown Co", null, null,
                null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null,
                isUnidentified: true));
        Assert.Equal("name.unidentified.person-only", ex.Code);
    }

    [Fact]
    public void UpdateDetails_ReportsModusOperandiChange_WithoutCarryingTheText()
    {
        var name = Person();
        name.ClearDomainEvents();

        name.UpdateDetails(name.NameType, name.LastOrBusinessName, name.FirstName, null, null, null, null, null, null,
            null, null, null, null, null, null, null, null, null, false, null, TestCalendar.Utc, Context,
            modusOperandi: "Poses as a utility worker");

        var updated = Assert.Single(name.DomainEvents.OfType<NameDetailsUpdatedDomainEvent>());
        Assert.True(updated.ModusOperandiChanged);
        Assert.DoesNotContain(updated.GetType().GetProperties(), p => p.Name == nameof(Name.ModusOperandi));
    }

    [Fact]
    public void UpdateDetails_IsRefused_WhileAnotherUserHoldsTheLock()
    {
        var name = Person();
        name.AcquireLock(new Ctx(Guid.NewGuid()), TimeSpan.FromMinutes(5));

        var ex = Assert.Throws<DomainException>(() => UpdateDescriptors(name, 70, null));
        Assert.Equal("record.lock.ownership", ex.Code);
    }

    // ── Descriptor history ──────────────────────────────────────────────────

    [Fact]
    public void UpdateDetails_WithUnchangedDescriptors_RecordsNoHistory()
    {
        var hair = Guid.NewGuid();
        var name = Person(height: 70, hair: hair);

        UpdateDescriptors(name, 70, hair);

        Assert.Empty(name.DescriptorHistory);
        Assert.Empty(name.DomainEvents.OfType<NameDescriptorsRecordedDomainEvent>());
    }

    [Fact]
    public void UpdateDetails_ChangingADescriptor_KeepsTheOldDescriptionAsABaseline()
    {
        var oldHair = Guid.NewGuid();
        var newHair = Guid.NewGuid();
        var name = Person(height: 70, hair: oldHair);

        UpdateDescriptors(name, 70, newHair);

        Assert.Equal(newHair, name.HairColorId);
        var timeline = name.DescriptorTimeline;
        Assert.Equal(2, timeline.Entries.Count);
        Assert.Equal(oldHair, timeline.Entries[0].HairColorId);
        Assert.Equal(newHair, timeline.Current!.HairColorId);
        Assert.Same(timeline.Entries[0], timeline.PreviousOf(timeline.Current));

        var recorded = Assert.Single(name.DomainEvents.OfType<NameDescriptorsRecordedDomainEvent>());
        Assert.True(recorded.BecameCurrent);
        Assert.Equal(timeline.Current.Id, recorded.EntryId);
    }

    [Fact]
    public void UpdateDetails_FromAnEmptyDescription_RecordsNoBaseline()
    {
        var name = Person();

        UpdateDescriptors(name, 72, null);

        var entry = Assert.Single(name.DescriptorHistory);
        Assert.Equal(72, entry.HeightInches);
        Assert.Equal(UserId, entry.RecordedByUserId);
    }

    [Fact]
    public void UpdateDetails_CanClearADescriptor()
    {
        var hair = Guid.NewGuid();
        var name = Person(height: 70, hair: hair);

        UpdateDescriptors(name, 70, null);

        Assert.Null(name.HairColorId);
        Assert.Null(name.DescriptorTimeline.Current!.HairColorId);
    }

    [Fact]
    public void RecordDescriptors_FillsValuesNotGiven_FromTheDescriptionInEffect()
    {
        var hair = Guid.NewGuid();
        var name = Person(height: 70, hair: hair);
        var source = new SourceReport(InvolvementOwnerTypes.Arrest, Guid.NewGuid());

        var entry = name.RecordDescriptors(DateTime.UtcNow.Date, new NameDescriptors(null, 210, null, null, null), source, TestCalendar.Utc, Context);

        Assert.NotNull(entry);
        Assert.Equal(70, entry!.HeightInches);
        Assert.Equal(210, entry.WeightLbs);
        Assert.Equal(hair, entry.HairColorId);
        Assert.Equal(source, entry.Source);
        Assert.Equal(210, name.WeightLbs);
        Assert.Equal(hair, name.HairColorId);

        var recorded = Assert.Single(name.DomainEvents.OfType<NameDescriptorsRecordedDomainEvent>());
        Assert.Equal(InvolvementOwnerTypes.Arrest, recorded.SourceOwnerType);
    }

    [Fact]
    public void RecordDescriptors_Backdated_DoesNotReplaceTheNewerDescription()
    {
        var name = Person();
        UpdateDescriptors(name, 72, null);

        var old = name.RecordDescriptors(DateTime.UtcNow.Date.AddYears(-3), new NameDescriptors(68, null, null, null, null), null, TestCalendar.Utc, Context);

        Assert.NotNull(old);
        Assert.Equal(72, name.HeightInches);
        Assert.Equal(68, name.DescriptorTimeline.Entries[0].HeightInches);
        var recorded = Assert.Single(name.DomainEvents.OfType<NameDescriptorsRecordedDomainEvent>(), e => e.EntryId == old!.Id);
        Assert.False(recorded.BecameCurrent);
    }

    [Fact]
    public void RecordDescriptors_SameAsInEffect_RecordsNothing()
    {
        var name = Person();
        UpdateDescriptors(name, 72, null);
        name.ClearDomainEvents();

        var entry = name.RecordDescriptors(DateTime.UtcNow.Date, new NameDescriptors(72, null, null, null, null), null, TestCalendar.Utc, Context);

        Assert.Null(entry);
        Assert.Empty(name.DomainEvents);
    }

    [Fact]
    public void RecordDescriptors_RejectsEmptyFutureAndBusiness()
    {
        var name = Person();
        Assert.Equal("name.descriptors.empty", Assert.Throws<DomainException>(() =>
            name.RecordDescriptors(DateTime.UtcNow.Date, NameDescriptors.None, null, TestCalendar.Utc, Context)).Code);
        Assert.Equal("name.descriptors.future", Assert.Throws<DomainException>(() =>
            name.RecordDescriptors(DateTime.UtcNow.Date.AddDays(2), new NameDescriptors(70, null, null, null, null), null, TestCalendar.Utc, Context)).Code);
        Assert.Equal("name.profile.person-only", Assert.Throws<DomainException>(() =>
            Business().RecordDescriptors(DateTime.UtcNow.Date, new NameDescriptors(70, null, null, null, null), null, TestCalendar.Utc, Context)).Code);
    }

    // ── Repeating detail ────────────────────────────────────────────────────

    [Fact]
    public void AddAlias_RaisesAnEventWithIdsOnly_AndReturnsTheExistingAliasForTheSameName()
    {
        var name = Person();
        var type = Guid.NewGuid();

        var alias = name.AddAlias(type, "Smyth", "Johnny", null, null, TestCalendar.Utc, Context);
        var again = name.AddAlias(type, " smyth ", "JOHNNY", null, null, TestCalendar.Utc, Context);

        Assert.Same(alias, again);
        Assert.Single(name.Aliases);
        Assert.Equal(name.Id, alias.NameId);
        Assert.Equal(JurisdictionId, alias.JurisdictionId);
        Assert.Equal(UserId, alias.RecordedByUserId);

        var added = Assert.Single(name.DomainEvents.OfType<NameProfileItemAddedDomainEvent>());
        Assert.Equal(NameProfileItemKinds.Alias, added.Kind);
        Assert.Equal(alias.Id, added.ItemId);
        Assert.DoesNotContain(added.GetType().GetProperties(), p => p.PropertyType == typeof(string) && p.Name != nameof(added.Kind) && p.Name != nameof(added.SourceOwnerType));
    }

    [Fact]
    public void UpdateAlias_ChangesValues_KeepsTheOriginalSourceUnlessANewOneIsGiven()
    {
        var name = Person();
        var source = new SourceReport(InvolvementOwnerTypes.Incident, Guid.NewGuid());
        var alias = name.AddAlias(null, "Smyth", null, null, source, TestCalendar.Utc, Context);

        name.UpdateAlias(alias.Id, null, "Smithe", "Jon", null, null, TestCalendar.Utc, Context);

        Assert.Equal("Smithe", alias.LastOrBusinessName);
        Assert.Equal("Jon", alias.FirstName);
        Assert.Equal(source, alias.Source);
        Assert.Single(name.DomainEvents.OfType<NameProfileItemChangedDomainEvent>());
    }

    [Fact]
    public void RemoveProfileItem_KeepsTheRowWithWhoRemovedIt_AndIsIdempotent()
    {
        var name = Person();
        var email = name.AddEmail("john@example.test", null, Context);

        name.RemoveProfileItem(NameProfileItemKinds.Email, email.Id, Context);
        name.RemoveProfileItem(NameProfileItemKinds.Email, email.Id, Context);

        Assert.True(email.IsRemoved);
        Assert.Equal(UserId, email.RemovedByUserId);
        Assert.Single(name.Emails);
        Assert.Single(name.DomainEvents.OfType<NameProfileItemRemovedDomainEvent>());

        // A removed row is no longer current: it cannot be edited, and the same value can be added again.
        Assert.Throws<DomainException>(() => name.UpdateEmail(email.Id, "x@example.test", null, Context));
        var readded = name.AddEmail("JOHN@example.test", null, Context);
        Assert.NotSame(email, readded);
    }

    [Fact]
    public void RemoveProfileItem_UnknownItem_Throws()
    {
        var ex = Assert.Throws<DomainException>(() =>
            Person().RemoveProfileItem(NameProfileItemKinds.Alias, Guid.NewGuid(), Context));
        Assert.Equal("name.profile.notfound", ex.Code);
    }

    [Fact]
    public void AdditionalDateOfBirth_RejectsThePrimaryAndFutureDates_AndDeduplicates()
    {
        var dob = new DateTime(1990, 5, 1);
        var name = Person(dob: dob);

        Assert.Equal("name.dob.primary", Assert.Throws<DomainException>(() =>
            name.AddAdditionalDateOfBirth(dob, null, TestCalendar.Utc, Context)).Code);
        Assert.Equal("name.dob.future", Assert.Throws<DomainException>(() =>
            name.AddAdditionalDateOfBirth(DateTime.UtcNow.AddDays(3), null, TestCalendar.Utc, Context)).Code);

        var other = name.AddAdditionalDateOfBirth(new DateTime(1990, 1, 5, 13, 0, 0), null, TestCalendar.Utc, Context);
        Assert.Equal(new DateTime(1990, 1, 5), other.DateOfBirth);
        Assert.Same(other, name.AddAdditionalDateOfBirth(new DateTime(1990, 1, 5), null, TestCalendar.Utc, Context));
    }

    [Fact]
    public void Identifier_DeduplicatesIgnoringPunctuationAndCase()
    {
        var name = Person();
        var sid = Guid.NewGuid();

        var first = name.AddIdentifier(sid, "tx-1234567", "TX", null, Context);
        var same = name.AddIdentifier(sid, "TX 1234567", "tx", null, Context);
        var otherIssuer = name.AddIdentifier(sid, "TX1234567", "OK", null, Context);

        Assert.Same(first, same);
        Assert.NotSame(first, otherIssuer);
        Assert.Equal("tx-1234567", first.Value);
        Assert.Equal("TX1234567", NameIdentifier.Normalize(first.Value));
    }

    [Fact]
    public void Address_ValidatesDates_AndDeduplicatesOpenAddresses()
    {
        var name = Person();
        var location = Guid.NewGuid();
        var home = Guid.NewGuid();

        var open = name.AddAddress(location, home, new DateTime(2020, 1, 1), null, null, TestCalendar.Utc, Context);
        Assert.Same(open, name.AddAddress(location, home, null, null, null, TestCalendar.Utc, Context));

        var ended = name.AddAddress(location, home, new DateTime(2015, 1, 1), new DateTime(2016, 1, 1), null, TestCalendar.Utc, Context);
        Assert.NotSame(open, ended);

        Assert.Equal("name.profile.date.range", Assert.Throws<DomainException>(() =>
            name.AddAddress(location, home, new DateTime(2020, 1, 1), new DateTime(2019, 1, 1), null, TestCalendar.Utc, Context)).Code);
        Assert.Equal("name.profile.date.future", Assert.Throws<DomainException>(() =>
            name.AddAddress(location, home, DateTime.UtcNow.AddDays(5), null, null, TestCalendar.Utc, Context)).Code);
    }

    [Fact]
    public void Employer_CannotBeTheNameItself()
    {
        var name = Person();
        var ex = Assert.Throws<DomainException>(() =>
            name.AddEmployer("Myself Inc", name.Id, null, null, null, null, TestCalendar.Utc, Context));
        Assert.Equal("name.profile.employer.self", ex.Code);
    }

    [Fact]
    public void PersonOnlyKinds_AreRefusedForABusiness_OtherKindsAreAllowed()
    {
        var business = Business();

        Assert.Throws<DomainException>(() => business.AddAdditionalDateOfBirth(new DateTime(2000, 1, 1), null, TestCalendar.Utc, Context));
        Assert.Throws<DomainException>(() => business.AddScarMarkTattoo(null, null, "Logo", null, Context));
        Assert.Throws<DomainException>(() => business.AddEmployer("Parent Co", null, null, null, null, null, TestCalendar.Utc, Context));

        business.AddAlias(null, "Acme Widgets", null, null, null, TestCalendar.Utc, Context); // trade name
        business.AddEmail("info@acme.test", null, Context);
        business.AddAddress(Guid.NewGuid(), null, null, null, null, TestCalendar.Utc, Context);
        Assert.Equal(3, business.DomainEvents.OfType<NameProfileItemAddedDomainEvent>().Count());
    }

    [Fact]
    public void ProfileChanges_AreRefused_WhileAnotherUserHoldsTheLock()
    {
        var name = Person();
        name.AcquireLock(new Ctx(Guid.NewGuid()), TimeSpan.FromMinutes(5));

        Assert.Throws<DomainException>(() => name.AddAlias(null, "Smyth", null, null, null, TestCalendar.Utc, Context));
        Assert.Throws<DomainException>(() =>
            name.RecordDescriptors(DateTime.UtcNow.Date, new NameDescriptors(70, null, null, null, null), null, TestCalendar.Utc, Context));
    }

    [Fact]
    public void RequiredText_IsRequired()
    {
        var name = Person();
        Assert.Throws<DomainException>(() => name.AddAlias(null, "  ", null, null, null, TestCalendar.Utc, Context));
        Assert.Throws<DomainException>(() => name.AddScarMarkTattoo(null, null, "", null, Context));
        Assert.Throws<DomainException>(() => name.AddIdentifier(Guid.NewGuid(), " ", null, null, Context));
        Assert.Throws<DomainException>(() => name.AddIdentifier(Guid.Empty, "123", null, null, Context));
        Assert.Throws<DomainException>(() => name.AddAddress(Guid.Empty, null, null, null, null, TestCalendar.Utc, Context));
    }

    // ── Review fixes ────────────────────────────────────────────────────────

    private static void ChangeType(Name name, string nameType, int? height = null, IReadOnlySet<Guid>? organizationIdentifierTypeIds = null) =>
        name.UpdateDetails(nameType, name.LastOrBusinessName, name.FirstName, name.MiddleName,
            null, null, name.DateOfBirth, null, null, height, null, null, null, null, null, null, null, null, false, null, TestCalendar.Utc, Context,
            organizationIdentifierTypeIds: organizationIdentifierTypeIds);

    /// <summary>What a record that a court sealed said of the person (3.3 D18) stays in the history, and the name shows nothing of it.</summary>
    [Fact]
    public void WhatASealedRecordGave_IsNotShown_NotBuiltOn_AndNotComparedWith()
    {
        var name = Person(height: 70);
        var arrest = new SourceReport(InvolvementOwnerTypes.Arrest, Guid.NewGuid());
        name.SetSealedSources(new HashSet<Guid> { arrest.OwnerId });

        var given = name.RecordDescriptors(DateTime.UtcNow.Date, new NameDescriptors(71, 185, null, null, null), arrest, TestCalendar.Utc, Context);

        Assert.NotNull(given);
        Assert.Equal((70, (int?)null), (name.HeightInches, name.WeightLbs));
        Assert.False(name.DomainEvents.OfType<NameDescriptorsRecordedDomainEvent>().Last().BecameCurrent);

        name.RecordDescriptors(DateTime.UtcNow.Date, new NameDescriptors(null, null, null, null, Guid.NewGuid()), source: null, TestCalendar.Utc, Context);
        Assert.Equal((70, (int?)null), (name.HeightInches, name.WeightLbs));

        var kept = name.DescriptorHistory.Count;
        UpdateDescriptors(name, 71, name.HairColorId, name.SkinToneId);
        Assert.Equal((71, kept + 1), (name.HeightInches, name.DescriptorHistory.Count));
    }

    [Fact]
    public void Business_GetsNoDescriptorHistory_AndASwitchToBusinessRecordsNone()
    {
        var business = Business();
        ChangeType(business, NameTypes.Business, height: 70);
        Assert.Empty(business.DescriptorHistory);
        Assert.Empty(business.DomainEvents.OfType<NameDescriptorsRecordedDomainEvent>());

        var person = Person(height: 70);
        ChangeType(person, NameTypes.Business);
        Assert.Empty(person.DescriptorHistory);
        Assert.Equal(NameTypes.Business, person.NameType);
    }

    [Fact]
    public void PersonWithPersonOnlyDetail_CannotBecomeABusiness_UntilItIsRemoved()
    {
        var name = Person();
        var smt = name.AddScarMarkTattoo(null, null, "Scar, left forearm", null, Context);

        var ex = Assert.Throws<DomainException>(() => ChangeType(name, NameTypes.Business));
        Assert.Equal("name.type.person-detail", ex.Code);
        Assert.Equal(NameTypes.Person, name.NameType);

        name.RemoveProfileItem(NameProfileItemKinds.ScarMarkTattoo, smt.Id, Context);
        ChangeType(name, NameTypes.Business);
        Assert.Equal(NameTypes.Business, name.NameType);
    }

    [Fact]
    public void CorrectingARow_IntoACopyOfAnother_IsRefused()
    {
        var name = Person();
        name.AddAlias(null, "Smyth", "John", null, null, TestCalendar.Utc, Context);
        var alias = name.AddAlias(null, "Smithe", "John", null, null, TestCalendar.Utc, Context);
        name.AddEmail("a@example.test", null, Context);
        var email = name.AddEmail("b@example.test", null, Context);
        var type = Guid.NewGuid();
        name.AddIdentifier(type, "TX123", "TX", null, Context);
        var identifier = name.AddIdentifier(type, "TX999", "TX", null, Context);
        name.AddAdditionalDateOfBirth(new DateTime(1990, 1, 1), null, TestCalendar.Utc, Context);
        var dob = name.AddAdditionalDateOfBirth(new DateTime(1991, 1, 1), null, TestCalendar.Utc, Context);
        var location = Guid.NewGuid();
        name.AddAddress(location, null, null, null, null, TestCalendar.Utc, Context);
        var address = name.AddAddress(Guid.NewGuid(), null, null, null, null, TestCalendar.Utc, Context);

        Assert.Equal("name.profile.duplicate", Assert.Throws<DomainException>(() =>
            name.UpdateAlias(alias.Id, null, "SMYTH", "john", null, null, TestCalendar.Utc, Context)).Code);
        Assert.Equal("name.profile.duplicate", Assert.Throws<DomainException>(() =>
            name.UpdateEmail(email.Id, "A@example.test", null, Context)).Code);
        Assert.Equal("name.profile.duplicate", Assert.Throws<DomainException>(() =>
            name.UpdateIdentifier(identifier.Id, type, "tx-123", "TX", null, Context)).Code);
        Assert.Equal("name.profile.duplicate", Assert.Throws<DomainException>(() =>
            name.UpdateAdditionalDateOfBirth(dob.Id, new DateTime(1990, 1, 1), null, TestCalendar.Utc, Context)).Code);
        Assert.Equal("name.profile.duplicate", Assert.Throws<DomainException>(() =>
            name.UpdateAddress(address.Id, location, null, null, null, null, TestCalendar.Utc, Context)).Code);

        // A row may be saved with its own values, and an ended address may repeat a current one.
        name.UpdateAlias(alias.Id, null, "Smithe", "Johnny", null, null, TestCalendar.Utc, Context);
        name.UpdateAddress(address.Id, location, null, new DateTime(2020, 1, 1), new DateTime(2021, 1, 1), null, TestCalendar.Utc, Context);
    }

    [Fact]
    public void PrimaryDateOfBirth_CannotRepeatAnAdditionalOne()
    {
        var name = Person(dob: new DateTime(1990, 1, 1));
        name.AddAdditionalDateOfBirth(new DateTime(1991, 1, 1), null, TestCalendar.Utc, Context);

        var ex = Assert.Throws<DomainException>(() =>
            name.UpdateDetails(name.NameType, name.LastOrBusinessName, name.FirstName, null, null, null,
                new DateTime(1991, 1, 1), null, null, null, null, null, null, null, null, null, null, null, false, null, TestCalendar.Utc, Context));
        Assert.Equal("name.dob.additional", ex.Code);
    }

    // ── Names over time (roadmap 1.13, D6) and an organization's identifiers (D8) ──

    [Fact]
    public void AliasDates_AreCalendarDates_TheEndNotBeforeTheStart_AndNotInTheFuture()
    {
        var name = Business();

        var alias = name.AddAlias(null, "Acme Holdings", null, null, null, TestCalendar.Utc, Context,
            (new DateTime(2019, 3, 1, 15, 30, 0), new DateTime(2021, 6, 30)));

        Assert.Equal((new DateTime(2019, 3, 1), new DateTime(2021, 6, 30)), (alias.FromDate, alias.ToDate));
        Assert.Equal("name.profile.date.range", Assert.Throws<DomainException>(() =>
            name.AddAlias(null, "Acme Ltd", null, null, null, TestCalendar.Utc, Context, (new DateTime(2021, 1, 2), new DateTime(2021, 1, 1)))).Code);
        Assert.Equal("name.profile.date.future", Assert.Throws<DomainException>(() =>
            name.AddAlias(null, "Acme Ltd", null, null, null, TestCalendar.Utc, Context, (DateTime.UtcNow.Date.AddDays(2), null))).Code);
        Assert.Equal("name.profile.date.range", Assert.Throws<DomainException>(() =>
            name.UpdateAlias(alias.Id, null, "Acme Holdings", null, null, null, TestCalendar.Utc, Context, (new DateTime(2021, 1, 2), new DateTime(2021, 1, 1)))).Code);
        // A refused correction leaves the row as it was.
        Assert.Equal("Acme Holdings", alias.LastOrBusinessName);
        Assert.Single(name.Aliases);

        // The same name added again comes back, without dates or with its own; with other dates it is refused, never
        // returned with them dropped.
        Assert.Same(alias, name.AddAlias(null, "ACME HOLDINGS", null, null, null, TestCalendar.Utc, Context));
        Assert.Same(alias, name.AddAlias(null, "Acme Holdings", null, null, null, TestCalendar.Utc, Context, (new DateTime(2019, 3, 1), new DateTime(2021, 6, 30))));
        Assert.Equal("name.profile.duplicate", Assert.Throws<DomainException>(() =>
            name.AddAlias(null, "Acme Holdings", null, null, null, TestCalendar.Utc, Context, (new DateTime(2022, 1, 1), null))).Code);
        // No dates, sent as such, are other dates too.
        Assert.Equal("name.profile.duplicate", Assert.Throws<DomainException>(() =>
            name.AddAlias(null, "Acme Holdings", null, null, null, TestCalendar.Utc, Context, (null, null))).Code);
        Assert.Equal((new DateTime(2019, 3, 1), new DateTime(2021, 6, 30)), (alias.FromDate, alias.ToDate));
        Assert.Single(name.Aliases);
    }

    [Fact]
    public void UpdateAlias_WithoutDates_KeepsTheStoredOnes_AndWithThem_ReplacesBoth()
    {
        var name = Business();
        var alias = name.AddAlias(null, "Acme Holdings", null, null, null, TestCalendar.Utc, Context, (new DateTime(2019, 3, 1), new DateTime(2021, 6, 30)));

        name.UpdateAlias(alias.Id, null, "Acme Holdings LLC", null, null, null, TestCalendar.Utc, Context);
        Assert.Equal((new DateTime(2019, 3, 1), new DateTime(2021, 6, 30)), (alias.FromDate, alias.ToDate));

        name.UpdateAlias(alias.Id, null, "Acme Holdings LLC", null, null, null, TestCalendar.Utc, Context, (null, new DateTime(2022, 1, 31)));
        Assert.Equal((null, new DateTime(2022, 1, 31)), (alias.FromDate, alias.ToDate));
    }

    [Fact]
    public void Renaming_AnOrganization_KeepsItsEarlierName_AsAPriorNameEndingOnTheDateGiven()
    {
        var name = Business();
        var priorType = Guid.NewGuid();
        name.ClearDomainEvents();

        Rename(name, "Acme Industries", keepUntil: new DateTime(2026, 6, 30), priorType);

        Assert.Equal("Acme Industries", name.LastOrBusinessName);
        var prior = Assert.Single(name.Aliases);
        Assert.Equal(("Acme Corp", priorType, (DateTime?)null, (DateTime?)new DateTime(2026, 6, 30), (SourceReport?)null),
            (prior.LastOrBusinessName, prior.AliasTypeId, prior.FromDate, prior.ToDate, prior.Source));
        Assert.Equal(prior.Id, Assert.Single(name.DomainEvents.OfType<NameProfileItemAddedDomainEvent>()).ItemId);

        // Not renamed (letter case aside), or nothing asked for: nothing kept.
        Rename(name, "ACME INDUSTRIES ", keepUntil: new DateTime(2026, 7, 1), priorType);
        Rename(name, "Acme Works", keepUntil: null, priorType);
        Assert.Single(name.Aliases);

        // A name it already holds as an alias is not added again.
        Rename(name, "Acme Corp", keepUntil: new DateTime(2026, 8, 1), priorType);
        Rename(name, "Acme Industries", keepUntil: new DateTime(2026, 9, 1), priorType);
        Assert.Equal(["Acme Corp", "Acme Works"], name.Aliases.Select(a => a.LastOrBusinessName).Order());
    }

    [Fact]
    public void KeepingAPriorName_IsRefused_ForAPerson_ForAFutureDate_AndWithoutTheType()
    {
        var person = Person();
        Assert.Equal("name.prior-name.organization-only", Assert.Throws<DomainException>(() =>
            Rename(person, "Smythe", new DateTime(2026, 6, 30), Guid.NewGuid())).Code);

        var business = Business();
        Assert.Equal("name.profile.date.future", Assert.Throws<DomainException>(() =>
            Rename(business, "Acme Industries", DateTime.UtcNow.Date.AddDays(2), Guid.NewGuid())).Code);
        Assert.Equal("name.prior-name.type", Assert.Throws<DomainException>(() =>
            Rename(business, "Acme Industries", new DateTime(2026, 6, 30), priorNameTypeId: null)).Code);
        Assert.Equal("Acme Corp", business.LastOrBusinessName);
        Assert.Empty(business.Aliases);

        // A save that does not rename it needs no type.
        Rename(business, "Acme Corp", new DateTime(2026, 6, 30), priorNameTypeId: null);
        Assert.Empty(business.Aliases);
    }

    [Fact]
    public void AnOrganizationHoldingAnOrganizationIdentifier_CannotBecomeAPerson_UntilItIsRemoved()
    {
        var name = Business();
        var fein = Guid.NewGuid();
        var passport = Guid.NewGuid();
        name.AddIdentifier(passport, "X1234567", null, null, Context);
        var held = name.AddIdentifier(fein, "12-3456789", "IRS", null, Context);

        var ex = Assert.Throws<DomainException>(() => ChangeType(name, NameTypes.Person, organizationIdentifierTypeIds: new HashSet<Guid> { fein }));
        Assert.Equal("name.type.organization-detail", ex.Code);
        Assert.Equal(NameTypes.Business, name.NameType);

        name.RemoveProfileItem(NameProfileItemKinds.Identifier, held.Id, Context);
        ChangeType(name, NameTypes.Person, organizationIdentifierTypeIds: new HashSet<Guid> { fein });
        Assert.Equal(NameTypes.Person, name.NameType);
    }

    [Fact]
    public void OrganizationIdentifierTypes_AreFourDefaults_AndThePersonValuesAreTheOthers()
    {
        var defaults = PicklistDefaults.For(PicklistTypes.NameIdentifierType).Select(d => d.Value).ToList();

        Assert.Equal(OrganizationIdentifierTypes.All, defaults.TakeLast(4));
        Assert.Equal(defaults.Count - 4, OrganizationIdentifierTypes.PersonValues.Count);
        Assert.True(OrganizationIdentifierTypes.IsPersonValue("oln"));
        Assert.True(OrganizationIdentifierTypes.IsOrganizationValue(" fein "));
        Assert.False(OrganizationIdentifierTypes.IsPersonValue(OrganizationIdentifierTypes.Fein));
        Assert.False(OrganizationIdentifierTypes.IsOrganizationValue("SID"));
        // A value an agency added itself is neither.
        Assert.False(OrganizationIdentifierTypes.IsPersonValue("LOCAL-PERMIT") || OrganizationIdentifierTypes.IsOrganizationValue("LOCAL-PERMIT"));
        Assert.Equal(OrganizationIdentifierTypes.All.ToHashSet(),
            OrganizationIdentifierTypes.CompanyWide.Concat(OrganizationIdentifierTypes.PerPlace).ToHashSet());
    }

    [Fact]
    public void ThePremisesAddressType_CannotBeSwitchedOff_ItsLabelCanChange()
    {
        var premises = new PicklistItem(JurisdictionId, AgencyId, PicklistTypes.NameAddressType, NameAddressTypes.Premises, "Business site", 5);
        Assert.True(premises.CannotBeSwitchedOff);
        var ex = Assert.Throws<DomainException>(premises.Deactivate);
        Assert.Equal("picklist.locked", ex.Code);
        Assert.Contains("premises", ex.Message);
        premises.UpdateLabel("Place of business");
        Assert.Equal("Place of business", premises.Label);
        Assert.False(new PicklistItem(JurisdictionId, AgencyId, PicklistTypes.NameAddressType, "Mailing", "Mailing", 1).CannotBeSwitchedOff);
        // An agency's own item of that value, in another letter case, is the premises type too.
        Assert.True(new PicklistItem(JurisdictionId, AgencyId, PicklistTypes.NameAddressType, "PREMISES", "Store", 2).CannotBeSwitchedOff);
        Assert.False(new PicklistItem(JurisdictionId, AgencyId, PicklistTypes.AliasType, NameAddressTypes.Premises, "Premises", 1).CannotBeSwitchedOff);
    }

    private static void Rename(Name name, string newName, DateTime? keepUntil, Guid? priorNameTypeId) =>
        name.UpdateDetails(name.NameType, newName, name.FirstName, name.MiddleName,
            name.SexId, name.RaceId, name.DateOfBirth, name.DriversLicenseNumber, name.DriversLicenseStateId,
            name.HeightInches, name.WeightLbs, name.HairColorId, name.EyeColorId, name.SuffixId, name.PlaceOfBirth, name.FbiNumber,
            name.LocalNumber, name.SocialSecurityNumber, name.IsCitizen, name.DeceasedDate, TestCalendar.Utc, Context,
            keepPriorNameUntil: keepUntil, priorNameTypeId: priorNameTypeId);

    private sealed record Ctx(Guid UserId) : IModificationContext
    {
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
