using Authority.Records.Testing;
using Xunit.Sdk;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>
/// The leak check itself: it ignores the digits a GUID or timestamp holds by chance, and catches
/// an SSN or a fragment of one wherever else it is planted.
/// </summary>
public sealed class IdentifierLeakAssertTests
{
    private static readonly string[] Ssn = IdentifierLeakAssert.SsnFragments("212-55-1234");

    [Fact]
    public void SsnFragments_AreTheNumberAsWritten_ItsDigits_LastFour_AndAreaNumber() =>
        Assert.Equal(["212-55-1234", "212551234", "1234", "212"], IdentifierLeakAssert.SsnFragments("212-55-1234"));

    [Fact]
    public void GuidsAndTimestamps_ThatHoldTheDigits_DoNotFail()
    {
        const string json = """
            {
              "NameId": "00001234-0212-4000-8000-212551234000",
              "OccurredOnUtc": "2026-11-26T21:21:12.1234567Z",
              "DateOfBirth": "1985-03-07T00:00:00",
              "Offset": "2026-11-26T12:12:34.212+00:00",
              "Message": "Merged 9f1234ab-0212-4000-8000-000000001234 at 2026-11-26T12:12:34.1234567Z",
              "Payload": "{\"EventId\":\"21212121-1234-4212-8212-123412341234\",\"Version\":3}",
              "ByName": { "abcd1234-0000-4000-8000-000000000212": true },
              "Compact": "00001234000040008000212551234000",
              "PhotoUrl": "/mugshots/00001234000040008000212551234000",
              "StorageKey": "a1b2c3d4000040008000000000000212/00001234000040008000212551234000.jpg",
              "RowVersion": "AAAA212AAAA1234AAAAAAA==",
              "traceId": "00-12340212551234000000000000001234-2125512340001234-00",
              "Detail": "Not found (trace 00-00001234000040008000212551234000-0212123400001234-01).",
              "Score": 60
            }
            """;

        IdentifierLeakAssert.NotInJson(json, Ssn);
        IdentifierLeakAssert.NotInText(
            "Event { Id = 00001234-0212-4000-8000-212551234000, At = 2026-11-26T21:21:12.1234567Z }", Ssn);
        IdentifierLeakAssert.NotInText(
            """{"title":"Not found","status":404,"traceId":"00-12340212551234000000000000001234-2125512340001234-00"}""", Ssn);
    }

    /// <summary>
    /// A token (roadmap 1.4 PR 5b) is left out as a whole value, by its shape, whatever field holds it. Shown here with a
    /// fragment of its own letters, which no identifier has (a token is all consonants): only the whole value is left out,
    /// so the same letters inside other text are found.
    /// </summary>
    [Fact]
    public void AWholeIdentifierToken_IsLeftOut_ByItsShape_WhateverItsField()
    {
        const string token = "idt-hdmtbcqp-kfcrlgsqhnbtdmpcfrlkgsqh";
        IdentifierLeakAssert.NotInJson($$"""{ "SocialSecurityNumber": "{{token}}", "Note": "{{token}}" }""", "kfcrlgsq");
        Assert.ThrowsAny<XunitException>(() => IdentifierLeakAssert.NotInJson($$"""{ "Note": "[SSN:{{token}}]" }""", "kfcrlgsq"));
    }

    /// <summary>
    /// A custody event's keyed digest (roadmap 1.11, D21), 64 lower-case hex digits, is left out by its shape, whole or with no
    /// letter or digit touching it; a run of another length, or one with a capital or a letter past f, is checked.
    /// </summary>
    [Fact]
    public void AnHmacInHex_IsLeftOut_ByItsShape_AndAnythingElseBesideItIsChecked()
    {
        const string digest = "212551234a1234b0212c55d1234e0f00212551234a1234b0212c55d1234e0f01";
        IdentifierLeakAssert.NotInJson($$"""{ "CustodyDigest": "{{digest}}", "Note": "digest {{digest}}." }""", Ssn);
        IdentifierLeakAssert.NotInText($$"""{"CustodyDigest":"{{digest}}","Sequence":3}""", Ssn);
        Assert.ThrowsAny<XunitException>(() => IdentifierLeakAssert.NotInJson($$"""{ "Note": "{{digest}} 1234" }""", Ssn));
        Assert.ThrowsAny<XunitException>(() => IdentifierLeakAssert.NotInJson($$"""{ "CustodyDigest": "{{digest[..^1]}}" }""", Ssn));
        Assert.ThrowsAny<XunitException>(() => IdentifierLeakAssert.NotInJson($$"""{ "CustodyDigest": "{{digest}}0" }""", Ssn));
        Assert.ThrowsAny<XunitException>(() => IdentifierLeakAssert.NotInJson($$"""{ "CustodyDigest": "{{digest.ToUpperInvariant()}}" }""", Ssn));
        Assert.ThrowsAny<XunitException>(() => IdentifierLeakAssert.NotInJson($$"""{ "CustodyDigest": "x{{digest}}" }""", Ssn));
    }

