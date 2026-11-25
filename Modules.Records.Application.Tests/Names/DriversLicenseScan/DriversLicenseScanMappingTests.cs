using Modules.Records.Application.Names.DriversLicenseScan;
using Modules.Records.Domain.Common;
using static Modules.Records.Application.Tests.Names.DriversLicenseScan.AamvaTestCards;

namespace Modules.Records.Application.Tests.Names.DriversLicenseScan;

/// <summary>
/// D-20 card codes to the NCIC codes in the agency's picklists, and the scan result a name form
/// prefills from: filled where the agency's picklist has the code, left empty with a reason where not.
/// </summary>
public sealed class DriversLicenseScanMappingTests
{
    private static readonly DateOnly Today = new(2026, 11, 25);

    [Theory]
    [InlineData("1", "M")]
    [InlineData("2", "F")]
    [InlineData("M", "M")]
    [InlineData("f", "F")]
    [InlineData("9", null)]
    [InlineData("X", null)]
    [InlineData(null, null)]
    public void Sex(string? card, string? ncic) => Assert.Equal(ncic, AamvaCodeMapping.Sex(card));

    [Theory]
    [InlineData("BLK", "BLK")]
    [InlineData("BLU", "BLU")]
    [InlineData("BRO", "BRO")]
    [InlineData("GRY", "GRY")]
    [InlineData("GRN", "GRN")]
    [InlineData("HAZ", "HAZ")]
    [InlineData("MAR", "MAR")]
    [InlineData("PNK", "PNK")]
    [InlineData("DIC", "MUL")]
    [InlineData("bro", "BRO")]
    [InlineData("UNK", null)]
    [InlineData("XYZ", null)]
    public void EyeColor(string card, string? ncic) => Assert.Equal(ncic, AamvaCodeMapping.EyeColor(card));

    [Theory]
    [InlineData("BLK", "BLK")]
    [InlineData("BLN", "BLN")]
    [InlineData("BRO", "BRO")]
    [InlineData("GRY", "GRY")]
    [InlineData("RED", "RED")]
    [InlineData("SDY", "SDY")]
    [InlineData("WHI", "WHI")]
    [InlineData("BAL", "XXX")]
    [InlineData("UNK", null)]
    [InlineData("BLU", null)]
    public void HairColor(string card, string? ncic) => Assert.Equal(ncic, AamvaCodeMapping.HairColor(card));

    [Theory]
    [InlineData("AI", "I")]
    [InlineData("BK", "B")]
    [InlineData("W", "W")]
    [InlineData("AP", null)] // Asian or Pacific Islander: two NCIC races
    [InlineData("H", null)]  // ethnicity, not race
    [InlineData("O", null)]
    [InlineData("U", null)]
    public void Race(string card, string? ncic) => Assert.Equal(ncic, AamvaCodeMapping.Race(card));

    [Theory]
    [InlineData("H", "H")]
    [InlineData("O", "N")]
    [InlineData("W", null)]
    public void Ethnicity(string card, string? ncic) => Assert.Equal(ncic, AamvaCodeMapping.Ethnicity(card));

    [Theory]
    [InlineData("JR", "JR")]
    [InlineData("Jr.", "JR")]
    [InlineData("SR", "SR")]
    [InlineData("III", "III")]
    [InlineData("2ND", "II")]
    [InlineData("4TH", "IV")]
    [InlineData("", null)]
    public void Suffix(string card, string? value) => Assert.Equal(value, AamvaCodeMapping.Suffix(card));

    // ── The mapped result ───────────────────────────────────────────────────

    private static readonly Guid Male = Guid.NewGuid();
    private static readonly Guid Brown = Guid.NewGuid();
    private static readonly Guid BlackHair = Guid.NewGuid();
    private static readonly Guid Texas = Guid.NewGuid();
    private static readonly Guid UnitedStates = Guid.NewGuid();
    private static readonly Guid Junior = Guid.NewGuid();

