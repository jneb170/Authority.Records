namespace Modules.Records.UI.Middleware;

/// <summary>
/// Response security headers (issue #133). The defaults are the intended policy. The settings
/// exist so an operator can relax or tighten the Content-Security-Policy from
/// <c>deploy/aws/app.env</c> without a deploy (for example to report-only while checking a
/// new third-party script), not as a per-agency choice.
/// </summary>
public sealed class SecurityHeadersOptions
{
    public const string SectionName = "SecurityHeaders";

    /// <summary>
    /// The Content-Security-Policy sent on HTML responses. Null or blank uses
    /// <see cref="SecurityHeadersMiddleware.DefaultContentSecurityPolicy"/>.
    /// </summary>
    public string? ContentSecurityPolicy { get; set; }

    /// <summary>
    /// Sends the policy as <c>Content-Security-Policy-Report-Only</c>, so the browser logs
    /// violations in the console instead of blocking them.
    /// </summary>
    public bool ContentSecurityPolicyReportOnly { get; set; }
}
