using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Lookups;
using Modules.Records.Domain.Entities.Lookups;

namespace Modules.Records.Application.Tests.Lookups;

/// <summary>What each kind of lookup asks by (roadmap 1G.1 PR 18a, D1): who or what, one way, with nothing of another kind.</summary>
public sealed class LookupFieldRulesTests
{
    private static readonly DateOnly Born = new(1990, 4, 12);

    private static List<string> Refused(LookupKind kind, LookupFields fields, string? agencysOwn = null) =>
        new LookupFieldRules(kind, TimeProvider.System, (_, code, _) => Task.FromResult(code == agencysOwn)).ValidateAsync(fields).GetAwaiter().GetResult()
            .Errors.Select(e => e.PropertyName).Distinct().Order().ToList();

    public static TheoryData<LookupKind, LookupFields> Complete => new()
    {
        { LookupKind.Person, new() { LastName = "O'Neil-Smith", FirstName = "José", MiddleName = "A.", DateOfBirth = Born, Sex = "F", Race = "w" } },
        { LookupKind.Person, new() { SocialSecurityNumber = "123-45-6789" } },
        { LookupKind.Person, new() { DriversLicenseNumber = "41235678", DriversLicenseState = "TX" } },
        { LookupKind.Person, new() { FbiNumber = "123456AB7" } },
        { LookupKind.Driver, new() { LastName = "Rivera", FirstName = "Ana", DateOfBirth = Born, Sex = "F" } },
        { LookupKind.Driver, new() { DriversLicenseNumber = "41235678", DriversLicenseState = "tx" } },
        { LookupKind.Vehicle, new() { PlateNumber = "KZR 4471", PlateState = "TX" } },
        { LookupKind.Vehicle, new() { Vin = "1HGCM82633A004352" } },
        // An old one is short.
        { LookupKind.Vehicle, new() { Vin = "A12345" } },
        { LookupKind.Article, new() { SerialNumber = "SN-1", ArticleType = "OWNTYPE" } },
        { LookupKind.Article, new() { OwnerAppliedNumber = "MINE1", ArticleType = "OWNTYPE" } },
        { LookupKind.Gun, new() { SerialNumber = "AB123", GunMake = "OWNTYPE" } },
        { LookupKind.Boat, new() { BoatRegistrationNumber = "TX 1234 AB" } },
        { LookupKind.Boat, new() { HullNumber = "ABC12345D404" } },
    };

    [Theory]
    [MemberData(nameof(Complete))]
    public void A_complete_one_is_asked(LookupKind kind, LookupFields fields) => Assert.Empty(Refused(kind, fields, agencysOwn: "OWNTYPE"));

    [Theory]
    [MemberData(nameof(Complete))]
    public void No_kind_takes_the_fields_of_another_and_an_empty_form_asks_nothing(LookupKind kind, LookupFields fields)
    {
        Assert.NotEmpty(Refused(kind, new LookupFields()));
        Assert.NotEmpty(Refused(kind, fields with { LastName = "Rivera", PlateNumber = "ABC", SerialNumber = "1", HullNumber = "2" }));
    }

    [Fact]
    public void Two_ways_at_once_a_number_without_its_state_and_a_name_without_a_birth_date_are_refused()
    {
        Assert.Contains("LastName", Refused(LookupKind.Person, new() { LastName = "Rivera", FirstName = "Ana", DateOfBirth = Born, SocialSecurityNumber = "123456789" }));
        Assert.Contains("LastName", Refused(LookupKind.Person, new() { FbiNumber = "1", StateIdNumber = "2" }));
        Assert.Contains("PlateNumber", Refused(LookupKind.Vehicle, new() { PlateNumber = "A1", PlateState = "TX", Vin = "A12345" }));
        Assert.Equal(["PlateState"], Refused(LookupKind.Vehicle, new() { PlateNumber = "A1" }));
        Assert.Contains("PlateState", Refused(LookupKind.Vehicle, new() { Vin = "A12345", PlateState = "TX" }));
        Assert.Equal(["DateOfBirth"], Refused(LookupKind.Person, new() { LastName = "Rivera", FirstName = "Ana" }));
        Assert.Equal(["FirstName"], Refused(LookupKind.Person, new() { LastName = "Rivera", DateOfBirth = Born }));
        Assert.Equal(["Sex"], Refused(LookupKind.Driver, new() { LastName = "Rivera", FirstName = "Ana", DateOfBirth = Born }));
    }

