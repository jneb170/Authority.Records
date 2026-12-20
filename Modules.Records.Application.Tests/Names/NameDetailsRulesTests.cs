using FluentValidation;
using Modules.Records.Application.Names.Commands.CreateName;
using Modules.Records.Application.Names.Commands.UpdateNameDetails;
using Modules.Records.Application.Names.Validators;
using Modules.Records.Application.Tests.Common;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Names;

/// <summary>
/// The rules a name create and a name save share (<see cref="NameDetailsRules"/>), held on both validators. The
/// pages' own payloads must keep passing: a business with every person-only field cleared, and a person with
/// every field set.
/// </summary>
public sealed class NameDetailsRulesTests
{
    private static readonly IValidator<CreateNameCommand> Create = new CreateNameCommandValidator(TestAgencyClocks.Central(DateTime.UtcNow));
    private static readonly IValidator<UpdateNameDetailsCommand> Update = new UpdateNameDetailsCommandValidator(TestAgencyClocks.Central(DateTime.UtcNow));

    [Fact]
    public void ThePagesPayloads_Pass()
    {
        Assert.True(Create.Validate(Person()).IsValid, string.Join("; ", Create.Validate(Person()).Errors));
        Assert.True(Update.Validate(ToUpdate(Person())).IsValid, string.Join("; ", Update.Validate(ToUpdate(Person())).Errors));
        Assert.True(Create.Validate(Business()).IsValid);
        Assert.True(Update.Validate(ToUpdate(Business())).IsValid);
    }

    [Theory]
    [InlineData("Robot")]
    [InlineData("person")]
    [InlineData("")]
    public void NameType_MustBePersonOrBusiness(string type)
    {
        Assert.Contains(Create.Validate(Person() with { NameType = type }).Errors, e => e.PropertyName == nameof(CreateNameCommand.NameType));
        Assert.Contains(Update.Validate(ToUpdate(Person()) with { NameType = type }).Errors, e => e.PropertyName == nameof(UpdateNameDetailsCommand.NameType));
    }

    public static TheoryData<string> PersonOnlyFields => new()
    {
        nameof(CreateNameCommand.FirstName), nameof(CreateNameCommand.MiddleName), nameof(CreateNameCommand.SuffixId),
        nameof(CreateNameCommand.SexId), nameof(CreateNameCommand.RaceId), nameof(CreateNameCommand.EthnicityId),
        nameof(CreateNameCommand.DateOfBirth), nameof(CreateNameCommand.PlaceOfBirth), nameof(CreateNameCommand.HeightInches),
        nameof(CreateNameCommand.WeightLbs), nameof(CreateNameCommand.HairColorId), nameof(CreateNameCommand.EyeColorId),
        nameof(CreateNameCommand.SkinToneId), nameof(CreateNameCommand.DriversLicenseNumber), nameof(CreateNameCommand.DriversLicenseStateId),
        nameof(CreateNameCommand.SocialSecurityNumber), nameof(CreateNameCommand.FbiNumber), nameof(CreateNameCommand.LocalNumber),
        nameof(CreateNameCommand.IsCitizen), nameof(CreateNameCommand.DeceasedDate), nameof(CreateNameCommand.FingerprintClassification),
        nameof(CreateNameCommand.ModusOperandi),
    };

    [Theory]
    [MemberData(nameof(PersonOnlyFields))]
    public void Business_WithOnePersonOnlyField_IsRefusedOnThatField(string field)
    {
        var person = Person();
        var business = Business();
        // Copy the one field from the fully filled person onto the business.
        var property = typeof(CreateNameCommand).GetProperty(field)!;
        var withField = business with { };
        property.SetValue(withField, property.GetValue(person));

        Assert.Contains(Create.Validate(withField).Errors, e => e.PropertyName == field && e.ErrorMessage.Contains("applies to a person"));
        Assert.Contains(Update.Validate(ToUpdate(withField)).Errors, e => e.PropertyName == field && e.ErrorMessage.Contains("applies to a person"));
    }

    [Fact]
    public void ValuesLongerThanTheirColumns_AreRefused_OnCreateAndSave()
    {
        var command = Person() with { PlaceOfBirth = new string('p', 101), FbiNumber = new string('F', 21), LocalNumber = new string('L', 21) };
        string[] fields = [nameof(CreateNameCommand.FbiNumber), nameof(CreateNameCommand.LocalNumber), nameof(CreateNameCommand.PlaceOfBirth)];

        Assert.Equal(fields, Create.Validate(command).Errors.Select(e => e.PropertyName).Distinct().Order());
        Assert.Equal(fields, Update.Validate(ToUpdate(command)).Errors.Select(e => e.PropertyName).Distinct().Order());
    }

