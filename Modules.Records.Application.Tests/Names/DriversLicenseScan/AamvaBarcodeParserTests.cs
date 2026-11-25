using Modules.Records.Application.Names.DriversLicenseScan;
using static Modules.Records.Application.Tests.Names.DriversLicenseScan.AamvaTestCards;

namespace Modules.Records.Application.Tests.Names.DriversLicenseScan;

/// <summary>
/// The AAMVA DL/ID barcode reader (roadmap 2.1): the header, each card version's elements, dates,
/// codes and units, and the ways keyboard-wedge scanners mangle the text.
/// </summary>
public sealed class AamvaBarcodeParserTests
{
    private static AamvaLicenseData Read(string payload)
    {
        var result = AamvaBarcodeParser.Parse(payload);
        Assert.True(result.Success, result.Error);
        return result.Data!;
    }

    // ── Header ──────────────────────────────────────────────────────────────

    [Fact]
    public void Header_IsRead_WithVersionsAndSubfileDirectory()
    {
        var result = AamvaBarcodeParser.Parse(Version10());

        Assert.True(result.Success);
        Assert.Empty(result.Warnings);
        var card = result.Data!;
        Assert.True(card.HeaderFound);
        Assert.Equal("636015", card.IssuerId);
        Assert.Equal(10, card.AamvaVersion);
        Assert.Equal(0, card.JurisdictionVersion);
        Assert.Equal(2, card.SubfileCount);
        Assert.Equal(["DL", "ZT"], card.SubfileTypes);
        Assert.Equal("DL", card.DocumentType);
    }

    [Fact]
    public void Version1Header_HasNoJurisdictionVersion()
    {
        var card = Read(Build(1, 0, "636000", [("DAQ", "123"), ("DAA", "SMITH,JOHN,Q"), ("DBB", "19900131")]));

        Assert.Equal(1, card.AamvaVersion);
        Assert.Null(card.JurisdictionVersion);
        Assert.Equal(1, card.SubfileCount);
    }

    [Fact]
    public void Header_WithJurisdictionVersionLeftOut_ByAnIssuerOnALaterVersion_IsStillRead()
    {
        // A version 3 header written the version 1 way: "ANSI " + IIN + "03" + count.
        var payload = Build(1, 0, "636020", [("DAQ", "123"), ("DCS", "SMITH"), ("DCT", "JOHN")])
            .Replace("ANSI 63602001", "ANSI 63602003", StringComparison.Ordinal);

        var card = Read(payload);

        Assert.Equal(3, card.AamvaVersion);
        Assert.Null(card.JurisdictionVersion);
        Assert.Equal("SMITH", card.FamilyName);
    }

    [Fact]
    public void FileTypeAamva_FromEarlyCards_IsAccepted()
    {
        var payload = Build(1, 0, "636000", [("DAQ", "123"), ("DAA", "SMITH,JOHN")])
            .Replace("ANSI ", "AAMVA", StringComparison.Ordinal);

        var card = Read(payload);

        Assert.True(card.HeaderFound);
        Assert.Equal("SMITH", card.FamilyName);
    }

    [Fact]
    public void IdCard_ReportsTheIdSubfile()
    {
        var card = Read(Build(9, 1, "636015", Version10Elements, documentType: "ID"));

        Assert.Equal("ID", card.DocumentType);
        Assert.Equal("41872256", card.LicenseNumber);
    }

    [Fact]
    public void DirectoryOffsetsThatAreWrong_DoNotMatter()
    {
        var payload = Version10().Replace("DL0041", "DL0999", StringComparison.Ordinal);

        Assert.Equal("SAMPLE", Read(payload).FamilyName);
    }

    // ── Version 10 elements ─────────────────────────────────────────────────