    [Fact]
    public void What_the_switch_could_not_carry_is_refused_and_named()
    {
        Assert.Equal(["LastName"], Refused(LookupKind.Person, new() { LastName = "Rivera/QW", FirstName = "Ana", DateOfBirth = Born }));
        Assert.Equal(["DateOfBirth"], Refused(LookupKind.Person, new() { LastName = "Rivera", FirstName = "Ana", DateOfBirth = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(9) }));
        Assert.Equal(["Sex"], Refused(LookupKind.Person, new() { LastName = "Rivera", FirstName = "Ana", DateOfBirth = Born, Sex = "Q9" }));
        Assert.Equal(["SocialSecurityNumber"], Refused(LookupKind.Person, new() { SocialSecurityNumber = "12-34" }));
        Assert.Equal(["PlateState"], Refused(LookupKind.Vehicle, new() { PlateNumber = "A1", PlateState = "ZZ" }));
        Assert.Equal(["Vin"], Refused(LookupKind.Vehicle, new() { Vin = "123456789012345678901" }));
        Assert.Contains("SerialNumber", Refused(LookupKind.Gun, new() { SerialNumber = "--", GunMake = "OWNTYPE" }, agencysOwn: "OWNTYPE"));
    }

    [Fact]
    public void A_plate_or_licence_from_outside_the_United_States_is_asked_when_the_agencys_State_list_has_it()
    {
        var plate = new LookupFields { PlateNumber = "A1", PlateState = "on" };
        var licence = new LookupFields { DriversLicenseNumber = "41235678", DriversLicenseState = "ON" };

        Assert.Empty(Refused(LookupKind.Vehicle, plate, agencysOwn: "ON"));
        Assert.Empty(Refused(LookupKind.Driver, licence, agencysOwn: "ON"));
        Assert.Equal(["PlateState"], Refused(LookupKind.Vehicle, plate));
        Assert.Equal(["DriversLicenseState"], Refused(LookupKind.Driver, licence));
    }

    /// <summary>A field that a kind is given later is refused of the others and left out of the audit trail, or this fails.</summary>
    [Fact]
    public void Every_field_is_kept_out_of_the_audit_trail_and_goes_into_the_normal_form()
    {
        foreach (var field in typeof(LookupFields).GetProperties())
        {
            var mark = Assert.Single(field.GetCustomAttributes(typeof(AuditRedactAttribute), false).Cast<AuditRedactAttribute>());
            Assert.Equal(AuditMask.Omit, mark.Mask);
            var filled = new LookupFields();
            field.SetValue(filled, field.PropertyType == typeof(string) ? "ab 1" : Born);
            Assert.NotNull(field.GetValue(filled.Normalized()));
            Assert.DoesNotContain("ab 1", filled.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Each_identifier_is_tokenized_and_a_birth_date_only_with_its_surname()
    {
        var person = new LookupFields { LastName = " de  la Cruz", FirstName = "Ana", DateOfBirth = Born, DriversLicenseNumber = "41-235 678", DriversLicenseState = "TX" }.Normalized();
        Assert.Equal([(AuditIdentifier.SurnameAndBirthDate, "DE LA CRUZ19900412"), (AuditIdentifier.DriversLicenseNumber, "41235678")], person.Identifiers());
        Assert.Empty(new LookupFields { LastName = "RIVERA" }.Identifiers());
        Assert.Empty(new LookupFields { DateOfBirth = Born }.Identifiers());
        Assert.Equal([(AuditIdentifier.PlateNumber, "KZR4471")], new LookupFields { PlateNumber = "kzr 4471", PlateState = "TX" }.Normalized().Identifiers());
        Assert.Equal(2, new LookupFields { BoatRegistrationNumber = "TX1", HullNumber = "H1" }.Identifiers().Count(i => i.Kind == AuditIdentifier.BoatNumber));
    }

    [Fact]
    public void What_was_asked_comes_back_from_its_bytes_as_it_was()
    {
        var text = new LookupAskedText(new LookupFields { LastName = "RIVERA", DateOfBirth = Born }, "Stop on Main", "Reserve officer Dale");
        Assert.Equal(text, LookupAskedText.From(text.ToBytes()));
        Assert.DoesNotContain("RIVERA", text.ToString(), StringComparison.Ordinal);
    }
}
