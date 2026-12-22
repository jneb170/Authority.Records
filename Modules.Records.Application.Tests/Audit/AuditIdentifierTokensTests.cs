using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Tests.Audit;

/// <summary>
/// Roadmap 1.4 PR 5b: how an identifier is normalized before it is tokenized, the fixed code of each kind, and how a token
/// is written (no key here; the HMAC is the host's, tested in <c>AuditIdentifierTokenTests</c>).
/// </summary>
public sealed class AuditIdentifierTokensTests
{
    private static readonly Guid KeyId = Guid.Parse("0a1b2c3d-4e5f-4061-8728-394a5b6c7d8e");
    private const string Valid = "idt-bncpdqfr-bbccddffgghhjjkkllmmnnpp";

    [Fact]
    public void A_token_is_the_prefix_the_keys_letters_and_twenty_four_letters_of_the_mac()
    {
        var mac = Enumerable.Range(0, 32).Select(i => (byte)(i * 17)).ToArray();

        var token = AuditIdentifierTokens.Format(KeyId, mac);

        // The key's id 0a1b2c3d…: 0→b a→n 1→c b→p 2→d c→q 3→f d→r. Then the MAC's first twelve bytes, a letter a half-byte.
        Assert.Equal(Valid, token);
        Assert.Equal(4 + 8 + 1 + 24, token.Length);
        Assert.True(AuditIdentifierTokens.IsToken(token));
        Assert.Equal("bncpdqfr", AuditIdentifierTokens.KeyTagOf(token));
        Assert.Equal("bncpdqfr", AuditIdentifierTokens.KeyTag(KeyId));
        Assert.DoesNotMatch("[0-9aeiou]", token[4..]);
    }

    [Fact]
    public void A_mac_shorter_than_a_token_keeps_is_refused() =>
        Assert.Throws<ArgumentException>(() => AuditIdentifierTokens.Format(KeyId, new byte[11]));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("idt-bncpdqfr-bbccddffgghhjjkkllmmnnp")] // a letter short
    [InlineData("idt-bncpdqfr-bbccddffgghhjjkkllmmnnppb")] // a letter long
    [InlineData("idt-bncpdqfr-bbccddffgghhjjkkllmmnnp1")] // a digit
    [InlineData("idt-bncpdqfr-bbccddffgghhjjkkllmmnnpa")] // a vowel
    [InlineData("IDT-BNCPDQFR-BBCCDDFFGGHHJJKKLLMMNNPP")] // upper case
    [InlineData(" idt-bncpdqfr-bbccddffgghhjjkkllmmnnpp")] // anything around it
    [InlineData("[SSN:idt-bncpdqfr-bbccddffgghhjjkkllmmnnpp]")]
    [InlineData("idt-bncpdqfr-bbccddffgghhjjkkllmmnnpp\n")] // a line ending after it ($ would match before it)
    public void Only_a_whole_token_reads_as_one(string? value)
    {
        Assert.False(AuditIdentifierTokens.IsToken(value));
        Assert.Null(AuditIdentifierTokens.KeyTagOf(value));
    }

    [Theory]
    [InlineData(AuditIdentifier.SocialSecurityNumber, "212-55-1234", "212551234")]
    [InlineData(AuditIdentifier.SocialSecurityNumber, "２１２ ５５ １２３４", "212551234")]
    [InlineData(AuditIdentifier.Phone, "+1 (512) 555-0147", "5125550147")]
    [InlineData(AuditIdentifier.Phone, "512-555-0147 x12", "512555014712")]
    [InlineData(AuditIdentifier.Email, "  Jane.Doe@Example.COM ", "jane.doe@example.com")]
    [InlineData(AuditIdentifier.UserName, " Officer@Example.com", "officer@example.com")]
    [InlineData(AuditIdentifier.DateOfBirth, " 1985-03-07 ", "1985-03-07")]
    [InlineData(AuditIdentifier.PlateNumber, "abc-123", "ABC123")]
    [InlineData(AuditIdentifier.DriversLicenseNumber, "tx 1234 5678", "TX12345678")]
    [InlineData(AuditIdentifier.SerialNumber, "1hgcm-82633-a004352", "1HGCM82633A004352")]
    [InlineData(AuditIdentifier.CourtDocumentNumber, "2026-cr-0001", "2026CR0001")]
    [InlineData(AuditIdentifier.SearchTerm, "  Garcia,   MARÍA\t1985 ", "garcia, maría 1985")]
    [InlineData(AuditIdentifier.OrganizationIdentifier, " 12-3456789 ", "123456789")]
    [InlineData(AuditIdentifier.OrganizationIdentifier, "mb-123 456", "MB123456")]
    [InlineData(AuditIdentifier.SocialSecurityNumber, "unknown", "UNKNOWN")] // nothing of its kind: letters and digits
    [InlineData(AuditIdentifier.PlateNumber, " -- ", "--")] // nothing at all: as typed
    public void An_identifier_is_normalized_by_its_kind(AuditIdentifier identifier, string value, string normalized) =>
        Assert.Equal(normalized, AuditIdentifierTokens.Normalize(identifier, value));

    [Theory]
    [InlineData(AuditIdentifier.StateIdNumber, "05123456", "05123456 5123456 TX5123456 TX05123456")]
    [InlineData(AuditIdentifier.StateIdNumber, "5123456", "5123456 05123456 TX5123456 TX05123456")]
    [InlineData(AuditIdentifier.StateIdNumber, "tx-05123456", "tx-05123456 5123456 05123456 TX5123456")]
    [InlineData(AuditIdentifier.StateIdNumber, "OK123456789", "OK123456789 123456789")]
    [InlineData(AuditIdentifier.StateIdNumber, "A12B7", "A12B7")] // no plain number: as typed
    [InlineData(AuditIdentifier.StateIdNumber, "00000000", "00000000")]
    [InlineData(AuditIdentifier.FbiNumber, "0123456", "0123456")]
    public void A_lookup_tries_every_way_a_SID_may_have_been_typed(AuditIdentifier identifier, string value, string tried) =>
        Assert.Equal(tried.Split(' '), AuditIdentifierTokens.Spellings(identifier, value));

    [Fact]
    public void Every_kind_has_a_fixed_code_of_its_own()
    {
        var codes = Enum.GetValues<AuditIdentifier>().ToDictionary(k => k, AuditIdentifierTokens.Code);

        Assert.Equal(codes.Count, codes.Values.Distinct().Count());
        // A code never changes: tokens made under it could no longer be matched.
        Assert.Equal("ssn", codes[AuditIdentifier.SocialSecurityNumber]);
        Assert.Equal("username", codes[AuditIdentifier.UserName]);
        Assert.Equal("term", codes[AuditIdentifier.SearchTerm]);
        Assert.Equal("orgid", codes[AuditIdentifier.OrganizationIdentifier]);
        Assert.Throws<ArgumentOutOfRangeException>(() => AuditIdentifierTokens.Code((AuditIdentifier)999));
    }
}