    [Fact]
    public void Version10_ReadsEveryElementTheRmsUses()
    {
        var card = Read(Version10());

        Assert.Equal("SAMPLE", card.FamilyName);
        Assert.Equal("JOHN", card.FirstName);
        Assert.Equal("QUINCY", card.MiddleName);
        Assert.Equal("JR", card.Suffix);
        Assert.Equal(new DateOnly(1990, 1, 31), card.DateOfBirth);
        Assert.Equal(new DateOnly(2022, 4, 15), card.IssueDate);
        Assert.Equal(new DateOnly(2030, 4, 15), card.ExpirationDate);
        Assert.Equal("1", card.SexCode);
        Assert.Equal("BRO", card.EyeColorCode);
        Assert.Equal("BLK", card.HairColorCode);
        Assert.Equal(70, card.HeightInches);
        Assert.Equal(180, card.WeightPounds);
        Assert.Equal("123 MAIN ST", card.Street1);
        Assert.Equal("APT 4", card.Street2);
        Assert.Equal("AUSTIN", card.City);
        Assert.Equal("TX", card.JurisdictionCode);
        Assert.Equal("78701-1234", card.PostalCode);
        Assert.Equal("USA", card.CountryCode);
        Assert.Equal("41872256", card.LicenseNumber);
        Assert.Equal("20220415102345678901", card.DocumentDiscriminator);
        Assert.Equal(AamvaTruncation.NotTruncated, card.FamilyNameTruncation);
        Assert.Equal(AamvaTruncation.NotTruncated, card.FirstNameTruncation);
        Assert.Equal(AamvaTruncation.NotTruncated, card.MiddleNameTruncation);
        Assert.False(card.DatesYearFirst);
        Assert.Null(card.RaceCode);
    }

    [Fact]
    public void JurisdictionSubfileElements_AreNotReadAsTheCards()
    {
        var payload = Build(10, 0, "636015", Without("DAQ"),
            jurisdictionSubfile: ("ZT", [("ZTA", "X")]))
            + "DAQ99999999" + Cr; // after the ZT subfile: not part of the DL subfile

        Assert.Null(Read(payload).LicenseNumber);
    }

    [Fact]
    public void PlaceholderValues_AreAbsent()
    {
        var card = Read(Build(10, 0, "636015", With(("DAD", "NONE"), ("DAH", "  "), ("DCU", "UNAVL"))));

        Assert.Null(card.MiddleName);
        Assert.Null(card.Street2);
        Assert.Null(card.Suffix);
    }

    [Fact]
    public void PaddingAndRepeatedSpaces_AreTrimmed()
    {
        var card = Read(Build(10, 0, "636015", With(("DCS", "  VAN   DER BERG  "), ("DAG", "12  OAK   LN "))));

        Assert.Equal("VAN DER BERG", card.FamilyName);
        Assert.Equal("12 OAK LN", card.Street1);
    }

    [Fact]
    public void ElementOrder_DoesNotMatter_AndTheFirstValueWins()
    {
        var reversed = Version10Elements.Reverse().Append(("DCS", "LATER")).ToArray();

        var card = Read(Build(10, 0, "636015", reversed));

        Assert.Equal("SAMPLE", card.FamilyName);
        Assert.Equal("41872256", card.LicenseNumber);
    }

    [Theory]
    [InlineData("T", AamvaTruncation.Truncated)]
    [InlineData("N", AamvaTruncation.NotTruncated)]
    [InlineData("U", AamvaTruncation.Unknown)]
    public void TruncationFlags_AreRead(string flag, AamvaTruncation expected)
    {
        var card = Read(Build(10, 0, "636015", With(("DDE", flag), ("DDF", flag), ("DDG", flag))));

        Assert.Equal(expected, card.FamilyNameTruncation);
        Assert.Equal(expected, card.FirstNameTruncation);
        Assert.Equal(expected, card.MiddleNameTruncation);
    }

    [Fact]
    public void TruncatedName_IsWarnedAbout()
    {
        var result = AamvaBarcodeParser.Parse(Build(10, 0, "636015", With(("DDE", "T"))));

        Assert.Contains(result.Warnings, w => w.Contains("last name was shortened", StringComparison.Ordinal));
    }

    [Fact]
    public void TruncationFlags_AbsentBeforeVersion4_AreNotStated()
    {
        var card = Read(Build(3, 0, "636015", [("DAQ", "1"), ("DCS", "SMITH"), ("DCT", "JOHN")]));

        Assert.Equal(AamvaTruncation.NotStated, card.FamilyNameTruncation);
    }

    [Fact]
    public void Race_IsReadWhenPresent()
    {
        Assert.Equal("W", Read(Build(10, 0, "636015", With(("DCL", "W")))).RaceCode);
    }

    [Fact]
    public void WeightInKilogramsOnly_IsConvertedToPounds()
    {
        Assert.Equal(181, Read(Build(10, 0, "636015", With(("DAX", "082")).Where(e => e.Id != "DAW"))).WeightPounds);
    }

    // ── Older versions ──────────────────────────────────────────────────────

