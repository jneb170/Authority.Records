using Modules.Records.UI.Pages.Account;

namespace Modules.Records.UI.Tests.Account;

public sealed class MfaPageFormattingTests
{
    [Fact]
    public void AuthenticatorUri_UsesTheStandardKeyUriFormat()
    {
        var uri = MfaModel.AuthenticatorUri("j.smith@pd.example", "ABCDEFGH23456");

        Assert.Equal(
            "otpauth://totp/Authority%20Records:j.smith%40pd.example?secret=ABCDEFGH23456&issuer=Authority%20Records&digits=6",
            uri);
    }

    [Fact]
    public void FormatKey_GroupsInFours()
        => Assert.Equal("abcd efgh 2345 6", MfaModel.FormatKey("ABCDEFGH23456"));

    [Theory]
    [InlineData("123 456", "123456")]
    [InlineData(" 123-456 ", "123456")]
    public void AuthenticatorCode_IgnoresSpacesAndDashes(string typed, string expected)
        => Assert.Equal(expected, LoginMfaModel.NormalizeAuthenticatorCode(typed));

    [Fact]
    public void RecoveryCode_KeepsTheDash_AndIsUpperCased()
        => Assert.Equal("ABCDE-12345", LoginMfaModel.NormalizeRecoveryCode(" abcde-12345 "));
}