    [Fact]
    public void DeathBeforeBirth_IsRefused_OnCreateAndSave_TheSameDayIsNot()
    {
        var before = Person() with { DateOfBirth = new DateTime(1990, 1, 1), DeceasedDate = new DateTime(1989, 12, 31) };
        var sameDay = Person() with { DateOfBirth = new DateTime(1990, 1, 1, 8, 0, 0), DeceasedDate = new DateTime(1990, 1, 1) };

        Assert.Contains(Create.Validate(before).Errors, e => e.PropertyName == nameof(CreateNameCommand.DeceasedDate));
        Assert.Contains(Update.Validate(ToUpdate(before)).Errors, e => e.PropertyName == nameof(UpdateNameDetailsCommand.DeceasedDate));
        Assert.True(Create.Validate(sameDay).IsValid);
        Assert.True(Update.Validate(ToUpdate(sameDay)).IsValid);
    }

    // 03:00 UTC on 25 Nov 2026 is still 21:00 on 24 Nov in a Central agency (UTC-6).
    public static TheoryData<DateTime, bool> BirthDates => new()
    {
        { new DateTime(2026, 11, 24), true },          // the agency's today
        { new DateTime(2026, 11, 24, 23, 0, 0), true }, // its today, whatever the time part
        { new DateTime(2026, 11, 25), false },         // already today in UTC, but tomorrow for the agency
    };

    [Theory]
    [MemberData(nameof(BirthDates))]
    public void DateOfBirth_IsNotAfterTheAgencysToday_OnCreateAndSave(DateTime dateOfBirth, bool valid)
    {
        var clock = TestAgencyClocks.Central(new DateTime(2026, 11, 25, 3, 0, 0, DateTimeKind.Utc));
        var person = Person() with { DateOfBirth = dateOfBirth, DeceasedDate = null };

        var created = new CreateNameCommandValidator(clock).Validate(person);
        var saved = new UpdateNameDetailsCommandValidator(clock).Validate(ToUpdate(person));

        Assert.Equal(valid, created.IsValid);
        Assert.Equal(valid, saved.IsValid);
        if (!valid)
        {
            Assert.Contains(created.Errors, e => e.PropertyName == nameof(CreateNameCommand.DateOfBirth));
            Assert.Contains(saved.Errors, e => e.PropertyName == nameof(UpdateNameDetailsCommand.DateOfBirth));
        }
    }

    [Fact]
    public void KeepingAPriorName_IsAnOrganizationsOnly_AndEndsOnADayThatHasCome()
    {
        // 03:00 UTC on 25 November is still 24 November in Central time.
        var validator = new UpdateNameDetailsCommandValidator(TestAgencyClocks.Central(new DateTime(2026, 11, 25, 3, 0, 0, DateTimeKind.Utc)));
        var business = ToUpdate(Business());

        Assert.True(validator.Validate(business with { KeepPriorNameUntil = new DateOnly(2026, 11, 24) }).IsValid);
        Assert.Equal(nameof(UpdateNameDetailsCommand.KeepPriorNameUntil), Assert.Single(
            validator.Validate(business with { KeepPriorNameUntil = new DateOnly(2026, 11, 25) }).Errors).PropertyName);
        Assert.Equal(nameof(UpdateNameDetailsCommand.KeepPriorNameUntil), Assert.Single(
            validator.Validate(ToUpdate(Person()) with { KeepPriorNameUntil = new DateOnly(2026, 11, 1) }).Errors).PropertyName);
    }

    /// <summary>A person with every field the page can fill, as NameCreate sends it.</summary>
    private static CreateNameCommand Person() => new(
        NameTypes.Person, "Okafor", "Ada", "N",
        Guid.NewGuid(), Guid.NewGuid(), new DateTime(1988, 4, 12),
        "D1234567", Guid.NewGuid(), 66, 150, Guid.NewGuid(), Guid.NewGuid(),
        Guid.NewGuid(), "Plano", "FB12345", "L-77",
        "412-55-7391", IsCitizen: true, DeceasedDate: new DateTime(2020, 1, 1),
        PrimaryPhone: "972-555-0142", EthnicityId: Guid.NewGuid(), SkinToneId: Guid.NewGuid(),
        FingerprintClassification: "AA12", ModusOperandi: "Night entry");

    /// <summary>A business as the page sends it: every person-only field cleared, phones kept.</summary>
    private static CreateNameCommand Business() => new(
        NameTypes.Business, "Acme Pawn", null, null, null, null, null, null, null, null, null, null, null,
        null, null, null, null, null, IsCitizen: false, DeceasedDate: null, PrimaryPhone: "972-555-0100");

    private static UpdateNameDetailsCommand ToUpdate(CreateNameCommand c) => new(
        Guid.NewGuid(), c.NameType, c.LastOrBusinessName, c.FirstName, c.MiddleName, c.SexId, c.RaceId, c.DateOfBirth,
        c.DriversLicenseNumber, c.DriversLicenseStateId, c.HeightInches, c.WeightLbs, c.HairColorId, c.EyeColorId,
        c.SuffixId, c.PlaceOfBirth, c.FbiNumber, c.LocalNumber, c.SocialSecurityNumber, c.IsCitizen, c.DeceasedDate,
        PrimaryPhone: c.PrimaryPhone, EthnicityId: c.EthnicityId, SkinToneId: c.SkinToneId,
        FingerprintClassification: c.FingerprintClassification, ModusOperandi: c.ModusOperandi,
        ExpectedVersion: Guid.NewGuid());
}