    [Fact]
    public void Version1_FullName_IsSplitIntoLastFirstMiddle()
    {
        var card = Read(Build(1, 0, "636000", [("DAQ", "123"), ("DAA", "SAMPLE,JOHN,QUINCY"), ("DBB", "19900131"), ("DAU", "509")]));

        Assert.Equal("SAMPLE", card.FamilyName);
        Assert.Equal("JOHN", card.FirstName);
        Assert.Equal("QUINCY", card.MiddleName);
        Assert.Null(card.Suffix);
        Assert.Equal(new DateOnly(1990, 1, 31), card.DateOfBirth);
        Assert.True(card.DatesYearFirst);
        Assert.Equal(69, card.HeightInches);
    }

    [Theory]
    [InlineData("SMITH$JOHN$Q$JR", "SMITH", "JOHN", "Q", "JR")]
    [InlineData("SMITH,JOHN,JR", "SMITH", "JOHN", null, "JR")]
    [InlineData("SMITH,JOHN,V", "SMITH", "JOHN", "V", null)]
    [InlineData("SMITH,JOHN", "SMITH", "JOHN", null, null)]
    [InlineData("SMITH,JOHN,LEE,ANN", "SMITH", "JOHN", "LEE ANN", null)]
    public void Version1_FullName_Variants(string full, string last, string first, string? middle, string? suffix)
    {
        var card = Read(Build(1, 0, "636000", [("DAQ", "123"), ("DAA", full)]));

        Assert.Equal((last, first, middle, suffix), (card.FamilyName, card.FirstName, card.MiddleName, card.Suffix));
    }

    [Fact]
    public void Version1_FullNameThatCannotBeSplit_IsLeftEmpty_WithAWarning()
    {
        var result = AamvaBarcodeParser.Parse(Build(1, 0, "636000", [("DAQ", "123"), ("DAA", "JOHN Q SMITH")]));

        Assert.True(result.Success);
        Assert.Null(result.Data!.FamilyName);
        Assert.Null(result.Data.FirstName);
        Assert.Contains(AamvaBarcodeParser.UnsplitFullNameWarning, result.Warnings);
    }

    [Fact]
    public void Version1_SeparateNameElements_ArePreferredToTheFullName()
    {
        var card = Read(Build(1, 0, "636000", [("DAQ", "1"), ("DAA", "X,Y"), ("DAB", "SMITH"), ("DAC", "JOHN"), ("DAE", "SR")]));

        Assert.Equal(("SMITH", "JOHN", "SR"), (card.FamilyName, card.FirstName, card.Suffix));
    }

    [Fact]
    public void Version1_ResidenceAddress_IsPreferredToTheMailingAddress()
    {
        var card = Read(Build(1, 0, "636000",
        [
            ("DAQ", "1"), ("DAA", "SMITH,JOHN"),
            ("DAG", "PO BOX 1"), ("DAI", "MAILTOWN"), ("DAJ", "TX"), ("DAK", "75001"),
            ("DAL", "9 ELM ST"), ("DAN", "HOMETOWN"), ("DAO", "OK"), ("DAP", "73301")
        ]));

        Assert.Equal(("9 ELM ST", "HOMETOWN", "OK", "73301"), (card.Street1, card.City, card.JurisdictionCode, card.PostalCode));
    }

    [Fact]
    public void Version1_HeightInCentimetres_IsUsedWhenThereIsNoFeetAndInches()
    {
        Assert.Equal(70, Read(Build(1, 0, "636000", [("DAQ", "1"), ("DAA", "A,B"), ("DAV", "178")])).HeightInches);
    }