    [Theory]
    // Not a token: a digit in it, a letter outside its sixteen, a part too long or short, something added before or after.
    [InlineData("idt-hdmtbcqp-kfcrlgsqhnbtdmpcfrl1234sqh")]
    [InlineData("idt-hdmtbcqp-kfcrlgsqhnbtdmpcfrlkgsqh 1234")]
    [InlineData("1234 idt-hdmtbcqp-kfcrlgsqhnbtdmpcfrlkgsqh")]
    [InlineData("idt-hdmtbcqp1234-kfcrlgsqhnbtdmpcfrlkgsqh")]
    [InlineData("idt-hdmtbcqp-kfcrlgsqhnbtdmpcfrlkgsqhb1234")]
    [InlineData("tok-hdmtbcqp-kfcrlgsqhnbtdmpcfrlkgsqh1234")]
    public void AStringShapedAlmostLikeAToken_IsChecked(string value) =>
        Assert.ThrowsAny<XunitException>(() => IdentifierLeakAssert.NotInJson($$"""{ "Token": "{{value}}" }""", Ssn));

    [Theory]
    [InlineData("""{ "MiddleName": "212-55-1234" }""")] // the number as written
    [InlineData("""{ "Note": "SSN 212551234" }""")] // its digits
    [InlineData("""{ "Note": "ending in 1234" }""")] // last four
    [InlineData("""{ "Note": "area 212" }""")] // area number
    [InlineData("""{ "SsnLastFour": 1234 }""")] // a number
    [InlineData("""{ "Ssn": 212551234 }""")]
    [InlineData("""{ "Id": "212551234" }""")] // no field is skipped by its name, only by its value
    [InlineData("""{ "OccurredOnUtc": "212-55-1234" }""")]
    [InlineData("""{ "Note": "00001234-0000-4000-8000-000000000000 1234" }""")] // beside a GUID
    [InlineData("""{ "Note": "2026-11-26T12:00:00Z 212" }""")] // beside a timestamp
    [InlineData("""{ "Note": "x2026-11-26T12:00:00.1234567Zy" }""")] // not a timestamp: letters touch it
    [InlineData("""{ "Note": "000000001234-0000-4000-8000-000000000000" }""")] // not a GUID: a group too long
    [InlineData("""{ "Url": "/mugshots/000012340000400080002125512340001" }""")] // not a compact GUID: 33 hex digits
    [InlineData("""{ "Url": "/mugshots/00001234000040008000212551234000 1234" }""")] // beside a compact GUID
    [InlineData("""{ "Payload": "{\"Ssn\":\"212-55-1234\"}" }""")] // inside JSON held in a string
    [InlineData("""{ "Payload": "[1, {\"x\": 1234}]" }""")]
    [InlineData("""{ "ByNumber": { "212551234": true } }""")] // a property name
    [InlineData("""[{ "Evidence": [{ "Description": "x" }, { "Description": "ends 1234" }] }]""")] // deep in an array
    [InlineData("""{ "Payload": "{ not json 1234" }""")] // a string that only looks like JSON
    [InlineData("""{ "traceId": "00-1234" }""")] // not the shape of a trace id
    [InlineData("""{ "traceId": "00-12340212551234000000000000001234-2125512340001234-00-1234" }""")] // one with more after it
    public void APlantedSsnOrFragment_IsCaught(string json) =>
        Assert.ThrowsAny<XunitException>(() => IdentifierLeakAssert.NotInJson(json, Ssn));

    [Theory]
    [InlineData("Profile { Ssn = 212-55-1234 }")]
    [InlineData("Profile { Id = 00001234-0000-4000-8000-000000000000, Last4 = 1234 }")]
    [InlineData("Profile { Area = 212 }")]
    public void APlantedSsnInText_IsCaught(string text) =>
        Assert.ThrowsAny<XunitException>(() => IdentifierLeakAssert.NotInText(text, Ssn));

    [Fact]
    public void TheFailure_NamesThePath()
    {
        var failure = Assert.ThrowsAny<XunitException>(() =>
            IdentifierLeakAssert.NotInJson("""[{ "Evidence": [{ "Description": "ends 1234" }] }]""", Ssn));

        Assert.Contains("$[0].Evidence[0].Description", failure.Message);
    }
}
