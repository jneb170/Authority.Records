using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.RecordNameDescriptors;
using Modules.Records.Application.Names.Commands.RemoveNameProfileItem;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Names.Commands.SaveNameAdditionalDateOfBirth;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Commands.SaveNameEmail;
using Modules.Records.Application.Names.Commands.SaveNameEmployer;
using Modules.Records.Application.Names.Commands.SaveNameIdentifier;
using Modules.Records.Application.Names.Commands.SaveNameScarMarkTattoo;
using Modules.Records.Application.Names.Validators;
using Modules.Records.Application.Tests.Common;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Names;

public sealed class NameProfileCommandValidatorTests
{
    private static readonly Guid NameId = Guid.NewGuid();

    [Fact]
    public void Alias_RequiresALastName_AndAcceptsAFullSource()
    {
        var validator = new SaveNameAliasCommandValidator(TestAgencyClocks.Utc());

        Assert.True(validator.Validate(new SaveNameAliasCommand(NameId, null, null, "Smyth", null, null,
            InvolvementOwnerTypes.Arrest, Guid.NewGuid())).IsValid);
        Assert.False(validator.Validate(new SaveNameAliasCommand(NameId, null, null, " ", null, null)).IsValid);
        Assert.False(validator.Validate(new SaveNameAliasCommand(Guid.Empty, null, null, "Smyth", null, null)).IsValid);
        Assert.False(validator.Validate(new SaveNameAliasCommand(NameId, null, null, new string('x', 251), null, null)).IsValid);
    }

    [Fact]
    public void AliasDates_AreNotAfterTheAgencysToday_AndTheEndNotBeforeTheStart()
    {
        // 03:00 UTC on 2 March is still 1 March in Central time: the agency's 2 March has not come yet.
        var validator = new SaveNameAliasCommandValidator(TestAgencyClocks.Central(new DateTime(2026, 3, 2, 3, 0, 0, DateTimeKind.Utc)));
        SaveNameAliasCommand With(DateTime? from, DateTime? to) =>
            new(NameId, null, null, "Acme Holdings", null, null, Dates: new AliasDates(from, to));

        Assert.True(validator.Validate(With(new DateTime(2019, 3, 1), new DateTime(2026, 3, 1))).IsValid);
        Assert.True(validator.Validate(With(null, null)).IsValid);
        Assert.True(validator.Validate(new SaveNameAliasCommand(NameId, null, null, "Acme Holdings", null, null)).IsValid);
        Assert.Equal("ToDate", Assert.Single(validator.Validate(With(null, new DateTime(2026, 3, 2))).Errors).PropertyName);
        Assert.Equal("FromDate", Assert.Single(validator.Validate(With(new DateTime(2026, 3, 2), null)).Errors).PropertyName);
        Assert.Equal("ToDate", Assert.Single(validator.Validate(With(new DateTime(2020, 1, 2), new DateTime(2020, 1, 1))).Errors).PropertyName);
    }

    [Theory]
    [InlineData(InvolvementOwnerTypes.Incident, false)] // type without a report
    [InlineData(null, true)]                            // report without a type
    [InlineData("Vehicle", true)]                       // not a report type
    public void Source_MustBeGivenInFullOrNotAtAll(string? ownerType, bool withId)
    {
        var command = new SaveNameEmailCommand(NameId, null, "a@example.test", ownerType, withId ? Guid.NewGuid() : null);
        Assert.False(new SaveNameEmailCommandValidator().Validate(command).IsValid);
    }

    [Fact]
    public void Email_MustBeAnEmailAddress()
    {
        var validator = new SaveNameEmailCommandValidator();
        Assert.True(validator.Validate(new SaveNameEmailCommand(NameId, null, "a@example.test")).IsValid);
        Assert.False(validator.Validate(new SaveNameEmailCommand(NameId, null, "not an email")).IsValid);
    }

    [Fact]
    public void AdditionalDateOfBirth_CannotBeInTheFuture()
    {
        var validator = new SaveNameAdditionalDateOfBirthCommandValidator();
        Assert.True(validator.Validate(new SaveNameAdditionalDateOfBirthCommand(NameId, null, new DateTime(1990, 1, 1))).IsValid);
        Assert.False(validator.Validate(new SaveNameAdditionalDateOfBirthCommand(NameId, null, DateTime.UtcNow.AddDays(2))).IsValid);
    }

    [Fact]
    public void Identifier_RequiresATypeAndANumber()
    {
        var validator = new SaveNameIdentifierCommandValidator();
        Assert.True(validator.Validate(new SaveNameIdentifierCommand(NameId, null, Guid.NewGuid(), "TX1234567", "TX")).IsValid);
        Assert.False(validator.Validate(new SaveNameIdentifierCommand(NameId, null, Guid.Empty, "TX1234567", null)).IsValid);
        Assert.False(validator.Validate(new SaveNameIdentifierCommand(NameId, null, Guid.NewGuid(), "", null)).IsValid);
    }