    [Theory]
    [InlineData("JOHN,QUINCY", "JOHN", "QUINCY")]
    [InlineData("JOHN QUINCY", "JOHN", "QUINCY")]
    [InlineData("JOHN,QUINCY,ADAMS", "JOHN", "QUINCY ADAMS")]
    [InlineData("JOHN", "JOHN", null)]
    public void Versions2And3_GivenNames_AreSplitIntoFirstAndMiddle(string given, string first, string? middle)
    {
        var card = Read(Build(3, 0, "636015", [("DAQ", "1"), ("DCS", "SAMPLE"), ("DCT", given), ("DBB", "01311990")]));

        Assert.Equal(("SAMPLE", first, middle), (card.FamilyName, card.FirstName, card.MiddleName));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    public void EveryVersion_ReadsTheLicenceNumberNameAndDateOfBirth(int version)
    {
        (string, string)[] elements = version switch
        {
            1 => [("DAQ", "41872256"), ("DAA", "SAMPLE,JOHN,QUINCY"), ("DBB", "19900131"), ("DAJ", "TX")],
            2 or 3 => [("DAQ", "41872256"), ("DCS", "SAMPLE"), ("DCT", "JOHN,QUINCY"), ("DBB", "01311990"), ("DAJ", "TX")],
            _ => [("DAQ", "41872256"), ("DCS", "SAMPLE"), ("DAC", "JOHN"), ("DAD", "QUINCY"), ("DBB", "01311990"), ("DAJ", "TX")]
        };

        var card = Read(Build(version, 1, "636015", elements));

        Assert.Equal(version, card.AamvaVersion);
        Assert.Equal(("41872256", "SAMPLE", "JOHN", "QUINCY"), (card.LicenseNumber, card.FamilyName, card.FirstName, card.MiddleName));
        Assert.Equal(new DateOnly(1990, 1, 31), card.DateOfBirth);
    }

    // ── Canadian cards ──────────────────────────────────────────────────────

    [Fact]
    public void CanadianCard_DatesAreYearFirst_HeightInCentimetres_PostalCodeFormatted()
    {
        var card = Read(Build(8, 1, "636012",
        [
            ("DAQ", "S1234-56789-01234"), ("DCS", "TREMBLAY"), ("DAC", "MARIE"), ("DBB", "19850704"),
            ("DBA", "20290704"), ("DAU", "165 cm"), ("DAJ", "ON"), ("DAK", "K1A0B1"), ("DCG", "CAN"), ("DBC", "2")
        ]));

        Assert.True(card.DatesYearFirst);
        Assert.Equal(new DateOnly(1985, 7, 4), card.DateOfBirth);
        Assert.Equal(new DateOnly(2029, 7, 4), card.ExpirationDate);
        Assert.Equal(65, card.HeightInches);
        Assert.Equal("K1A 0B1", card.PostalCode);
        Assert.Equal("2", card.SexCode);
    }

    [Fact]
    public void CanadianProvince_WithoutCountry_StillReadsDatesYearFirst()
    {
        var card = Read(Build(8, 1, "636028", [("DAQ", "1"), ("DCS", "A"), ("DBB", "19850704"), ("DAJ", "BC")]));

        Assert.True(card.DatesYearFirst);
        Assert.Equal(new DateOnly(1985, 7, 4), card.DateOfBirth);
    }

    // ── Dates, heights, postal codes ────────────────────────────────────────

    [Theory]
    [InlineData("01311990", false, 1990, 1, 31)]
    [InlineData("19900131", true, 1990, 1, 31)]
    [InlineData("19900131", false, 1990, 1, 31)] // a US card written year-first: read the other way
    [InlineData("01311990", true, 1990, 1, 31)]
    [InlineData("02292000", false, 2000, 2, 29)]
    [InlineData("01-31-1990", false, 1990, 1, 31)]
    public void Dates_AreRead(string value, bool yearFirst, int y, int m, int d)
    {
        Assert.Equal(new DateOnly(y, m, d), AamvaBarcodeParser.ReadDate(value, yearFirst));
    }

    [Theory]
    [InlineData("00000000")]
    [InlineData("02302000")]
    [InlineData("13311990")]
    [InlineData("0131199")]
    [InlineData("ABCDEFGH")]
    [InlineData("")]
    public void UnreadableDates_AreNull(string value)
    {
        Assert.Null(AamvaBarcodeParser.ReadDate(value, yearFirst: false));
        Assert.Null(AamvaBarcodeParser.ReadDate(value, yearFirst: true));
    }

    [Fact]
    public void UnreadableDateOfBirth_IsWarnedAbout()
    {
        var result = AamvaBarcodeParser.Parse(Build(10, 0, "636015", With(("DBB", "99999999"))));

        Assert.Null(result.Data!.DateOfBirth);
        Assert.Contains(result.Warnings, w => w.Contains("date of birth", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("070 IN", 70)]
    [InlineData("070 in", 70)]
    [InlineData("070IN", 70)]
    [InlineData("178 cm", 70)]
    [InlineData("178 CM", 70)]
    [InlineData("070", 70)]
    [InlineData("509", 69)]
    [InlineData("600", 72)]
    [InlineData("5-09", 69)]
    [InlineData("5'09\"", 69)]
    [InlineData("5'9", 69)]
    public void Heights_AreReadInInches(string value, int inches)
    {
        Assert.Equal(inches, AamvaBarcodeParser.ReadHeight(value));
    }

    [Theory]
    [InlineData("")]
    [InlineData("TALL")]
    [InlineData("999 in")]
    [InlineData("000 in")]
    [InlineData("5-14")]
    [InlineData("599")]
    public void ImplausibleOrUnreadableHeights_AreNull(string value)
    {
        Assert.Null(AamvaBarcodeParser.ReadHeight(value));
    }

    [Theory]
    [InlineData("787011234  ", "78701-1234")]
    [InlineData("787010000  ", "78701")]
    [InlineData("78701", "78701")]
    [InlineData("78701-1234", "78701-1234")]
    [InlineData("K1A0B1", "K1A 0B1")]
    [InlineData("k1a 0b1", "K1A 0B1")]
    public void PostalCodes_AreFormatted(string value, string expected)
    {
        Assert.Equal(expected, AamvaBarcodeParser.PostalCode(value));
    }

    [Fact]
    public void ShortPostalCode_IsNull()
    {
        Assert.Null(AamvaBarcodeParser.PostalCode("1234"));
    }

    // ── What keyboard-wedge scanners send ───────────────────────────────────

    [Theory]
    [InlineData("\n", "\r\n")]   // LF sent as Enter (CRLF)
    [InlineData("\n", "\r")]     // LF translated to CR
    [InlineData("\r", "\n")]     // CR translated to LF
    [InlineData("\u001e", "")]   // record separator dropped
    [InlineData("\r", "")]       // segment terminator dropped
    [InlineData("\n", "<LF>")]   // stand-ins
    [InlineData("\n", "[LF]")]
    [InlineData("\u001e", "<RS>")]
    [InlineData("\r", "<CR>")]
    public void TranslatedOrDroppedControlCharacters_StillRead(string from, string to)
    {
        var card = Read(Version10().Replace(from, to, StringComparison.Ordinal));

        Assert.Equal(("SAMPLE", "JOHN", "QUINCY", "41872256"), (card.FamilyName, card.FirstName, card.MiddleName, card.LicenseNumber));
        Assert.Equal(new DateOnly(1990, 1, 31), card.DateOfBirth);
        Assert.Equal("78701-1234", card.PostalCode);
    }

    [Fact]
    public void AllSeparatorsDropped_ElementsAreSplitOnTheirIdentifiers_WithAWarning()
    {
        var flat = Version10().Replace("\n", "", StringComparison.Ordinal).Replace("\r", "", StringComparison.Ordinal)
            .Replace("\u001e", "", StringComparison.Ordinal);

        var result = AamvaBarcodeParser.Parse(flat);

        Assert.True(result.Success, result.Error);
        Assert.Contains(AamvaBarcodeParser.SeparatorsDroppedWarning, result.Warnings);
        var card = result.Data!;
        Assert.Equal(("SAMPLE", "JOHN", "QUINCY", "41872256"), (card.FamilyName, card.FirstName, card.MiddleName, card.LicenseNumber));
        Assert.Equal(new DateOnly(1990, 1, 31), card.DateOfBirth);
        Assert.Equal("BLK", card.HairColorCode);
        Assert.Equal(70, card.HeightInches);
        Assert.Equal(new DateOnly(2030, 4, 15), card.ExpirationDate);
        Assert.Equal("78701-1234", card.PostalCode);
    }

    [Fact]
    public void AllSeparatorsDropped_TheLastElementDoesNotSwallowTheJurisdictionSubfile()
    {
        var flat = Build(10, 0, "636015", Without("DAY").Append(("DAY", "BRO")).ToArray(),
                jurisdictionSubfile: ("ZT", [("ZTA", "TEXAS ONLY")]))
            .Replace("\n", "", StringComparison.Ordinal).Replace("\r", "", StringComparison.Ordinal);

        Assert.Equal("BRO", Read(flat).EyeColorCode);
    }

    [Fact]
    public void MissingComplianceIndicatorAndSeparators_BeforeTheHeader_StillRead()
    {
        var payload = Version10()[4..]; // starts at "ANSI "

        var card = Read(payload);

        Assert.True(card.HeaderFound);
        Assert.Equal("SAMPLE", card.FamilyName);
    }

    [Fact]
    public void ScannerPrefixAndTrailingJunk_AreIgnored()
    {
        var card = Read("]L2" + Version10() + "\r\n\r\nTRAILING NOISE 123");

        Assert.Equal("SAMPLE", card.FamilyName);
        Assert.Equal("41872256", card.LicenseNumber);
    }

    [Fact]
    public void NoHeaderAtAll_FieldsAreFoundByIdentifier_WithAWarning()
    {
        var payload = string.Join("\n", Version10Elements.Select(e => e.Id + e.Value));

        var result = AamvaBarcodeParser.Parse(payload);

        Assert.True(result.Success);
        Assert.Contains(AamvaBarcodeParser.NoHeaderWarning, result.Warnings);
        Assert.False(result.Data!.HeaderFound);
        Assert.Equal(("SAMPLE", "JOHN", "41872256"), (result.Data.FamilyName, result.Data.FirstName, result.Data.LicenseNumber));
        Assert.Equal(new DateOnly(1990, 1, 31), result.Data.DateOfBirth);
    }

    [Fact]
    public void SubfileWithoutHeader_IsFoundByItsDesignator()
    {
        var payload = "garbage line\nDLDAQ41872256\nDCSSAMPLE\nDACJOHN\nDBB01311990\n";

        var card = Read(payload);

        Assert.Equal("DL", card.DocumentType);
        Assert.Equal(("SAMPLE", "41872256"), (card.FamilyName, card.LicenseNumber));
    }

    [Fact]
    public void TabsAndByteOrderMark_AreHarmless()
    {
        var card = Read("﻿" + Version10().Replace("MAIN ST", "MAIN\tST", StringComparison.Ordinal));

        Assert.Equal("123 MAIN ST", card.Street1);
    }

    // ── Bad input ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null, AamvaBarcodeParser.NothingScannedMessage)]
    [InlineData("", AamvaBarcodeParser.NothingScannedMessage)]
    [InlineData("   \n\r ", AamvaBarcodeParser.NothingScannedMessage)]
    [InlineData("hello world", AamvaBarcodeParser.NotALicenseMessage)]
    [InlineData("0123456789012", AamvaBarcodeParser.NotALicenseMessage)]
    [InlineData("@\n\u001e\rANSI 6360151000", AamvaBarcodeParser.NotALicenseMessage)]
    [InlineData("ZTZTATEXAS", AamvaBarcodeParser.NotALicenseMessage)]
    [InlineData("DAQ\nDCS\nDAC\n", AamvaBarcodeParser.NotALicenseMessage)]
    public void UnusableInput_FailsWithAReason(string? input, string expected)
    {
        var result = AamvaBarcodeParser.Parse(input);

        Assert.False(result.Success);
        Assert.Equal(expected, result.Error);
        Assert.Null(result.Data);
    }

    [Fact]
    public void TooLongInput_FailsWithAReason()
    {
        var result = AamvaBarcodeParser.Parse(Version10() + new string('X', AamvaBarcodeParser.MaxInputLength));

        Assert.False(result.Success);
        Assert.Equal(AamvaBarcodeParser.TooLongMessage, result.Error);
    }

    [Fact]
    public void EveryPrefixOfARealPayload_NeverThrows()
    {
        var payload = Version10();
        for (var length = 0; length <= payload.Length; length++)
            _ = AamvaBarcodeParser.Parse(payload[..length]);
    }

    [Fact]
    public void RandomInput_NeverThrows()
    {
        var random = new Random(2026);
        const string alphabet = "ANSIDLZTCBAQSKJ0123456789 @,$'-\"\n\r\u001e\u0000\t<>[]";
        for (var i = 0; i < 2000; i++)
        {
            var chars = new char[random.Next(0, 400)];
            for (var c = 0; c < chars.Length; c++)
                chars[c] = alphabet[random.Next(alphabet.Length)];
            var input = random.Next(3) == 0 ? "@\n\u001e\rANSI 636015100002DL00410290" + new string(chars) : new string(chars);
            _ = AamvaBarcodeParser.Parse(input);
        }
    }

    [Fact]
    public void Results_NeverPrintPersonalData()
    {
        var result = AamvaBarcodeParser.Parse(Version10());

        foreach (var text in new[] { result.ToString(), result.Data!.ToString() })
        {
            Assert.DoesNotContain("SAMPLE", text);
            Assert.DoesNotContain("41872256", text);
            Assert.DoesNotContain("1990", text);
        }
    }
}
