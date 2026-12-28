using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// The installation's part of the logon notice (roadmap 1.5 PR 4, D11), bound from <c>Authentication:LogonNotice</c>. Host
/// configuration, not an agency setting: the notice is shown before anyone, and so any agency, is known.
/// </summary>
public sealed class LogonNoticeOptions
{
    /// <summary>The longest <see cref="Text"/> an installation should set. A longer one is still shown whole (<see cref="Problems"/>).</summary>
    public const int MaxTextLength = 2000;

    /// <summary>The value of <see cref="Acknowledgement"/> (the default) under which selecting the button acknowledges the notice.</summary>
    public const string SignInAcknowledgement = "SignIn";

    /// <summary>The value of <see cref="Acknowledgement"/> under which signing in with an account asks for a tick first.</summary>
    public const string CheckboxAcknowledgement = "Checkbox";

    /// <summary>A paragraph added after the fixed statements, such as the wording a CJIS Systems Agency asks for. Plain text.</summary>
    public string? Text { get; set; }

    /// <summary>
    /// <see cref="SignInAcknowledgement"/> or <see cref="CheckboxAcknowledgement"/>, in any case. Any other value asks for the
    /// tick, so a mistyped value never asks less of a user than the installation meant.
    /// </summary>
    public string? Acknowledgement { get; set; }

    /// <summary>Whether signing in with an account needs a tick.</summary>
    public bool NeedsTick =>
        !string.IsNullOrWhiteSpace(Acknowledgement) && !Is(SignInAcknowledgement);

    /// <summary>
    /// What an administrator of the server should correct, for the log at start. None of it stops the server or a sign-in: a
    /// notice is never cut short or left out.
    /// </summary>
    public IEnumerable<string> Problems()
    {
        if (NeedsTick && !Is(CheckboxAcknowledgement))
        {
            yield return $"Authentication:LogonNotice:Acknowledgement is neither {SignInAcknowledgement} nor {CheckboxAcknowledgement}; " +
                "every password form asks for a tick.";
        }
        if (Text?.Trim().Length > MaxTextLength)
        {
            yield return $"Authentication:LogonNotice:Text is {Text.Trim().Length} characters, over the {MaxTextLength} a sign-in " +
                "page is laid out for; it is shown whole.";
        }
    }

    private bool Is(string value) => string.Equals(Acknowledgement?.Trim(), value, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The system use notification shown before every sign-in with an account (roadmap 1.5 PR 4, D10; CJIS AC-8): the policy's four
/// statements, which no setting can change or remove, then the installation's own paragraph, then a line about the public demo where
/// it is offered. The Razor sign-in page, the React sign-in screen and the API (<c>GET /api/v1/auth/options</c>) all show this text.
/// The demo's own button asks for no acknowledgement of it (Documents/rulings/1.5.md, 28 December).
/// </summary>
/// <param name="Text">What is shown: paragraphs parted by a blank line.</param>
/// <param name="Version">
/// Which text it is: the first 16 hexadecimal digits of the SHA-256 of <paramref name="Text"/> in UTF-8. A sign-in's audit row
/// keeps it (<see cref="AuditingSignInManager.AcknowledgingNotice"/>), so the wording a user acknowledged can be told from a copy
/// of the wording.
/// </param>
/// <param name="NeedsTick">Whether signing in needs a tick as well as the button (<see cref="LogonNoticeOptions.Acknowledgement"/>).</param>
public sealed partial record LogonNotice(string Text, string Version, bool NeedsTick)
{
    /// <summary>The four statements of CJIS AC-8, in its order.</summary>
    public const string Statements =
        "You are accessing a restricted information system. System usage may be monitored, recorded and subject to audit. " +
        "Unauthorized use is prohibited and subject to criminal and civil penalties. Use of the system indicates consent to " +
        "monitoring and recording.";

    /// <summary>AC-8's description of the authorized use, for a system the public may use.</summary>
    public const string DemoStatement =
        "This is a public demonstration holding only fictional records. Anyone may explore it; do not enter real information " +
        "about anyone.";

    /// <summary>The notice for a server with <paramref name="options"/>, which offers the public demo sign-in or does not.</summary>
    public static LogonNotice Compose(LogonNoticeOptions options, bool demoOffered)
    {
        var paragraphs = new List<string> { Statements };
        var own = options.Text?.ReplaceLineEndings("\n").Trim();
        if (!string.IsNullOrEmpty(own))
            paragraphs.Add(BlankLines().Replace(own, "\n\n"));
        if (demoOffered)
            paragraphs.Add(DemoStatement);

        var text = string.Join("\n\n", paragraphs);
        var version = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
        return new LogonNotice(text, version, options.NeedsTick);
    }

    /// <summary><see cref="Text"/>'s paragraphs, for a page to lay out.</summary>
    public IReadOnlyList<string> Paragraphs => Text.Split("\n\n");

    /// <summary>
    /// Whether a sign-in form that showed the notice <paramref name="version"/>, ticked or not, acknowledges this one. A form
    /// from before the notice changed (or from before there was one) does not: its user has not seen this text.
    /// </summary>
    public bool IsAcknowledgedBy(string? version, bool ticked) => IsVersion(version) && (ticked || !NeedsTick);

    /// <summary>Whether <paramref name="version"/> names this text.</summary>
    public bool IsVersion(string? version) => string.Equals(version, Version, StringComparison.Ordinal);

    [GeneratedRegex(@"\n[^\S\n]*(?:\n[^\S\n]*)+")]
    private static partial Regex BlankLines();
}