    private static readonly ReadDriversLicenseScanHandler.PicklistEntry[] Picklists =
    [
        new(PicklistTypes.Sex, "M", "Male", Male),
        new(PicklistTypes.Sex, "F", "Female", Guid.NewGuid()),
        new(PicklistTypes.EyeColor, "BRO", "Brown", Brown),
        new(PicklistTypes.HairColor, "BLK", "Black", BlackHair),
        new(PicklistTypes.State, "TX", "Texas", Texas),
        new(PicklistTypes.Country, "US", "United States", UnitedStates),
        new(PicklistTypes.Suffix, "JR", "JR", Junior),
        new(PicklistTypes.Race, "W", "White", Guid.NewGuid()),
    ];

    private static DriversLicenseScanDto Map(string payload, ReadDriversLicenseScanHandler.PicklistEntry[]? picklists = null) =>
        ReadDriversLicenseScanHandler.Map(AamvaBarcodeParser.Parse(payload), picklists ?? Picklists, Today);

    [Fact]
    public void FullCard_FillsEveryFieldTheNameFormHas()
    {
        var dto = Map(Version10());

        Assert.True(dto.Success);
        Assert.Equal("DL", dto.DocumentType);
        Assert.Equal(("SAMPLE", "JOHN", "QUINCY"), (dto.LastName, dto.FirstName, dto.MiddleName));
        Assert.Equal(Junior, dto.SuffixId);
        Assert.Equal(new DateTime(1990, 1, 31), dto.DateOfBirth);
        Assert.Equal(Male, dto.SexId);
        Assert.Equal(70, dto.HeightInches);
        Assert.Equal(180, dto.WeightLbs);
        Assert.Equal(Brown, dto.EyeColorId);
        Assert.Equal(BlackHair, dto.HairColorId);
        Assert.Equal("41872256", dto.DriversLicenseNumber);
        Assert.Equal(Texas, dto.DriversLicenseStateId);
        Assert.Equal(new DateTime(2030, 4, 15), dto.ExpirationDate);
        Assert.Equal(new DateTime(2022, 4, 15), dto.IssueDate);
        Assert.False(dto.IsExpired);
        Assert.False(dto.IsUnder21);
        Assert.Null(dto.RaceId);

        var address = dto.Address!;
        Assert.Equal(("123 MAIN ST", "APT 4", "AUSTIN", "TX", "78701-1234"),
            (address.Street1, address.Street2, address.City, address.StateCode, address.PostalCode));
        Assert.Equal(Texas, address.StateId);
        Assert.Equal(UnitedStates, address.CountryId);
        Assert.Equal("123 MAIN ST APT 4, AUSTIN, TX 78701-1234", address.OneLine);

        Assert.Contains(dto.Fields, f => f is { Label: "Sex", Value: "Male", Filled: true });
        Assert.Contains(dto.Fields, f => f is { Label: "Eye color", Value: "Brown", Filled: true });
        Assert.Contains(dto.Fields, f => f is { Label: "Height", Value: "5' 10\"", Filled: true });
        Assert.Contains(dto.Fields, f => f is { Label: "Date of birth", Value: "01/31/1990", Filled: true });
        Assert.Contains(dto.Fields, f => f is { Label: "Expires", Filled: false });
    }

    [Fact]
    public void CodeMissingFromTheAgencysPicklist_IsLeftEmpty_AndSaysWhy()
    {
        var dto = Map(Version10(), Picklists.Where(p => p.Type != PicklistTypes.EyeColor && p.Type != PicklistTypes.State).ToArray());

        Assert.Null(dto.EyeColorId);
        Assert.Null(dto.DriversLicenseStateId);
        Assert.Null(dto.Address!.StateId);
        var eye = Assert.Single(dto.Fields, f => f.Label == "Eye color");
        Assert.False(eye.Filled);
        Assert.Contains("BRO is not an active choice in your agency's eye color list", eye.Note);
        var state = Assert.Single(dto.Fields, f => f.Label == "DL state");
        Assert.Contains("TX is not an active choice in your agency's state list", state.Note);
    }

