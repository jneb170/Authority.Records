using System.Text.RegularExpressions;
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

    /// <summary>
    /// A code works once (roadmap 1.5 PR 5a), so a form that takes one is sent once: the second click's would be refused, and
    /// counted toward the lockout. What the script does is tested in <c>web/e2e/sign-in.spec.ts</c>.
    /// </summary>
    [Fact]
    public void Every_page_that_takes_a_code_sends_its_form_once()
    {
        var root = ProductSource.Root();
        var pages = ProductSource.Files(root, ".cshtml")
            .Select(path => (Path: path, Source: File.ReadAllText(Path.Combine(root, path))))
            .Where(page => page.Source.Contains("one-time-code", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(["LoginMfa.cshtml", "Mfa.cshtml", "Unlock.cshtml"],
            pages.Select(page => Path.GetFileName(page.Path)).Order(StringComparer.Ordinal));
        Assert.All(pages, page =>
        {
            var form = Assert.Single(Regex.Matches(page.Source, "<form\\b(?<attributes>[^>]*)>(?<inside>.*?)</form>", RegexOptions.Singleline),
                m => m.Groups["inside"].Value.Contains("one-time-code", StringComparison.Ordinal));
            Assert.Contains("data-submit-once", form.Groups["attributes"].Value);
            Assert.Contains("<script src=\"/js/submitOnce.js\"></script>", page.Source);
        });
    }
}