    [Theory]
    [InlineData("123-45-6789", false)]
    [InlineData("123 45 6789", false)]
    [InlineData("123456789", true)]   // a passport number has nine digits too
    [InlineData("A123-45-6789", true)]
    public void Identifier_WrittenAsAnSsn_IsRefused_WhateverItsType(string value, bool valid)
    {
        var command = new SaveNameIdentifierCommand(NameId, null, Guid.NewGuid(), value, null);
        Assert.Equal(valid, new SaveNameIdentifierCommandValidator().Validate(command).IsValid);
    }

    [Fact]
    public void ScarMarkTattoo_RequiresADescription()
    {
        var validator = new SaveNameScarMarkTattooCommandValidator();
        Assert.True(validator.Validate(new SaveNameScarMarkTattooCommand(NameId, null, null, null, "Scar, left forearm")).IsValid);
        Assert.False(validator.Validate(new SaveNameScarMarkTattooCommand(NameId, null, null, null, "")).IsValid);
    }

    [Fact]
    public void AddressAndEmployer_DatesMustBeInOrderAndNotInTheFuture()
    {
        var address = new SaveNameAddressCommandValidator();
        Assert.True(address.Validate(new SaveNameAddressCommand(NameId, null, Guid.NewGuid(), null, new DateTime(2020, 1, 1), new DateTime(2021, 1, 1))).IsValid);
        Assert.False(address.Validate(new SaveNameAddressCommand(NameId, null, Guid.NewGuid(), null, new DateTime(2021, 1, 1), new DateTime(2020, 1, 1))).IsValid);
        Assert.False(address.Validate(new SaveNameAddressCommand(NameId, null, Guid.NewGuid(), null, DateTime.UtcNow.AddDays(3), null)).IsValid);
        Assert.False(address.Validate(new SaveNameAddressCommand(NameId, null, Guid.Empty, null, null, null)).IsValid);

        var employer = new SaveNameEmployerCommandValidator();
        Assert.True(employer.Validate(new SaveNameEmployerCommand(NameId, null, "Acme", null, "Clerk", null, null)).IsValid);
        Assert.False(employer.Validate(new SaveNameEmployerCommand(NameId, null, "Acme", NameId, null, null, null)).IsValid);
        Assert.False(employer.Validate(new SaveNameEmployerCommand(NameId, null, "", null, null, null, null)).IsValid);
    }

    [Fact]
    public void Remove_RequiresAKnownKind()
    {
        var validator = new RemoveNameProfileItemCommandValidator();
        Assert.True(validator.Validate(new RemoveNameProfileItemCommand(NameId, NameProfileItemKinds.Alias, Guid.NewGuid())).IsValid);
        Assert.False(validator.Validate(new RemoveNameProfileItemCommand(NameId, "Vehicle", Guid.NewGuid())).IsValid);
    }

    [Fact]
    public void Descriptors_NeedAtLeastOneValue_AndAPastOrPresentDate()
    {
        var validator = new RecordNameDescriptorsCommandValidator();
        Assert.True(validator.Validate(new RecordNameDescriptorsCommand(NameId, DateTime.UtcNow.Date, 70, null, null, null, null)).IsValid);
        Assert.False(validator.Validate(new RecordNameDescriptorsCommand(NameId, DateTime.UtcNow.Date, null, null, null, null, null)).IsValid);
        Assert.False(validator.Validate(new RecordNameDescriptorsCommand(NameId, DateTime.UtcNow.AddDays(2), 70, null, null, null, null)).IsValid);
        Assert.False(validator.Validate(new RecordNameDescriptorsCommand(NameId, DateTime.UtcNow.Date, 500, null, null, null, null)).IsValid);
    }

    [Theory]
    [InlineData("POAA12PM", true)]
    [InlineData(" POAA12PM ", true)] // trimmed on save
    [InlineData("12345678901234567890 ", true)]
    [InlineData("PO-AA", false)]
    [InlineData("123456789012345678901", false)]
    public void CreateName_ChecksTheFingerprintClassification(string fpc, bool valid)
    {
        var command = Person() with { FingerprintClassification = fpc };
        Assert.Equal(valid, new CreateNameCommandValidator(TestAgencyClocks.Central(DateTime.UtcNow)).Validate(command).IsValid);
    }

    [Fact]
    public void CreateName_OnlyAPersonCanBeUnidentified()
    {
        var validator = new CreateNameCommandValidator(TestAgencyClocks.Central(DateTime.UtcNow));
        Assert.True(validator.Validate(Person() with { IsUnidentified = true }).IsValid);
        Assert.False(validator.Validate(Person() with { NameType = NameTypes.Business, IsUnidentified = true }).IsValid);
        Assert.False(validator.Validate(Person() with { ModusOperandi = new string('x', 2001) }).IsValid);
    }

    private static CreateNameCommand Person() => new(
        NameTypes.Person, "Doe", "John", null, null, null, null, null, null, null, null, null, null,
        null, null, null, null, null, false, null);
}