    [Fact]
    public void UnknownOrUnspecifiedCodes_AreLeftEmpty_NotRecordedAsUnknown()
    {
        var dto = Map(Build(10, 0, "636015", With(("DBC", "9"), ("DAY", "UNK"), ("DAZ", "UNK"))));

        Assert.Null(dto.SexId);
        Assert.Null(dto.EyeColorId);
        Assert.Null(dto.HairColorId);
        Assert.Equal("Not specified on the card.", Assert.Single(dto.Fields, f => f.Label == "Sex").Note);
        Assert.Equal("Unknown on the card.", Assert.Single(dto.Fields, f => f.Label == "Hair color").Note);
    }

    [Fact]
    public void CodeWithNoSingleNcicEquivalent_IsLeftEmpty()
    {
        var dto = Map(Build(10, 0, "636015", With(("DCL", "AP"))));

        Assert.Null(dto.RaceId);
        Assert.Contains("AP", Assert.Single(dto.Fields, f => f.Label == "Race").Note);
    }

    [Fact]
    public void HispanicOnTheCard_IsEthnicity_NotRace()
    {
        var ethnicity = Guid.NewGuid();
        var dto = Map(Build(10, 0, "636015", With(("DCL", "H"))),
            [.. Picklists, new(PicklistTypes.Ethnicity, "H", "Hispanic or Latino", ethnicity)]);

        Assert.Equal(ethnicity, dto.EthnicityId);
        Assert.Null(dto.RaceId);
        Assert.DoesNotContain(dto.Fields, f => f.Label == "Race");
    }

    [Fact]
    public void IdCard_DoesNotFillTheDriversLicenseNumber()
    {
        var dto = Map(Build(10, 0, "636015", Version10Elements, documentType: "ID"));

        Assert.Equal("ID", dto.DocumentType);
        Assert.Null(dto.DriversLicenseNumber);
        Assert.Null(dto.DriversLicenseStateId);
        Assert.Contains("ID card", Assert.Single(dto.Fields, f => f.Label == "DL number").Note);
        Assert.Equal("SAMPLE", dto.LastName);
    }

    [Fact]
    public void ExpiredCard_IsFlagged()
    {
        var dto = Map(Build(10, 0, "636015", With(("DBA", "01312024"))));

        Assert.True(dto.IsExpired);
        Assert.Contains("The card has expired.", dto.Warnings);
        Assert.Contains("Expired", Assert.Single(dto.Fields, f => f.Label == "Expires").Note);
    }

    [Fact]
    public void PersonUnder21_IsFlagged()
    {
        Assert.True(Map(Build(10, 0, "636015", With(("DBB", "11262005")))).IsUnder21);
        Assert.False(Map(Build(10, 0, "636015", With(("DBB", "11252005")))).IsUnder21);
    }

    [Fact]
    public void DateOfBirthInTheFuture_IsNotFilled()
    {
        var dto = Map(Build(10, 0, "636015", With(("DBB", "01012030"))));

        Assert.Null(dto.DateOfBirth);
        Assert.False(Assert.Single(dto.Fields, f => f.Label == "Date of birth").Filled);
    }

    [Fact]
    public void TruncatedName_IsFilled_WithANoteToCheckIt()
    {
        var dto = Map(Build(10, 0, "636015", With(("DDE", "T"))));

        var last = Assert.Single(dto.Fields, f => f.Label == "Last name");
        Assert.True(last.Filled);
        Assert.Contains("Shortened", last.Note);
    }

    [Fact]
    public void AddressWithoutCity_IsNotOffered()
    {
        Assert.Null(Map(Build(10, 0, "636015", Without("DAI"))).Address);
    }

    [Fact]
    public void UnusableScan_IsAFailedResult()
    {
        var dto = ReadDriversLicenseScanHandler.Map(AamvaBarcodeParser.Parse("@ANSI 6360151000"), Picklists, Today);

        Assert.False(dto.Success);
        Assert.Equal(AamvaBarcodeParser.NotALicenseMessage, dto.Error);
    }

    [Fact]
    public void Query_NeverPrintsTheScan()
    {
        var query = new ReadDriversLicenseScanQuery(Version10());

        Assert.DoesNotContain("SAMPLE", query.ToString());
        Assert.DoesNotContain("SAMPLE", Map(Version10()).ToString());
    }
}
